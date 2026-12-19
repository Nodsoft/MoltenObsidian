using System.Security.AccessControl;
using System.Security.Principal;
using Nodsoft.MoltenObsidian.Export.Archive;
using Nodsoft.MoltenObsidian.Tool.Commands.Export;
using Nodsoft.MoltenObsidian.Tool.Services;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;

namespace Nodsoft.MoltenObsidian.Tool.Tests.Specifications;

/// <summary>Specifies the archive command's format and filesystem rules.</summary>
public sealed class ArchiveCommandTests
{
	/// <summary>Format selection is case insensitive and extensionless names gain the corresponding suffix.</summary>
	[Test]
	[Property("Description", "Output names with no suffix use ZIP by default or the explicit format. Existing supported extensions select the writer.")]
	[Arguments("vault", null, "vault.zip", VaultArchiveFormat.Zip)]
	[Arguments("vault", "tar.gz", "vault.tar.gz", VaultArchiveFormat.TarGZip)]
	[Arguments("vault.tar.gz", null, "vault.tar.gz", VaultArchiveFormat.TarGZip)]
	[Arguments("vault.TAR.BZ2", "tar.bz2", "vault.TAR.BZ2", VaultArchiveFormat.TarBZip2)]
	[Arguments("vault", "Tar.Zst", "vault.tar.zst", VaultArchiveFormat.TarZstd)]
	[Arguments("vault.TAR.ZST", null, "vault.TAR.ZST", VaultArchiveFormat.TarZstd)]
	[Arguments("vault.backup.zip", null, "vault.backup.zip", VaultArchiveFormat.Zip)]
	public async Task Format_SelectsWriter(string output, string? format, string name, VaultArchiveFormat expected)
	{
		await using var cli = new CliWorkspace();
		var settings = new ExportArchiveSettings
		{
			FromUrl = "https://example.invalid/data.json", Output = cli.PathTo(output), Format = format
		};
		var result = settings.Validate();
		await Assert.That(result.Successful).IsTrue().Because(result.Message ?? "");
		await Assert.That(settings.Destination.Name).IsEqualTo(name);
		await Assert.That(settings.ArchiveFormat).IsEqualTo(expected);
	}

	/// <summary>Check legal boundary values without allocating a high-level compressor.</summary>
	[Test]
	[Property("Description", "An inferred Zstandard archive accepts both ends of the compression range and zero for the default level.")]
	[Arguments(-131072)]
	[Arguments(0)]
	[Arguments(22)]
	public async Task ZstdLevel_AcceptsBoundsAndDefault(int level)
	{
		await using var cli = new CliWorkspace();
		var settings = new ExportArchiveSettings
		{
			FromUrl = "https://example.invalid/data.json", Output = cli.PathTo("vault.tar.zst"),
			ZstdLevel = level.ToString(System.Globalization.CultureInfo.InvariantCulture)
		};
		var result = settings.Validate();
		await Assert.That(result.Successful).IsTrue().Because(result.Message ?? "");
		await Assert.That(settings.ArchiveFormat).IsEqualTo(VaultArchiveFormat.TarZstd);
		await Assert.That(settings.ParsedZstdLevel).IsEqualTo(level);
	}

	/// <summary>Inspect the published file after both first creation and forced replacement.</summary>
	[Test]
	[Property("Description", "New archives are private, and forced replacements preserve a restricted destination even in a shared directory.")]
	public async Task Publication_ProtectsArchivePermissions()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/Note.md", "private");
		var destination = new FileInfo(cli.PathTo("backup.zip"));
		var first = await cli.RunAsync("export", "archive", "--from-folder", "source", "-o", "backup.zip");
		await first.AssertSuccessAsync();
		await AssertPrivateAsync(destination);

		string? originalAcl = null;
		if (OperatingSystem.IsWindows())
		{
			// A custom protected DACL distinguishes preservation from creating another owner-only file.
			var security = destination.GetAccessControl();
			security.AddAccessRule(new FileSystemAccessRule(
				new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.Read, AccessControlType.Allow));
			destination.SetAccessControl(security);
			originalAcl = destination.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
		}
		else
		{
			File.SetUnixFileMode(destination.FullName, UnixFileMode.UserRead);
		}

		cli.WriteText("source/Note.md", "updated");
		var replace = await cli.RunAsync("export", "archive", "--from-folder", "source", "-o", "backup.zip", "--force");
		await replace.AssertSuccessAsync();
		if (OperatingSystem.IsWindows())
			await Assert.That(destination.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access)).IsEqualTo(originalAcl);
		else
			await Assert.That(File.GetUnixFileMode(destination.FullName)).IsEqualTo(UnixFileMode.UserRead);
		using var archive = System.IO.Compression.ZipFile.OpenRead(destination.FullName);
		using var note = new StreamReader(archive.GetEntry("Note.md")!.Open());
		await Assert.That(note.ReadToEnd()).IsEqualTo("updated");
	}

	private static async Task AssertPrivateAsync(FileInfo file)
	{
		if (!OperatingSystem.IsWindows())
		{
			const UnixFileMode allowed = UnixFileMode.UserRead | UnixFileMode.UserWrite;
			await Assert.That(File.GetUnixFileMode(file.FullName) & ~allowed).IsEqualTo(UnixFileMode.None);
			return;
		}

		using var identity = WindowsIdentity.GetCurrent();
		var security = file.GetAccessControl();
		await Assert.That(security.AreAccessRulesProtected).IsTrue();
		var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
		await Assert.That(rules.Single().IdentityReference).IsEqualTo(identity.User);
	}

	/// <summary>Check publication and cleanup even if the operation is cancelled after validation.</summary>
	[Test]
	[Property("Description", "An interrupted forced replacement leaves the original output intact and removes all temporary sibling files.")]
	public async Task Cancellation_ProtectsPreviousArchive()
	{
		await using var cli = new CliWorkspace();
		using var vault = FileSystemVault.FromDirectory(cli.CreateDirectory("source"));
		cli.WriteText("backup.zip", "original");
		var settings = new ExportArchiveSettings
		{
			FromFolder = cli.PathTo("source"), Output = cli.PathTo("backup.zip"), Force = true
		};
		await Assert.That(settings.Validate().Successful).IsTrue();
		await Assert.That(async () => await ExportArchiveCommand.WriteArchiveAsync(vault, settings, new CancellationToken(true)))
			.ThrowsExactly<OperationCanceledException>();
		await Assert.That(cli.Files()).IsEquivalentTo(["backup.zip"]);
		await Assert.That(cli.ReadText("backup.zip")).IsEqualTo("original");
	}

	/// <summary>Simulate another process creating the destination during export.</summary>
	[Test]
	[Property("Description", "A destination created after validation survives publication failure and the diagnostic identifies the output file.")]
	public async Task PublicationConflict_ProtectsNewFile()
	{
		await using var cli = new CliWorkspace();
		using var vault = FileSystemVault.FromDirectory(cli.CreateDirectory("source"));
		var settings = new ExportArchiveSettings
		{
			FromFolder = cli.PathTo("source"), Output = cli.PathTo("backup.zip")
		};
		await Assert.That(settings.Validate().Successful).IsTrue();
		cli.WriteText("backup.zip", "other writer");
		var error = await Assert.That(async () => await ExportArchiveCommand.WriteArchiveAsync(vault, settings, CancellationToken.None))
			.Throws<IOException>();
		await Assert.That(error!.Message).Contains("backup.zip");
		await Assert.That(cli.Files()).IsEquivalentTo(["backup.zip"]);
		await Assert.That(cli.ReadText("backup.zip")).IsEqualTo("other writer");
	}

	/// <summary>Cancel a transfer before the remote server sends any data.</summary>
	[Test]
	[Property("Description", "The in-progress archive is owner-only while waiting for HTTP headers and cancellation deletes it.")]
	public async Task Cancellation_InterruptsPendingRemoteOpen()
	{
		await using var cli = new CliWorkspace();
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		await using var app = builder.Build();
		TaskCompletionSource opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
		app.MapGet("/vault.json", () => Results.Json(new { files = new[] { new { path = "slow.bin" } } }));
		app.MapGet("/slow.bin", async (HttpContext context) =>
		{
			opening.TrySetResult();
			await Task.Delay(TimeSpan.FromSeconds(15), context.RequestAborted);
		});
		using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current!.Execution.CancellationToken);
		await app.StartAsync(cts.Token);
		var settings = new ExportArchiveSettings
		{
			FromUrl = app.Urls.Single() + "/vault.json", Output = cli.PathTo("new.zip")
		};
		await Assert.That(settings.Validate().Successful).IsTrue();
		await using var source = await VaultSource.OpenRemoteAsync(settings.ManifestUri!, false, cts.Token);
		var vault = new VerifiedVault(source.Vault, source.Manifest!, cts.Token);
		var export = ExportArchiveCommand.WriteArchiveAsync(vault, settings, cts.Token);
		await opening.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token);
		try
		{
			await AssertPrivateAsync(cli.Root.EnumerateFiles().Single());
		}
		finally
		{
			await cts.CancelAsync();
		}
		await Assert.That(async () => await export.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None))
			.Throws<OperationCanceledException>();
		await Assert.That(cli.Files()).IsEmpty();
	}

	/// <summary>Check metadata from a remotely loaded manifest as each file is read.</summary>
	[Test]
	[Property("Description", "An incorrect optional size or Base64 SHA-256 field is detected for short, long, empty and same-length changed files.")]
	[Arguments(2L, null, "abc")]
	[Arguments(4L, null, "abc")]
	[Arguments(1L, null, "")]
	[Arguments(null, "47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", "abc")]
	[Arguments(3L, "corrupt", "abc")]
	public async Task Integrity_RejectsStaleBytes(long? size, string? hash, string text)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("file", text);
		using var vault = FileSystemVault.FromDirectory(cli.Root);
		var verified = new VerifiedVault(vault, new() { Files = [new() { Path = "file", Size = size, Hash = hash }] });
		await Assert.That(async () => await verified.ExportArchiveBytesAsync()).ThrowsExactly<InvalidDataException>();
	}
}
