#if NET11_0_OR_GREATER
using System.Diagnostics;
using System.Security.Authentication;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.Sftp;
using static Nodsoft.MoltenObsidian.Tests.Vaults.Sftp.SftpServerFixture;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Exercises the provider over SSH using a dedicated SFTP-only server for each test.</summary>
public sealed class SftpIntegrationTests
{
	private static CancellationToken Cancellation => TestContext.Current!.Execution.CancellationToken;

	/// <summary>Resolving the singleton and browsing the tree reads only the manifest, exactly once.</summary>
	[Test]
	public async Task Registration_OnlyDownloadsManifest()
	{
		await using var server = new SftpServerFixture();
		using var services = new ServiceCollection().AddMoltenObsidianSftpVault(server.Configure).BuildServiceProvider();
		IVault vault = services.GetRequiredService<IVault>();

		await Assert.That(services.GetRequiredService<IVault>()).IsSameReferenceAs(vault);
		await Assert.That(vault.Root.Name).IsEqualTo("Handbook");
		await Assert.That(vault.Root.Subfolders.Single().Path).IsEqualTo("Guides");
		await Assert.That(vault.Files.Keys).IsEquivalentTo([Note, Image]);
		await Assert.That(vault.Notes.Keys).IsEquivalentTo([Note]);
		await Assert.That(vault.Notes[Note]).IsSameReferenceAs(vault.Files[Note]);
		await Assert.That(vault.GetFile("private.md")).IsNull();
		await Assert.That(server.Opens).IsEquivalentTo([ManifestPath]);
	}

	/// <summary>Concurrent handles and subsequent reads share the original SSH connection.</summary>
	[Test]
	public async Task OpenRead_ReusesConnectionForOverlappingAndRepeatedReads()
	{
		await using var server = new SftpServerFixture();
		using var vault = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		IVaultFile image = vault.Files[Image];
		byte[] expected = server.Files[Root + "/" + Image];
		byte[] actual = new byte[expected.Length];
		await using (Stream stream = await image.OpenReadAsync())
		{
			await Assert.That(stream.CanWrite).IsFalse();
			await Assert.That(stream.Length).IsEqualTo((long)expected.Length);
			await stream.ReadExactlyAsync(actual.AsMemory(0, 3), Cancellation);
			ObsidianText note = await vault.Notes[Note].ReadDocumentAsync(Cancellation);
			await Assert.That(note.Text).IsEqualTo("# Welcome");
			await stream.ReadExactlyAsync(actual.AsMemory(3), Cancellation);
		}

		await Assert.That(actual.SequenceEqual(expected)).IsTrue();
		await Assert.That((await image.ReadBytesAsync(Cancellation)).SequenceEqual(expected)).IsTrue();
		await Assert.That(server.Opens).IsEquivalentTo([ManifestPath, Root + "/" + Image, Root + "/" + Note, Root + "/" + Image]);
		await Assert.That(server.Connections).IsEqualTo(1);
	}

	/// <summary>Names are literal SFTP paths, including when the account root is the vault.</summary>
	[Test]
	public async Task OpenRead_PreservesNamesAtAccountRoot()
	{
		await using var server = new SftpServerFixture();
		const string name = "日本語 #1 %20.md";
		server.Publish(name);
		server.Files["/" + RemoteVaultManifest.ManifestFileName] = server.Files[ManifestPath];
		server.Files["/" + name] = "# Heading"u8.ToArray();
		var options = server.Options();
		options.RootPath = "/";
		using var vault = await SftpRemoteVault.OpenAsync(options, Cancellation);
		var note = await vault.Notes[name].ReadDocumentAsync(Cancellation);
		await Assert.That(note.Text).IsEqualTo("# Heading");
	}

	/// <summary>Parallel downloads and seeks on the same file have independent positions.</summary>
	[Test]
	public async Task OpenRead_ConcurrentHandlesAreIndependent()
	{
		await using var server = new SftpServerFixture();
		byte[] expected = new byte[128 * 1024 + 7];
		new Random(83).NextBytes(expected);
		server.Files[Root + "/" + Image] = expected;
		using var vault = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		IVaultFile image = vault.Files[Image];

		async Task<byte[]> ReadFromAsync(int offset)
		{
			await using Stream stream = await image.OpenReadAsync();
			stream.Seek(offset, SeekOrigin.Begin);
			byte[] tail = new byte[expected.Length - offset];
			await stream.ReadExactlyAsync(tail, Cancellation);
			return tail;
		}

		byte[][] results = await Task.WhenAll(image.ReadBytesAsync(Cancellation).AsTask(), ReadFromAsync(123),
			image.ReadBytesAsync(Cancellation).AsTask(), ReadFromAsync(65539));
		await Assert.That(results[0].SequenceEqual(expected)).IsTrue();
		await Assert.That(results[1].AsSpan().SequenceEqual(expected.AsSpan(123))).IsTrue();
		await Assert.That(results[2].SequenceEqual(expected)).IsTrue();
		await Assert.That(results[3].AsSpan().SequenceEqual(expected.AsSpan(65539))).IsTrue();
		await Assert.That(server.Connections).IsEqualTo(1);
	}

	/// <summary>Disposing the vault prevents new reads and lets outstanding streams finish.</summary>
	[Test]
	public async Task Dispose_DisconnectsAfterLastReader()
	{
		await using var server = new SftpServerFixture();
		using var vault = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		IVaultFile image = vault.Files[Image];
		await using (Stream stream = await image.OpenReadAsync())
		{
			vault.Dispose();
			await Assert.That(async () => await image.OpenReadAsync()).ThrowsExactly<ObjectDisposedException>();
			using MemoryStream result = new();
			await stream.CopyToAsync(result, Cancellation);
			await Assert.That(result.ToArray().SequenceEqual(server.Files[Root + "/" + Image])).IsTrue();
		}
		await server.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
	}

	/// <summary>Publishing a replacement manifest changes only subsequently opened vaults.</summary>
	[Test]
	public async Task Open_PicksUpNewManifest()
	{
		await using var server = new SftpServerFixture();
		using var first = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		server.Publish("private.md");
		using var next = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await Assert.That(first.Files.Keys).IsEquivalentTo([Note, Image]);
		await Assert.That(next.Files.Keys).IsEquivalentTo(["private.md"]);
		await Assert.That(server.Opens).IsEquivalentTo([ManifestPath, ManifestPath]);
	}

	/// <summary>An untrusted server sees no authentication attempt.</summary>
	[Test]
	public async Task Open_RejectsHostBeforeAuthentication()
	{
		await using var server = new SftpServerFixture();
		var options = server.Options();
		options.HostKeyFingerprint = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('=');
		var error = await Assert.That(async () => await SftpRemoteVault.OpenAsync(options, Cancellation)).ThrowsExactly<AuthenticationException>();
		await Assert.That(error!.ToString()).DoesNotContain(options.Password!);
		await Assert.That(server.Connections).IsEqualTo(1);
		await Assert.That(server.AuthenticationAttempts).IsEqualTo(0);
		await Assert.That(server.Opens).IsEmpty();
	}

	/// <summary>Authentication failures are distinct from trust and manifest errors.</summary>
	[Test]
	public async Task Open_ReportsRejectedPasswordWithoutExposingIt()
	{
		await using var server = new SftpServerFixture();
		var options = server.Options();
		options.Password = "wrong-password";
		var error = await Assert.That(async () => await SftpRemoteVault.OpenAsync(options, Cancellation)).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(error!.ToString()).DoesNotContain(options.Password);
		await Assert.That(server.AuthenticationAttempts).IsGreaterThan(0);
		await Assert.That(server.Opens).IsEmpty();
	}

	/// <summary>Authenticates with an encrypted OpenSSH key and redacts failed passphrases.</summary>
	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task Open_UsesPrivateKey(bool wrongPassphrase)
	{
		await using var server = new SftpServerFixture();
		var options = server.Options();
		DirectoryInfo directory = Directory.CreateTempSubdirectory("molten-sftp-");
		try
		{
			options.Password = null;
			options.PrivateKeyPath = Path.Combine(directory.FullName, "reader");
			options.PrivateKeyPassphrase = Guid.NewGuid().ToString("N");
			using var process = Process.Start(new ProcessStartInfo("ssh-keygen")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				ArgumentList = { "-q", "-t", "ecdsa", "-b", "256", "-N", options.PrivateKeyPassphrase, "-f", options.PrivateKeyPath }
			})!;
			await process.WaitForExitAsync(Cancellation);
			await Assert.That(process.ExitCode).IsEqualTo(0);
			string publicKey = await File.ReadAllTextAsync(options.PrivateKeyPath + ".pub", Cancellation);
			server.AuthorizedKey = Convert.FromBase64String(publicKey.Split(' ')[1]);

			if (wrongPassphrase)
			{
				options.PrivateKeyPassphrase = "incorrect-passphrase";
				var error = await Assert.That(async () => await SftpRemoteVault.OpenAsync(options, Cancellation))
					.ThrowsExactly<UnauthorizedAccessException>();
				await Assert.That(error!.ToString()).DoesNotContain(options.PrivateKeyPassphrase);
				await Assert.That(error.ToString()).DoesNotContain(options.PrivateKeyPath);
				await Assert.That(server.Opens).IsEmpty();
				return;
			}

			using var vault = await SftpRemoteVault.OpenAsync(options, Cancellation);
			await Assert.That(vault.Notes.Keys).IsEquivalentTo([Note]);
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	/// <summary>Missing or malformed manifests fail during vault creation.</summary>
	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public async Task Open_ReportsInvalidManifest(bool missing)
	{
		await using var server = new SftpServerFixture();
		if (missing) server.Files.Remove(ManifestPath);
		else server.Files[ManifestPath] = "{"u8.ToArray();
		var options = server.Options();
		var error = await Assert.That(async () => await SftpRemoteVault.OpenAsync(options, Cancellation)).ThrowsExactly<InvalidDataException>();
		await Assert.That(error!.ToString()).DoesNotContain(Root);
		await Assert.That(error.ToString()).DoesNotContain(options.Password!);
	}

	/// <summary>A failure while streaming the manifest closes the connection and identifies the failed stage.</summary>
	[Test]
	public async Task Open_ReportsManifestReadFailure()
	{
		await using var server = new SftpServerFixture { FailRead = ManifestPath };
		await Assert.That(async () => await SftpRemoteVault.OpenAsync(server.Options(), Cancellation))
			.ThrowsExactly<InvalidDataException>();
		await Assert.That(server.Opens).IsEquivalentTo([ManifestPath]);
		await server.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
	}

	/// <summary>Links at the root or manifest are rejected before the server opens the file.</summary>
	[Test]
	[Arguments("/srv")]
	[Arguments(Root)]
	[Arguments(ManifestPath)]
	public async Task Open_RejectsSymlink(string path)
	{
		await using var server = new SftpServerFixture { Symlink = path };
		await Assert.That(async () => await SftpRemoteVault.OpenAsync(server.Options(), Cancellation)).ThrowsExactly<InvalidDataException>();
		await Assert.That(server.Opens).IsEmpty();
	}

	/// <summary>Rechecks all components for links when opening content after publication.</summary>
	[Test]
	[Arguments(Root)]
	[Arguments(Root + "/Guides")]
	[Arguments(Root + "/" + Image)]
	public async Task OpenRead_RejectsSymlink(string path)
	{
		await using var server = new SftpServerFixture();
		using var vault = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		server.Symlink = path;
		await Assert.That(async () => await vault.Files[Image].OpenReadAsync()).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(server.Opens).IsEquivalentTo([ManifestPath]);
	}

	/// <summary>Missing files report their vault-relative path and omit the server path.</summary>
	[Test]
	public async Task OpenRead_ReportsMissingFile()
	{
		await using var server = new SftpServerFixture();
		using var vault = await SftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		server.Files.Remove(Root + "/" + Image);
		var error = await Assert.That(async () => await vault.Files[Image].OpenReadAsync()).ThrowsExactly<FileNotFoundException>();
		await Assert.That(error!.FileName).IsEqualTo(Image);
		await Assert.That(error.ToString()).DoesNotContain(Root);
	}
}
#endif
