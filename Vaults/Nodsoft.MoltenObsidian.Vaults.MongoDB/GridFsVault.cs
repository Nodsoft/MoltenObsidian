using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

/// <summary>A writable vault backed by a GridFS bucket or a folder within it.</summary>
/// <remarks>Use one writer per bucket or overlapping prefixes. Reopen to see external changes.</remarks>
public sealed partial class GridFsVault : IWritableVault
{
	private readonly GridFSBucket _bucket;
	private readonly GridFsSource _source;
	private readonly SemaphoreSlim _writer = new(1, 1);
	private volatile GridFsTree _tree;

	private GridFsVault(IMongoDatabase database, GridFsSource source)
	{
		_source = source;
		// Use the primary for read-after-write checks and newly uploaded content.
		_bucket = new GridFSBucket(database.WithReadPreference(ReadPreference.Primary), new GridFSBucketOptions
		{
			BucketName = source.BucketName,
			// The driver requires an explicit write concern when aborting a partial upload.
			WriteConcern = database.Settings.WriteConcern is { IsAcknowledged: true } concern
				? concern : WriteConcern.Acknowledged
		});
		_tree = new GridFsTree(this, _bucket);
	}

	/// <inheritdoc />
	public string Name => _source.Name;

	/// <inheritdoc />
	public IVaultFolder Root => _tree.Root;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFolder> Folders => _tree.Folders;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFile> Files => _tree.Files;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultNote> Notes => _tree.Notes;

	/// <inheritdoc />
	public IVaultFolder? GetFolder(string? path) => path is null or "" ? Root : Folders.GetValueOrDefault(path);

	/// <summary>Looks up an exact file path, then tries an extensionless wikilink as a Markdown note.</summary>
	public IVaultFile? GetFile(string path)
	{
		var tree = _tree;
		if (tree.Files.TryGetValue(path, out var file)) return file;
		if (Path.HasExtension(path) || !GridFsSource.IsRelativePath(path)) return null;

		// Keep the path ordinal and prefer .md if notes differ only by extension case.
		return tree.Notes.GetValueOrDefault(path + ".md")
			?? tree.Notes.GetValueOrDefault(path + ".MD")
			?? tree.Notes.GetValueOrDefault(path + ".Md")
			?? tree.Notes.GetValueOrDefault(path + ".mD");
	}

	/// <summary>Raised after successful edits through this instance. External writes are not monitored.</summary>
	public event IVault.VaultUpdateEventHandler? VaultUpdate;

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
		var vault = new GridFsVault(database, new GridFsSource(bucketName, pathPrefix));
		await vault.LoadAsync(vault._tree, cancellationToken).ConfigureAwait(false);
		return vault;
	}

	private async Task LoadAsync(GridFsTree tree, CancellationToken cancellationToken = default)
	{
		using var cursor = await _source.SelectRevisions(_bucket.Database).ToCursorAsync(cancellationToken).ConfigureAwait(false);
		while (await cursor.MoveNextAsync(cancellationToken).ConfigureAwait(false))
			tree.Load(_source, cursor.Current);
	}

	// The synchronous DI factory uses the driver's synchronous cursor to avoid blocking on async work.
	internal static GridFsVault Open(IMongoDatabase database, GridFsSource source)
	{
		ArgumentNullException.ThrowIfNull(database);
		var vault = new GridFsVault(database, source);
		using var cursor = source.SelectRevisions(vault._bucket.Database).ToCursor();
		while (cursor.MoveNext())
			vault._tree.Load(source, cursor.Current);
		return vault;
	}
}
