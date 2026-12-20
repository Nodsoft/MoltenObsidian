namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

internal static class SftpPath
{
	// SFTP uses literal slash-separated names, independent of the client's OS.
	public static bool IsValidRelative(string? path)
	{
		if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Any(char.IsControl))
			return false;

		foreach (string part in path.Split('/'))
		{
			if (part is "" or "." or ".." || (part.Length >= 2 && char.IsAsciiLetter(part[0]) && part[1] == ':'))
				return false;
		}
		return true;
	}
}
