using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.Http;
using Nodsoft.MoltenObsidian.Vaults.Http.Data;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Http;

/// <summary>
/// Provides tests for the <see cref="HttpRemoteVault"/> class.
/// </summary>
[ClassDataSource<HttpVaultServerFixture>(Shared = SharedType.PerClass)]
public sealed class HttpRemoteVaultTests
{
	private readonly HttpVaultServerFixture _fixture;

	/// <summary>
	/// Initializes a new instance of the <see cref="HttpRemoteVaultTests" /> class.
	/// </summary>
	public HttpRemoteVaultTests(HttpVaultServerFixture fixture)
	{
		_fixture = fixture;
	}

	/// <summary>
	/// Tests that the vault can be created.
	/// </summary>
	[Test]
	public async Task CreateVaultFromManifest_Nominal()
	{
		// Arrange
		// Act
		IVault vault = await _fixture.CreateHttpRemoteVaultAsync(TestContext.Current!.Execution.CancellationToken);

		// Assert
		await Assert.That(vault).IsNotNull();
		await Assert.That(vault.Root).IsNotNull();
		await Assert.That(vault.Root.Name).IsEqualTo("TestVault");
		await Assert.That(vault.Files.Keys).IsEquivalentTo(_fixture.Manifest.Files.Select(f => f.Path));
	}

	/// <summary>
	/// Tests the retrieval of a file from a <see cref="HttpRemoteVault" />.
	/// </summary>
	/// <param name="path">The path of the file to retrieve.</param>
	[Test]
	[Arguments("README.md")]
	[Arguments("VeryNiceFolder/Hidden Note.md")]
	public async Task GetFile_Nominal(string path)
	{
		// Arrange
		IVault vault = _fixture.Vault;

		// Act
		IVaultFile? file = vault.Files.GetValueOrDefault(path);

		// Assert
		await Assert.That(file).IsNotNull();
		await Assert.That(file.Path).IsEqualTo(path);
	}

	/// <summary>
	/// Tests the retrieval of a non-existent file from a <see cref="HttpRemoteVault" />.
	/// </summary>
	[Test]
	public async Task GetFile_FileDoesNotExist()
	{
		// Arrange
		IVault vault = _fixture.Vault;

		// Act
		IVaultFile? file = vault.GetFile("NonExistentFile.txt");

		// Assert
		await Assert.That(file).IsNull();
	}

	/// <summary>
	/// Tests the retrieval of a directory from a <see cref="HttpRemoteVault" />.
	/// </summary>
	/// <param name="path">The path of the directory to retrieve.</param>
	[Test]
	[Arguments("VeryNiceFolder")]
	public async Task GetDirectory_Nominal(string path)
	{
		// Arrange
		IVault vault = _fixture.Vault;

		// Act
		IVaultFolder? folder = vault.GetFolder(path);

		// Assert
		await Assert.That(folder).IsNotNull();
		await Assert.That(folder.Path).IsEqualTo(path);
	}

	/// <summary>
	/// Tests the retrieval of a non-existent directory from a <see cref="HttpRemoteVault" />.
	/// </summary>
	[Test]
	public async Task GetDirectory_NonExistent_Nominal()
	{
		// Arrange
		IVault vault = _fixture.Vault;

		// Act
		IVaultFolder? folder = vault.GetFolder("NonExistentFolder");

		// Assert
		await Assert.That(folder).IsNull();
	}

	/// <summary>
	/// Tests the correct typing of a markdown file as a note.
	/// </summary>
	[Test]
	public async Task GetFile_FileIsNote_Nominal()
	{
		// Arrange
		IVault vault = _fixture.Vault;

		// Act
		IVaultFile? file = vault.GetFile("VeryNiceFolder/Hidden Note.md");

		// Assert
		await Assert.That(file).IsNotNull();
		await Assert.That(file.ContentType).IsEqualTo("text/markdown");
		await Assert.That(file).IsAssignableTo<IVaultNote>();
		await Assert.That(file).IsTypeOf<HttpRemoteNote>();
	}

	/// <summary>
	/// Tests the content of a note file.
	/// </summary>
	[Test]
	public async Task GetNoteContent_SimpleNote_Nominal()
	{
		// Arrange
		IVault vault = _fixture.Vault;
		IVaultNote note = vault.Notes["VeryNiceFolder/Hidden Note.md"];

		// Act
		string content = await note.ReadDocumentAsync(TestContext.Current!.Execution.CancellationToken);

		// Assert
		await Assert.That(note).IsNotNull();
		await Assert.That(content).IsEqualTo($"This is a hidden note!{Environment.NewLine}Not at all.{Environment.NewLine}It's just in a folder.");
	}

	/// <summary>
	/// Tests the HTML conversion of a note, containing tags and internal links.
	/// </summary>
	[Test]
	public async Task GetNoteContent_ComplexNote_Nominal()
	{
		// Arrange
		IVault vault = _fixture.Vault;
		IVaultNote note = vault.Notes["README.md"];

		// Act
		ObsidianText content = await note.ReadDocumentAsync(TestContext.Current!.Execution.CancellationToken);

		// Assert
		await Assert.That(note).IsNotNull();

		await Assert.That(content.Text).IsEqualTo($"# README{Environment.NewLine}{Environment.NewLine}" +
			$"This is a test vault, meant to be used with the `Nodsoft.MoltenObsidian.Tests` project's test suite.{Environment.NewLine}{Environment.NewLine}" +
			$"## See also :{Environment.NewLine}{Environment.NewLine}Check out this #cool_tag and #cooler_tag, and my [[Hidden Note]].");

		await Assert.That(content.ToHtml()).IsEqualTo("<h1 id=\"readme\">README</h1>\n<p>This is a test vault, meant to be used with the <code>Nodsoft.MoltenObsidian.Tests</code> project's test suite.</p>\n" +
			/*lang=html*/"<h2 id=\"see-also\">See also :</h2>\n<p>Check out this <span class=\"tag moltenobsidian-tag\" data-name=\"cool_tag\">cool_tag</span> and <span class=\"tag moltenobsidian-tag\" data-name=\"cooler_tag\">cooler_tag</span>, " +
			/*lang=html*/"and my <a href=\"VeryNiceFolder/Hidden%20Note\" title=\"Hidden Note\">Hidden Note</a>.</p>\n");
	}
}
