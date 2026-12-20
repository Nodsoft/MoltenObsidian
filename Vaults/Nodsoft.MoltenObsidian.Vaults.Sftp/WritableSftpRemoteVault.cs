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

	private async ValueTask NotifyAsync(UpdateType type, IVaultEntity entity)
	{
		if (VaultUpdate is not { } subscribers) return;
		VaultUpdateEventArgs args = new(type, entity);
		foreach (var handler in Delegate.EnumerateInvocationList(subscribers))
			await handler(this, args).ConfigureAwait(false);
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

	// Serialize the remote change and its matching index update. Event handlers may themselves write.
	private async ValueTask<T> MutateAsync<T>(Func<ValueTask<(T Entity, UpdateType? Change)>> operation) where T : IVaultEntity
	{
		await _mutations.WaitAsync().ConfigureAwait(false);
		(T Entity, UpdateType? Change) result;
		try
		{
			result = await _sftp.ExecuteAsync(operation).ConfigureAwait(false);
		}
		finally
		{
			_mutations.Release();
		}
		if (result.Change is { } change)
			await NotifyAsync(change, result.Entity).ConfigureAwait(false);
		return result.Entity;
	}

	/// <inheritdoc />
	public ValueTask<IVaultFolder> CreateFolderAsync(string path) => MutateAsync<IVaultFolder>(async () =>
	{
		path = SftpPath.Normalize(path);
		bool exists = Folders.ContainsKey(path);
		await CreateAsync(path, null).ConfigureAwait(false);
		return (EnsureFolder(path), exists ? null : UpdateType.Add);
	});

	/// <inheritdoc />
	public ValueTask<IVaultFile> WriteFileAsync(string path, Stream content) => MutateAsync<IVaultFile>(async () =>
	{
		ArgumentNullException.ThrowIfNull(content);
		path = SftpPath.Normalize(path);
		if (Folders.ContainsKey(path))
			throw new InvalidOperationException($"A folder already exists at '{path}'.");
		bool exists = Files.ContainsKey(path);
		await CreateAsync(path, content).ConfigureAwait(false);
		return (UpsertFile(path), exists ? UpdateType.Update : UpdateType.Add);
	});

	private async ValueTask CreateAsync(string path, Stream? content)
	{
		string directory = content is null ? path : SftpPath.Parent(path);
		for (string parent = directory; parent.Length > 0; parent = SftpPath.Parent(parent))
			if (Files.ContainsKey(parent)) throw new InvalidOperationException($"A file already exists at '{parent}'.");

		List<string> created = [];
		try
		{
			await _sftp.CreateDirectoriesAsync(directory, created).ConfigureAwait(false);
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
		await MutateAsync<IVaultFile>(async () =>
		{
			path = SftpPath.Normalize(path);
			if (!Files.ContainsKey(path)) throw new FileNotFoundException("File not found in the SFTP vault.", path);
			await _sftp.DeleteAsync(path, directory: false).ConfigureAwait(false);
			return (RemoveFile(path), UpdateType.Remove);
		}).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async ValueTask DeleteFolderAsync(string path)
	{
		List<IVaultEntity> entries = [];
		int remaining = 0;
		try
		{
			await MutateAsync<IVaultFolder>(async () =>
			{
				path = SftpPath.Normalize(path);
				entries = await CheckSubtreeAsync(path).ConfigureAwait(false);
				// Delete children first, keeping the index in sync even if a later removal fails.
				for (remaining = entries.Count; remaining > 0; remaining--)
				{
					IVaultEntity entry = entries[remaining - 1];
					await _sftp.DeleteAsync(entry.Path, entry is IVaultFolder).ConfigureAwait(false);
					if (entry is IVaultFolder) RemoveFolder(entry.Path);
					else RemoveFile(entry.Path);
				}
				return ((IVaultFolder)entries[0], UpdateType.Remove);
			}).ConfigureAwait(false);
		}
		catch when (remaining > 0 && remaining < entries.Count)
		{
			// A partial delete cannot be rolled back. Report only the entries actually removed.
			for (int i = entries.Count - 1; i >= remaining; i--)
				await NotifyAsync(UpdateType.Remove, entries[i]).ConfigureAwait(false);
			throw;
		}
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
	public ValueTask<IVaultFile> MoveFileAsync(string sourcePath, string destinationPath) => MutateAsync<IVaultFile>(async () =>
	{
		sourcePath = SftpPath.Normalize(sourcePath);
		destinationPath = SftpPath.Normalize(destinationPath);
		if (!Files.ContainsKey(sourcePath) || (await _sftp.InspectAsync(sourcePath).ConfigureAwait(false))?.FileType != UnixFileType.RegularFile)
			throw new FileNotFoundException("File not found in the SFTP vault.", sourcePath);
		await MoveAsync(sourcePath, destinationPath).ConfigureAwait(false);
		return (RelocateFile(sourcePath, destinationPath), UpdateType.Move);
	});

	/// <inheritdoc />
	public ValueTask<IVaultFolder> MoveFolderAsync(string sourcePath, string destinationPath) => MutateAsync<IVaultFolder>(async () =>
	{
		sourcePath = SftpPath.Normalize(sourcePath);
		destinationPath = SftpPath.Normalize(destinationPath);
		if (destinationPath.StartsWith(sourcePath + "/", StringComparison.Ordinal))
			throw new ArgumentException("Cannot move a folder inside itself.", nameof(destinationPath));
		await CheckSubtreeAsync(sourcePath).ConfigureAwait(false);
		await MoveAsync(sourcePath, destinationPath).ConfigureAwait(false);
		return (RelocateFolder(sourcePath, destinationPath), UpdateType.Move);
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
