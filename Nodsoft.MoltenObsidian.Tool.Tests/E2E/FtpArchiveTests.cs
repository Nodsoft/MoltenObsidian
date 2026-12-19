using System.IO.Compression;
using FluentFTP;
using Nodsoft.MoltenObsidian.Export.Archive;
using Nodsoft.MoltenObsidian.Tool.Services;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Exercises the real FluentFTP client against an isolated loopback vault.</summary>
public sealed class FtpArchiveTests
{
	/// <summary>Bind the scheme and port without opening a connection.</summary>
	[Test]
	[Property("Description", "FTP and explicit FTPS use port 21 by default, while FTPS on port 990 starts with TLS immediately.")]
	[Arguments("ftp://example.invalid/", 21, FtpEncryptionMode.None)]
	[Arguments("ftps://example.invalid/", 21, FtpEncryptionMode.Explicit)]
	[Arguments("ftps://example.invalid:990/", 990, FtpEncryptionMode.Implicit)]
	public async Task FromUrl_SelectsEncryptionMode(string url, int port, FtpEncryptionMode mode)
	{
		await using var client = VaultSource.CreateFtpClient(new(url));
		await Assert.That(client.Port).IsEqualTo(port);
		await Assert.That(client.Config.EncryptionMode).IsEqualTo(mode);
		await Assert.That(client.Config.ValidateAnyCertificate).IsFalse();
	}

	/// <summary>Load an explicitly named manifest under a path containing a space.</summary>
	[Test]
	[Property("Description", "FTP export honors the port, decoded credentials and nested manifest URL, then downloads both original files in one session.")]
	public async Task FromFtp_ExportsNestedVault()
	{
		await using var cli = new CliWorkspace();
		await using var server = new LoopbackFtpServer();
		var result = await cli.RunAsync("export", "archive", "--from-url", server.ManifestUri.AbsoluteUri, "-o", "backup.zip");
		await result.AssertSuccessAsync();
		await Assert.That(server.Transfers).IsEquivalentTo(["index.json", "Docs/My note.md", "image.bin"]);
		await AssertContentsAsync(File.ReadAllBytes(cli.PathTo("backup.zip")));
	}

	/// <summary>The data socket can close normally before a failed transfer reply arrives.</summary>
	[Test]
	[Property("Description", "A final FTP 426 after the file data causes a failed export and removes the partial output.")]
	public async Task FromFtp_RejectsLateFailure()
	{
		await using var cli = new CliWorkspace();
		await using var server = new LoopbackFtpServer(failAfterData: "image.bin");
		var result = await cli.RunAsync("export", "archive", "--from-url", server.ManifestUri.AbsoluteUri, "-o", "backup.zip");
		await Assert.That(server.Transfers).Contains("image.bin");
		await Assert.That(result.ExitCode).IsNotEqualTo(0);
		await Assert.That(cli.Files()).IsEmpty();
	}

	/// <summary>Exercise the command with its production trust settings.</summary>
	[Test]
	[Property("Description", "FTPS rejects an untrusted certificate before sending credentials and never retries over plaintext.")]
	public async Task FromFtps_RejectsUntrustedCertificate()
	{
		await using var cli = new CliWorkspace();
		await using var server = new LoopbackFtpServer(tls: true, expectRejection: true);
		var result = await cli.RunAsync("export", "archive", "--from-url", server.ManifestUri.AbsoluteUri, "-o", "backup.zip");
		await Assert.That(result.ExitCode).IsNotEqualTo(0);
		await Assert.That(server.AttemptedTls).IsTrue();
		await Assert.That(server.AttemptedLogin).IsFalse();
		await Assert.That(result.StdOut + result.StdErr).DoesNotContain("pass%3Aword");
		await Assert.That(cli.Files()).IsEmpty();
	}

	/// <summary>Trust only the in-memory server certificate in this one client.</summary>
	[Test]
	[Property("Description", "Explicit FTPS encrypts the manifest, note and binary transfers on separate data connections.")]
	public async Task FromFtps_EncryptsEveryTransfer()
	{
		var ct = TestContext.Current!.Execution.CancellationToken;
		await using var server = new LoopbackFtpServer(tls: true);
		var client = VaultSource.CreateFtpClient(server.ManifestUri);
		client.ValidateCertificate += (_, e) => e.Accept = e.Certificate.Equals(server.Certificate);
		await using var source = await VaultSource.OpenFtpAsync(server.ManifestUri, client, excludeObsidian: false, ct);
		await Assert.That(source.Vault.Name).IsEqualTo("My Vault");
		await AssertContentsAsync(await source.Vault.ExportArchiveBytesAsync(ct: ct));
		await Assert.That(server.EncryptedTransfers).IsEqualTo(3);
	}

	private static async Task AssertContentsAsync(byte[] bytes)
	{
		using var archive = new ZipArchive(new MemoryStream(bytes));
		await Assert.That((await ReadAsync("Docs/My note.md")).SequenceEqual("# Original\r\n"u8.ToArray())).IsTrue();
		await Assert.That((await ReadAsync("image.bin")).SequenceEqual(new byte[] { 0, 255, 128, 13, 10 })).IsTrue();

		async Task<byte[]> ReadAsync(string path)
		{
			await using var stream = archive.GetEntry(path)!.Open();
			using var buffer = new MemoryStream();
			await stream.CopyToAsync(buffer);
			return buffer.ToArray();
		}
	}
}
