using Tmds.Ssh;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

internal sealed partial class SftpConnection
{
	// Keep the connection alive through a whole scan or mutation, including rollback.
	public async ValueTask<T> ExecuteAsync<T>(Func<ValueTask<T>> operation)
	{
		Acquire();
		try
		{
			return await operation().ConfigureAwait(false);
		}
		catch (SshException error)
		{
			throw ConnectionError(error);
		}
		catch (SftpException error)
		{
			throw error.Error switch
			{
				SftpError.PermissionDenied => new UnauthorizedAccessException("The server denied access to the SFTP vault."),
				SftpError.NoSuchFile => new FileNotFoundException("The SFTP vault entry no longer exists."),
				_ => new IOException("The SFTP vault operation failed.")
			};
		}
		finally
		{
			Release();
		}
	}

	public async ValueTask<Dictionary<string, UnixFileType>> ListAsync(string directory, CancellationToken ct)
	{
		var attributes = await InspectAsync(directory, ct).ConfigureAwait(false);
		if (attributes?.FileType != UnixFileType.Directory)
			throw new DirectoryNotFoundException($"SFTP vault directory '{directory}' was not found.");

		// Traverse one level at a time so excluded or linked directories are never entered.
		var entries = _client.GetDirectoryEntriesAsync(_root + directory,
			static (ref SftpFileEntry entry) => (entry.FileName.ToString(), entry.FileType),
			new Tmds.Ssh.EnumerationOptions { FollowFileLinks = false, FollowDirectoryLinks = false });
		Dictionary<string, UnixFileType> result = new(StringComparer.Ordinal);
		try
		{
			await foreach (var (name, type) in entries.WithCancellation(ct).ConfigureAwait(false))
				if (!result.TryAdd(name, type))
					throw new InvalidDataException("Duplicate SFTP directory entry.");
		}
		catch (Exception error) when (error is InvalidOperationException or InvalidDataException)
		{
			// Tmds.Ssh requires size, owner, mode and timestamps on each READDIR entry.
			throw new InvalidDataException("The SFTP server returned invalid or incomplete directory metadata.");
		}
		return result;
	}

	public async ValueTask CreateDirectoriesAsync(string path, Func<string, bool> isIndexed, List<string> created)
	{
		if ((await InspectAsync("").ConfigureAwait(false))?.FileType != UnixFileType.Directory)
			throw new DirectoryNotFoundException("The SFTP vault root does not exist.");

		string current = "";
		foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			current = current.Length == 0 ? name : current + "/" + name;
			var attributes = await StatAsync(_root + current, CancellationToken.None).ConfigureAwait(false);
			if (attributes is null)
			{
				await _client.CreateNewDirectoryAsync(_root + current, createParents: false).ConfigureAwait(false);
				created.Add(current);
			}
			else if (attributes.FileType != UnixFileType.Directory)
				throw new InvalidOperationException($"A file already exists at '{current}'.");
			// A case-insensitive server can resolve an alias that READDIR never listed.
			else if (!isIndexed(current))
				throw new InvalidOperationException($"Directory '{current}' is not indexed under this spelling. Check the path or reopen the vault.");
		}
	}

	public async ValueTask DeleteAsync(string path, bool directory)
	{
		var attributes = await InspectAsync(path).ConfigureAwait(false);
		if (directory)
		{
			if (attributes?.FileType != UnixFileType.Directory)
				throw new DirectoryNotFoundException($"SFTP vault directory '{path}' was not found.");
			await _client.DeleteDirectoryAsync(_root + path, recursive: false).ConfigureAwait(false);
		}
		else
		{
			if (attributes?.FileType != UnixFileType.RegularFile)
				throw new FileNotFoundException($"SFTP vault file '{path}' was not found.", path);
			await _client.DeleteFileAsync(_root + path).ConfigureAwait(false);
		}
	}

	public ValueTask RenameAsync(string source, string destination) =>
		_client.RenameAsync(_root + source, _root + destination);

	// SFTP v3 rename cannot replace an existing target. Stage beside the target, close
	// the upload before touching the original, and keep a backup until installation succeeds.
	public async ValueTask UploadAsync(string path, Stream content, bool overwrite, CancellationToken ct = default)
	{
		var original = await InspectAsync(path, ct).ConfigureAwait(false);
		if (original is not null && (!overwrite || original.FileType != UnixFileType.RegularFile))
			throw new InvalidOperationException($"An entry already exists at '{path}'.");
		// Tmds.Ssh uses -1 for omitted UID/GID fields. Require explicit IDs before replacing a file.
		if (original is { Uid: -1 } or { Gid: -1 })
			throw new IOException("The SFTP server did not report the file's owner and group.");

		string sibling = path[..(path.LastIndexOf('/') + 1)] + SftpPath.TemporaryPrefix + Guid.NewGuid().ToString("N");
		string temporary = sibling + ".tmp";
		string backup = sibling + ".bak";
		var options = new FileOpenOptions();
		// Keep the upload private until the server has applied the original owner and group.
		if (original is not null) options.CreatePermissions = UnixFilePermissions.UserRead | UnixFilePermissions.UserWrite;
		SftpFile upload = await _client.CreateNewFileAsync(_root + temporary, FileAccess.Write, options, ct)
			.ConfigureAwait(false);
		try
		{
			using (upload)
			{
				await content.CopyToAsync(upload, ct).ConfigureAwait(false);
				if (original is not null)
					await RestoreAccessAsync(upload, original, ct).ConfigureAwait(false);
				await upload.CloseAsync(ct).ConfigureAwait(false);
			}
			var target = await InspectAsync(path, ct).ConfigureAwait(false);
			var staged = await StatAsync(_root + temporary, ct).ConfigureAwait(false);
			if (original?.FileType != target?.FileType || staged?.FileType != UnixFileType.RegularFile)
				throw new IOException($"The remote files changed during upload to '{path}'.");
			// Verify the effective access after close. Some servers acknowledge but ignore FSETSTAT.
			if (original is not null && (!HasSameAccess(staged, original) || !HasSameAccess(target!, original)))
				throw new IOException("Could not preserve the SFTP file's owner, group and permissions.");
			ct.ThrowIfCancellationRequested();
			if (original is not null)
				await RenameAsync(path, backup).ConfigureAwait(false);
			try
			{
				await RenameAsync(temporary, path).ConfigureAwait(false);
			}
			catch when (original is not null)
			{
				// If another writer created the target this rename will fail, preserving both copies.
				await RenameAsync(backup, path).ConfigureAwait(false);
				throw;
			}
		}
		catch
		{
			await TryDeleteAsync(temporary, directory: false).ConfigureAwait(false);
			throw;
		}
		if (original is not null)
			await TryDeleteAsync(backup, directory: false).ConfigureAwait(false);
	}

	private static bool HasSameAccess(FileEntryAttributes file, FileEntryAttributes original) =>
		file.Uid == original.Uid && file.Gid == original.Gid && file.Permissions == original.Permissions;

	private static async ValueTask RestoreAccessAsync(SftpFile upload, FileEntryAttributes original, CancellationToken ct)
	{
		var staged = await upload.GetAttributesAsync(ct).ConfigureAwait(false);
		if (staged.Uid != original.Uid || staged.Gid != original.Gid)
		{
			// Changing ownership can clear mode bits, so check the mode afterwards.
			await upload.SetAttributesAsync(ids: (original.Uid, original.Gid), cancellationToken: ct).ConfigureAwait(false);
			staged = await upload.GetAttributesAsync(ct).ConfigureAwait(false);
			if (staged.Uid != original.Uid || staged.Gid != original.Gid)
				throw new IOException("Could not preserve the SFTP file's owner and group.");
		}
		if (staged.Permissions != original.Permissions)
			await upload.SetAttributesAsync(permissions: original.Permissions, cancellationToken: ct).ConfigureAwait(false);
	}

	// Never mask the primary failure or recursively delete an item another writer may have populated.
	public async ValueTask TryDeleteAsync(string path, bool directory)
	{
		try { await DeleteAsync(path, directory).ConfigureAwait(false); }
		catch (Exception error) when (error is IOException or SshException or UnauthorizedAccessException) { }
	}
}
