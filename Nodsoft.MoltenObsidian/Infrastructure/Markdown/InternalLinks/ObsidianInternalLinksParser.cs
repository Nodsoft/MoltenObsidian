using System.Text.RegularExpressions;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Syntax.Inlines;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Infrastructure.Markdown.InternalLinks;

/// <summary>
/// Provides parsing for Obsidian internal links for Markdig.
/// </summary>
/// <seealso cref="InternalLink" />
public sealed partial class ObsidianInternalLinksParser : InlineParser
{
	/// <summary>
	/// Regex pattern with named variables for internal links.
	/// This pattern is based on the Obsidian internal link syntax, and supports links (and/or anchors), display titles, and tooltips.
	/// </summary>
	/// <example>
	///	The following are all valid internal links:
	/// [[mySecretNote]]
	/// [[my-other-note#over-there]]
	/// [[note_one|not note one]]
	/// [[note#section|display|tooltip]]
	/// </example>
	[GeneratedRegex(
		"""
		^\[\[(
			# link, and optional anchor
			(?<link>[^\|\#\]]+)?(\#(?<anchor>[^\|\]]+))?
			
			# display title (optional)
			(\|(?<title>[^|\]]+))?
			
			# tooltip (optional)
			(\|(?<tooltip>[^|\]]+))?
		)\]\]
		""", RegexOptions.Multiline | RegexOptions.ExplicitCapture | RegexOptions.Compiled | RegexOptions.IgnorePatternWhitespace | RegexOptions.NonBacktracking)]
	private static partial Regex InternalLinkRegex();
	
	/// <summary>
	/// Initializes a new instance of the <see cref="ObsidianInternalLinksParser"/> class.
	/// </summary>
	public ObsidianInternalLinksParser()
	{
		OpeningCharacters = ['['];
	}

	/// <inheritdoc />
	public override bool Match(InlineProcessor processor, scoped ref StringSlice slice)
	{
		// Seek to the first two opening brackets
		if (slice.CurrentChar is not '[' || slice.PeekChar() is not '['
		    || processor.Context?.Properties.GetValueOrDefault("currentFile") is not IVaultNote currentFile)
		{
			return false;
		}

		// Match the entire slice, including its last character, without copying the rest of the block.
		Match match = InternalLinkRegex().Match(slice.Text, slice.Start, slice.Length);

		if (!match.Success || match.Index != slice.Start)
		{
			return false;
		}


		InternalLink internalLink = new()
		{
			TargetNote = match.Groups["link"].Value,
			TargetSection = match.Groups["anchor"].Value,
			Display = match.Groups["title"].Value, 
			Tooltip = match.Groups["tooltip"].Value,

			Span =
			{
				Start = processor.GetSourcePosition(slice.Start, out int line, out int column),
				End = processor.GetSourcePosition(slice.Start + match.Length - 1, out _, out _)
			},
			Line = line,
			Column = column,
		};

		if (internalLink.ResolveVaultLink(currentFile) is not { } resolved)
		{
			return false;
		}

		internalLink.Url = internalLink switch
		{
			{ TargetNote: not (null or ""), TargetSectionLinkFragment: { } section and not "" } 
				when resolved.Path is [.. var path, '.', 'm', 'd']
				=> $"{path}#{section.ToLowerInvariant().Replace(' ', '-')}",
				
			{ TargetNote: not (null or "") } when resolved.Path is [.. var path, '.', 'm', 'd'] => path,
			{ TargetSection: not (null or "") } => $"{currentFile.Path}#{internalLink.TargetSectionLinkFragment}",
			_ => "#"
		};

		internalLink.Title = internalLink switch
		{
			{ Display: { } display and not "" } => display,
			{ TargetNote: { } note and not "", TargetSection: { } section and not "" } => $"{note.Split("/").Last()} > {section}",
			{ TargetNote: not (null or "") } => internalLink.TargetNote.Split("/").Last(),
			{ TargetSection: not (null or "") } => internalLink.TargetSection,
			_ => string.Empty
		};
			
		internalLink.AppendChild(new LiteralInline(internalLink.Title));
		processor.Inline = internalLink;
			
		// Adjust the slice to account for the matched text
		slice.Start += match.Length;
			
		return true;
	}
}
