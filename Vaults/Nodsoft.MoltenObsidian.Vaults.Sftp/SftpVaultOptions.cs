namespace Nodsoft.MoltenObsidian.Vaults.Sftp;

/// <summary>Connection and trust settings for a read-only SFTP vault.</summary>
public sealed class SftpVaultOptions
{
	/// <summary>The SSH server's hostname or IP address.</summary>
	public string Host { get; set; } = "";

	/// <summary>The SSH port, defaulting to 22.</summary>
	public int Port { get; set; } = 22;

	/// <summary>The SSH account used to read the vault.</summary>
	public string Username { get; set; } = "";

	/// <summary>The trusted server host key fingerprint in OpenSSH SHA256: format.</summary>
	public string HostKeyFingerprint { get; set; } = "";

	/// <summary>The absolute POSIX path to the vault, as seen by the SFTP account.</summary>
	public string RootPath { get; set; } = "";

	/// <summary>The local path to an OpenSSH private key. Mutually exclusive with <see cref="Password"/>.</summary>
	public string? PrivateKeyPath { get; set; }

	/// <summary>The passphrase for an encrypted private key.</summary>
	public string? PrivateKeyPassphrase { get; set; }

	/// <summary>The SSH account password. Mutually exclusive with <see cref="PrivateKeyPath"/>.</summary>
	public string? Password { get; set; }

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(Host);
		ArgumentException.ThrowIfNullOrWhiteSpace(Username);
		ArgumentOutOfRangeException.ThrowIfLessThan(Port, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(Port, 65535);
		ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
		if (!RootPath.StartsWith('/') || (RootPath != "/" && !SftpPath.IsValidRelative(RootPath[1..].TrimEnd('/'))))
			throw new ArgumentException("The vault root must be an absolute SFTP directory path.", nameof(RootPath));

		if ((PrivateKeyPath is null) == (Password is null))
			throw new ArgumentException("Specify either a private key or a password for SFTP.");
		if (PrivateKeyPath is not null)
			ArgumentException.ThrowIfNullOrWhiteSpace(PrivateKeyPath);
		else
		{
			ArgumentException.ThrowIfNullOrEmpty(Password);
			if (PrivateKeyPassphrase is not null)
				throw new ArgumentException("A passphrase requires a private key.", nameof(PrivateKeyPassphrase));
		}

		// OpenSSH prints the 32-byte digest as unpadded base64.
		const string prefix = "SHA256:";
		Span<byte> digest = stackalloc byte[32];
		if (HostKeyFingerprint is null || !HostKeyFingerprint.StartsWith(prefix, StringComparison.Ordinal) ||
			!Convert.TryFromBase64String(HostKeyFingerprint[prefix.Length..] + "=", digest, out int size) ||
			size != digest.Length || Convert.ToBase64String(digest).TrimEnd('=') != HostKeyFingerprint[prefix.Length..])
			throw new ArgumentException("A trusted OpenSSH SHA256: host key fingerprint is required.", nameof(HostKeyFingerprint));
	}
}
