
namespace Nodsoft.MoltenObsidian.Tests.Core;

/// <summary>
/// Provides tests for the <see cref="ObsidianText"/> struct.
/// </summary>
/// <seealso cref="ObsidianText"/>
public sealed class ObsidianTextTests
{
    private const string PlainText = "This is a plain text string.";

    private const string MarkdownText = 
        """
        # This is a Markdown header

        This is a Markdown paragraph.
        """;

    private const string MarkdownFrontmatterText = 
        """
        ---
        title: This is a title
        date: 2021-09-01
        ---
        
        """ + MarkdownText;

    /// <summary>
    /// Tests the HTML parsing of an <see cref="ObsidianText"/> from a plain text string.
    /// </summary>
    [Test]
    public async Task ToHtml_PlainText_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(PlainText);

        // Act
        string html = obsidianText.ToHtml();

        // Assert
        await Assert.That(html).IsEqualTo("<p>This is a plain text string.</p>\n");
    }
    
    /// <summary>
    /// Tests the HTML parsing of an <see cref="ObsidianText"/> from a Markdown string.
    /// </summary>
    [Test]
    public async Task ToHtml_Markdown_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(MarkdownText);

        // Act
        string html = obsidianText.ToHtml();

        // Assert
        await Assert.That(html).IsEqualTo("<h1 id=\"this-is-a-markdown-header\">This is a Markdown header</h1>\n" +
            "<p>This is a Markdown paragraph.</p>\n");
    }
    
    /// <summary>
    /// Tests the HTML parsing of an <see cref="ObsidianText"/> from a Markdown string with frontmatter.
    /// </summary>
    [Test]
    public async Task ToHtml_MarkdownWithFrontmatter_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(MarkdownFrontmatterText);

        // Act
        string html = obsidianText.ToHtml();

        // Assert
        await Assert.That(html).IsEqualTo("<h1 id=\"this-is-a-markdown-header\">This is a Markdown header</h1>\n" +
            "<p>This is a Markdown paragraph.</p>\n");
    }
    
    /// <summary>
    /// Tests the HTML parsing of an <see cref="ObsidianText"/> from an empty string.
    /// </summary>
    [Test]
    public async Task ToHtml_EmptyText_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new("");

        // Act
        string html = obsidianText.ToHtml();

        // Assert
        await Assert.That(html).IsEqualTo("");
    }
    
    /// <summary>
    /// Tests the HTML parsing of an <see cref="ObsidianText"/> that contains a BOM.
    /// </summary>
    [Test]
    public async Task ToHtml_BomText_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new('\uFEFF' + MarkdownText);

        // Act
        string html = obsidianText.ToHtml();

        // Assert
        await Assert.That(html).IsEqualTo("<h1 id=\"this-is-a-markdown-header\">This is a Markdown header</h1>\n" +
            "<p>This is a Markdown paragraph.</p>\n");
    }
    
    /// <summary>
    /// Tests the retrieval of Frontmatter from an <see cref="ObsidianText"/> with frontmatter.
    /// </summary>
    [Test]
    public async Task GetFrontmatter_MarkdownWithFrontmatter_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(MarkdownFrontmatterText);

        // Act
        Dictionary<string, object> frontmatter = obsidianText.Frontmatter;

        // Assert
        await Assert.That(frontmatter.Count).IsEqualTo(2);
        await Assert.That(frontmatter["title"]).IsEqualTo("This is a title");
        await Assert.That(frontmatter["date"]).IsEqualTo(new DateTime(2021, 9, 1).ToString("yyyy-MM-dd"));
    }
    
    /// <summary>
    /// Tests the retrieval of Frontmatter from an <see cref="ObsidianText"/> without frontmatter.
    /// </summary>
    [Test]
    public async Task GetFrontmatter_MarkdownWithoutFrontmatter_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(MarkdownText);

        // Act
        Dictionary<string, object> frontmatter = obsidianText.Frontmatter;

        // Assert
        await Assert.That(frontmatter).IsEmpty();
    }
    
    /// <summary>
    /// Tests the retrieval of Frontmatter from an <see cref="ObsidianText"/> with an empty frontmatter.
    /// </summary>
    [Test]
    public async Task GetFrontmatter_EmptyFrontmatter_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(
            """
            ---
            ---
            """ + MarkdownText
        );

        // Act
        Dictionary<string, object> frontmatter = obsidianText.Frontmatter;

        // Assert
        await Assert.That(frontmatter).IsEmpty();
    }
    
    /// <summary>
    /// Tests the string representation of an <see cref="ObsidianText"/> with a Markdown string.
    /// </summary>
    [Test]
    public async Task ToString_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(MarkdownText);

        // Act
        string text = obsidianText.ToString();

        // Assert
        await Assert.That(text).IsEqualTo(MarkdownText);
    }
    
    /// <summary>
    /// Tests the string representation of an <see cref="ObsidianText"/> with a frontmatter Markdown string.
    /// </summary>
    [Test]
    public async Task ToString_Frontmatter_Nominal()
    {
        // Arrange
        ObsidianText obsidianText = new(MarkdownFrontmatterText);

        // Act
        string text = obsidianText.ToString();

        // Assert
        await Assert.That(text).IsEqualTo(MarkdownText);
    }
}
