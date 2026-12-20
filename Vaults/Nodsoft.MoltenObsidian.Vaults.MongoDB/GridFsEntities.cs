using MongoDB.Bson;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

internal sealed class GridFsFolder : IVaultFolder
{
	private readonly List<IVaultFolder> _subfolders = [];
	private readonly List<IVaultFile> _files = [];

	internal GridFsFolder(IVault vault, string name, string path, IVaultFolder? parent)
	{
		Vault = vault;
		Name = name;
		Path = path;
		Parent = parent;
		Subfolders = _subfolders.AsReadOnly();
		Files = _files.AsReadOnly();
	}

	public IVault Vault { get; }
	public string Name { get; }
	public string Path { get; }
	public IVaultFolder? Parent { get; }
	public IReadOnlyList<IVaultFolder> Subfolders { get; }
	public IReadOnlyList<IVaultFile> Files { get; }

	internal void AddFolder(GridFsFolder folder) => _subfolders.Add(folder);
	internal void AddFile(GridFsFile file) => _files.Add(file);
}

internal class GridFsFile(string name, string path, GridFsFolder parent, string contentType, GridFSBucket bucket, BsonValue id)
	: IVaultFile
{
	public IVault Vault => Parent.Vault;
	public string Name { get; } = name;
	public string Path { get; } = path;
	public IVaultFolder Parent { get; } = parent;
	public string ContentType { get; } = contentType;

	public async ValueTask<Stream> OpenReadAsync()
	{
		try
		{
			var stream = await bucket.OpenDownloadStreamAsync(id).ConfigureAwait(false);
			return new GridFsReadStream(stream, Path);
		}
		catch (GridFSFileNotFoundException ex)
		{
			throw new FileNotFoundException($"The selected GridFS revision of '{Path}' no longer exists.", Path, ex);
		}
	}
}

internal sealed class GridFsNote(string name, string path, GridFsFolder parent, string contentType, GridFSBucket bucket, BsonValue id)
	: GridFsFile(name, path, parent, contentType, bucket, id), IVaultNote
{
	public string NoteName => Name[..^3];
}
