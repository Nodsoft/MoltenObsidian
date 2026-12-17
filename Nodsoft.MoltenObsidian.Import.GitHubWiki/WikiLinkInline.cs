using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Syntax.Inlines;

namespace Nodsoft.MoltenObsidian.Import.GitHubWiki;

internal sealed class WikiLinkInline(string page, string? label) : LinkInline
{
    public string Display { get; } = label ?? page;
    public string? AlternateTarget { get; } = label;
}

// Prefer [[page|display]] but preserve the second field for wikis using [[display|page]].
// Parsing inline keeps examples in code spans and fenced blocks untouched.
internal sealed class WikiLinkInlineParser : InlineParser
{
    public WikiLinkInlineParser() => OpeningCharacters = ['['];

    public override bool Match(InlineProcessor processor, scoped ref StringSlice slice)
    {
        if (slice.PeekChar() != '[')
        {
            return false;
        }

        ReadOnlySpan<char> content = slice.AsSpan()[2..];
        int end = content.IndexOfAny("[]\r\n");
        if (end <= 0 || !content[end..].StartsWith("]]"))
        {
            return false;
        }

        content = content[..end];
        int separator = content.IndexOf('|');
        ReadOnlySpan<char> target = (separator < 0 ? content : content[..separator]).Trim();
        if (target.IsEmpty)
        {
            return false;
        }

        string page = target.ToString();
        string? label = separator < 0 ? null : content[(separator + 1)..].Trim().ToString();
        if (label is "" || label?.Contains('|') == true)
        {
            return false;
        }

        int length = end + 4;
        
        WikiLinkInline link = new(page, label)
        {
            Url = page,
            IsClosed = true,
            Span = new(
                processor.GetSourcePosition(slice.Start, out int line, out int column),
                processor.GetSourcePosition(slice.Start + length - 1)
            ),
            Line = line,
            Column = column
        };
        
        link.AppendChild(new LiteralInline(link.Display));
        processor.Inline = link;
        slice.Start += length;
        return true;
    }
}
