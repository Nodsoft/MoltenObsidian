using System.Text;
using System.Text.Json.Serialization;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Mathematics;
using Markdig.Renderers.Html;
using Markdig.Renderers.Normalize;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Nodsoft.MoltenObsidian.Infrastructure.Markdown.Tags;

namespace Nodsoft.MoltenObsidian;

/// <summary>
/// A read-only outline of a Markdown document. Each heading belongs to the nearest
/// preceding heading with a smaller level, or is a root if there is none.
/// </summary>
/// <seealso cref="ObsidianText.GetPageTree"/>
[PublicAPI]
public sealed class PageTree
{
	private PageTree(List<PageHeading> roots, List<PageHeading> headings)
	{
		Roots = roots.AsReadOnly();
		Headings = headings.AsReadOnly();
	}

	// Only the hierarchy is serialized. Rebuild the flat view using the same heading instances.
	[JsonConstructor]
	private PageTree(IReadOnlyList<PageHeading> roots)
	{
		Roots = roots.ToList().AsReadOnly();
		List<PageHeading> headings = [];
		AppendHeadings(Roots);
		Headings = headings.AsReadOnly();

		void AppendHeadings(IReadOnlyList<PageHeading> items)
		{
			foreach (PageHeading item in items)
			{
				headings.Add(item);
				AppendHeadings(item.Children);
			}
		}
	}

	/// <summary>
	/// The top-level headings in document order. These can have different levels.
	/// </summary>
	public IReadOnlyList<PageHeading> Roots { get; }

	/// <summary>
	/// All headings in document order, including descendants.
	/// </summary>
	[JsonIgnore]
	public IReadOnlyList<PageHeading> Headings { get; }

	/// <summary>
	/// Builds an outline from an already parsed document, using the IDs assigned by its Markdown pipeline.
	/// </summary>
	/// <param name="document">The parsed Markdown document.</param>
	/// <param name="getTitle">An optional plain-text title selector for custom inline syntax.</param>
	/// <param name="source">The original Markdown used to parse <paramref name="document"/>. If omitted,
	/// Markdig normalizes the inline content for <see cref="PageHeading.DisplayTitle"/>.</param>
	public static PageTree FromDocument(MarkdownDocument document, Func<HeadingBlock, string>? getTitle = null, string? source = null)
	{
		ArgumentNullException.ThrowIfNull(document);

		List<PageHeading> roots = [];
		List<PageHeading> headings = [];
		Stack<PageHeading> ancestors = new();
		StringBuilder? buffer = null;
		NormalizeRenderer? renderer = null;

		foreach (HeadingBlock block in document.Descendants<HeadingBlock>())
		{
			string title = getTitle is null ? GetTitle(block.Inline, ref buffer) : getTitle(block);
			string displayTitle = GetDisplayTitle(block, title, source, ref renderer);
			PageHeading heading = new(block.Level, title, displayTitle, block.TryGetAttributes()?.Id);
			headings.Add(heading);

			// Close siblings and deeper branches without inventing nodes for skipped levels.
			while (ancestors.TryPeek(out PageHeading? previous) && previous.Level >= heading.Level)
			{
				ancestors.Pop();
			}

			if (ancestors.TryPeek(out PageHeading? parent))
			{
				parent.AddChild(heading);
			}
			else
			{
				roots.Add(heading);
			}

			ancestors.Push(heading);
		}

		return new(roots, headings);
	}

	private static string GetDisplayTitle(HeadingBlock block, string title, string? source, ref NormalizeRenderer? renderer)
	{
		if (block.Inline is not { FirstChild: not null } inlines)
		{
			return string.Empty;
		}

		SourceSpan span = inlines.Span;
		if (source is not null && span.Start >= 0 && span.End < source.Length && span.Length > 0)
		{
			ReadOnlySpan<char> markdown = source.AsSpan(span.Start, span.Length);
			// A multiline heading inside a quote or list can include container markers between lines.
			if (block.Parent is MarkdownDocument || !markdown.ContainsAny('\r', '\n'))
			{
				return markdown.SequenceEqual(title) ? title : markdown.ToString();
			}
		}

		renderer ??= new NormalizeRenderer(new StringWriter())
		{
			ObjectRenderers = { new HeadingInlineRenderer() }
		};
		StringWriter writer = (StringWriter)renderer.Writer;
		writer.GetStringBuilder().Clear();
		renderer.WriteLeafInline(block);
		return writer.ToString();
	}

	// Markdig's normalizer skips these extension nodes when the original Markdown is unavailable.
	private sealed class HeadingInlineRenderer : NormalizeObjectRenderer<Inline>
	{
		protected override void Write(NormalizeRenderer renderer, Inline obj)
		{
			switch (obj)
			{
				case Tag tag:
					renderer.Write('#').Write(tag.Name);
					break;
				case MathInline math:
					string delimiter = new(math.Delimiter, math.DelimiterCount);
					renderer.Write(delimiter).Write(math.Content).Write(delimiter);
					break;
				case AbbreviationInline abbreviation:
					renderer.Write(abbreviation.Abbreviation.Label);
					break;
				case ContainerInline container:
					renderer.WriteChildren(container);
					break;
			}
		}
	}

	private static string GetTitle(ContainerInline? inlines, ref StringBuilder? buffer)
	{
		if (inlines?.FirstChild is null)
		{
			return string.Empty;
		}

		if (inlines.FirstChild is LiteralInline { NextSibling: null } literal)
		{
			return literal.Content.ToString();
		}

		// Links (including resolved wikilinks) and emphasis carry their text in child inlines.
		buffer ??= new();
		buffer.Clear();
		foreach (Inline inline in inlines.Descendants<Inline>())
		{
			ReadOnlySpan<char> content = inline switch
			{
				LiteralInline text => text.Content.AsSpan(),
				CodeInline code => code.ContentSpan,
				HtmlEntityInline entity => entity.Transcoded.AsSpan(),
				AutolinkInline link => link.Url,
				MathInline math => math.Content.AsSpan(),
				AbbreviationInline abbreviation => abbreviation.Abbreviation.Label,
				Tag tag => tag.Name,
				LineBreakInline => " ",
				_ => default
			};
			buffer.Append(content);
		}

		return buffer.ToString();
	}
}
