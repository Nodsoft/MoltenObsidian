using System.Text;
using Markdig.Extensions.AutoIdentifiers;
using Nodsoft.MoltenObsidian.Converter;
using Nodsoft.MoltenObsidian.Import.GitHubWiki;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Tests.Import;

/// <summary>Exercises the public import API against offline wiki checkouts.</summary>
public sealed class GitHubWikiImporterTests
{
    /// <summary>Sidebar, footer and unlisted pages form a single vault on either provider.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ImportDirectory_BuildsNavigationAndRewritesLinks(bool fileSystem)
    {
        using var fixture = new Fixture(fileSystem);
        fixture.Add("_Sidebar.md", """
            # User guide
            - [Start](Home)
            - [Basics](./Getting%20Started#intro)
              - [Install](Install.md)
              - Notes
                - [[Next Page]]
            - No link
            - [Missing](Unknown)
            - [External](https://example.org/Unlisted)
            """);
        fixture.Add("_Footer.md", """
            - Reference
              - [FAQ](/owner/repo/wiki/FAQ)
              - [Duplicate](Install)
            """);
        fixture.Add("Home.md", "[Intro](Getting-Started#intro) [FAQ](https://github.com/owner/repo/wiki/FAQ)");
        fixture.Add("Getting-Started.md", "Go to [Install](Install) or [[Next Page|next]].");
        fixture.Add("Install.md", "[Home](https://github.com/OWNER/repo/wiki) ![shot](img/shot.png)");
        fixture.Add("Next-Page.md", "[FAQ](FAQ.markdown?view=1#help)");
        fixture.Add("FAQ.markdown", "[Back](../wiki/Home)");
        fixture.Add("Unlisted.md", "# Keep me");
        fixture.Add(".git/config", "private");
        fixture.Add(".obsidian/app.json", "{}");
        fixture.Add("moltenobsidian.manifest.json", "{}");
        byte[] image = [0, 255, 1, 128, 10];
        fixture.Add("img/shot.png", image);

        var paths = await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault, "owner/repo");

        await Assert.That(paths.Count).IsEqualTo(7);
        await Assert.That(paths["Home.md"]).IsEqualTo("index.md");
        await Assert.That(paths["Getting-Started.md"]).IsEqualTo("User guide/Basics/index.md");
        await Assert.That(fixture.Vault.Files.Keys).IsEquivalentTo(paths.Values);
        await Assert.That(fixture.Vault.Folders.Keys).IsEquivalentTo(
            ["User guide", "User guide/Basics", "User guide/Basics/Notes", "Reference", "img"]);
        await Assert.That(await fixture.Read("index.md"))
            .IsEqualTo("[Intro](User%20guide/Basics/index.md#intro) [FAQ](Reference/FAQ.md)");
        await Assert.That(await fixture.Read("User guide/Basics/index.md"))
            .IsEqualTo("Go to [Install](Install.md) or [next](Notes/Next-Page.md).");
        await Assert.That(await fixture.Read("User guide/Basics/Install.md"))
            .IsEqualTo("[Home](../../index.md) ![shot](../../img/shot.png)");
        await Assert.That(await fixture.Read("User guide/Basics/Notes/Next-Page.md"))
            .IsEqualTo("[FAQ](../../../Reference/FAQ.md?view=1#help)");
        await Assert.That(await fixture.Read("Reference/FAQ.md")).IsEqualTo("[Back](../index.md)");
        await Assert.That(await fixture.Read("Unlisted.md")).IsEqualTo("# Keep me");
        await Assert.That((await fixture.Vault.Files["img/shot.png"].ReadBytesAsync()).SequenceEqual(image)).IsTrue();
    }

    /// <summary>Keep the original document outside of known local link destinations.</summary>
    [Test]
    public async Task ImportDirectory_ChangesOnlyResolvedLinks()
    {
        using var fixture = new Fixture();
        const string input = """
            ---
            title: "[Page](A)"
            ---
            [Page](<A> "Keep this") [x][ref] [y][ref] [[label|A]]
            [Outside](https://github.com/another/repo/wiki/A) [unknown](B) [here](#heading)
            ![Figure](https://raw.githubusercontent.com/wiki/owner/repo/picture.png)
            `[Example](A)` and `[[A]]`

            ```md
            [Code](A)
            ```

            [ref]: A "Original title"
            """;
        fixture.Add("Notes.md", input);
        fixture.Add("A.md", "");
        fixture.Add("picture.png", "");
        await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault, "owner/repo");
        await Assert.That(await fixture.Read("Notes.md")).IsEqualTo(input
            .Replace("(<A>", "(A.md").Replace("[[label|A]]", "[label](A.md)")
            .Replace("https://raw.githubusercontent.com/wiki/owner/repo/", "")
            .Replace("[ref]: A ", "[ref]: A.md "));
        await Assert.That(await fixture.Read("A.md")).IsEmpty();
    }

    /// <summary>Obsidian links should resolve to imported notes in Molten Obsidian's HTML renderer.</summary>
    [Test]
    public async Task ImportDirectory_ObsidianLinksResolveInRenderer()
    {
        using var fixture = new Fixture();
        fixture.Add("Home.md", "[Guide](Guide#usage) and [[Guide|Details]]");
        fixture.Add("_Footer.md", "- Docs\n  - [Guide](Guide)");
        fixture.Add("Guide.md", "## Usage");

        await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault, useObsidianLinks: true);

        await Assert.That(await fixture.Read("index.md")).IsEqualTo("[[Docs/Guide.md#usage|Guide]] and [[Docs/Guide.md|Details]]");
        string html = (await fixture.Vault.Notes["index.md"].ReadDocumentAsync()).ToHtml();
        await Assert.That(html).Contains("href=\"Docs/Guide#usage\"");
        await Assert.That(html).Contains("href=\"Docs/Guide\" title=\"Details\">Details</a>");
    }

    /// <summary>A note in a folder must address the intended page from the vault root.</summary>
    [Test]
    public async Task ImportDirectory_AnchorsNestedWikiLinksToVaultRoot()
    {
        using var fixture = new Fixture();
        fixture.Add("A/Current.md", "[Open](/A/B/Page)");
        fixture.Add("A/B/Page.md", "Intended");
        fixture.Add("A/A/B/Page.md", "Other");

        await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault, useObsidianLinks: true);

        await Assert.That(await fixture.Read("A/Current.md")).IsEqualTo("[[/A/B/Page.md|Open]]");
        string html = (await fixture.Vault.Notes["A/Current.md"].ReadDocumentAsync()).ToHtml();
        await Assert.That(html).Contains("href=\"A/B/Page\"");
    }

    /// <summary>Encoded heading fragments must survive relocation and rendering unchanged.</summary>
    [Test]
    public async Task ImportDirectory_KeepsEncodedFragmentsInMarkdown()
    {
        using var fixture = new Fixture();
        fixture.Add("Home.md", "[Open](Guide#caf%C3%A9) and [[Guide#caf%C3%A9|Details]]");
        fixture.Add("_Sidebar.md", "# Docs\n- [Guide](Guide)");
        fixture.Add("Guide.md", "## Café");

        await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault, useObsidianLinks: true);

        await Assert.That(await fixture.Read("index.md"))
            .IsEqualTo("[Open](Docs/Guide.md#caf%C3%A9) and [Details](Docs/Guide.md#caf%C3%A9)");
        string html = (await fixture.Vault.Notes["index.md"].ReadDocumentAsync()).ToHtml();
        await Assert.That(html).Contains("href=\"Docs/Guide.md#caf%C3%A9\"");

        // GitHub preserves accents in heading IDs. The default HTML pipeline folds them to ASCII.
        var builder = new ObsidianPipelineBuilder();
        builder.Extensions.Replace<AutoIdentifierExtension>(new AutoIdentifierExtension(AutoIdentifierOptions.GitHub));
        string guide = (await fixture.Vault.Notes["Docs/Guide.md"].ReadDocumentAsync())
            .ToHtml(new ObsidianHtmlConverter(builder.Build()));
        await Assert.That(guide).Contains("id=\"café\"");
    }

    /// <summary>A folder index can link back to Home and keep table cells intact.</summary>
    [Test]
    public async Task ImportDirectory_NestedIndexLinksToRoot()
    {
        using var fixture = new Fixture();
        fixture.Add("Home.md", "Home");
        fixture.Add("_Sidebar.md", "- [Guide](Guide)\n  - [Page](wiki/Page)");
        fixture.Add("Guide.md", """
            [[Home]]

            | Link | Name |
            | ---- | ---- |
            | [More](Page) | More |
            """);
        fixture.Add("Page.md", "Page");
        await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault, useObsidianLinks: true);

        string note = await fixture.Read("Guide/index.md");
        await Assert.That(note).Contains("[[/index.md|Home]]");
        await Assert.That(note).Contains("| [More](Page.md) | More |");
        string html = (await fixture.Vault.Notes["Guide/index.md"].ReadDocumentAsync()).ToHtml();
        await Assert.That(html).Contains("href=\"index\"");
    }

    /// <summary>Remote import accepts the public cancellationToken argument and honors pre-cancellation.</summary>
    [Test]
    [Property("Description", "Passing an already cancelled token by name stops the wiki import before cloning and leaves the vault empty.")]
    public async Task Import_PreCancelledTokenLeavesVaultEmpty()
    {
        var vault = new InMemoryVault("test");
        await Assert.That(async () => await GitHubWikiImporter.ImportAsync("owner", "repo", vault,
            cancellationToken: new CancellationToken(canceled: true))).ThrowsExactly<OperationCanceledException>();
        await Assert.That(vault.Files).IsEmpty();
        await Assert.That(vault.Folders).IsEmpty();
    }

    /// <summary>Cancellation is honored before the first write.</summary>
    [Test]
    public async Task ImportDirectory_CancelledImportDoesNotWrite()
    {
        using var fixture = new Fixture();
        fixture.Add("Home.md", "text");
        await Assert.That(async () => await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault,
            ct: new CancellationToken(true))).ThrowsExactly<OperationCanceledException>();
        await Assert.That(fixture.Vault.Files).IsEmpty();
    }

    /// <summary>A folder alone also makes the destination nonempty.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ImportDirectory_RejectsPopulatedVault(bool folder)
    {
        using var fixture = new Fixture();
        fixture.Add("Home.md", "new");
        if (folder) await fixture.Vault.CreateFolderAsync("existing");
        else await fixture.Vault.WriteNoteAsync("index.md", "old"u8.ToArray());
        await Assert.That(async () => await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault))
            .ThrowsExactly<InvalidOperationException>();
        if (folder) await Assert.That(fixture.Vault.Files).IsEmpty();
        else await Assert.That(await fixture.Read("index.md")).IsEqualTo("old");
    }

    /// <summary>Ambiguous destinations fail before the first write.</summary>
    [Test]
    public async Task ImportDirectory_RejectsCollisionsBeforeWriting()
    {
        using var fixture = new Fixture();
        fixture.Add("Home.md", "home");
        fixture.Add("index.md", "index");
        fixture.Add("img/file", "file");
        await Assert.That(async () => await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault))
            .ThrowsExactly<InvalidDataException>();
        await Assert.That(fixture.Vault.Files).IsEmpty();
        await Assert.That(fixture.Vault.Folders).IsEmpty();
    }

    /// <summary>Labels cannot direct writes outside the vault or into its configuration.</summary>
    [Test]
    public async Task ImportDirectory_TreatsLabelsAsSingleFolderNames()
    {
        using var fixture = new Fixture();
        fixture.Add("_Sidebar.md", "- ../escape\\name:\n  - .obsidian\n    - [Page](A)");
        fixture.Add("A.md", "text");
        await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault);
        await Assert.That(fixture.Vault.Notes.Keys).IsEquivalentTo(["-escape-name-/obsidian/A.md"]);
    }

    /// <summary>Headings and parent labels produce portable paths before links are rewritten.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ImportDirectory_NormalizesWindowsDeviceNames(bool fileSystem)
    {
        using var fixture = new Fixture(fileSystem);
        fixture.Add("_Sidebar.md", """
            # CON
            - [Guide](Guide)
            - [aUx.tar.gz](Setup)
              - COM1
                - lpt²
                  - COM10
                    - [Install](Install)
            """);
        fixture.Add("Guide.md", "[Setup](Setup)");
        fixture.Add("Setup.md", "Setup");
        fixture.Add("Install.md", "Install");

        var paths = await GitHubWikiImporter.ImportDirectoryAsync(fixture.Source, fixture.Vault);

        await Assert.That(await fixture.Read("_CON/Guide.md")).IsEqualTo("[Setup](_aUx.tar.gz/index.md)");
        await Assert.That(paths["Setup.md"]).IsEqualTo("_CON/_aUx.tar.gz/index.md");
        await Assert.That(paths["Install.md"]).IsEqualTo("_CON/_aUx.tar.gz/_COM1/_lpt²/COM10/Install.md");
    }

    private sealed class Fixture(bool fileSystem = false) : IDisposable
    {
        public DirectoryInfo Source { get; } = Directory.CreateTempSubdirectory("WikiSource-");
        private readonly DirectoryInfo? _output = fileSystem ? Directory.CreateTempSubdirectory("WikiVault-") : null;
        public IWritableVault Vault => field ??= _output is null ? new InMemoryVault("test") : FileSystemVault.FromDirectory(_output);

        public void Add(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));

        public void Add(string name, byte[] bytes)
        {
            string path = Path.Join(Source.FullName, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        public async Task<string> Read(string path) => Encoding.UTF8.GetString(await Vault.Notes[path].ReadBytesAsync());

        public void Dispose()
        {
            (Vault as IDisposable)?.Dispose();
            foreach (var file in Vault.Files.Values.OfType<IDisposable>()) file.Dispose();
            Source.Delete(recursive: true);
            _output?.Delete(recursive: true);
        }
    }
}
