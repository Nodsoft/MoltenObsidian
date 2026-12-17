using Markdig;
using Markdig.Parsers.Inlines;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Nodsoft.MoltenObsidian.Import.GitHubWiki;

internal sealed record WikiNavigationEntry(
    string Target,
    IReadOnlyList<string> Folders,
    string? ChildFolder = null,
    string? AlternateTarget = null
);

internal static class WikiNavigation
{
    internal static MarkdownPipeline Pipeline { get; } = CreatePipeline();

    private static MarkdownPipeline CreatePipeline()
    {
        MarkdownPipelineBuilder builder = new MarkdownPipelineBuilder().UsePreciseSourceLocation().UseYamlFrontMatter()
            .UsePipeTables(new() { UseGfmRules = true });
        
        builder.InlineParsers.InsertBefore<LinkInlineParser>(new WikiLinkInlineParser());
        return builder.Build();
    }

    public static IEnumerable<WikiNavigationEntry> Parse(string markdown)
    {
        List<(int Level, string Name)> sections = [];
        foreach (Block block in Markdown.Parse(markdown, Pipeline))
        {
            if (block is HeadingBlock heading)
            {
                sections.RemoveAll(s => s.Level >= heading.Level);
                string name = Text(heading.Inline);
                if (name.Length > 0)
                {
                    sections.Add((heading.Level, name));
                }
            }
            else if (block is ListBlock { IsOrdered: false } list)
            {
                foreach (WikiNavigationEntry entry in ReadList(list, [.. sections.Select(s => s.Name)]))
                {
                    yield return entry;
                }
            }
        }
    }

    private static IEnumerable<WikiNavigationEntry> ReadList(ListBlock list, IReadOnlyList<string> folders)
    {
        foreach (ListItemBlock item in list.OfType<ListItemBlock>())
        {
            // Only inspect the item's own label. Links in sublists belong to their children.
            ContainerInline? label = item.OfType<ParagraphBlock>().FirstOrDefault()?.Inline;
            LinkInline? link = label?.FindDescendants<LinkInline>().FirstOrDefault(l => !l.IsImage);
            ListBlock[] children = [.. item.OfType<ListBlock>().Where(l => !l.IsOrdered)];
            string? name = children.Length > 0 && Text(link ?? label) is { Length: > 0 } text ? text : null;
            
            if (link?.Url is { Length: > 0 } target)
            {
                yield return new(target, folders, name, (link as WikiLinkInline)?.AlternateTarget);
            }

            foreach (ListBlock nested in children)
            {
                foreach (WikiNavigationEntry entry in ReadList(nested, name is null ? folders : [.. folders, name]))
                {
                    yield return entry;
                }
            }
        }
    }

    private static string Text(ContainerInline? label) 
        => label is null 
            ? "" 
            : string.Concat(label.FindDescendants<Inline>().Select(inline => inline switch
            {
                LiteralInline literal => literal.Content.ToString(),
                CodeInline code => code.Content,
                HtmlEntityInline entity => entity.Transcoded.ToString(),
                _ => ""
            })).Trim();
}
