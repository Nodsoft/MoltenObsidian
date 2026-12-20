using Nodsoft.MoltenObsidian.Manifest;

namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

internal static class SftpPath
{
	public const string TemporaryPrefix = ".moltenobsidian-sftp-";
	// Protect the filesystem provider's exclusions even on case-insensitive SFTP servers.
	private static readonly HashSet<string> ExcludedNames = new(StringComparer.OrdinalIgnoreCase)
	{
		".git", ".obsidian", ".vs", ".vscode", "node_modules", ".DS_Store", RemoteVaultManifest.ManifestFileName
	};

	public static string Parent(string path)
	{
		int slash = path.LastIndexOf('/');
		return slash < 0 ? "" : path[..slash];
	}

	public static bool IsWritableName(string name) =>
		IsValidName(name) && !name.EndsWith('.') && !name.EndsWith(' ');

	// Exclude publishing metadata and the provider's own staging files even for direct writes.
	public static bool IsExcluded(string name) =>
		ExcludedNames.Contains(name) || name.StartsWith(TemporaryPrefix, StringComparison.OrdinalIgnoreCase);

	public static string Normalize(string? path)
	{
		// IWritableVault accepts a single leading slash relative to the vault.
		if (path?.StartsWith('/') == true) path = path[1..];
		if (path is null)
			throw new ArgumentException("Invalid vault-relative path.", nameof(path));
		foreach (string name in path.Split('/'))
		{
			if (!IsWritableName(name))
				throw new ArgumentException("Invalid vault-relative path.", nameof(path));
			if (IsExcluded(name))
				throw new UnauthorizedAccessException("This path is excluded from the SFTP vault.");
		}
		return path;
	}

	// SFTP uses literal slash-separated names, independent of the client's OS.
	public static bool IsValidRelative(string? path) => path is not null && path.Split('/').All(IsValidName);

	private static bool IsValidName(string name) =>
		name is not ("" or "." or "..") && !name.Contains('/') && !name.Contains('\\') && !name.Any(char.IsControl) &&
		!(name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':');
}
