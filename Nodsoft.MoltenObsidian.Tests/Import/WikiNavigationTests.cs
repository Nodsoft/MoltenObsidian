using Markdig;
using Markdig.Syntax;
using Nodsoft.MoltenObsidian.Import.GitHubWiki;

namespace Nodsoft.MoltenObsidian.Tests.Import;

/// <summary>Verifies navigation inferred from GitHub Wiki Markdown.</summary>
public sealed class WikiNavigationTests
{
    /// <summary>Both plain labels and linked parents group their descendants.</summary>
    [Test]
    public async Task NestedLists_PreserveLabelsAndIgnoreUnlinkedLeaves()
    {
        var entries = WikiNavigation.Parse("""
            - **Setup** &amp; use
              - [**Quick** start](Getting-Started "Page title") and more
                - [[Step 1|First step]]
                - `[[Example]]`
              - ![Icon](icon.png) [Advanced][ref]
              - Unlinked
            - [[Home]]

            [ref]: ./Advanced.md
            """).ToArray();

        await Assert.That(entries.Select(e => e.Target)).IsEquivalentTo(["Getting-Started", "Step 1", "./Advanced.md", "Home"]);
        await Assert.That(entries[0].ChildFolder).IsEqualTo("Quick start");
        await Assert.That(entries[0].Folders).IsEquivalentTo(["Setup & use"]);
        await Assert.That(string.Join('/', entries[1].Folders)).IsEqualTo("Setup & use/Quick start");
        await Assert.That(entries[1].AlternateTarget).IsEqualTo("First step");
        await Assert.That(entries[2].Folders).IsEquivalentTo(["Setup & use"]);
        await Assert.That(entries[3].Folders).IsEmpty();
        await Assert.That(entries[3].AlternateTarget).IsNull();
    }

    /// <summary>Headings group lists until another heading at the same or a higher level.</summary>
    [Test]
    public async Task Headings_CreateSectionsForUnorderedLists()
    {
        var entries = WikiNavigation.Parse("""
            # Guides
            ### *Platform*
            * [[Windows|Windows setup]]
              * [Install](Install)
            ## Other
            + [FAQ](FAQ)
            # More
            - [Help](Help)

            1. [Ordered](Ordered)

            [Outside list](Outside)
            """).ToArray();

        await Assert.That(entries.Length).IsEqualTo(4);
        await Assert.That(entries[0].ChildFolder).IsEqualTo("Windows setup");
        await Assert.That(string.Join('/', entries[1].Folders)).IsEqualTo("Guides/Platform/Windows setup");
        await Assert.That(string.Join('/', entries[2].Folders)).IsEqualTo("Guides/Other");
        await Assert.That(string.Join('/', entries[3].Folders)).IsEqualTo("More");
    }

    /// <summary>Precise source spans allow the importer to rewrite only actual wiki links.</summary>
    [Test]
    public async Task WikiLinks_RespectMarkdownBoundariesAndSourceLocations()
    {
        const string markdown = """
            ---
            title: [[YAML]]
            ---
            `[[Code]]` and \[[Escaped]] and [[Unclosed

            ```
            [[Fenced]]
            ```

            - First line
              next [[ Page#part | See more ]] [[End]]
            """;
        var links = Markdown.Parse(markdown, WikiNavigation.Pipeline).Descendants<WikiLinkInline>().ToArray();

        await Assert.That(links.Length).IsEqualTo(2);
        await Assert.That(links[0].Url).IsEqualTo("Page#part");
        await Assert.That(links[0].Display).IsEqualTo("See more");
        await Assert.That(links[1].Display).IsEqualTo("End");
        await Assert.That(markdown[links[0].Span.Start..(links[0].Span.End + 1)]).IsEqualTo("[[ Page#part | See more ]]");
        await Assert.That(markdown[links[1].Span.Start..(links[1].Span.End + 1)]).IsEqualTo("[[End]]");
    }
}
