using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

/// <summary>A read-only snapshot of a GridFS bucket or a folder within it.</summary>
public sealed class GridFsVault : IVault
{
	private readonly GridFSBucket _bucket;
	private readonly GridFsFolder _root;
	private readonly Dictionary<string, IVaultFolder> _folders = new(StringComparer.Ordinal);
	private readonly Dictionary<string, IVaultFile> _files = new(StringComparer.Ordinal);
	private readonly Dictionary<string, IVaultNote> _notes = new(StringComparer.Ordinal);

	private GridFsVault(IMongoDatabase database, GridFsSource source)
	{
		_bucket = new GridFSBucket(database, new GridFSBucketOptions { BucketName = source.BucketName });
		_root = new GridFsFolder(this, source.Name, "", null);
		Folders = _folders.AsReadOnly();
		Files = _files.AsReadOnly();
		Notes = _notes.AsReadOnly();
	}

	/// <inheritdoc />
	public string Name => _root.Name;

	/// <inheritdoc />
	public IVaultFolder Root => _root;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFolder> Folders { get; }

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFile> Files { get; }

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultNote> Notes { get; }

	/// <inheritdoc />
	public IVaultFolder? GetFolder(string? path) => path is null or "" ? Root : Folders.GetValueOrDefault(path);

	/// <summary>Looks up an exact file path, then tries an extensionless wikilink as a Markdown note.</summary>
	public IVaultFile? GetFile(string path)
	{
		if (Files.TryGetValue(path, out var file)) return file;
		return !Path.HasExtension(path) && GridFsSource.IsRelativePath(path)
			? Notes.GetValueOrDefault(path + ".md") : null;
	}

	/// <summary>Snapshots never raise updates. Open a new vault to see newly published files.</summary>
	public event IVault.VaultUpdateEventHandler? VaultUpdate { add { } remove { } }

	/// <summary>Loads the latest revision of each filename without downloading file contents.</summary>
	/// <param name="database">An application-owned database whose client must outlive the vault and its streams.</param>
	/// <param name="bucketName">The GridFS bucket to browse.</param>
	/// <param name="pathPrefix">An optional slash-separated folder path, with or without a trailing slash.</param>
	/// <param name="cancellationToken">Cancels metadata retrieval.</param>
	/// <exception cref="ArgumentException">The bucket name or prefix is invalid.</exception>
	/// <exception cref="InvalidDataException">A path names both a file and a folder.</exception>
	public static async Task<GridFsVault> OpenAsync(IMongoDatabase database, string bucketName,
		string? pathPrefix = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(database);
		var source = new GridFsSource(bucketName, pathPrefix);
		var vault = new GridFsVault(database, source);
		using var cursor = await source.SelectRevisions(database).ToCursorAsync(cancellationToken).ConfigureAwait(false);
		while (await cursor.MoveNextAsync(cancellationToken).ConfigureAwait(false))
			vault.AddFiles(source, cursor.Current);
		return vault;
	}

	// The synchronous DI factory uses the driver's synchronous cursor to avoid blocking on async work.
	internal static GridFsVault Open(IMongoDatabase database, GridFsSource source)
	{
		ArgumentNullException.ThrowIfNull(database);
		var vault = new GridFsVault(database, source);
		using var cursor = source.SelectRevisions(database).ToCursor();
		while (cursor.MoveNext())
			vault.AddFiles(source, cursor.Current);
		return vault;
	}

	private void AddFiles(GridFsSource source, IEnumerable<BsonDocument> revisions)
	{
		foreach (var revision in revisions)
		{
			if (revision["_id"] is not BsonString filename || source.GetRelativePath(filename.Value) is not { } path)
				continue;

			if (_folders.ContainsKey(path)) throw PathConflict(path);
			var parent = GetOrCreateParent(path);
			string name = path[(path.LastIndexOf('/') + 1)..];
			string contentType = revision["contentType"] is BsonString mime && !string.IsNullOrWhiteSpace(mime.Value)
				? mime.Value : MimeTypes.GetMimeType(name);
			BsonValue id = revision["fileId"];
			GridFsFile file = name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
				? new GridFsNote(name, path, parent, contentType, _bucket, id)
				: new GridFsFile(name, path, parent, contentType, _bucket, id);

			parent.AddFile(file);
			_files.Add(path, file);
			if (file is IVaultNote note) _notes.Add(path, note);
		}
	}

	private GridFsFolder GetOrCreateParent(string path)
	{
		var parent = _root;
		int start = 0;
		int separator;
		while ((separator = path.IndexOf('/', start)) >= 0)
		{
			string folderPath = path[..separator];
			if (_files.ContainsKey(folderPath)) throw PathConflict(folderPath);
			if (_folders.TryGetValue(folderPath, out var existing))
			{
				parent = (GridFsFolder)existing;
			}
			else
			{
				var child = new GridFsFolder(this, path[start..separator], folderPath, parent);
				parent.AddFolder(child);
				_folders.Add(folderPath, child);
				parent = child;
			}
			start = separator + 1;
		}
		return parent;
	}

	private static InvalidDataException PathConflict(string path)
		=> new($"GridFS path '{path}' is both a file and a folder.");
}
