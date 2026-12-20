using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

public partial class SftpRemoteVault : IVault
{
	private static readonly JsonSerializerOptions ManifestOptions = CreateManifestOptions();
	private readonly Func<string, ValueTask<Stream>> _openRead;

	// Writers are serialized by the writable provider. Readers may enumerate while a mutation completes.
	private ImmutableDictionary<string, IVaultFolder> _folders = ImmutableDictionary<string, IVaultFolder>.Empty;
	private ImmutableDictionary<string, IVaultFile> _files = ImmutableDictionary<string, IVaultFile>.Empty;
	private ImmutableDictionary<string, IVaultNote> _notes = ImmutableDictionary<string, IVaultNote>.Empty;

	private protected SftpRemoteVault(string name, Func<string, ValueTask<Stream>> openRead)
	{
		Name = name;
		_openRead = openRead;
		Root = new Folder(this, "", null);
	}

	/// <inheritdoc />
	public string Name { get; }

	/// <inheritdoc />
	public IVaultFolder Root { get; }

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFolder> Folders => _folders;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFile> Files => _files;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultNote> Notes => _notes;

	/// <inheritdoc />
	/// <remarks>Only changes made through a writable vault raise notifications.</remarks>
	public virtual event IVault.VaultUpdateEventHandler? VaultUpdate { add { } remove { } }

	private static JsonSerializerOptions CreateManifestOptions()
	{
		// The shared model defaults to an empty list even when the document omits "files".
		var resolver = new DefaultJsonTypeInfoResolver();
		resolver.Modifiers.Add(info =>
		{
			if (info.Type != typeof(RemoteVaultManifest)) return;
			info.Properties.Single(property => property.Name == "files").IsRequired = true;
			// IVault only exposes the file hierarchy. Avoid materializing every note's outline.
			info.Properties.Remove(info.Properties.Single(property => property.Name == "pageTrees"));
		});
		return new(JsonSerializerDefaults.Web)
		{
			TypeInfoResolver = resolver,
			AllowDuplicateProperties = false,
			RespectNullableAnnotations = true
		};
	}

	internal static async Task<SftpRemoteVault> FromManifestAsync(Stream stream,
		Func<string, ValueTask<Stream>> openRead, CancellationToken cancellationToken)
	{
		RemoteVaultManifest? manifest;
		try
		{
			manifest = await JsonSerializer.DeserializeAsync<RemoteVaultManifest>(stream, ManifestOptions, cancellationToken)
				.ConfigureAwait(false);
		}
		catch (JsonException)
		{
			throw new InvalidDataException("Invalid SFTP vault manifest.");
		}
		catch (IOException)
		{
			throw new InvalidDataException("Could not read the SFTP vault manifest.");
		}

		if (manifest?.Files is null)
			throw new InvalidDataException("Missing SFTP vault manifest or file list.");

		var vault = new SftpRemoteVault(manifest.Name, openRead);
		foreach (ManifestFile entry in manifest.Files)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string path = entry.Path;
			if (!SftpPath.IsValidRelative(path))
				throw new InvalidDataException("Unsafe file path in SFTP vault manifest.");
			if (vault.Files.ContainsKey(path) || vault.Folders.ContainsKey(path))
				throw new InvalidDataException("Conflicting paths in SFTP vault manifest.");

			string contentType = entry.ContentType ?? (IsNote(path) ? "text/markdown" : "application/octet-stream");
			vault.AddFile(path, contentType);
		}
		return vault;
	}

	private protected IVaultFolder EnsureFolder(string path)
	{
		if (_folders.TryGetValue(path, out IVaultFolder? existing)) return existing;
		var parent = (Folder)Root;
		for (int start = 0; start < path.Length;)
		{
			int slash = path.IndexOf('/', start);
			string prefix = slash < 0 ? path : path[..slash];
			if (_files.ContainsKey(prefix))
				throw new InvalidDataException("Conflicting paths in SFTP vault manifest.");
			if (!_folders.TryGetValue(prefix, out IVaultFolder? folder))
			{
				var child = new Folder(this, prefix, parent);
				_folders = _folders.Add(prefix, child);
				parent.ChildFolders = parent.ChildFolders.Add(child);
				folder = child;
			}
			parent = (Folder)folder;
			if (slash < 0) break;
			start = slash + 1;
		}
		return parent;
	}

	private Folder EnsureParent(string path) => (Folder)EnsureFolder(SftpPath.Parent(path));

	private static bool IsNote(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

	private protected IVaultFile UpsertFile(string path) => _files.GetValueOrDefault(path) ?? AddFile(path);

	private RemoteFile AddFile(string path, string? contentType = null, RemoteFile? existing = null)
	{
		Folder parent = EnsureParent(path);
		bool markdown = IsNote(path) ||
			string.Equals(contentType?.Split(';', 2)[0].Trim(), "text/markdown", StringComparison.OrdinalIgnoreCase);
		RemoteFile file;
		if (existing is not null && (existing is IVaultNote) == markdown)
		{
			file = existing;
			file.Path = path;
			file.Parent = parent;
		}
		else
		{
			file = markdown
				? new Note(this, path, parent, contentType ?? "text/markdown")
				: new RemoteFile(this, path, parent, contentType);
		}
		parent.ChildFiles = parent.ChildFiles.Add(file);
		IndexFile(file);
		return file;
	}

	private void IndexFile(RemoteFile file)
	{
		_files = _files.Add(file.Path, file);
		if (file is IVaultNote note)
			_notes = _notes.Add(file.Path, note);
	}

	private void UnindexFile(RemoteFile file)
	{
		_files = _files.Remove(file.Path);
		_notes = _notes.Remove(file.Path);
	}

	private protected IVaultFile RemoveFile(string path)
	{
		var file = (RemoteFile)_files[path];
		file.Parent!.ChildFiles = file.Parent.ChildFiles.Remove(file);
		UnindexFile(file);
		return file;
	}

	private protected IVaultFile RelocateFile(string sourcePath, string destinationPath) =>
		AddFile(destinationPath, existing: (RemoteFile)RemoveFile(sourcePath));

	private protected IVaultFolder RemoveFolder(string path) => RemapSubtree(path, null);

	private protected IVaultFolder RelocateFolder(string sourcePath, string destinationPath) =>
		RemapSubtree(sourcePath, destinationPath);

	private Folder RemapSubtree(string sourcePath, string? destinationPath)
	{
		var folder = (Folder)_folders[sourcePath];
		folder.Parent!.ChildFolders = folder.Parent.ChildFolders.Remove(folder);
		if (destinationPath is not null)
		{
			folder.Parent = EnsureParent(destinationPath);
			folder.Parent.ChildFolders = folder.Parent.ChildFolders.Add(folder);
		}

		// Descendants retain their parents and identity. Only their indexed paths change.
		Stack<Folder> pending = new();
		pending.Push(folder);
		while (pending.TryPop(out Folder? current))
		{
			_folders = _folders.Remove(current.Path);
			if (destinationPath is not null)
			{
				current.Path = destinationPath + current.Path[sourcePath.Length..];
				_folders = _folders.Add(current.Path, current);
			}
			foreach (Folder child in current.ChildFolders)
				pending.Push(child);
			foreach (RemoteFile file in current.ChildFiles)
			{
				UnindexFile(file);
				if (destinationPath is null) continue;
				file.Path = destinationPath + file.Path[sourcePath.Length..];
				IndexFile(file);
			}
		}
		return folder;
	}

	private abstract class Entity(SftpRemoteVault vault, string path, Folder? parent) : IVaultEntity
	{
		public string Name => Parent is null ? Vault.Name : FileName(Path);
		private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
		public string Path { get; set; } = path;
		public Folder? Parent { get; set; } = parent;
		IVaultFolder? IVaultEntity.Parent => Parent;
		public SftpRemoteVault Vault { get; } = vault;
		IVault IVaultEntity.Vault => Vault;
	}

	private sealed class Folder(SftpRemoteVault vault, string path, Folder? parent) : Entity(vault, path, parent), IVaultFolder
	{
		public ImmutableList<Folder> ChildFolders { get; set; } = [];
		public ImmutableList<RemoteFile> ChildFiles { get; set; } = [];
		public IReadOnlyList<IVaultFolder> Subfolders => ChildFolders;
		public IReadOnlyList<IVaultFile> Files => ChildFiles;
	}

	private class RemoteFile(SftpRemoteVault vault, string path, Folder parent, string? contentType)
		: Entity(vault, path, parent), IVaultFile
	{
		public string ContentType => contentType ?? MimeTypes.GetMimeType(fileName: Name);
		public ValueTask<Stream> OpenReadAsync() => Vault._openRead(Path);
	}

	private sealed class Note(SftpRemoteVault vault, string path, Folder parent, string contentType)
		: RemoteFile(vault, path, parent, contentType), IVaultNote
	{
		public string NoteName => Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? Name[..^3] : Name;
	}
}
