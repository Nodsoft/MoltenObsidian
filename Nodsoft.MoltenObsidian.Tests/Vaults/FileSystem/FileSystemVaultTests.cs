using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.FileSystem.Data;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.FileSystem;

/// <summary>
/// Provides tests for the <see cref="FileSystemVault"/> class.
/// </summary>
/// <seealso cref="FileSystemVault"/>
[ClassDataSource<FileSystemVaultFixture>(Shared = SharedType.PerClass)]
public sealed class FileSystemVaultTests
{
    private readonly FileSystemVaultFixture _fixture;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSystemVaultTests"/> class.
    /// </summary>
    /// <param name="fixture">The fixture to use for the tests.</param>
    public FileSystemVaultTests(FileSystemVaultFixture fixture)
    {
        _fixture = fixture;
    }
    
    /// <summary>
    /// Tests the creation of a <see cref="FileSystemVault"/> from a directory.
    /// </summary>
    [Test]
    public async Task FromDirectory_Existing_Nominal()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        FileSystemVaultFolder root = (FileSystemVaultFolder)vault.Root;
        
        // Act
        // Assert
        await Assert.That(vault).IsNotNull();
        await Assert.That(vault.Root).IsNotNull();
        await Assert.That(vault.Name).IsEqualTo("TestVault");
        await Assert.That(root.Name).IsEqualTo("TestVault");
        await Assert.That(root.PhysicalDirectoryInfo).IsEqualTo(_fixture.DirectoryInfo);
        await Assert.That(root.Path).IsEqualTo("");
    }
    
    /// <summary>
    /// Tests the creation of a <see cref="FileSystemVault"/> from a directory that does not exist.
    /// </summary>
    [Test]
    public async Task FromDirectory_NonExistent_ThrowsDirectoryNotFoundException()
    {
        // Arrange
        DirectoryInfo nonExistentFolder = new("NonExistentFolder");
        
        // Act
        // ReSharper disable once ConvertToLocalFunction
        Action act = () => FileSystemVault.FromDirectory(nonExistentFolder);
        
        // Assert
        await Assert.That(nonExistentFolder.Exists).IsFalse();
        await Assert.That(act).ThrowsExactly<DirectoryNotFoundException>();
    }
    
    /// <summary>
    /// Tests the retrieval of a file from a <see cref="FileSystemVault"/>.
    /// </summary>
    /// <param name="path">The path of the file to retrieve.</param>
    [Test]
    [Arguments("README.md")]
    [Arguments("VeryNiceFolder/Hidden Note.md")]
    public async Task GetFile_Nominal(string path)
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        IVaultFile? file = vault.GetFile(path);
        
        // Assert
        await Assert.That(file).IsNotNull();
        await Assert.That(file.Path).IsEqualTo(path);
    }
    
    /// <summary>
    /// Tests the retrieval of a non-existent file from a <see cref="FileSystemVault"/>.
    /// </summary>
    [Test]
    public async Task GetFile_FileDoesNotExist()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        IVaultFile? file = vault.GetFile("NonExistentFile.txt");
        
        // Assert
        await Assert.That(file).IsNull();
    }
    
    /// <summary>
    /// Tests the retrieval of a directory from a <see cref="FileSystemVault"/>.
    /// </summary>
    /// <param name="path">The path of the directory to retrieve.</param>
    [Test]
    [Arguments("VeryNiceFolder")]
    public async Task GetDirectory_Nominal(string path)
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        IVaultFolder? folder = vault.GetFolder(path);
        
        // Assert
        await Assert.That(folder).IsNotNull();
        await Assert.That(folder.Path).IsEqualTo(path);
    }
    
    /// <summary>
    /// Tests the retrieval of a non-existent directory from a <see cref="FileSystemVault"/>.
    /// </summary>
    [Test]
    public async Task GetDirectory_NonExistent_Nominal()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        IVaultFolder? folder = vault.GetFolder("NonExistentFolder");
        
        // Assert
        await Assert.That(folder).IsNull();
    }
    
    /// <summary>
    /// Tests the retrieval of an ignored folder from a <see cref="FileSystemVault"/>.
    /// </summary>
    [Test]
    public async Task GetDirectory_IgnoredFolder_Nominal()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        const string path = ".obsidian";
        IVaultFolder? folder = vault.GetFolder(path);
        
        // Assert
        await Assert.That(folder).IsNull();
        await Assert.That(vault.ExcludedFolders).Contains(path);

    }
    
    /// <summary>
    /// Tests the correct typing of a Markdown file as a note.
    /// </summary>
    [Test]
    public async Task GetFile_FileIsNote_Nominal()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        IVaultFile? file = vault.GetFile("VeryNiceFolder/Hidden Note.md");
        
        // Assert
        await Assert.That(file).IsNotNull();
        await Assert.That(file.ContentType).IsEqualTo("text/markdown");
        await Assert.That(file).IsAssignableTo<IVaultNote>();
        await Assert.That(file).IsTypeOf<FileSystemVaultNote>();
    }
    
    /// <summary>
    /// Tests the content of a note file.
    /// </summary>
    [Test]
    public async Task GetNoteContent_SimpleNote_Nominal()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        IVaultNote note = vault.Notes["VeryNiceFolder/Hidden Note.md"];
        
        // Act
        string content = await note.ReadDocumentAsync(ct: TestContext.Current!.Execution.CancellationToken);
        
        
        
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
        FileSystemVault vault = _fixture.Vault;
        IVaultNote note = vault.Notes["README.md"];
        
        // Act
        ObsidianText content = await note.ReadDocumentAsync(ct: TestContext.Current!.Execution.CancellationToken);
        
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
