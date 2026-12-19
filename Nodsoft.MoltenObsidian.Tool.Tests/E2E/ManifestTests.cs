using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Checks the on-disk JSON contract consumed by remote vault clients.</summary>
public sealed class ManifestTests
{
	private const string Manifest = "moltenobsidian.manifest.json";

	/// <summary>The default manifest describes the original bytes and excludes local tooling files.</summary>
	[Test]
	[Property("Description", "The default vault manifest records frontmatter, byte sizes, SHA-256 hashes and MIME types while omitting page trees and ignored files.")]
	public async Task Generate_WritesFileMetadataInTheVaultByDefault()
	{
		await using var cli = new CliWorkspace();
		byte[] note = "---\ntitle: Café\n---\n# Getting started"u8.ToArray();
		byte[] image = [0x89, 0x50, 0x4E, 0x47, 0, 0xFF];
		cli.WriteBytes("My Vault/Docs/Getting started.md", note);
		cli.WriteBytes("My Vault/photo.png", image);
		foreach (string folder in new[] { ".obsidian", ".git", ".vs", ".vscode", "node_modules" })
			cli.WriteText($"My Vault/{folder}/private.md", "Excluded");
		cli.WriteText("My Vault/Docs/.DS_Store", "Excluded");

		var result = await cli.RunAsync("manifest", "generate", "My Vault");
		await result.AssertSuccessAsync();

		var manifest = JsonElement.Parse(cli.ReadText($"My Vault/{Manifest}"));
		await Assert.That(manifest.GetProperty("name").GetString()).IsEqualTo("My Vault");
		await Assert.That(manifest.TryGetProperty("pageTrees", out _)).IsFalse();
		var files = manifest.GetProperty("files").EnumerateArray().ToDictionary(file => file.GetProperty("path").GetString()!);
		await Assert.That(files.Keys).IsEquivalentTo(["Docs/Getting started.md", "photo.png"]);
		var entry = files["Docs/Getting started.md"];
		await Assert.That(entry.GetProperty("title").GetString()).IsEqualTo("Café");
		await AssertFileAsync(entry, note, "text/markdown");
		await AssertFileAsync(files["photo.png"], image, "image/png");
	}

	private static async Task AssertFileAsync(JsonElement file, byte[] bytes, string contentType)
	{
		await Assert.That(file.GetProperty("size").GetInt64()).IsEqualTo(bytes.LongLength);
		await Assert.That(file.GetProperty("hash").GetString()).IsEqualTo(Convert.ToBase64String(SHA256.HashData(bytes)));
		await Assert.That(file.GetProperty("contentType").GetString()).IsEqualTo(contentType);
	}

	/// <summary>Consume the generated manifest through the archive command's case-insensitive HTTP reader.</summary>
	[Test]
	[Property("Description", "Frontmatter cannot override generated manifest fields. HTTP export preserves the original YAML and rejects a later same-size edit.")]
	public async Task Frontmatter_ReservedKeysCannotOverrideIntegrity()
	{
		await using var cli = new CliWorkspace();
		byte[] note = "---\nPaTh: Other.md\nsize: large\nhAsH: draft\nCONTENTTYPE: text/plain\ntitle: Guide\n---\n# Original"u8.ToArray();
		cli.WriteBytes("vault/Guide.md", note);
		var generate = await cli.RunAsync("manifest", "generate", "vault", "--force");
		await generate.AssertSuccessAsync();

		var entry = JsonElement.Parse(cli.ReadText($"vault/{Manifest}")).GetProperty("files").EnumerateArray().Single();
		await Assert.That(entry.EnumerateObject().Select(p => p.Name)).IsEquivalentTo(["path", "size", "hash", "contentType", "title"]);
		await Assert.That(entry.GetProperty("title").GetString()).IsEqualTo("Guide");
		await Assert.That(entry.GetProperty("path").GetString()).IsEqualTo("Guide.md");
		await AssertFileAsync(entry, note, "text/markdown");

		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		await using var server = builder.Build();
		server.MapGet($"/{Manifest}", () => Results.File(cli.PathTo($"vault/{Manifest}")));
		server.MapGet("/Guide.md", () => Results.File(cli.PathTo("vault/Guide.md")));
		await server.StartAsync(TestContext.Current!.Execution.CancellationToken);
		string url = $"{server.Urls.Single()}/{Manifest}";
		var export = await cli.RunAsync("export", "archive", "--from-url", url, "-o", "vault.zip");
		await export.AssertSuccessAsync();
		using (var zip = ZipFile.OpenRead(cli.PathTo("vault.zip")))
		using (var stream = zip.GetEntry("Guide.md")!.Open())
		using (var extracted = new MemoryStream())
		{
			stream.CopyTo(extracted);
			await Assert.That(extracted.ToArray().SequenceEqual(note)).IsTrue();
		}

		note[^1] = (byte)'!';
		cli.WriteBytes("vault/Guide.md", note);
		var changed = await cli.RunAsync("export", "archive", "--from-url", url, "-o", "changed.zip");
		await changed.AssertFailureAsync("SHA-256 mismatch");
		await Assert.That(File.Exists(cli.PathTo("changed.zip"))).IsFalse();
	}

	/// <summary>Each note gets a separate outline keyed by its full path, even when names repeat.</summary>
	[Test]
	[Property("Description", "Both output aliases direct the manifest to the selected folder, where page trees distinguish same-named notes and preserve heading order, nesting and anchors.")]
	[Arguments("-o")]
	[Arguments("--output")]
	public async Task Generate_WritesPageTreesOnlyToTheRequestedDirectory(string outputOption)
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("Vault/.obsidian");
		cli.WriteText("Vault/Guide.md", "No headings.");
		cli.WriteText("Vault/Docs/Guide.md", "# **Intro**\n### Setup {#install}\n# Next");
		cli.WriteText("Vault/asset.txt", "# Not a note");
		cli.CreateDirectory("Build output");

		var result = await cli.RunAsync("manifest", "generate", "Vault", outputOption, "Build output", "--include-page-trees");
		await result.AssertSuccessAsync();

		await Assert.That(cli.Files("Vault")).IsEquivalentTo(["Guide.md", "Docs/Guide.md", "asset.txt"]);
		await Assert.That(cli.Files("Build output")).IsEquivalentTo([Manifest]);
		var manifest = JsonElement.Parse(cli.ReadText($"Build output/{Manifest}"));
		var trees = manifest.GetProperty("pageTrees");
		await Assert.That(trees.EnumerateObject().Select(tree => tree.Name)).IsEquivalentTo(["Guide.md", "Docs/Guide.md"]);
		await Assert.That(trees.GetProperty("Guide.md").GetProperty("roots").GetArrayLength()).IsEqualTo(0);
		var roots = trees.GetProperty("Docs/Guide.md").GetProperty("roots");
		await Assert.That(roots.GetArrayLength()).IsEqualTo(2);
		await Assert.That(roots[0].GetProperty("title").GetString()).IsEqualTo("Intro");
		await Assert.That(roots[0].GetProperty("displayTitle").GetString()).IsEqualTo("**Intro**");
		await Assert.That(roots[0].GetProperty("id").GetString()).IsEqualTo("intro");
		var child = roots[0].GetProperty("children").EnumerateArray().Single();
		await Assert.That(child.GetProperty("level").GetInt32()).IsEqualTo(3);
		await Assert.That(child.GetProperty("id").GetString()).IsEqualTo("install");
		await Assert.That(roots[1].GetProperty("title").GetString()).IsEqualTo("Next");
	}

	/// <summary>Repeated options replace the defaults and filter the file list and outlines together.</summary>
	[Test]
	[Property("Description", "Repeated --ignore-folder and --ignore-file options replace the defaults and exclude matching names at any depth from files and page trees.")]
	public async Task Generate_AppliesEveryCustomFileAndFolderExclusion()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("Vault/.obsidian");
		cli.WriteText("Vault/Drafts/One.md", "# Draft");
		cli.WriteText("Vault/Docs/Private/Two.md", "# Private");
		cli.WriteText("Vault/Docs/Secret.md", "# Secret");
		cli.WriteText("Vault/Hidden.md", "# Hidden");
		cli.WriteText("Vault/Drafts-public/Guide.md", "# Public");
		cli.WriteText("Vault/.vscode/Readme.md", "# Editor");
		cli.WriteText("Vault/.DS_Store", "Included by custom filters");

		var result = await cli.RunAsync("manifest", "generate", "Vault", "--include-page-trees",
			"--ignore-folder", "Drafts", "--ignore-folder", "Private",
			"--ignore-file", "Secret.md", "--ignore-file", "Hidden.md");
		await result.AssertSuccessAsync();

		var manifest = JsonElement.Parse(cli.ReadText($"Vault/{Manifest}"));
		var paths = manifest.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()!);
		await Assert.That(paths).IsEquivalentTo(["Drafts-public/Guide.md", ".vscode/Readme.md", ".DS_Store"]);
		var outlines = manifest.GetProperty("pageTrees").EnumerateObject().Select(tree => tree.Name);
		await Assert.That(outlines).IsEquivalentTo(["Drafts-public/Guide.md", ".vscode/Readme.md"]);
	}

	/// <summary>Automated callers without a terminal must opt in to overwriting an existing file.</summary>
	[Test]
	[Property("Description", "When standard input is closed, the overwrite prompt fails and the existing manifest remains byte-for-byte unchanged.")]
	public async Task Generate_WithoutConfirmationPreservesExistingManifest()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("vault/.obsidian");
		cli.WriteText("vault/Note.md", "# New note");
		byte[] original = "{\"name\":\"Prior\",\"files\":[]}\n"u8.ToArray();
		cli.WriteBytes($"vault/{Manifest}", original);

		var result = await cli.RunAsync("manifest", "generate", "vault");

		await result.AssertFailureAsync("Overwrite?");
		await Assert.That(File.ReadAllBytes(cli.PathTo($"vault/{Manifest}")).SequenceEqual(original)).IsTrue();
	}

	/// <summary>Force allows a plain folder and truncates stale output without indexing the manifest itself.</summary>
	[Test]
	[Property("Description", "Both -f and --force replace a stale manifest in a folder without .obsidian and exclude the manifest from its own file list.")]
	[Arguments("-f")]
	[Arguments("--force")]
	public async Task Generate_ForceReplacesAnExistingManifestWithoutPrompting(string forceOption)
	{
		await using var cli = new CliWorkspace();
		cli.WriteText($"Plain folder/{Manifest}", new string('x', 4096));

		var result = await cli.RunAsync("manifest", "generate", "Plain folder", forceOption);
		await result.AssertSuccessAsync();

		var manifest = JsonElement.Parse(cli.ReadText($"Plain folder/{Manifest}"));
		await Assert.That(manifest.GetProperty("name").GetString()).IsEqualTo("Plain folder");
		await Assert.That(manifest.GetProperty("files").GetArrayLength()).IsEqualTo(0);
	}
}
