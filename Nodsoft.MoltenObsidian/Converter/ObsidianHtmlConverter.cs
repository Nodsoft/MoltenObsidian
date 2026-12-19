using Markdig;
using Markdig.Syntax;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Converter;

/// <summary>
/// Provides conversion between Obsidian-flavoured Markdown and HTML.
/// </summary>
public sealed class ObsidianHtmlConverter
{
	/// <summary>
	/// Singleton instance of <see cref="ObsidianHtmlConverter"/>,
	/// with default settings mimicking Obsidian's behaviour as closely as possible.
	/// </summary>
	public static ObsidianHtmlConverter Default { get; } = new(new ObsidianPipelineBuilder(true).Build());
	
	private readonly MarkdownPipeline _pipeline;

	/// <summary>
	/// Initializes a new instance of the <see cref="ObsidianHtmlConverter"/> class.
	/// </summary>
	public ObsidianHtmlConverter(MarkdownPipeline pipeline)
	{
		_pipeline = pipeline;
	}

	/// <summary>
	/// Converts Obsidian-flavoured Markdown to HTML.
	/// </summary>
	/// <param name="markdown">The Markdown to convert.</param>
	/// <returns>The converted Markdown, in HTML format.</returns>
	// ReSharper disable once RedundantNameQualifier
	public string Convert(string markdown) => Markdown.ToHtml(markdown, _pipeline);
	
	/// <summary>
	/// Converts Obsidian-flavoured Markdown to HTML.
	/// </summary>
	/// <param name="markdown">The Markdown to convert.</param>
	/// <param name="currentFile">The current file whose contents are being converted.</param>
	public string Convert(string markdown, IVaultNote currentFile)
		=> Markdown.ToHtml(markdown, _pipeline, CreateContext(currentFile));

	internal MarkdownDocument Parse(string markdown, IVaultNote? currentFile)
		=> Markdown.Parse(markdown, _pipeline, CreateContext(currentFile));

	internal string Convert(MarkdownDocument document) => document.ToHtml(_pipeline);

	private static MarkdownParserContext? CreateContext(IVaultNote? currentFile) => currentFile is null
		? null
		: new() { Properties = { { "currentFile", currentFile } } };
}
