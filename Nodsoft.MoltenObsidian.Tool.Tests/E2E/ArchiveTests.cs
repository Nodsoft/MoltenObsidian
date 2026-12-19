using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.ZStandard;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Exercise the installed command surface in disposable working directories.</summary>
public sealed class ArchiveTests
{
	/// <summary>Read the CLI's actual compressed TAR files.</summary>
	[Test]
	[Property("Description", "Explicit formats and inferred suffixes produce readable compressed TAR files with the original note, including positive and negative Zstandard levels.")]
	[Arguments("backup.tar.gz", new[] { "--format", "tar.gz", "-o", "backup" })]
	[Arguments("backup.tar.bz2", new[] { "--format", "tar.bz2", "-o", "backup" })]
	[Arguments("backup.tar.zst", new[] { "--format", "TAR.ZST", "-o", "backup" })]
	[Arguments("backup.TAR.ZST", new[] { "-o", "backup.TAR.ZST", "--zstd-level=-3" })]
	[Arguments("backup.tar.zst", new[] { "-o", "backup.tar.zst", "--zstd-level", "6" })]
	public async Task CompressedTar_PreservesNote(string output, string[] options)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/Note.md", "[[Home]]");
		var result = await cli.RunAsync(["export", "archive", "--from-folder", "source", .. options]);
		await result.AssertSuccessAsync();
		using var archive = File.OpenRead(cli.PathTo(output));
		using Stream decompressed = Path.GetExtension(output).ToLowerInvariant() switch
		{
			".gz" => new GZipStream(archive, CompressionMode.Decompress),
			".bz2" => BZip2Stream.Create(archive, SharpCompress.Compressors.CompressionMode.Decompress, false),
			".zst" => new DecompressionStream(archive),
			_ => throw new ArgumentOutOfRangeException(nameof(output))
		};
		using var reader = new TarReader(decompressed);
		var note = reader.GetNextEntry()!;
		await Assert.That(note.Name).IsEqualTo("Note.md");
		using var data = new StreamReader(note.DataStream!);
		await Assert.That(data.ReadToEnd()).IsEqualTo("[[Home]]");
		await Assert.That(reader.GetNextEntry()).IsNull();
	}

	/// <summary>Verify the CLI passes a fast level through to the encoder.</summary>
	[Test]
	[Property("Description", "The CLI produces the same Zstandard frame as compressing its TAR payload directly at the requested negative level.")]
	public async Task Zstd_UsesCliLevel()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/Note.md", string.Concat(Enumerable.Repeat("Read [[Home]] and [[Index]].\n", 1024)));
		var result = await cli.RunAsync("export", "archive", "--from-folder", "source", "--zstd-level=-3", "-o", "backup.tar.zst");
		await result.AssertSuccessAsync();

		byte[] bytes = File.ReadAllBytes(cli.PathTo("backup.tar.zst"));
		using var input = new MemoryStream(bytes);
		using var tar = new DecompressionStream(input);
		using var expected = new MemoryStream();
		await using (var encoder = new CompressionStream(expected, level: -3))
			await tar.CopyToAsync(encoder);
		await Assert.That(bytes.SequenceEqual(expected.ToArray())).IsTrue();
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

	/// <summary>Linked worktrees and submodules use regular files to point to their Git metadata.</summary>
	[Test]
	[Property("Description", "Local exports omit root and nested .git pointer files while preserving .gitignore, .gitmodules and the submodule's content.")]
	public async Task FromFolder_ExcludesGitPointerFiles()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/.git", "gitdir: /private/repo/.git/worktrees/notes\n");
		cli.WriteText("source/.gitignore", "*.tmp\n");
		cli.WriteText("source/.gitmodules", "[submodule \"Docs\"]\n\tpath = Docs\n");
		cli.WriteText("source/Docs/.git", "gitdir: ../.git/modules/Docs\n");
		cli.WriteText("source/Docs/Note.md", "# Welcome");

		var result = await cli.RunAsync("export", "archive", "--from-folder", "source", "-o", "backup.zip");
		await result.AssertSuccessAsync();
		using var archive = ZipFile.OpenRead(cli.PathTo("backup.zip"));
		await Assert.That(archive.Entries.Select(e => e.FullName)).IsEquivalentTo(
			[".gitignore", ".gitmodules", "Docs/", "Docs/Note.md"]);
	}

	/// <summary>Explicitly allow replacement and omit plugin data regardless of case.</summary>
	[Test]
	[Property("Description", "A forced archive keeps a private Unix destination private and honors --exclude-obsidian even for mixed-case settings directories.")]
	public async Task Force_OverwritesWithoutSettings()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/.Obsidian/plugins/plugin/data.json", "private");
		cli.WriteText("source/Note.md", "# Hello");
		cli.WriteText("out.zip", "original");
		const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(cli.PathTo("out.zip"), ownerOnly);
		var result = await cli.RunAsync("export", "archive", "--from-folder", "source", "--exclude-obsidian", "-f", "-o", "out.zip");
		await result.AssertSuccessAsync();
		if (!OperatingSystem.IsWindows()) await Assert.That(File.GetUnixFileMode(cli.PathTo("out.zip"))).IsEqualTo(ownerOnly);
		await Assert.That(result.StdOut).Contains("Archiving 1 file...");
		await Assert.That(result.StdOut).Contains("Exported 1 file (");
		using var zip = ZipFile.OpenRead(cli.PathTo("out.zip"));
		await Assert.That(zip.Entries.Select(e => e.FullName)).IsEquivalentTo(["Note.md"]);
	}

	/// <summary>Reject invalid inputs before opening any output stream.</summary>
	[Test]
	[Property("Description", "Invalid sources, paths, formats, compression levels and accidental overwrites return a failure and leave the workspace unchanged.")]
	[Arguments(new[] { "-o", "test.zip" }, "exactly one")]
	[Arguments(new[] { "--from-folder", "vault", "--from-url", "https://example.invalid/", "-o", "a" }, "exactly one")]
	[Arguments(new[] { "--from-folder", "missing", "-o", "a" }, "does not exist")]
	[Arguments(new[] { "--from-url", "file:///manifest.json", "-o", "a" }, "absolute HTTP")]
	[Arguments(new[] { "--from-folder", "vault" }, "--output")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "vault/a.zip" }, "outside")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "test.rar" }, "Supported archive formats")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.gz", "--format", "zip" }, "conflicts")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.zst", "--format", "tar.gz" }, "conflicts")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.zst", "--zstd-level=-131073" }, "--zstd-level")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.zst", "--zstd-level", "23" }, "--zstd-level")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.zst", "--zstd-level", "fast" }, "--zstd-level must be an integer")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.zst", "--zstd-level", "999999999999" }, "--zstd-level must be an integer")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "backup.zip", "--force", "--zstd-level", "0" }, "--zstd-level")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.gz", "--zstd-level", "3" }, "--zstd-level")]
	[Arguments(new[] { "--from-folder", "vault", "-o", "a.tar.bz2", "--zstd-level", "3" }, "--zstd-level")]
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

	/// <summary>Follow the manifest redirect even when the old location serves a valid but stale file.</summary>
	[Test]
	[Property("Description", "HTTP export downloads each file once from the redirected manifest directory, even without a size or hash.")]
	public async Task Http_ResolvesFilesRelativeToRedirectedManifest()
	{
		await using var cli = new CliWorkspace();
		await using var server = CreateServer();
		ConcurrentQueue<string> requests = new();
		server.Use(async (context, next) =>
		{
			requests.Enqueue(context.Request.Path.ToString());
			await next(context);
		});
		server.MapGet("/current.json", () => Results.Redirect("/v2/manifest.json"));
		server.MapGet("/v2/manifest.json", () => Results.Json(new { files = new[] { new { path = "Note.md" } } }));
		server.MapGet("/Note.md", () => Results.Text("stale"));
		server.MapGet("/v2/Note.md", () => Results.Text("current"));
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);

		var result = await cli.RunAsync("export", "archive", "--from-url", server.Urls.Single() + "/current.json", "-o", "out.zip");
		await result.AssertSuccessAsync();
		using var zip = ZipFile.OpenRead(cli.PathTo("out.zip"));
		await Assert.That(Encoding.UTF8.GetString(Read(zip, "Note.md"))).IsEqualTo("current");
		await Assert.That(requests.SequenceEqual(["/current.json", "/v2/manifest.json", "/v2/Note.md"])).IsTrue();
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

	/// <summary>Invariant globalization can disable Unicode normalization even when Normalize succeeds.</summary>
	[Test]
	[Property("Description", "With invariant globalization, ASCII archives still work and the CLI refuses Unicode collisions before fetching either file.")]
	public async Task InvariantGlobalization_RejectsUnicodeConflicts()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("source/Note.md", "ASCII");
		var local = cli.Tool("export", "archive", "--from-folder", "source", "-o", "local.zip");
		local.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
		await (await cli.RunAsync(local)).AssertSuccessAsync();

		await using var server = CreateServer();
		server.MapGet("/manifest", () => Results.Json(new
		{
			files = new[] { new { path = "Caf\u00e9.md" }, new { path = "Cafe\u0301.md" } }
		}));
		int reads = 0;
		server.MapGet("/{name}", () => { Interlocked.Increment(ref reads); return Results.Text("Original"); });
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);
		var remote = cli.Tool("export", "archive", "--from-url", server.Urls.Single() + "/manifest", "-o", "remote.zip");
		remote.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
		var result = await cli.RunAsync(remote);
		await result.AssertFailureAsync("archive path");
		await Assert.That(reads).IsEqualTo(0);
		await Assert.That(cli.Files()).IsEquivalentTo(["source/Note.md", "local.zip"]);
	}

	/// <summary>Portable archive names have stricter requirements than POSIX site output.</summary>
	[Test]
	[Property("Description", "Archive preflight rejects a colon in a remote note name on every platform without downloading any files.")]
	public async Task Http_RejectsColonBeforeDownload()
	{
		await using var cli = new CliWorkspace();
		await using var server = CreateServer();
		server.MapGet("/manifest", () => Results.Json(new { files = new[] { new { path = "Journal/14:00.md" } } }));
		int reads = 0;
		server.MapGet("/Journal/{name}", () => { Interlocked.Increment(ref reads); return Results.Text("Original"); });
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);

		var result = await cli.RunAsync("export", "archive", "--from-url", server.Urls.Single() + "/manifest", "-o", "out.zip");
		await result.AssertFailureAsync("Unsafe archive path");
		await Assert.That(reads).IsEqualTo(0);
		await Assert.That(cli.Files()).IsEmpty();
	}

	/// <summary>Failed remote reads never publish partial archives.</summary>
	[Test]
	[Property("Description", "A mismatching size, changed hash, missing file or unsafe remote path aborts a forced export and preserves the previous archive.")]
	[Arguments("hash", "SHA-256 mismatch", "backup.tar.gz")]
	[Arguments("size", "Size mismatch", "backup.tar.gz")]
	[Arguments("missing", "404", "backup.tar.gz")]
	[Arguments("traversal", "Unsafe", "backup.tar.gz")]
	[Arguments("hash", "SHA-256 mismatch", "backup.tar.zst")]
	[Arguments("missing", "404", "backup.tar.zst")]
	public async Task Http_FailureIsAtomic(string failure, string diagnostic, string output)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText(output, "original");
		await using var server = CreateServer();
		string path = failure == "traversal" ? "../escape" : "file.bin";
		string hash = Convert.ToBase64String(SHA256.HashData("old"u8));
		server.MapGet("/manifest", () => Results.Json(new { files = new[] { new { path, size = failure == "size" ? 9 : 3, hash } } }));
		if (failure != "missing") server.MapGet("/file.bin", () => Results.Text("new"));
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);
		var result = await cli.RunAsync("export", "archive", "--from-url", server.Urls.Single() + "/manifest",
			"--force", "-o", output);
		await result.AssertFailureAsync(diagnostic);
		await Assert.That(cli.Files()).IsEquivalentTo([output]);
		await Assert.That(cli.ReadText(output)).IsEqualTo("original");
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
