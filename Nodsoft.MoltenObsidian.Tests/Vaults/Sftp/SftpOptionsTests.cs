using Nodsoft.MoltenObsidian.Vaults.Sftp;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Checks configuration and cancellation before attempting any network access.</summary>
public sealed class SftpOptionsTests
{
	private static SftpVaultOptions Options() => new()
	{
		Host = "docs.example.org",
		Username = "reader",
		Password = "test-password",
		HostKeyFingerprint = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('='),
		RootPath = "/"
	};

	/// <summary>Accept both the account root and absolute subdirectories.</summary>
	[Test]
	[Arguments("/")]
	[Arguments("/srv/docs/")]
	[Arguments("/my handbook")]
	public async Task ValidSettings_RespectCancellationBeforeConnecting(string root)
	{
		var options = Options();
		options.RootPath = root;
		await Assert.That(options.Port).IsEqualTo(22);
		await Assert.That(async () => await SftpRemoteVault.OpenAsync(options, new CancellationToken(true)))
			.ThrowsExactly<OperationCanceledException>();
	}

	/// <summary>Invalid ports are rejected before creating the transport.</summary>
	[Test]
	[Arguments(0)]
	[Arguments(65536)]
	public async Task InvalidPort(int port)
	{
		var options = Options();
		options.Port = port;
		await Assert.That(options.Validate).ThrowsExactly<ArgumentOutOfRangeException>();
	}

	/// <summary>Each account needs exactly one credential and only keys accept a passphrase.</summary>
	[Test]
	[Arguments(null, null, null)]
	[Arguments("test-password", "reader-key", null)]
	[Arguments("test-password", null, "passphrase")]
	[Arguments(null, " ", "passphrase")]
	[Arguments("", null, null)]
	public async Task InvalidCredentials(string? password, string? key, string? passphrase)
	{
		var options = Options();
		options.Password = password;
		options.PrivateKeyPath = key;
		options.PrivateKeyPassphrase = passphrase;
		var error = await Assert.That(options.Validate).ThrowsExactly<ArgumentException>();
		await Assert.That(error!.ToString()).DoesNotContain("test-password");
		await Assert.That(error.ToString()).DoesNotContain("reader-key");
	}

	/// <summary>Host trust must be a complete OpenSSH SHA-256 fingerprint.</summary>
	[Test]
	[Arguments("")]
	[Arguments("MD5:00:11:22")]
	[Arguments("SHA256:short")]
	[Arguments("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA!")]
	public async Task InvalidFingerprint(string pin)
	{
		var options = Options();
		options.HostKeyFingerprint = pin;
		await Assert.That(options.Validate).ThrowsExactly<ArgumentException>();
	}

	/// <summary>Only absolute, unambiguous POSIX paths are accepted for the root.</summary>
	[Test]
	[Arguments("")]
	[Arguments("docs")]
	[Arguments("/docs/../other")]
	[Arguments("//srv/docs")]
	[Arguments(@"/docs\book")]
	[Arguments("/docs\0")]
	public async Task InvalidRoot(string path)
	{
		var options = Options();
		options.RootPath = path;
		await Assert.That(options.Validate).ThrowsExactly<ArgumentException>();
	}
}
