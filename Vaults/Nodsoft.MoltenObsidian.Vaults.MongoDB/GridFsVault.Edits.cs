using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

public sealed partial class GridFsVault
{
	/// <inheritdoc />
	public async ValueTask<IVaultFolder> CreateFolderAsync(string path)
	{
		path = GridFsSource.WritablePath(path);
		return (GridFsFolder)await EditAsync(path, async () =>
		{
			if (Folders.TryGetValue(path, out var existing)) return (null, (GridFsFolder)existing);
			CheckFree(path);
			await CheckHistoryAsync(path, null).ConfigureAwait(false);
			var folder = await PersistAsync(path, async () =>
			{
				var revision = await CreateMarkerAsync(path).ConfigureAwait(false);
				var created = _tree.EnsureFolder(path);
				created.Revision = revision;
				return created;
			}).ConfigureAwait(false);
			return (UpdateType.Add, folder);
		}).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async ValueTask<IVaultNote> WriteNoteAsync(string path, Stream content)
		=> (IVaultNote)await WriteAsync(GridFsSource.WritablePath(path, requireNote: true), content).ConfigureAwait(false);

	/// <inheritdoc />
	public ValueTask<IVaultFile> WriteFileAsync(string path, Stream content)
		=> WriteAsync(GridFsSource.WritablePath(path), content);

	private async ValueTask<IVaultFile> WriteAsync(string path, Stream content)
	{
		ArgumentNullException.ThrowIfNull(content);
		if (!content.CanRead) throw new ArgumentException("Expected a readable stream.", nameof(content));
		return (GridFsFile)await EditAsync(path, async () =>
		{
			var file = (GridFsFile?)Files.GetValueOrDefault(path);
			if (file is null) CheckFree(path);
			await CheckHistoryAsync(path, file).ConfigureAwait(false);

			var previous = file?.Revision;
			var options = previous?.ContentType is { } type
				? new GridFSUploadOptions { Metadata = new BsonDocument("contentType", type) } : null;
			using var upload = await _bucket.OpenUploadStreamAsync(_source.Filename(path), options).ConfigureAwait(false);
			try
			{
				await content.CopyToAsync(upload).ConfigureAwait(false);
			}
			catch
			{
				await upload.AbortAsync().ConfigureAwait(false);
				throw;
			}

			var revision = await PersistAsync(path, () => CompleteUploadAsync(path, upload, previous)).ConfigureAwait(false);
			if (file is null) return (UpdateType.Add, _tree.AddFile(path, revision));
			file.Revision = revision;
			return (UpdateType.Update, file);
		}).ConfigureAwait(false);
	}

	private async Task<GridFsRevision> CompleteUploadAsync(string path, GridFSUploadStream upload, GridFsRevision? previous)
	{
		try
		{
			await upload.CloseAsync().ConfigureAwait(false);
			// The upload must be the new winner and the entire previous history must
			// still be present, even if an older revision changed during streaming.
			var history = await _source.GetHistoryAsync(_bucket.Database, path).ConfigureAwait(false);
			if (history.Count != 1 || !history.TryGetValue(path, out var ids)
				|| !ids[0].Equals((BsonValue)upload.Id)
				|| (previous is null ? ids.Count != 1 : !previous.Matches(ids.Skip(1))))
				throw Stale(path);
			return new GridFsRevision(ids, previous?.ContentType);
		}
		catch
		{
			// Close disposes the stream even if inserting the file record fails.
			// DeleteAsync removes any orphan chunks before reporting a missing file.
			try { await _bucket.DeleteAsync(upload.Id).ConfigureAwait(false); }
			catch (GridFSFileNotFoundException) { }
			throw;
		}
	}

	/// <inheritdoc />
	public ValueTask DeleteNoteAsync(string path) => DeleteAsync(GridFsSource.WritablePath(path, requireNote: true), false);

	/// <inheritdoc />
	public ValueTask DeleteFileAsync(string path) => DeleteAsync(GridFsSource.WritablePath(path), false);

	/// <inheritdoc />
	public ValueTask DeleteFolderAsync(string path) => DeleteAsync(GridFsSource.WritablePath(path), true);

	private async ValueTask DeleteAsync(string path, bool folder)
	{
		await EditAsync(path, async () =>
		{
			var entity = FindSource(path, folder);
			var history = await CheckHistoryAsync(path, entity).ConfigureAwait(false);
			return (UpdateType.Remove, await PersistAsync(path, async () =>
			{
				await PreserveParentAsync(entity).ConfigureAwait(false);
				foreach (var ids in history.Values)
				{
					// Delete the current revision last so a failure cannot expose an older one.
					for (int i = ids.Count - 1; i >= 0; i--)
						await _bucket.DeleteAsync(ids[i]).ConfigureAwait(false);
				}
				_tree.Remove(entity);
				return entity;
			}).ConfigureAwait(false));
		}).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async ValueTask<IVaultFile> MoveFileAsync(string sourcePath, string destinationPath)
		=> (IVaultFile)await MoveAsync(GridFsSource.WritablePath(sourcePath), GridFsSource.WritablePath(destinationPath), false).ConfigureAwait(false);

	/// <inheritdoc />
	public async ValueTask<IVaultNote> MoveNoteAsync(string sourcePath, string destinationPath)
		=> (IVaultNote)await MoveAsync(GridFsSource.WritablePath(sourcePath, requireNote: true),
			GridFsSource.WritablePath(destinationPath, requireNote: true), false).ConfigureAwait(false);

	/// <inheritdoc />
	public async ValueTask<IVaultFolder> MoveFolderAsync(string sourcePath, string destinationPath)
		=> (IVaultFolder)await MoveAsync(GridFsSource.WritablePath(sourcePath), GridFsSource.WritablePath(destinationPath), true).ConfigureAwait(false);

	private ValueTask<GridFsEntity> MoveAsync(string source, string destination, bool folder)
		=> EditAsync(source, async () =>
		{
			var entity = FindSource(source, folder);
			if (folder && destination.StartsWith(source + "/", StringComparison.Ordinal))
				throw new ArgumentException("A folder cannot be moved inside itself.", nameof(destination));
			CheckFree(destination);
			var parent = (GridFsFolder?)GetFolder(GridFsTree.ParentPath(destination))
				?? throw new DirectoryNotFoundException($"The destination parent of '{destination}' does not exist.");
			var history = await CheckHistoryAsync(source, entity).ConfigureAwait(false);
			await CheckHistoryAsync(destination, null).ConfigureAwait(false);
			if (parent != Root && !await _source.FolderExistsAsync(_bucket.Database, parent.Path).ConfigureAwait(false))
				throw Stale(parent.Path);

			return (UpdateType.Move, await PersistAsync(source, async () =>
			{
				if (parent != entity.Parent) await PreserveParentAsync(entity).ConfigureAwait(false);
				foreach (var (key, ids) in history)
				{
					string filename = _source.Filename(destination + key[source.Length..]);
					foreach (var id in ids)
						await _bucket.RenameAsync(id, filename).ConfigureAwait(false);
				}
				return _tree.Move(entity, destination, parent);
			}).ConfigureAwait(false));
		});

	private GridFsEntity FindSource(string path, bool folder)
	{
		if (folder) return (GridFsFolder?)Folders.GetValueOrDefault(path)
			?? throw new DirectoryNotFoundException($"Folder '{path}' does not exist.");
		return (GridFsFile?)Files.GetValueOrDefault(path) ?? throw new FileNotFoundException($"File '{path}' does not exist.", path);
	}

	private void CheckFree(string path)
	{
		if (Folders.ContainsKey(path) || Files.ContainsKey(path))
			throw new InvalidOperationException($"An entity already exists at '{path}'.");
		for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
			if (Files.ContainsKey(path[..i]))
				throw new InvalidOperationException($"A file already exists at '{path[..i]}'.");
	}

	private async Task<GridFsRevision> CreateMarkerAsync(string path)
	{
		var options = new GridFSUploadOptions { Metadata = new BsonDocument(GridFsSource.Marker, true) };
		var id = await _bucket.UploadFromBytesAsync(_source.Filename(path + "/"), [], options).ConfigureAwait(false);
		return new GridFsRevision([id]);
	}

	private async Task PreserveParentAsync(GridFsEntity entity)
	{
		var parent = entity.Parent!;
		// Different snapshots can each remove a sibling. Make the parent durable
		// before removing this child, even if other children are still visible.
		if (parent != Root && !await _source.HasFolderMarkerAsync(_bucket.Database, parent.Path).ConfigureAwait(false))
			parent.Revision = await CreateMarkerAsync(parent.Path).ConfigureAwait(false);
	}

	private async Task<Dictionary<string, List<BsonValue>>> CheckHistoryAsync(string path, GridFsEntity? entity)
	{
		var history = await _source.GetHistoryAsync(_bucket.Database, path).ConfigureAwait(false);
		int expected = 0;
		if (entity is not null)
		{
			foreach (var entry in entity.Subtree())
			{
				if (entry.Revision is not { } revision) continue;
				expected++;
				if (!history.TryGetValue(entry.Key, out var ids) || !revision.Matches(ids))
					throw Stale(entry.Path);
			}
		}
		if (expected != history.Count) throw Stale(path);
		return history;
	}

	private static IOException Stale(string path)
		=> new($"GridFS contents at '{path}' changed. Reopen the vault before editing.");

	private async ValueTask<GridFsEntity> EditAsync(string path, Func<Task<(UpdateType? Type, GridFsEntity Entity)>> edit)
	{
		await _writer.WaitAsync().ConfigureAwait(false);
		(UpdateType? type, GridFsEntity entity) result;
		try
		{
			result = await edit().ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is MongoException or TimeoutException)
		{
			throw new IOException($"Could not edit GridFS path '{path}'.", ex);
		}
		finally
		{
			_writer.Release();
		}

		// Subscribers may call back into the vault, so notify outside the writer gate.
		if (result.type is { } type && VaultUpdate is { } handlers)
		{
			var args = new VaultUpdateEventArgs(type, result.entity);
			foreach (IVault.VaultUpdateEventHandler handler in handlers.GetInvocationList())
				await handler(this, args).ConfigureAwait(false);
		}
		return result.entity;
	}

	// A GridFS move or delete can span many documents. After an interrupted operation
	// reload into a separate tree so a failed read cannot leave a half-built index.
	private async Task<T> PersistAsync<T>(string path, Func<Task<T>> persist)
	{
		try
		{
			return await persist().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			var recovered = new GridFsTree(this, _bucket);
			try
			{
				await LoadAsync(recovered).ConfigureAwait(false);
				_tree = recovered;
			}
			catch (Exception recoveryError)
			{
				throw new IOException($"Could not reconcile GridFS path '{path}'. Reopen the vault.", new AggregateException(ex, recoveryError));
			}
			throw new IOException($"Could not complete the edit at GridFS path '{path}'. The vault has been reloaded.", ex);
		}
	}
}
