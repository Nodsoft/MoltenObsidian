using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Nodsoft.MoltenObsidian.Blazor.Helpers;

/// <summary>Renders inline formatting suitable for use inside a navigation link.</summary>
internal static class PageHeadingLabel
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .Build();

    public static RenderFragment Format(PageHeading heading)
    {
        // Standalone Markdown lacks vault and reference definitions. Only keep formatting
        // for bracketed labels if the visible text still matches the resolved heading.
        string markdown = heading.DisplayTitle;
        if (Markdown.Parse(markdown, Pipeline) is not [ParagraphBlock { Inline: { } content }]
            || (markdown.Contains('[') && string.Concat(content.Descendants<LeafInline>().Select(GetText)) != heading.Title))
        {
            return builder => builder.AddContent(0, heading.Title);
        }

        return builder => WriteInlines(builder, content);
    }

    private static string? GetText(LeafInline inline) => inline switch
    {
        LiteralInline text => text.Content.ToString(),
        CodeInline code => code.Content,
        HtmlEntityInline entity => entity.Transcoded.ToString(),
        AutolinkInline link => link.Url,
        LineBreakInline => " ",
        _ => null
    };

    private static void WriteInlines(RenderTreeBuilder builder, ContainerInline content)
    {
        foreach (Inline inline in content)
        {
            switch (inline)
            {
                case CodeInline code:
                    builder.OpenElement(1, "code");
                    builder.AddContent(2, code.Content);
                    builder.CloseElement();
                    break;
                case EmphasisInline emphasis:
                    builder.OpenElement(3, emphasis.DelimiterChar switch
                    {
                        '~' => emphasis.DelimiterCount == 2 ? "del" : "sub",
                        '^' => "sup",
                        '+' => "ins",
                        '=' => "mark",
                        _ => emphasis.DelimiterCount == 2 ? "strong" : "em"
                    });
                    WriteInlines(builder, emphasis);
                    builder.CloseElement();
                    break;
                case ContainerInline nested:
                    // Keep the text of links and images without nesting interactive elements.
                    builder.OpenRegion(4);
                    WriteInlines(builder, nested);
                    builder.CloseRegion();
                    break;
                case LeafInline leaf:
                    builder.AddContent(5, GetText(leaf));
                    break;
            }
        }
    }
}
