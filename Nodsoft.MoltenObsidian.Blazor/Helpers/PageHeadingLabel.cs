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
        // Standalone Markdown has no vault or reference definitions. Keep the resolved label in those cases.
        string markdown = heading.DisplayTitle;
        if (markdown.Contains("[[", StringComparison.Ordinal) || markdown.Contains("][", StringComparison.Ordinal)
            || Markdown.Parse(markdown, Pipeline) is not [ParagraphBlock { Inline: { } content }])
        {
            return builder => builder.AddContent(0, heading.Title);
        }

        return builder => WriteInlines(builder, content);
    }

    private static void WriteInlines(RenderTreeBuilder builder, ContainerInline content)
    {
        foreach (Inline inline in content)
        {
            switch (inline)
            {
                case LiteralInline text:
                    builder.AddContent(0, text.Content.ToString());
                    break;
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
                case HtmlEntityInline entity:
                    builder.AddContent(5, entity.Transcoded.ToString());
                    break;
                case AutolinkInline link:
                    builder.AddContent(6, link.Url);
                    break;
                case LineBreakInline:
                    builder.AddContent(7, " ");
                    break;
            }
        }
    }
}
