using Markdig;
using Markdig.Syntax;
using Nodsoft.MoltenObsidian.Converter;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Tests.Core;

/// <summary>
/// Tests the heading hierarchy and navigation targets extracted from Obsidian Markdown.
/// </summary>
public sealed class PageTreeTests
{
    /// <summary>
    /// Skipped levels attach to the nearest preceding heading with a smaller level.
    /// </summary>
    [Test]
    public async Task GetPageTree_PreservesLevelsAndSiblingOrder()
    {
        ObsidianText text = new("""
            ## Start
            #### Deep
            ###### Leaf
            ### Back
            ### Peer
            ## Next
            # End
            """);

        PageTree tree = text.GetPageTree();

        await Assert.That(tree.Roots.Count).IsEqualTo(3);
        PageHeading start = tree.Roots[0];
        await Assert.That(start.Title).IsEqualTo("Start");
        await Assert.That(start.Level).IsEqualTo(2);
        await Assert.That(start.Children.Count).IsEqualTo(3);
        await Assert.That(start.Children[0].Level).IsEqualTo(4);
        PageHeading leaf = await Assert.That(start.Children[0].Children).HasSingleItem();
        await Assert.That(leaf.Level).IsEqualTo(6);
        await Assert.That(leaf.Children).IsEmpty();
        await Assert.That(start.Children[1].Title).IsEqualTo("Back");
        await Assert.That(start.Children[2].Title).IsEqualTo("Peer");
        await Assert.That(tree.Roots[1].Title).IsEqualTo("Next");
        await Assert.That(tree.Roots[2].Title).IsEqualTo("End");
        await Assert.That(tree.Headings.Count).IsEqualTo(7);
        await Assert.That(tree.Headings[2]).IsSameReferenceAs(leaf);
        await Assert.That(tree.Headings[3]).IsSameReferenceAs(start.Children[1]);
    }

    /// <summary>
    /// The Markdown body contains two setext headings and examples of heading syntax in code.
    /// </summary>
    [Test]
    public async Task GetPageTree_ParsesSetextAndIgnoresFrontmatterAndCode()
    {
        ObsidianText text = new("""
            ---
            title: Example
            # YAML comment
            ---
            Guide
            =====

            ```markdown
            # Fenced
            ```

                # Indented

            Details
            -------
            """);

        PageHeading root = await Assert.That(text.GetPageTree().Roots).HasSingleItem();
        await Assert.That(root.Title).IsEqualTo("Guide");
        await Assert.That(root.Level).IsEqualTo(1);
        PageHeading child = await Assert.That(root.Children).HasSingleItem();
        await Assert.That(child.Title).IsEqualTo("Details");
        await Assert.That(child.Level).IsEqualTo(2);
    }

    /// <summary>
    /// Labels are plain text and IDs match the HTML, including duplicate and explicit IDs.
    /// </summary>
    [Test]
    public async Task GetPageTree_UsesPlainTextAndRenderedIds()
    {
        ObsidianText text = new("""
            # **Hello** [world](https://example.com)
            # Hello world
            # `API` &amp; tools {#CustomAnchor}
            """);

        PageTree tree = text.GetPageTree();
        string html = text.ToHtml();

        await Assert.That(tree.Roots.Count).IsEqualTo(3);
        await Assert.That(tree.Roots[0].Title).IsEqualTo("Hello world");
        await Assert.That(tree.Roots[0].DisplayTitle).IsEqualTo("**Hello** [world](https://example.com)");
        await Assert.That(tree.Roots[0].Id).IsEqualTo("hello-world");
        await Assert.That(tree.Roots[1].DisplayTitle).IsEqualTo("Hello world");
        await Assert.That(tree.Roots[1].Id).IsEqualTo("hello-world-1");
        await Assert.That(tree.Roots[2].Title).IsEqualTo("API & tools");
        await Assert.That(tree.Roots[2].DisplayTitle).IsEqualTo("`API` &amp; tools");
        await Assert.That(tree.Roots[2].Id).IsEqualTo("CustomAnchor");
        foreach (PageHeading heading in tree.Roots)
        {
            await Assert.That(html).Contains($"<h1 id=\"{heading.Id}\">");
        }
    }

    /// <summary>
    /// Inline Markdown is preserved independently of the heading and container syntax.
    /// </summary>
    [Test]
    [Arguments("### _Hello_ **world** ###", "_Hello_ **world**")]
    [Arguments("> ## Escaped \\*text\\* and $x^2$", "Escaped \\*text\\* and $x^2$")]
    [Arguments("## Topic #guide", "Topic #guide")]
    [Arguments("> First\n> *second*\n> ---", "First\n*second*")]
    [Arguments("> #guide\n> Math $x$\n> ---", "#guide\nMath $x$")]
    public async Task GetPageTree_DisplayTitlePreservesInlineMarkdown(string markdown, string expected)
    {
        ObsidianText text = new(markdown);
        PageHeading heading = await Assert.That(text.GetPageTree().Roots).HasSingleItem();
        await Assert.That(heading.DisplayTitle).IsEqualTo(expected);
    }

    /// <summary>
    /// Tag and math inlines survive reconstruction when the source text is unavailable.
    /// </summary>
    [Test]
    public async Task FromDocument_DisplayTitleIncludesExtensionSyntax()
    {
        MarkdownDocument document = Markdown.Parse("## *See* #guide and $x^2$", new ObsidianPipelineBuilder().Build());
        PageHeading heading = await Assert.That(PageTree.FromDocument(document).Roots).HasSingleItem();
        await Assert.That(heading.DisplayTitle).IsEqualTo("*See* #guide and $x^2$");
    }

    /// <summary>
    /// Documents without headings yield an empty tree.
    /// </summary>
    [Test]
    [Arguments("")]
    [Arguments("A paragraph with a #tag and `# inline code`.")]
    public async Task GetPageTree_NoHeadings_ReturnsEmptyTree(string markdown)
    {
        ObsidianText text = new(markdown);
        PageTree tree = text.GetPageTree();
        await Assert.That(tree.Roots).IsEmpty();
        await Assert.That(tree.Headings).IsEmpty();
    }

    /// <summary>
    /// A zero-initialized text value has an empty body.
    /// </summary>
    [Test]
    public async Task GetPageTree_DefaultText_ReturnsEmptyTree()
    {
        ObsidianText text = default;
        await Assert.That(text.GetPageTree().Roots).IsEmpty();
        await Assert.That(text.ToHtml(out PageTree tree)).IsEmpty();
        await Assert.That(tree.Headings).IsEmpty();
    }

    /// <summary>
    /// Multiline headings form one label, and empty headings retain their generated target.
    /// </summary>
    [Test]
    public async Task GetPageTree_PreservesMultilineAndEmptyHeadings()
    {
        ObsidianText text = new("First\r\n*second*\r\n===\r\n\r\n##");
        string html = text.ToHtml(out PageTree tree);

        PageHeading root = await Assert.That(tree.Roots).HasSingleItem();
        await Assert.That(root.Title).IsEqualTo("First second");
        await Assert.That(root.DisplayTitle).IsEqualTo("First\r\n*second*");
        PageHeading child = await Assert.That(root.Children).HasSingleItem();
        await Assert.That(child.Title).IsEmpty();
        await Assert.That(child.DisplayTitle).IsEmpty();
        await Assert.That(html).Contains($"<h2 id=\"{child.Id}\"></h2>");
    }

    /// <summary>
    /// A converter without automatic identifiers produces headings without link targets.
    /// </summary>
    [Test]
    public async Task ToHtml_WithPageTree_UsesCustomPipelineOnce()
    {
        int parses = 0;
        MarkdownPipelineBuilder builder = new();
        builder.DocumentProcessed += _ => parses++;
        ObsidianHtmlConverter converter = new(builder.Build());
        ObsidianText text = new("# Title");

        string html = text.ToHtml(out PageTree tree, converter);

        await Assert.That(parses).IsEqualTo(1);
        await Assert.That(html).IsEqualTo("<h1>Title</h1>\n");
        PageHeading heading = await Assert.That(tree.Roots).HasSingleItem();
        await Assert.That(heading.Id).IsNull();
        await Assert.That(text.GetPageTree(converter).Roots[0].Id).IsNull();
    }

    /// <summary>
    /// A note's vault provides the context for resolving wikilinks in heading titles.
    /// </summary>
    [Test]
    public async Task GetPageTree_UsesVaultContextForWikilinksAndTags()
    {
        InMemoryVault vault = new("Outline");
        await vault.WriteNoteAsync("Details.md", Stream.Null);
        IVaultNote note = await vault.WriteNoteAsync("Guide.md", "# See #guide and [[Details|Setup]]"u8.ToArray());
        ObsidianText text = await note.ReadDocumentAsync(TestContext.Current!.Execution.CancellationToken);

        string html = text.ToHtml(out PageTree tree);

        PageHeading heading = await Assert.That(tree.Roots).HasSingleItem();
        await Assert.That(heading.Title).IsEqualTo("See guide and Setup");
        await Assert.That(heading.DisplayTitle).IsEqualTo("See #guide and [[Details|Setup]]");
        await Assert.That(text.GetPageTree().Roots[0].Title).IsEqualTo(heading.Title);
        await Assert.That(html).Contains($"<h1 id=\"{heading.Id}\">");
        await Assert.That(html).IsEqualTo(text.ToHtml());
    }

    /// <summary>
    /// Consumers with a parsed document can supply their own title extraction.
    /// </summary>
    [Test]
    public async Task FromDocument_UsesCustomTitlesAndPreservesContainerHeadings()
    {
        MarkdownDocument document = Markdown.Parse("# **First**\n\n> ### Nested");
        PageTree tree = PageTree.FromDocument(document, block => $"Level {block.Level}");

        PageHeading root = await Assert.That(tree.Roots).HasSingleItem();
        await Assert.That(root.Title).IsEqualTo("Level 1");
        await Assert.That(root.DisplayTitle).IsEqualTo("**First**");
        PageHeading child = await Assert.That(root.Children).HasSingleItem();
        await Assert.That(child.Title).IsEqualTo("Level 3");
        await Assert.That(child.DisplayTitle).IsEqualTo("Nested");
    }
}
