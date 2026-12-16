using Bunit;
using Markdig;
using Microsoft.AspNetCore.Components;
using Nodsoft.MoltenObsidian.Converter;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Blazor.Tests.Components;

/// <summary>
/// Tests the structure and link targets of <see cref="ObsidianPageNavigation"/>.
/// </summary>
public sealed class ObsidianPageNavigationTests : IDisposable
{
	private readonly BunitContext _ctx = new();

	/// <inheritdoc/>
	public void Dispose() => _ctx.Dispose();

	private IRenderedComponent<ObsidianPageNavigation> Render(PageTree? tree)
		=> _ctx.Render<ObsidianPageNavigation>(p => p.Add(c => c.Tree, tree));

	/// <summary>
	/// Each list follows the parsed hierarchy, even when the heading levels skip numbers.
	/// </summary>
	[Test]
	public async Task Render_NestedHeadings_PreservesHierarchyAndOrder()
	{
		ObsidianText text = new("""
			## Guide
			#### Setup
			###### Details
			### Setup
			## More {#CustomAnchor}
			""");

		var cut = Render(text.GetPageTree());

		cut.Find("nav[aria-label='On this page'] > ul > li > ul > li > ul > li > a[href$='#details']");
		await Assert.That(cut.FindAll("nav > ul > li").Count).IsEqualTo(2);
		await Assert.That(cut.FindAll("nav > ul > li:first-child > ul > li").Count).IsEqualTo(2);
		var links = cut.FindAll("nav a");
		await Assert.That(links.Count).IsEqualTo(5);
		await Assert.That(links[0].TextContent).IsEqualTo("Guide");
		await Assert.That(links[1].GetAttribute("href")).EndsWith("#setup");
		await Assert.That(links[3].GetAttribute("href")).EndsWith("#setup-1");
		await Assert.That(links[4].GetAttribute("href")).EndsWith("#CustomAnchor");
	}

	/// <summary>
	/// A heading link replaces just the fragment when the app base differs from the note URL.
	/// </summary>
	[Test]
	public async Task Render_NestedNote_PreservesPathAndQuery()
	{
		NavigationManager navigation = _ctx.Services.GetRequiredService<NavigationManager>();
		const string path = "vault/Notes/My%20Page?mode=read&search=a%23b";
		navigation.NavigateTo(path + "#previous");

		var cut = Render(new ObsidianText("# New section").GetPageTree());

		string href = cut.Find("nav a").GetAttribute("href")!;
		await Assert.That(navigation.ToAbsoluteUri(href).AbsoluteUri)
			.IsEqualTo(navigation.ToAbsoluteUri(path + "#new-section").AbsoluteUri);
	}

	/// <summary>
	/// No landmark is rendered while loading or when the note has no headings.
	/// </summary>
	[Test]
	public async Task Render_ChangingTree_ReplacesOrRemovesNavigation()
	{
		var cut = Render(null);
		await Assert.That(cut.Markup.Trim()).IsEmpty();

		cut.Render(p => p.Add(c => c.Tree, new ObsidianText("# Before").GetPageTree()));
		cut.Find("a[href$='#before']");

		cut.Render(p => p.Add(c => c.Tree, new ObsidianText("# After").GetPageTree()));
		await Assert.That(cut.FindAll("a").Count).IsEqualTo(1);
		cut.Find("a[href$='#after']");

		cut.Render(p => p.Add(c => c.Tree, new ObsidianText("No headings").GetPageTree()));
		await Assert.That(cut.Markup.Trim()).IsEmpty();
	}

	/// <summary>
	/// A pipeline without heading identifiers produces labels without broken links.
	/// </summary>
	[Test]
	public async Task Render_HeadingsWithoutIds_RendersNestedLabels()
	{
		ObsidianHtmlConverter converter = new(new MarkdownPipelineBuilder().Build());
		ObsidianText text = new("# Introduction\n## Overview");

		var cut = Render(text.GetPageTree(converter));

		await Assert.That(cut.FindAll("a")).IsEmpty();
		await Assert.That(cut.Find("nav > ul > li > span").TextContent).IsEqualTo("Introduction");
		await Assert.That(cut.Find("li > ul > li > span").TextContent).IsEqualTo("Overview");
	}

	/// <summary>Inline formatting is preserved without introducing extra links, images or raw HTML.</summary>
	[Test]
	public async Task Render_FormattedHeading_ProducesOneSafeLink()
	{
		ObsidianText text = new("""
			# **Read** [*more*](https://example.com) in `a<b` &amp; ![tips](photo.jpg) <img src=x>
			""");

		var cut = Render(text.GetPageTree());

		var link = await Assert.That(cut.FindAll("a")).HasSingleItem();
		await Assert.That(link.QuerySelector("strong")?.TextContent).IsEqualTo("Read");
		await Assert.That(link.QuerySelector("em")?.TextContent).IsEqualTo("more");
		await Assert.That(link.QuerySelector("code")?.TextContent).IsEqualTo("a<b");
		await Assert.That(link.TextContent.Trim()).IsEqualTo("Read more in a<b & tips");
		await Assert.That(cut.FindAll("img, p")).IsEmpty();
	}

	/// <summary>Tags and math use the text resolved by the note's Markdown pipeline.</summary>
	[Test]
	[Arguments("Topic #guide", "Topic guide")]
	[Arguments("Formula $x^2$", "Formula x^2")]
	public async Task Render_UnsupportedInlineSyntax_UsesResolvedTitle(string heading, string expected)
	{
		ObsidianText text = new($"# {heading}");

		var cut = Render(text.GetPageTree());

		await Assert.That(cut.Find("nav a").TextContent).IsEqualTo(expected);
	}

	/// <summary>Reference definitions in the note determine which brackets belong in the label.</summary>
	[Test]
	[Arguments("Read [guide]", "Read guide")]
	[Arguments("Read [guide][]", "Read guide")]
	[Arguments("Read [more][guide]", "Read more")]
	[Arguments("Read [draft] and [guide]", "Read [draft] and guide")]
	public async Task Render_ReferenceLink_UsesResolvedTitle(string heading, string expected)
	{
		ObsidianText text = new($"# {heading}\n\n[guide]: https://example.com");

		var cut = Render(text.GetPageTree());

		var link = await Assert.That(cut.FindAll("nav a")).HasSingleItem();
		await Assert.That(link.TextContent).IsEqualTo(expected);
	}

	/// <summary>Literal brackets do not prevent inline formatting.</summary>
	[Test]
	public async Task Render_UndefinedReference_PreservesBracketsAndEmphasis()
	{
		ObsidianText text = new("# **Read** [draft]");

		var cut = Render(text.GetPageTree());

		await Assert.That(cut.Find("nav a").TextContent).IsEqualTo("Read [draft]");
		await Assert.That(cut.Find("nav a strong").TextContent).IsEqualTo("Read");
	}

	/// <summary>A note's display alias remains the label for its own fragment link.</summary>
	[Test]
	public async Task Render_VaultLink_UsesResolvedAlias()
	{
		InMemoryVault vault = new("Guide");
		await vault.WriteNoteAsync("Setup.md", Stream.Null);
		var note = await vault.WriteNoteAsync("Index.md", "# See [[Setup|Installation]]"u8.ToArray());
		ObsidianText text = await note.ReadDocumentAsync(TUnit.Core.TestContext.Current!.Execution.CancellationToken);
		string html = text.ToHtml(out PageTree tree);

		var cut = Render(tree);

		var link = await Assert.That(cut.FindAll("a")).HasSingleItem();
		await Assert.That(link.TextContent).IsEqualTo("See Installation");
		await Assert.That(html).Contains($"<h1 id=\"{new Uri(link.GetAttribute("href")!).Fragment[1..]}\">");
	}

	/// <summary>Fragment changes update the current location without replacing the tree.</summary>
	[Test]
	public async Task Render_FragmentChanges_MovesCurrentLocation()
	{
		var navigation = _ctx.Services.GetRequiredService<NavigationManager>();
		navigation.NavigateTo("notes/guide#first");
		var cut = Render(new ObsidianText("# First\n## Second").GetPageTree());
		await Assert.That(cut.Find("a[aria-current='location']").TextContent).IsEqualTo("First");

		await cut.InvokeAsync(() => navigation.NavigateTo("notes/guide#second"));

		var current = await Assert.That(cut.FindAll("a[aria-current='location']")).HasSingleItem();
		await Assert.That(current.TextContent).IsEqualTo("Second");
	}

	/// <summary>Empty headings never create nameless links or hide useful descendants.</summary>
	[Test]
	public async Task Render_BlankHeading_ShowsItsChildren()
	{
		var cut = Render(new ObsidianText("#\n## Child").GetPageTree());
		await Assert.That(cut.Find("nav > ul > li > a").TextContent).IsEqualTo("Child");
		await Assert.That(cut.FindAll("a").Count).IsEqualTo(1);

		cut.Render(p => p.Add(c => c.Tree, new ObsidianText("#").GetPageTree()));
		await Assert.That(cut.Markup.Trim()).IsEmpty();
	}

	/// <summary>The host can localize the landmark, style it and supply its own inline content.</summary>
	[Test]
	public async Task Render_CustomLabelAndTemplate_AppliesToAllLevels()
	{
		var cut = _ctx.Render<ObsidianPageNavigation>(p => p
			.Add(c => c.Tree, new ObsidianText("# Start\n## Details").GetPageTree())
			.Add(c => c.Label, "Contents")
			.Add(c => c.AdditionalAttributes, new Dictionary<string, object> { ["class"] = "sidebar" })
			.Add(c => c.HeadingTemplate, heading => builder => builder.AddContent(0, $"{heading.Level}. {heading.Title}")));

		cut.Find("nav.sidebar[aria-label='Contents']");
		var links = cut.FindAll("a");
		await Assert.That(links[0].TextContent).IsEqualTo("1. Start");
		await Assert.That(links[1].TextContent).IsEqualTo("2. Details");
	}
}
