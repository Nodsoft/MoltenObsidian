using System.Runtime.Versioning;
using System.Text.Json;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Tmds.Ssh;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

/// <summary>A writable SFTP vault indexed from the remote directory. Reopen to see external changes.</summary>
[UnsupportedOSPlatform("browser")]
public sealed class WritableSftpRemoteVault : SftpRemoteVault, IWritableVault
{
	private readonly SemaphoreSlim _mutations = new(1, 1);
	private readonly SftpConnection _sftp;

	private WritableSftpRemoteVault(SftpConnection connection) : base(connection.RootName, connection.OpenReadAsync)
		=> _sftp = connection;

	/// <inheritdoc />
	public override event IVault.VaultUpdateEventHandler? VaultUpdate;

	private readonly record struct Notification(IVault.VaultUpdateEventHandler Handlers, VaultUpdateEventArgs Args, NotificationBatch Batch);
	private readonly Queue<Notification> _notifications = [];
	private readonly AsyncLocal<NotificationBatch?> _dispatching = new();

	// A top-level write waits for its own notifications and any writes made by its subscribers.
	// A nested write must return to the subscriber before the next notification can run.
	private sealed class NotificationBatch
	{
		public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public int Pending;
		public List<Exception>? Errors;
	}

	private async Task DispatchAsync()
	{
		while (true)
		{
			// Leave the current item at the head so enqueuing writers know a dispatcher is active.
			Notification current;
			lock (_notifications) current = _notifications.Peek();
			var batch = current.Batch;
			_dispatching.Value = batch;
			foreach (var handler in Delegate.EnumerateInvocationList(current.Handlers))
			{
				try { await handler(this, current.Args).ConfigureAwait(false); }
				catch (Exception error) { (batch.Errors ??= []).Add(error); }
			}
			_dispatching.Value = null;
			lock (_notifications)
			{
				_notifications.Dequeue();
				if (--batch.Pending == 0)
				{
					if (batch.Errors is { } errors)
						batch.Completion.SetException(errors.Count == 1 ? errors[0] : new AggregateException(errors));
					else batch.Completion.SetResult();
				}
				if (_notifications.Count == 0) return;
			}
		}
	}

	/// <summary>Scans an existing directory and creates an initial manifest only if the directory is empty.</summary>
	/// <remarks>Edits do not publish a new manifest. Reads and writes share the same SSH connection.</remarks>
	public new static Task<WritableSftpRemoteVault> OpenAsync(SftpVaultOptions options, CancellationToken cancellationToken = default)
		=> OpenCoreAsync(options, static (connection, ct) => connection.ExecuteAsync(async () =>
		{
			var vault = new WritableSftpRemoteVault(connection);
			await vault.ScanAsync(ct).ConfigureAwait(false);
			return vault;
		}).AsTask(), cancellationToken);

	private async ValueTask ScanAsync(CancellationToken ct)
	{
		Stack<string> pending = new();
		pending.Push("");
		while (pending.TryPop(out string? directory))
		{
			var entries = await _sftp.ListAsync(directory, ct).ConfigureAwait(false);
			if (directory.Length == 0 && entries.Count == 0)
			{
				var manifest = new RemoteVaultManifest { Name = Name };
				using MemoryStream content = new(JsonSerializer.SerializeToUtf8Bytes(manifest, JsonSerializerOptions.Web));
				await _sftp.UploadAsync(RemoteVaultManifest.ManifestFileName, content, overwrite: false, ct).ConfigureAwait(false);
			}

			foreach (var (name, type) in entries)
			{
				ct.ThrowIfCancellationRequested();
				if (!SftpPath.IsWritableName(name) || SftpPath.IsExcluded(name)) continue;
				string path = directory.Length == 0 ? name : directory + "/" + name;
				if (type == UnixFileType.Directory)
				{
					EnsureFolder(path);
					pending.Push(path);
				}
				else if (type == UnixFileType.RegularFile)
					UpsertFile(path);
			}
		}
	}

	// Collect changes while holding the mutation gate, including any successful parts of a failed delete.
	private async ValueTask<T> MutateAsync<T>(Func<List<VaultUpdateEventArgs>, ValueTask<T>> operation) where T : IVaultEntity
	{
		List<VaultUpdateEventArgs> changes = [];
		await _mutations.WaitAsync().ConfigureAwait(false);
		T result;
		try
		{
			result = await _sftp.ExecuteAsync(() => operation(changes)).ConfigureAwait(false);
		}
		catch (Exception mutationError)
		{
			// Partial deletions still need delivery. A handler failure must not hide the storage error.
			try { await FinishMutationAsync(changes).ConfigureAwait(false); }
			catch (Exception deliveryError) { throw new AggregateException(mutationError, deliveryError); }
			throw;
		}
		await FinishMutationAsync(changes).ConfigureAwait(false);
		return result;
	}

	private Task FinishMutationAsync(List<VaultUpdateEventArgs> changes)
	{
		bool startDispatcher = false;
		Task delivery = Task.CompletedTask;
		lock (_notifications)
		{
			try
			{
				if (changes.Count > 0 && VaultUpdate is { } handlers)
				{
					startDispatcher = _notifications.Count == 0;
					var batch = _dispatching.Value;
					if (batch is null || batch.Pending == 0)
					{
						batch = new();
						delivery = batch.Completion.Task;
					}
					batch.Pending += changes.Count;
					foreach (var change in changes)
						_notifications.Enqueue(new(handlers, change, batch));
				}
			}
			finally
			{
				// Publish in commit order, but let handlers reenter before dispatching.
				_mutations.Release();
			}
		}
		if (startDispatcher) _ = DispatchAsync();
		return delivery;
	}

	/// <inheritdoc />
	public ValueTask<IVaultFolder> CreateFolderAsync(string path) => MutateAsync<IVaultFolder>(async changes =>
	{
		path = SftpPath.Normalize(path);
		bool exists = Folders.ContainsKey(path);
		await CreateAsync(path, null).ConfigureAwait(false);
		var folder = EnsureFolder(path);
		if (!exists) changes.Add(new(UpdateType.Add, folder));
		return folder;
	});

	/// <inheritdoc />
	public ValueTask<IVaultFile> WriteFileAsync(string path, Stream content) => MutateAsync<IVaultFile>(async changes =>
	{
		ArgumentNullException.ThrowIfNull(content);
		path = SftpPath.Normalize(path);
		if (Folders.ContainsKey(path))
			throw new InvalidOperationException($"A folder already exists at '{path}'.");
		bool exists = Files.ContainsKey(path);
		await CreateAsync(path, content).ConfigureAwait(false);
		var file = UpsertFile(path);
		changes.Add(new(exists ? UpdateType.Update : UpdateType.Add, file));
		return file;
	});

	private async ValueTask CreateAsync(string path, Stream? content)
	{
		string directory = content is null ? path : SftpPath.Parent(path);
		for (string parent = directory; parent.Length > 0; parent = SftpPath.Parent(parent))
			if (Files.ContainsKey(parent)) throw new InvalidOperationException($"A file already exists at '{parent}'.");

		List<string> created = [];
		try
		{
			await _sftp.CreateDirectoriesAsync(directory, Folders.ContainsKey, created).ConfigureAwait(false);
			if (content is not null)
				await _sftp.UploadAsync(path, content, overwrite: Files.ContainsKey(path)).ConfigureAwait(false);
		}
		catch
		{
			for (int i = created.Count - 1; i >= 0; i--)
				await _sftp.TryDeleteAsync(created[i], directory: true).ConfigureAwait(false);
			throw;
		}
	}

	/// <inheritdoc />
	public async ValueTask DeleteFileAsync(string path)
	{
		await MutateAsync<IVaultFile>(async changes =>
		{
			path = SftpPath.Normalize(path);
			if (!Files.ContainsKey(path)) throw new FileNotFoundException("File not found in the SFTP vault.", path);
			await _sftp.DeleteAsync(path, directory: false).ConfigureAwait(false);
			var file = RemoveFile(path);
			changes.Add(new(UpdateType.Remove, file));
			return file;
		}).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async ValueTask DeleteFolderAsync(string path)
	{
		await MutateAsync<IVaultFolder>(async changes =>
		{
			path = SftpPath.Normalize(path);
			var entries = await CheckSubtreeAsync(path).ConfigureAwait(false);
			int remaining = entries.Count;
			try
			{
				// Delete children first, keeping the index in sync even if a later removal fails.
				for (; remaining > 0; remaining--)
				{
					IVaultEntity entry = entries[remaining - 1];
					await _sftp.DeleteAsync(entry.Path, entry is IVaultFolder).ConfigureAwait(false);
					if (entry is IVaultFolder) RemoveFolder(entry.Path);
					else RemoveFile(entry.Path);
				}
			}
			catch
			{
				// A partial delete cannot be rolled back. Report only the entries actually removed.
				for (int i = entries.Count - 1; i >= remaining; i--)
					changes.Add(new(UpdateType.Remove, entries[i]));
				throw;
			}
			changes.Add(new(UpdateType.Remove, entries[0]));
			return (IVaultFolder)entries[0];
		}).ConfigureAwait(false);
	}

	// Never move or recursively delete a directory containing excluded, linked or unindexed entries.
	private async ValueTask<List<IVaultEntity>> CheckSubtreeAsync(string path)
	{
		if (!Folders.TryGetValue(path, out IVaultFolder? folder))
			throw new DirectoryNotFoundException($"Folder '{path}' not found in the SFTP vault.");

		List<IVaultEntity> entries = [folder];
		for (int i = 0; i < entries.Count; i++)
		{
			if (entries[i] is not IVaultFolder current) continue;
			var children = await _sftp.ListAsync(current.Path, CancellationToken.None).ConfigureAwait(false);
			foreach (var (name, type) in children)
			{
				string child = current.Path + "/" + name;
				if (!SftpPath.IsWritableName(name) || SftpPath.IsExcluded(name))
					throw new UnauthorizedAccessException("The folder contains a protected entry.");
				if (type == UnixFileType.Directory && Folders.TryGetValue(child, out var subfolder))
					entries.Add(subfolder);
				else if (type == UnixFileType.RegularFile && Files.TryGetValue(child, out var file))
					entries.Add(file);
				else
					throw new UnauthorizedAccessException("The folder contains an unindexed entry.");
			}
			if (children.Count != current.Subfolders.Count + current.Files.Count)
				throw new IOException("The remote folder has changed. Reopen the SFTP vault.");
		}
		return entries;
	}

	/// <inheritdoc />
	public ValueTask<IVaultFile> MoveFileAsync(string sourcePath, string destinationPath) => MutateAsync<IVaultFile>(async changes =>
	{
		sourcePath = SftpPath.Normalize(sourcePath);
		destinationPath = SftpPath.Normalize(destinationPath);
		if (!Files.ContainsKey(sourcePath) || (await _sftp.InspectAsync(sourcePath).ConfigureAwait(false))?.FileType != UnixFileType.RegularFile)
			throw new FileNotFoundException("File not found in the SFTP vault.", sourcePath);
		await MoveAsync(sourcePath, destinationPath).ConfigureAwait(false);
		var file = RelocateFile(sourcePath, destinationPath);
		changes.Add(new(UpdateType.Move, file));
		return file;
	});

	/// <inheritdoc />
	public ValueTask<IVaultFolder> MoveFolderAsync(string sourcePath, string destinationPath) => MutateAsync<IVaultFolder>(async changes =>
	{
		sourcePath = SftpPath.Normalize(sourcePath);
		destinationPath = SftpPath.Normalize(destinationPath);
		if (destinationPath.StartsWith(sourcePath + "/", StringComparison.Ordinal))
			throw new ArgumentException("Cannot move a folder inside itself.", nameof(destinationPath));
		await CheckSubtreeAsync(sourcePath).ConfigureAwait(false);
		await MoveAsync(sourcePath, destinationPath).ConfigureAwait(false);
		var folder = RelocateFolder(sourcePath, destinationPath);
		changes.Add(new(UpdateType.Move, folder));
		return folder;
	});

	private async ValueTask MoveAsync(string source, string destination)
	{
		string parent = SftpPath.Parent(destination);
		if (parent.Length > 0 && !Folders.ContainsKey(parent))
			throw new DirectoryNotFoundException($"Destination folder '{parent}' not found in the SFTP vault.");
		if (Folders.ContainsKey(destination) || Files.ContainsKey(destination) ||
			await _sftp.InspectAsync(destination).ConfigureAwait(false) is not null)
			throw new InvalidOperationException($"An entry already exists at '{destination}'.");
		await _sftp.RenameAsync(source, destination).ConfigureAwait(false);
	}

	private static string NotePath(string path) => path?.EndsWith(".md", StringComparison.OrdinalIgnoreCase) == true
		? path : throw new ArgumentException("Note paths must end in .md.", nameof(path));

	/// <inheritdoc />
	public async ValueTask<IVaultNote> WriteNoteAsync(string path, Stream content) =>
		(IVaultNote)await WriteFileAsync(NotePath(path), content).ConfigureAwait(false);

	/// <inheritdoc />
	public ValueTask DeleteNoteAsync(string path) => DeleteFileAsync(NotePath(path));

	/// <inheritdoc />
	public async ValueTask<IVaultNote> MoveNoteAsync(string sourcePath, string destinationPath) =>
		(IVaultNote)await MoveFileAsync(NotePath(sourcePath), NotePath(destinationPath)).ConfigureAwait(false);
}
