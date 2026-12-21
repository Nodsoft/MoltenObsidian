using System.Collections.Immutable;
using MongoDB.Bson;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

// The first ID pins reads. Keep every older ID too, so a replacement cannot hide
// behind an unchanged revision count and winner. Only the tree loader appends IDs.
internal sealed class GridFsRevision(List<BsonValue> ids, string? contentType = null)
{
	internal BsonValue Id => ids[0];
	internal string? ContentType { get; } = contentType;
	internal void AddOlderId(BsonValue id) => ids.Add(id);
	internal bool Matches(IEnumerable<BsonValue> history) => ids.SequenceEqual(history);
}

internal abstract class GridFsEntity(IVault vault, string path, GridFsFolder? parent) : IVaultEntity
{
	public IVault Vault { get; } = vault;
	public string Path { get; internal set; } = path;
	public string Name
	{
		get
		{
			string current = Path;
			return current.Length == 0 ? Vault.Name : current[(current.LastIndexOf('/') + 1)..];
		}
	}
	public GridFsFolder? Parent { get; internal set; } = parent;
	IVaultFolder? IVaultEntity.Parent => Parent;

	// An inferred folder has no revision until it needs an explicit marker.
	internal volatile GridFsRevision? Revision;
	internal string Key => this is GridFsFolder ? Path + "/" : Path;

	internal IEnumerable<GridFsEntity> Subtree()
	{
		var pending = new Stack<GridFsEntity>();
		pending.Push(this);
		while (pending.TryPop(out var item))
		{
			yield return item;
			if (item is not GridFsFolder folder) continue;
			foreach (GridFsFolder child in folder.Subfolders) pending.Push(child);
			foreach (GridFsFile file in folder.Files) pending.Push(file);
		}
	}
}

internal sealed class GridFsFolder(IVault vault, string path, GridFsFolder? parent)
	: GridFsEntity(vault, path, parent), IVaultFolder
{
	private ImmutableList<IVaultFolder> _subfolders = [];
	private ImmutableList<IVaultFile> _files = [];

	public IReadOnlyList<IVaultFolder> Subfolders => _subfolders;
	public IReadOnlyList<IVaultFile> Files => _files;

	internal void Attach(GridFsEntity child)
	{
		if (child is GridFsFolder folder) _subfolders = _subfolders.Add(folder);
		else _files = _files.Add((GridFsFile)child);
	}

	internal void Detach(GridFsEntity child)
	{
		if (child is GridFsFolder folder) _subfolders = _subfolders.Remove(folder);
		else _files = _files.Remove((GridFsFile)child);
	}
}

internal class GridFsFile(string path, GridFsFolder parent, GridFSBucket bucket)
	: GridFsEntity(parent.Vault, path, parent), IVaultFile
{
	public string ContentType => Revision!.ContentType ?? MimeTypes.GetMimeType(Name);

	public async ValueTask<Stream> OpenReadAsync()
	{
		var revision = Revision!;
		string path = Path;
		try
		{
			var stream = await bucket.OpenDownloadStreamAsync(revision.Id).ConfigureAwait(false);
			return new GridFsReadStream(stream, path);
		}
		catch (GridFSFileNotFoundException ex)
		{
			throw new FileNotFoundException($"The selected GridFS revision of '{path}' no longer exists.", path, ex);
		}
	}
}

internal sealed class GridFsNote(string path, GridFsFolder parent, GridFSBucket bucket)
	: GridFsFile(path, parent, bucket), IVaultNote
{
	public string NoteName => Name[..^3];
}
