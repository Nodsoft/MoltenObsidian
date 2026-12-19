using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Tests.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Tests.Manifest;


/// <summary>
/// Provides tests for the vault manifest system
/// </summary>
[ClassDataSource<FileSystemVaultFixture>(Shared = SharedType.PerClass)]
public sealed class VaultManifestTests
{
    private readonly FileSystemVaultFixture _fixture;

    /// <summary>
    /// Initializes a new instance of the <see cref="VaultManifestTests"/> class.
    /// </summary>
    /// <param name="fixture">The vault fixture to use for testing.</param>
    public VaultManifestTests(FileSystemVaultFixture fixture)
    {
        _fixture = fixture;
    }
    
    /// <summary>
    /// Tests that a vault manifest can be generated from a vault.
    /// </summary>
    [Test]
    public async Task GenerateManifest_Created()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, TestContext.Current!.Execution.CancellationToken);
        
        // Assert
        await Assert.That(manifest).IsNotNull();
        await Assert.That(manifest.Name).IsEqualTo(vault.Name);
    }
    
    /// <summary>Reserve only the fields serialized alongside a note's extension data.</summary>
    [Test]
    [Property("Description", "Manifest generation discards every casing of reserved file keys and retains similarly named frontmatter with its original spelling.")]
    public async Task GenerateManifest_ReservesOnlyFileProperties()
    {
        InMemoryVault vault = new("Vault");
        await vault.WriteNoteAsync("Guide.md", """
            ---
            path: Wrong.md
            PATH: Other.md
            SiZe: custom
            hash: changed
            contentType: text/plain
            sourcePath: Home.md
            HashTag: custom
            hashTag: different
            ---
            # Guide
            """u8.ToArray());

        var manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, TestContext.Current!.Execution.CancellationToken);
        var metadata = manifest.Files.Single().Metadata;
        await Assert.That(metadata.Keys).IsEquivalentTo(["sourcePath", "HashTag", "hashTag"]);
        await Assert.That(metadata["sourcePath"]).IsEqualTo("Home.md");
        await Assert.That(metadata["HashTag"]).IsEqualTo("custom");
        await Assert.That(metadata["hashTag"]).IsEqualTo("different");
    }

    /// <summary>
    /// Tests that a vault manifest is equivalent in file paths to its source vault.
    /// </summary>
    [Test]
    public async Task GenerateManifest_EquivalentPaths()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, TestContext.Current!.Execution.CancellationToken);
        
        // Assert
        await Assert.That(manifest).IsNotNull();
        await Assert.That(manifest.Files.Count).IsEqualTo(vault.Files.Count);

        await Assert.That(manifest.Files.Select(f => f.Path)).IsEquivalentTo(vault.Files.Select(f => f.Key));
    }
    
    /// <summary>
    /// Tests that a vault manifest is equivalent in file sizes to its source vault.
    /// </summary>
    [Test]
    public async Task GenerateManifest_EquivalentSizes()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, TestContext.Current!.Execution.CancellationToken);
        
        // Assert
        await Assert.That(manifest).IsNotNull();
        await Assert.That(manifest.Files.Count).IsEqualTo(vault.Files.Count);
        foreach (var f in vault.Files)
        {
            ManifestFile manifestFile = manifest.Files.FirstOrDefault(mf => mf.Path == f.Key);
            await using Stream stream = await f.Value.OpenReadAsync();

            await Assert.That(manifestFile.Size).IsEqualTo(stream.Length);
        }
    }
    
    /// <summary>
    /// Tests that a vault manifest is equivalent in file hashes to its source vault.
    /// </summary>
    [Test]
    public async Task GenerateManifest_EquivalentHashes()
    {
        // Arrange
        FileSystemVault vault = _fixture.Vault;
        
        // Act
        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, TestContext.Current!.Execution.CancellationToken);
        
        // Assert
        await Assert.That(manifest).IsNotNull();
        await Assert.That(manifest.Files.Count).IsEqualTo(vault.Files.Count);
        foreach (var f in vault.Files)
        {
            ManifestFile manifestFile = manifest.Files.FirstOrDefault(mf => mf.Path == f.Key);
            await using Stream stream = await f.Value.OpenReadAsync();
            string hash = await VaultManifestGenerator.HashDataAsync(stream, TestContext.Current!.Execution.CancellationToken);

            await Assert.That(manifestFile.Hash).IsEqualTo(hash);
        }
    }
}
