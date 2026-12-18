using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Compressors.BZip2;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Exercise the installed command surface in disposable working directories.</summary>
public sealed class ArchiveTests
{
	/// <summary>Read the CLI's actual compressed TAR files.</summary>
	[Test]
	[Property("Description", "Both explicit compression options add their compound suffix and produce a TAR containing the original note.")]
	[Arguments("tar.gz")]
	[Arguments("tar.bz2")]
	public async Task CompressedTar_AddsSuffixAndPreservesNote(string format)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/Note.md", "[[Home]]");
		var result = await cli.RunAsync("export", "archive", "--from-folder", "source", "--format", format, "-o", "backup");
		await result.AssertSuccessAsync();
		using var archive = File.OpenRead(cli.PathTo("backup." + format));
		using Stream decompressed = format == "tar.gz"
			? new GZipStream(archive, CompressionMode.Decompress)
			: BZip2Stream.Create(archive, SharpCompress.Compressors.CompressionMode.Decompress, false);
		using var reader = new TarReader(decompressed);
		var note = reader.GetNextEntry()!;
		await Assert.That(note.Name).IsEqualTo("Note.md");
		using var data = new StreamReader(note.DataStream!);
		await Assert.That(data.ReadToEnd()).IsEqualTo("[[Home]]");
		await Assert.That(reader.GetNextEntry()).IsNull();
	}

	/// <summary>Local exports preserve the source, including configuration unless explicitly excluded.</summary>
	[Test]
	[Property("Description", "Default ZIP output preserves original notes and attachments, includes available settings and omits the standard filesystem exclusions.")]
	public async Task FromFolder_ExportsEditableFiles()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("My Vault/.obsidian/app.json", "{}");
		cli.WriteText("My Vault/.git/config", "private");
		cli.WriteText("My Vault/moltenobsidian.manifest.json", "{}");
		cli.CreateDirectory("My Vault/Empty");
		const string note = "---\r\ntitle: Intro\r\n---\r\n![[img.bin]]";
		cli.WriteText("My Vault/Intro.md", note);
		byte[] image = [0, 255, 7];
		cli.WriteBytes("My Vault/img.bin", image);
		var result = await cli.RunAsync("export", "archive", "--from-folder", "My Vault", "--output", "My backup");
		await result.AssertSuccessAsync();
		await Assert.That(result.StdOut).Contains("3 files");
		await Assert.That(result.StdOut).Contains("bytes");
		using var archive = ZipFile.OpenRead(cli.PathTo("My backup.zip"));
		await Assert.That(archive.Entries.Select(e => e.FullName)).IsEquivalentTo(
			[".obsidian/", ".obsidian/app.json", "Empty/", "Intro.md", "img.bin"]);
		await Assert.That(Read(archive, "Intro.md").SequenceEqual(Encoding.UTF8.GetBytes(note))).IsTrue();
		await Assert.That(Read(archive, "img.bin").SequenceEqual(image)).IsTrue();
		await Assert.That(cli.ReadText("My Vault/Intro.md")).IsEqualTo(note);
	}

	/// <summary>Explicitly allow replacement and omit plugin data regardless of case.</summary>
	[Test]
	[Property("Description", "A forced archive replaces the previous output only on success and honors --exclude-obsidian even for mixed-case settings directories.")]
	public async Task Force_OverwritesWithoutSettings()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/.Obsidian/plugins/plugin/data.json", "private");
		cli.WriteText("source/Note.md", "# Hello");
		cli.WriteText("out.zip", "original");
		var result = await cli.RunAsync("export", "archive", "--from-folder", "source", "--exclude-obsidian", "-f", "-o", "out.zip");
		await result.AssertSuccessAsync();
		await Assert.That(result.StdOut).Contains("Archiving 1 file...");
		await Assert.That(result.StdOut).Contains("Exported 1 file (");
		using var zip = ZipFile.OpenRead(cli.PathTo("out.zip"));
		await Assert.That(zip.Entries.Select(e => e.FullName)).IsEquivalentTo(["Note.md"]);
	}

	/// <summary>Reject invalid inputs before opening any output stream.</summary>
	[Test]
	[Property("Description", "Invalid sources, paths, format conflicts and accidental overwrites return a failure and leave the workspace unchanged.")]
	[Arguments(new[] { "-o", "test.zip" }, "exactly one")]
	[Arguments(new[] { "--from-folder", "vault", "--from-url", "https://example.invalid/", "-o", "a" }, "exactly one")]
	[Arguments(new[] { "--from-folder", "missing", "-o", "a" }, "does not exist")]
	[Arguments(new[] { "--from-url", "file:///manifest.json", "-o", "a" }, "absolute HTTP")]
	[Arguments(new[] { "--from-folder", "vault" }, "--output")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "vault/a.zip" }, "outside")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "test.rar" }, "Supported archive formats")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.gz", "--format", "zip" }, "conflicts")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "backup.zip" }, "already exists")]
	public async Task InvalidInput_PreservesFiles(string[] args, string error)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("vault/Note.md", "original");
		cli.WriteText("backup.zip", "old");
		var result = await cli.RunAsync(["export", "archive", .. args]);
		await result.AssertFailureAsync(error);
		await Assert.That(cli.Files()).IsEquivalentTo(["vault/Note.md", "backup.zip"]);
		await Assert.That(cli.ReadText("backup.zip")).IsEqualTo("old");
	}

	/// <summary>Read a generated manifest under a URL prefix, preserving reserved URI characters in filenames.</summary>
	[Test]
	[Property("Description", "HTTP archive verifies a generated manifest and resolves encoded paths once without downloading excluded Obsidian configuration.")]
	public async Task Http_VerifiesFilesAndSkipsConfiguration()
	{
		await using var cli = new CliWorkspace();
		const string path = "Notes/C# 100%.md";
		cli.WriteText("vault/" + path, "Quick [[link]]");
		cli.WriteText("vault/.obsidian/app.json", "{}");
		var generate = await cli.RunAsync("manifest", "generate", "vault", "--ignore-folder", ".git");
		await generate.AssertSuccessAsync();

		await using var server = CreateServer();
		server.MapGet("/v/index.json", () => Results.File(cli.PathTo("vault/moltenobsidian.manifest.json")));
		int reads = 0;
		server.MapGet("/v/Notes/{name}", (string name) =>
		{
			Interlocked.Increment(ref reads);
			return name == "C# 100%.md" ? Results.File(cli.PathTo("vault/" + path)) : Results.NotFound();
		});
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);
		var result = await cli.RunAsync("export", "archive", "--from-url", server.Urls.Single() + "/v/index.json",
			"--exclude-obsidian", "-o", "remote.zip");
		await result.AssertSuccessAsync();
		await Assert.That(reads).IsEqualTo(1);
		using var zip = ZipFile.OpenRead(cli.PathTo("remote.zip"));
		await Assert.That(zip.Entries.Select(e => e.FullName)).IsEquivalentTo(["Notes/", path]);
		await Assert.That(Encoding.UTF8.GetString(Read(zip, path))).IsEqualTo("Quick [[link]]");
	}

	/// <summary>Remote archives can contain settings and omit optional metadata.</summary>
	[Test]
	[Property("Description", "An HTTP manifest without sizes or hashes still exposes its .obsidian folder and settings by default.")]
	public async Task Http_OptionalMetadata()
	{
		await using var cli = new CliWorkspace();
		await using var server = CreateServer();
		server.MapGet("/moltenobsidian.manifest.json", () => Results.Json(new { files = new[] { new { path = ".obsidian/app.json" } } }));
		server.MapGet("/.obsidian/app.json", () => Results.Text("{}"));
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);
		var result = await cli.RunAsync("export", "archive", "--from-url", server.Urls.Single() + "/", "-o", "out.zip");
		await result.AssertSuccessAsync();
		using var zip = ZipFile.OpenRead(cli.PathTo("out.zip"));
		await Assert.That(Encoding.UTF8.GetString(Read(zip, ".obsidian/app.json"))).IsEqualTo("{}");
	}

	/// <summary>Failed remote reads never publish partial archives.</summary>
	[Test]
	[Property("Description", "A mismatching size, changed hash, missing file or unsafe remote path aborts a forced export and preserves the previous archive.")]
	[Arguments("hash", "SHA-256 mismatch")]
	[Arguments("size", "Size mismatch")]
	[Arguments("missing", "404")]
	[Arguments("traversal", "Unsafe")]
	public async Task Http_FailureIsAtomic(string failure, string diagnostic)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("backup.tar.gz", "original");
		await using var server = CreateServer();
		string path = failure == "traversal" ? "../escape" : "file.bin";
		string hash = Convert.ToBase64String(SHA256.HashData("old"u8));
		server.MapGet("/manifest", () => Results.Json(new { files = new[] { new { path, size = failure == "size" ? 9 : 3, hash } } }));
		if (failure != "missing") server.MapGet("/file.bin", () => Results.Text("new"));
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);
		var result = await cli.RunAsync("export", "archive", "--from-url", server.Urls.Single() + "/manifest",
			"--force", "-o", "backup.tar.gz");
		await result.AssertFailureAsync(diagnostic);
		await Assert.That(cli.Files()).IsEquivalentTo(["backup.tar.gz"]);
		await Assert.That(cli.ReadText("backup.tar.gz")).IsEqualTo("original");
	}

	private static WebApplication CreateServer()
	{
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		return builder.Build();
	}

	private static byte[] Read(ZipArchive zip, string path)
	{
		using Stream stream = zip.GetEntry(path)!.Open();
		using MemoryStream output = new();
		stream.CopyTo(output);
		return output.ToArray();
	}
}
