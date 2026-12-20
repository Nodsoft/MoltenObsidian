using Nodsoft.MoltenObsidian.Vaults.MongoDB;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.MongoDB;

/// <summary>Checks path selection without requiring a running MongoDB server.</summary>
public sealed class GridFsPathTests
{
	/// <summary>Registration rejects invalid prefixes before invoking the database factory.</summary>
	[Test]
	[Arguments("/")]
	[Arguments("/support")]
	[Arguments("support//")]
	[Arguments("support/./index")]
	[Arguments("support/../private")]
	[Arguments(@"support\guides")]
	[Arguments("C:/support")]
	[Arguments(" ")]
	public async Task Register_InvalidPrefix_Throws(string prefix)
	{
		await Assert.That(() => new ServiceCollection().AddMoltenObsidianGridFsVault(
			_ => throw new InvalidOperationException(), "handbooks", prefix)).Throws<ArgumentException>();
	}

	/// <summary>Noncanonical paths never become visible by normalizing or stripping their segments.</summary>
	[Test]
	[Arguments("support")]
	[Arguments("support/")]
	[Arguments("support-archive/Start.md")]
	[Arguments("Support/Start.md")]
	[Arguments("support//Start.md")]
	[Arguments("support/Guides/")]
	[Arguments("support/Guides/../Start.md")]
	[Arguments("support/./Start.md")]
	[Arguments("support/C:/Start.md")]
	[Arguments(@"support/Guides\Start.md")]
	[Arguments("support/Guides/\0Start.md")]
	public async Task GetRelativePath_OutsideOrMalformed_ReturnsNull(string filename)
	{
		var source = new GridFsSource("handbooks", "support");
		await Assert.That(source.GetRelativePath(filename)).IsNull();
	}

	/// <summary>Published names remain literal and keep their original casing and punctuation.</summary>
	[Test]
	[Arguments("products/v1.0 [en]+")]
	[Arguments("products/v1.0 [en]+/")]
	public async Task GetRelativePath_NestedPrefix_StripsOnlySelectedFolder(string prefix)
	{
		var source = new GridFsSource("handbooks", prefix);
		const string path = "Guides/はじめに #1 100%.MD";
		await Assert.That(source.Name).IsEqualTo("v1.0 [en]+");
		await Assert.That(source.GetRelativePath("products/v1.0 [en]+/" + path)).IsEqualTo(path);
	}

	/// <summary>The whole bucket is available when the prefix is null or empty.</summary>
	[Test]
	[Arguments(null)]
	[Arguments("")]
	public async Task GetRelativePath_NoPrefix_UsesBucketRoot(string? prefix)
	{
		var source = new GridFsSource("handbooks", prefix);
		await Assert.That(source.Name).IsEqualTo("handbooks");
		await Assert.That(source.GetRelativePath("support/Guides/Start.md")).IsEqualTo("support/Guides/Start.md");
		await Assert.That(source.GetRelativePath("/private.md")).IsNull();
	}
}
