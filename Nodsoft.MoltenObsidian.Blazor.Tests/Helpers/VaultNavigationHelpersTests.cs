using System.Text;
using Nodsoft.MoltenObsidian.Blazor.Helpers;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Blazor.Tests.Helpers;

/// <summary>
/// Provides tests for the <see cref="VaultNavigationHelpers"/> class.
/// </summary>
/// <seealso cref="VaultNavigationHelpers"/>
public sealed class VaultNavigationHelpersTests
{
	/// <summary>
	/// Tests that a folder containing a "README.md" file returns it as the index note.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_WithReadmeMd_ReturnsNote()
	{
		// Arrange
		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync("README.md", Stream.Null);

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNotNull();
		await Assert.That(result.Path).IsEqualTo("README.md");
	}

	/// <summary>
	/// Tests that a folder containing an "index.md" file returns it as the index note.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_WithIndexMd_ReturnsNote()
	{
		// Arrange
		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync("index.md", Stream.Null);

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNotNull();
		await Assert.That(result.Path).IsEqualTo("index.md");
	}

	/// <summary>
	/// Tests that "README.md" detection is case-insensitive.
	/// </summary>
	[Test]
	[Arguments("readme.md")]
	[Arguments("Readme.md")]
	[Arguments("README.MD")]
	public async Task GetIndexNoteAsync_ReadmeMdCaseInsensitive_ReturnsNote(string filename)
	{
		// Arrange
		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync(filename, Stream.Null);

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNotNull();
	}

	/// <summary>
	/// Tests that "index.md" detection is case-insensitive.
	/// </summary>
	[Test]
	[Arguments("index.md")]
	[Arguments("Index.md")]
	[Arguments("INDEX.MD")]
	public async Task GetIndexNoteAsync_IndexMdCaseInsensitive_ReturnsNote(string filename)
	{
		// Arrange
		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync(filename, Stream.Null);

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNotNull();
	}

	/// <summary>
	/// Tests that a folder with no index note returns null.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_NoIndexNote_ReturnsNull()
	{
		// Arrange
		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync("other-note.md", Stream.Null);

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNull();
	}

	/// <summary>
	/// Tests that an empty folder returns null.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_EmptyFolder_ReturnsNull()
	{
		// Arrange
		InMemoryVault vault = new("TestVault");

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNull();
	}

	/// <summary>
	/// Tests that an index note with frontmatter setting "moltenobsidian:index:enabled" to false
	/// is not returned as the index note.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_DisabledByFrontmatter_ReturnsNull()
	{
		// Arrange
		const string content = """
			---
			moltenobsidian:index:enabled: false
			---

			# Hidden Index
			""";

		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync("README.md", Encoding.UTF8.GetBytes(content));

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNull();
	}

	/// <summary>
	/// Tests that an index note with frontmatter not setting "moltenobsidian:index:enabled"
	/// is returned normally.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_FrontmatterWithoutIndexKey_ReturnsNote()
	{
		// Arrange
		const string content = """
			---
			title: Home
			---

			# Home
			""";

		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync("README.md", Encoding.UTF8.GetBytes(content));

		// Act
		IVaultNote? result = await vault.Root.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNotNull();
	}

	/// <summary>
	/// Tests that an index note inside a subfolder is also correctly detected.
	/// </summary>
	[Test]
	public async Task GetIndexNoteAsync_IndexNoteInSubfolder_ReturnsNote()
	{
		// Arrange
		InMemoryVault vault = new("TestVault");
		await vault.WriteNoteAsync("section/README.md", Stream.Null);

		IVaultFolder? subfolder = (vault as IVault).GetFolder("section");

		// Act
		IVaultNote? result = await subfolder!.GetIndexNoteAsync();

		// Assert
		await Assert.That(result).IsNotNull();
		await Assert.That(result.Path).IsEqualTo("section/README.md");
	}
}
