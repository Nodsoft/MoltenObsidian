#if NET11_0_OR_GREATER
using Nodsoft.MoltenObsidian.Vaults.Sftp;
using static Nodsoft.MoltenObsidian.Tests.Vaults.Sftp.SftpServerFixture;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Checks effective file access after replacing a published note over SFTP.</summary>
public sealed class WritableSftpPermissionsTests
{
	private const string NotePath = Root + "/note.md";
	private const uint OwnerOnly = 0x180; // 0600
	private const uint GroupReadable = 0x1A0; // 0640
	private const uint ReaderOwner = 3000;
	private const uint ReaderGroup = 2000;
	private static CancellationToken Cancellation => TestContext.Current!.Execution.CancellationToken;

	/// <summary>Restore reader access whether the upload already belongs to the reader group or needs a group change.</summary>
	[Test]
	[Arguments(1000u)]
	[Arguments(ReaderGroup)]
	public Task Overwrite_PreservesGroupAccess(uint group) =>
		AssertAccessPreservedAsync((GroupReadable, 1000, group));

	/// <summary>Only the owner differs when the editor replaces a reader's private note.</summary>
	[Test]
	public Task Overwrite_PreservesOwnerAccess() =>
		AssertAccessPreservedAsync((OwnerOnly, ReaderOwner, 1000));

	private static async Task AssertAccessPreservedAsync((uint Mode, uint Owner, uint Group) metadata)
	{
		PosixAccess access = new();
		access.Files[NotePath] = metadata;
		await using var server = new SftpServerFixture(writable: true) { Access = access };
		string file = Path.Join(server.VaultDirectory, "note.md");
		File.WriteAllText(file, "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		using MemoryStream content = new("replacement"u8.ToArray());
		await vault.WriteNoteAsync("note.md", content);

		await Assert.That(File.ReadAllText(file)).IsEqualTo("replacement");
		await Assert.That(access.Files[NotePath]).IsEqualTo(metadata);
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([file]);
	}

	/// <summary>A successful FSETSTAT response alone does not guarantee the server honored the change.</summary>
	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public Task Overwrite_IgnoredMetadataLeavesOriginalInPlace(bool ignoreMode) =>
		AssertOverwriteRejectedAsync(new() { IgnoreMode = ignoreMode, IgnoreGroup = !ignoreMode }, (GroupReadable, 1000, ReaderGroup));

	/// <summary>Matching mode and group are insufficient if the server ignores the original UID.</summary>
	[Test]
	public Task Overwrite_IgnoredOwnerLeavesOriginalInPlace() =>
		AssertOverwriteRejectedAsync(new() { IgnoreOwner = true }, (OwnerOnly, ReaderOwner, 1000));

	/// <summary>Missing owner IDs on both files must never be treated as equal ownership.</summary>
	[Test]
	public async Task Overwrite_MissingOwnershipRejectsBeforeUpload()
	{
		await using var server = new SftpServerFixture(writable: true);
		string file = Path.Join(server.VaultDirectory, "note.md");
		File.WriteAllText(file, "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		server.OmitOwnership = true;
		using MemoryStream content = new("replacement"u8.ToArray());
		await Assert.That(async () => await vault.WriteNoteAsync("note.md", content)).ThrowsExactly<IOException>();
		await Assert.That(server.Opens).IsEmpty();
		await Assert.That(server.Access.Renames).IsEqualTo(0);
		await Assert.That(File.ReadAllText(file)).IsEqualTo("original");
	}

	private static async Task AssertOverwriteRejectedAsync(PosixAccess access, (uint Mode, uint Owner, uint Group) metadata)
	{
		access.Files[NotePath] = metadata;
		await using var server = new SftpServerFixture(writable: true) { Access = access };
		string file = Path.Join(server.VaultDirectory, "note.md");
		File.WriteAllText(file, "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		var original = vault.Notes["note.md"];
		int events = 0;
		vault.VaultUpdate += (_, _) => { events++; return ValueTask.CompletedTask; };
		using MemoryStream content = new("replacement"u8.ToArray());
		var error = await Assert.That(async () => await vault.WriteNoteAsync("note.md", content)).ThrowsExactly<IOException>();

		await Assert.That(error!.ToString()).DoesNotContain(Root);
		await Assert.That(access.AttributeWrites).IsGreaterThan(0);
		await Assert.That(access.Renames).IsEqualTo(0);
		await Assert.That(File.ReadAllText(file)).IsEqualTo("original");
		await Assert.That(access.Files[NotePath]).IsEqualTo(metadata);
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([file]);
		await Assert.That(vault.Notes["note.md"]).IsSameReferenceAs(original);
		await Assert.That(events).IsEqualTo(0);
	}

	/// <summary>Servers that already apply the desired mode, owner and group need no metadata writes.</summary>
	[Test]
	public async Task Overwrite_MatchingAccessSkipsAttributeChanges()
	{
		PosixAccess access = new();
		access.Files[NotePath] = (OwnerOnly, 1000, 1000);
		await using var server = new SftpServerFixture(writable: true) { Access = access };
		File.WriteAllText(Path.Join(server.VaultDirectory, "note.md"), "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		using MemoryStream content = new("replacement"u8.ToArray());
		await vault.WriteNoteAsync("note.md", content);
		await Assert.That(access.AttributeWrites).IsEqualTo(0);
	}
}
#endif
