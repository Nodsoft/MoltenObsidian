using System.Text.Json;

namespace Nodsoft.MoltenObsidian.Tool.Tests.E2E;

/// <summary>Checks the files produced by the static site command from local and HTTP vaults.</summary>
public sealed class StaticSiteTests
{
	private const string Manifest = "moltenobsidian.manifest.json";

	/// <summary>Preserve vault paths, split Markdown and frontmatter, and copy attachments unchanged.</summary>
	[Test]
	[Property("Description", "Local export renders Markdown and wikilinks as HTML, writes frontmatter to YAML and preserves binary attachments and folder structure.")]
	public async Task FromFolder_ExportsHtmlYamlAndBinaryAssets()
	{
		await using var cli = new CliWorkspace();
		const string guide = "---\ntitle: User guide\n---\n# Getting started\n\nRead **this**.";
		byte[] image = [0, 255, 13, 10, 128, 1];
		cli.WriteText("My Vault/Docs/First steps.md", guide);
		cli.WriteText("My Vault/Home.md", "[[First steps]]");
		cli.WriteBytes("My Vault/Assets/logo.png", image);
		cli.WriteText("My Vault/.obsidian/settings.json", "{}");
		cli.WriteText($"My Vault/{Manifest}", "{}");
		cli.WriteText("My Site/Home.html", new string('x', 500));

		var result = await cli.RunAsync("ssg", "generate", "--from-folder", "My Vault", "-o", "My Site");

		await result.AssertSuccessAsync();
		await Assert.That(cli.Files("My Site")).IsEquivalentTo(
			["Home.html", "Docs/First steps.html", "Docs/First steps.yaml", "Assets/logo.png"]);
		await Assert.That(cli.ReadText("My Site/Home.html").TrimEnd()).IsEqualTo(
			"<p><a href=\"Docs/First%20steps\" title=\"First steps\">First steps</a></p>");
		await Assert.That(cli.ReadText("My Site/Docs/First steps.html").TrimEnd()).IsEqualTo(
			"<h1 id=\"getting-started\">Getting started</h1>\n<p>Read <strong>this</strong>.</p>");
		await Assert.That(cli.ReadText("My Site/Docs/First steps.yaml").TrimEnd()).IsEqualTo("title: User guide");
		await Assert.That(File.ReadAllBytes(cli.PathTo("My Site/Assets/logo.png")).SequenceEqual(image)).IsTrue();
		await Assert.That(cli.ReadText("My Vault/Docs/First steps.md")).IsEqualTo(guide);
	}

	/// <summary>Combining an empty filename stem with a destination must not replace its sibling files.</summary>
	[Test]
	[Property("Description", "Root files with only an extension stay inside the site directory when copied or converted to HTML.")]
	public async Task FromFolder_ExtensionOnlyNamesStayInsideOutput()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("site");
		cli.WriteText("vault/.env", "sample");
		cli.WriteText("vault/.md", "Welcome");
		cli.WriteText("site.env", "existing");
		cli.WriteText("site.html", "existing");

		var result = await cli.RunAsync("ssg", "generate", "--from-folder", "vault", "-o", "site");

		await result.AssertSuccessAsync();
		await Assert.That(cli.ReadText("site.env")).IsEqualTo("existing");
		await Assert.That(cli.ReadText("site.html")).IsEqualTo("existing");
		await Assert.That(cli.ReadText("site/.env")).IsEqualTo("sample");
		await Assert.That(cli.ReadText("site/.html").TrimEnd()).IsEqualTo("<p>Welcome</p>");
	}

	/// <summary>Without an output argument the working directory receives both the site and manifest.</summary>
	[Test]
	[Property("Description", "With --generate-manifest and no output path, the CLI writes HTML and a manifest without page trees to the working directory.")]
	public async Task GenerateManifest_DefaultsToCurrentDirectoryWithoutPageTrees()
	{
		await using var cli = new CliWorkspace();
		cli.WriteText("vault/Intro.md", "# Welcome");

		var result = await cli.RunAsync("ssg", "generate", "--from-folder", "vault", "--generate-manifest");

		await result.AssertSuccessAsync();
		await Assert.That(cli.Files()).IsEquivalentTo(["vault/Intro.md", "Intro.html", Manifest]);
		var manifest = JsonElement.Parse(cli.ReadText(Manifest));
		await Assert.That(manifest.GetProperty("name").GetString()).IsEqualTo("vault");
		await Assert.That(manifest.GetProperty("files").EnumerateArray().Single().GetProperty("path").GetString())
			.IsEqualTo("Intro.md");
		await Assert.That(manifest.TryGetProperty("pageTrees", out _)).IsFalse();
	}

	/// <summary>All repeated exclusions apply to assets, the file list and heading outlines alike.</summary>
	[Test]
	[Property("Description", "The exported site and manifest respect the same file and folder filters, and page tree anchors match the rendered HTML headings.")]
	public async Task IncludePageTrees_UsesTheSameSelectionAndAnchorsAsTheSite()
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("site");
		cli.WriteText("vault/Private/Note.md", "# Secret");
		cli.WriteText(OperatingSystem.IsWindows() ? "vault/Journal/14-00.md" : "vault/Journal/14:00.md", "# Private journal");
		cli.WriteText("vault/Docs/Drafts/Note.md", "# Draft");
		cli.WriteText("vault/Docs/Skip.md", "# Skip");
		cli.WriteText("vault/data.txt", "Skip");
		cli.WriteText("vault/Docs/DraftsPublished/Skip.md", "# Read me {#read-here}");
		cli.WriteText("vault/Docs/data.txt", "Keep");

		var result = await cli.RunAsync("ssg", "generate", "--from-folder", "vault", "--output-path", "site",
			"--ignored-folders", "Private", "--ignored-folders", "Docs/Drafts", "--ignored-folders", "Journal",
			"--ignored-files", "Docs/Skip.md", "--ignored-files", "data.txt",
			"--generate-manifest", "--include-page-trees");

		await result.AssertSuccessAsync();
		await Assert.That(cli.Files("site")).IsEquivalentTo(["Docs/DraftsPublished/Skip.html", "Docs/data.txt", Manifest]);
		var manifest = JsonElement.Parse(cli.ReadText($"site/{Manifest}"));
		var files = manifest.GetProperty("files").EnumerateArray();
		const string note = "Docs/DraftsPublished/Skip.md";
		await Assert.That(files.Select(file => file.GetProperty("path").GetString()!)).IsEquivalentTo([note, "Docs/data.txt"]);
		var trees = manifest.GetProperty("pageTrees");
		await Assert.That(trees.EnumerateObject().Single().Name).IsEqualTo(note);
		var heading = trees.GetProperty(note).GetProperty("roots").EnumerateArray().Single();
		await Assert.That(heading.GetProperty("id").GetString()).IsEqualTo("read-here");
		await Assert.That(cli.ReadText("site/Docs/DraftsPublished/Skip.html")).Contains("<h1 id=\"read-here\">Read me</h1>");
	}

	/// <summary>Consume the manifest command's output over HTTP and skip ignored files before downloading them.</summary>
	[Test]
	[Property("Description", "HTTP export resolves notes and attachments relative to a direct or redirected manifest, skips the ignored note and preserves the binary data.")]
	[Arguments("/vault/" + Manifest)]
	[Arguments("/current.json")]
	public async Task FromUrl_ExportsRemoteNotesAndAttachments(string manifestPath)
	{
		await using var cli = new CliWorkspace();
		byte[] image = [0, 128, 255];
		cli.WriteText("vault/Docs/Remote note.md", "A **remote** note.");
		cli.WriteText("vault/Hidden.md", "This note should never be downloaded.");
		cli.WriteBytes("vault/file.bin", image);
		var generate = await cli.RunAsync("manifest", "generate", "vault", "--force", "--include-page-trees");
		await generate.AssertSuccessAsync();

		// Serve the original files below a path prefix. A request for Hidden.md would return 404.
		await using var app = CreateServer();
		app.MapGet("/current.json", () => Results.Redirect($"/vault/{Manifest}"));
		app.MapGet($"/vault/{Manifest}", () => Results.File(cli.PathTo($"vault/{Manifest}"), "application/json"));
		app.MapGet("/vault/Docs/Remote note.md", () => Results.File(cli.PathTo("vault/Docs/Remote note.md")));
		app.MapGet("/vault/file.bin", () => Results.File(cli.PathTo("vault/file.bin")));
		await app.StartAsync(TestContext.Current!.Execution.CancellationToken);

		cli.CreateDirectory("site");
		var result = await cli.RunAsync("ssg", "generate", "--from-url", app.Urls.Single() + manifestPath,
			"--ignored-files", "Hidden.md", "-o", "site");

		await result.AssertSuccessAsync();
		await Assert.That(cli.Files("site")).IsEquivalentTo(["Docs/Remote note.html", "file.bin"]);
		await Assert.That(cli.ReadText("site/Docs/Remote note.html").TrimEnd()).IsEqualTo("<p>A <strong>remote</strong> note.</p>");
		await Assert.That(File.ReadAllBytes(cli.PathTo("site/file.bin")).SequenceEqual(image)).IsTrue();
	}

	/// <summary>Apply exclusions before checking whether the destination can represent a colon.</summary>
	[Test]
	[Property("Description", "HTTP notes containing a colon render on POSIX, fail before any file downloads on Windows, and can be ignored by file or folder on either platform.")]
	[Arguments(null, null)]
	[Arguments("--ignored-files", "Journal/14:00.md")]
	[Arguments("--ignored-folders", "Journal")]
	public async Task FromUrl_ColonInNoteNameRespectsOutputPlatform(string? option, string? value)
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("site");
		await using var app = CreateServer();
		const string journal = "Journal/14:00.md";
		app.MapGet("/vault/index.json", () => Results.Json(new { files = new[] { new { path = "Home.md" }, new { path = journal } } }));
		int reads = 0;
		app.MapGet("/vault/{**path}", (string path) =>
		{
			Interlocked.Increment(ref reads);
			return path is "Home.md" or journal ? Results.Text("Original") : Results.NotFound();
		});
		await app.StartAsync(TestContext.Current!.Execution.CancellationToken);

		string[] exclusions = option is null ? [] : [option, value!];
		var result = await cli.RunAsync(["ssg", "generate", "--from-url", app.Urls.Single() + "/vault/index.json",
			"-o", "site", .. exclusions]);
		if (option is null && OperatingSystem.IsWindows())
		{
			await result.AssertFailureAsync("Unsafe");
			await Assert.That(reads).IsEqualTo(0);
			await Assert.That(cli.Files()).IsEmpty();
			return;
		}

		await result.AssertSuccessAsync();
		await Assert.That(reads).IsEqualTo(option is null ? 2 : 1);
		await Assert.That(cli.ReadText("site/Home.html").TrimEnd()).IsEqualTo("<p>Original</p>");
		if (option is not null)
			await Assert.That(cli.Files("site")).IsEquivalentTo(["Home.html"]);
		else
			await Assert.That(cli.ReadText("site/Journal/14:00.html").TrimEnd()).IsEqualTo("<p>Original</p>");
	}

	/// <summary>Reject paths which can reset the destination or leave the vault directory.</summary>
	[Test]
	[Property("Description", "The manifest rejects absolute paths, drive designators, backslashes and traversal segments before requesting files or creating output.")]
	[Arguments("/rooted.md")]
	[Arguments("C:/absolute.md")]
	[Arguments("d:relative.md")]
	[Arguments("Docs/C:/reset.md")]
	[Arguments("Docs/../outside.md")]
	[Arguments("Docs\\outside.md")]
	public async Task FromUrl_RejectsUnsafeManifestPaths(string path)
	{
		await using var cli = new CliWorkspace();
		cli.CreateDirectory("site");
		await using var app = CreateServer();
		app.MapGet("/vault/index.json", () => Results.Json(new { files = new[] { new { path } } }));
		int reads = 0;
		app.MapGet("/{**path}", () => { Interlocked.Increment(ref reads); return Results.NotFound(); });
		await app.StartAsync(TestContext.Current!.Execution.CancellationToken);

		var result = await cli.RunAsync("ssg", "generate", "--from-url", app.Urls.Single() + "/vault/index.json", "-o", "site");
		await result.AssertFailureAsync("Unsafe");
		await Assert.That(reads).IsEqualTo(0);
		await Assert.That(cli.Files()).IsEmpty();
	}

	/// <summary>A failed manifest download must report an error and leave the destination untouched.</summary>
	[Test]
	[Property("Description", "An HTTP 503 response for the remote manifest causes a nonzero exit, reports the status code and produces no site files.")]
	public async Task FromUrl_ReportsHttpFailureWithoutCreatingAssets()
	{
		await using var cli = new CliWorkspace();
		await using var app = CreateServer();
		app.MapGet($"/vault/{Manifest}", () => Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
		await app.StartAsync(TestContext.Current!.Execution.CancellationToken);

		var result = await cli.RunAsync("ssg", "generate", "--from-url", $"{app.Urls.Single()}/vault/{Manifest}");

		await result.AssertFailureAsync("503");
		await Assert.That(cli.Files()).IsEmpty();
	}

	private static WebApplication CreateServer()
	{
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		return builder.Build();
	}
}
