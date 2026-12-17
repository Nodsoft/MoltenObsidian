using Markdig.Helpers;
using Markdig.Parsers;

namespace Nodsoft.MoltenObsidian.Infrastructure.Markdown.Tags;

/// <summary>
/// Provides parsing for Obsidian Tags for Markdig.
/// </summary>
public class ObsidianTagsParser : InlineParser
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ObsidianTagsParser"/> class.
    /// </summary>
    public ObsidianTagsParser()
    {
        OpeningCharacters = ['#'];
    }

    /// <inheritdoc />
    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        // Seek to the first hash character
        if (slice.CurrentChar is not '#' || !slice.PeekChar(-1).IsWhiteSpaceOrZero() || slice.PeekChar() is '#')
        {
            return false;
        }

        // Grab the remainder of the slice, and check if it matches the tag pattern.
        
        // Set the end position to the next blank space, forbidden character, or end of the slice.
        // Allowed chars: a-z, A-Z, 0-9, _, /, -
        
        // ReSharper disable once StringLiteralTypo
        const string allowedChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_/-";
        const string disallowedStandaloneChars = "0123456789";
        
        int endPos = slice.Start;
        
        while (endPos < slice.Text.Length 
               && slice[endPos] is var currentChar && !currentChar.IsWhiteSpaceOrZero() 
               && (allowedChars.Contains(currentChar) || endPos == slice.Start && currentChar is '#'))
        {
            endPos++;
        }

        if (slice.Text[slice.Start..endPos] is not ['#', .. [_, ..] match])
        {
            return false;
        }
        
        // Disallow full-numeric tags
        if (match.All(disallowedStandaloneChars.Contains))
        {
            return false;
        }
        
        // Create a new tag inline, and add it to the processor.
        processor.Inline = new Tag(match)
        {
            Span = { Start = processor.GetSourcePosition(slice.Start), End = processor.GetSourcePosition(endPos - 1) }
        };

        slice.Start = endPos;
        return true;
    }
}
