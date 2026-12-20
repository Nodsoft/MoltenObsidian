using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

public sealed partial class SftpRemoteVault : IVault
{
	private static readonly JsonSerializerOptions ManifestOptions = CreateManifestOptions();
	private readonly Func<string, ValueTask<Stream>> _openRead;

	/// <inheritdoc />
	public string Name { get; }

	/// <inheritdoc />
	public IVaultFolder Root { get; }

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFolder> Folders { get; }

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFile> Files { get; }

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultNote> Notes { get; }

	/// <inheritdoc />
	/// <remarks>The manifest is a snapshot. Reopen the vault to pick up changes.</remarks>
	public event IVault.VaultUpdateEventHandler VaultUpdate { add { } remove { } }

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

		return new(manifest, openRead, cancellationToken);
	}

	private SftpRemoteVault(RemoteVaultManifest manifest, Func<string, ValueTask<Stream>> openRead,
		CancellationToken cancellationToken)
	{
		_openRead = openRead;
		Name = manifest.Name;
		var root = new Folder(this, "", null);
		Root = root;
		Dictionary<string, IVaultFolder> folders = new(StringComparer.Ordinal);
		Dictionary<string, IVaultFile> files = new(StringComparer.Ordinal);
		Dictionary<string, IVaultNote> notes = new(StringComparer.Ordinal);

		foreach (ManifestFile entry in manifest.Files)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string path = entry.Path;
			if (!SftpPath.IsValidRelative(path))
				throw new InvalidDataException("Unsafe file path in SFTP vault manifest.");
			if (files.ContainsKey(path) || folders.ContainsKey(path))
				throw new InvalidDataException("Conflicting paths in SFTP vault manifest.");

			Folder parent = root;
			for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
			{
				string prefix = path[..slash];
				if (files.ContainsKey(prefix))
					throw new InvalidDataException("Conflicting paths in SFTP vault manifest.");

				if (!folders.TryGetValue(prefix, out IVaultFolder? folder))
				{
					folder = new Folder(this, prefix, parent);
					folders.Add(prefix, folder);
					parent.ChildFolders.Add(folder);
				}
				parent = (Folder)folder;
			}

			bool markdown = path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(entry.ContentType?.Split(';', 2)[0].Trim(), "text/markdown", StringComparison.OrdinalIgnoreCase);
			RemoteFile file = markdown
				? new Note(this, path, parent, entry.ContentType ?? "text/markdown")
				: new RemoteFile(this, path, parent, entry.ContentType ?? "application/octet-stream");
			files.Add(path, file);
			parent.ChildFiles.Add(file);
			if (file is IVaultNote note)
				notes.Add(path, note);
		}

		Folders = folders.AsReadOnly();
		Files = files.AsReadOnly();
		Notes = notes.AsReadOnly();
	}

	private abstract class Entity(SftpRemoteVault vault, string path, Folder? parent) : IVaultEntity
	{
		public string Name { get; } = parent is null ? vault.Name : path[(path.LastIndexOf('/') + 1)..];
		public string Path { get; } = path;
		public IVaultFolder? Parent { get; } = parent;
		public SftpRemoteVault Vault { get; } = vault;
		IVault IVaultEntity.Vault => Vault;
	}

	private sealed class Folder : Entity, IVaultFolder
	{
		public List<IVaultFolder> ChildFolders { get; } = [];
		public List<IVaultFile> ChildFiles { get; } = [];
		public IReadOnlyList<IVaultFolder> Subfolders { get; }
		public IReadOnlyList<IVaultFile> Files { get; }

		public Folder(SftpRemoteVault vault, string path, Folder? parent) : base(vault, path, parent)
		{
			Subfolders = ChildFolders.AsReadOnly();
			Files = ChildFiles.AsReadOnly();
		}
	}

	private class RemoteFile(SftpRemoteVault vault, string path, Folder parent, string contentType)
		: Entity(vault, path, parent), IVaultFile
	{
		public string ContentType { get; } = contentType;
		public ValueTask<Stream> OpenReadAsync() => Vault._openRead(Path);
	}

	private sealed class Note(SftpRemoteVault vault, string path, Folder parent, string contentType)
		: RemoteFile(vault, path, parent, contentType), IVaultNote
	{
		public string NoteName => Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? Name[..^3] : Name;
	}
}
