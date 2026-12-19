using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Manifest;

/// <summary>
/// Provides manifest generation for a filesystem-based Molten Obsidian vault.
/// </summary>
public static class VaultManifestGenerator
{
	// JsonExtensionData writes frontmatter alongside these fields. Web clients match their names case-insensitively.
	private static readonly HashSet<string> ReservedFileProperties = new(StringComparer.OrdinalIgnoreCase)
	{
		nameof(ManifestFile.Path), nameof(ManifestFile.Size), nameof(ManifestFile.Hash), nameof(ManifestFile.ContentType)
	};

	/// <summary>
	/// Generates a manifest without page trees.
	/// </summary>
	/// <param name="vault">The vault to describe.</param>
	/// <param name="ct">A cancellation token.</param>
	/// <returns>A <see cref="RemoteVaultManifest"/> instance.</returns>
	[OverloadResolutionPriority(1)]
	public static Task<RemoteVaultManifest> GenerateManifestAsync(IVault vault, CancellationToken ct = default)
		=> GenerateManifestAsync(vault, includePageTrees: false, ct);

	/// <summary>
	/// Generates a manifest for the specified vault, optionally including Markdown heading trees.
	/// </summary>
	/// <param name="vault">The vault to describe.</param>
	/// <param name="includePageTrees">Include a <see cref="PageTree"/> for each note, even if it has no headings.</param>
	/// <param name="ct">A cancellation token.</param>
	public static Task<RemoteVaultManifest> GenerateManifestAsync(IVault vault, bool includePageTrees, CancellationToken ct = default)
		=> GenerateManifestAsync(vault.Name, vault.Files.Values, includePageTrees, ct);

	/// <summary>
	/// Generates a manifest for a selection of vault files, such as a static site export.
	/// </summary>
	public static async Task<RemoteVaultManifest> GenerateManifestAsync(
		string vaultName, IEnumerable<IVaultFile> vaultFiles, bool includePageTrees, CancellationToken ct = default)
	{
		List<ManifestFile> files = [];
		Dictionary<string, PageTree>? pageTrees = includePageTrees ? new(StringComparer.Ordinal) : null;

		foreach (IVaultFile file in vaultFiles)
		{
			if (file.Name is not RemoteVaultManifest.ManifestFileName)
			{
				files.Add(await ExtractManifestInfoAsync(file, pageTrees, ct));
			}
		}

		// Build and return the manifest
		return new()
		{
			Name = vaultName,
			Files = [..files],
			PageTrees = pageTrees
		};
	}

	/// <summary>
	/// Extracts manifest information from a vault file.
	/// </summary>
	/// <param name="file">The file to extract information from.</param>
	/// <param name="pageTrees">The optional collection of note outlines.</param>
	/// <param name="ct">A cancellation token.</param>
	/// <returns>A <see cref="ManifestFile"/> instance.</returns>
	private static async Task<ManifestFile> ExtractManifestInfoAsync(IVaultFile file, Dictionary<string, PageTree>? pageTrees, CancellationToken ct)
	{
		await using Stream stream = await file.OpenReadAsync();
		string hash = await HashDataAsync(stream, ct);
		Dictionary<string, object> metadata;
		if (file is IVaultNote note)
		{
			ObsidianText document = await note.ReadDocumentAsync(ct);
			metadata = document.Frontmatter?.Where(static pair => !ReservedFileProperties.Contains(pair.Key)).ToDictionary() ?? [];
			pageTrees?.Add(file.Path, document.GetPageTree());
		}
		else
		{
			metadata = [];
		}

		return new()
		{
			Path = file.Path,
			Hash = hash,
			Size = stream.Length,
			ContentType = Manifest.MimeTypes.GetMimeType(file.Name), // A fuller namespace is required here because of a conflict with the other apparitions of MimeTypes.
			Metadata = metadata
		};
	}

	/// <summary>
	/// Computes the SHA256 hash of the specified stream.
	/// </summary>
	/// <param name="stream">The stream to hash.</param>
	/// <param name="ct">A cancellation token.</param>
	/// <returns>The SHA256 hash of the stream.</returns>
	internal static async ValueTask<string> HashDataAsync(Stream stream, CancellationToken ct = default)
	{
		return Convert.ToBase64String(await SHA256.HashDataAsync(stream, ct));
	}
}
