#if NET11_0_OR_GREATER
using Nodsoft.MoltenObsidian.Vaults.Sftp;
using static Nodsoft.MoltenObsidian.Tests.Vaults.Sftp.SftpServerFixture;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Checks effective file access after replacing a published note over SFTP.</summary>
public sealed class WritableSftpPermissionsTests
{
	private const string NotePath = Root + "/note.md";
	private const uint GroupReadable = 0x1A0; // 0640
	private const uint ReaderGroup = 2000;
	private static CancellationToken Cancellation => TestContext.Current!.Execution.CancellationToken;

	/// <summary>Restore reader access whether the upload already belongs to the reader group or needs a group change.</summary>
	[Test]
	[Arguments(1000u)]
	[Arguments(ReaderGroup)]
	public async Task Overwrite_PreservesGroupAccess(uint group)
	{
		PosixAccess access = new();
		access.Files[NotePath] = (GroupReadable, group);
		await using var server = new SftpServerFixture(writable: true) { Access = access };
		string file = Path.Join(server.VaultDirectory, "note.md");
		File.WriteAllText(file, "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		using MemoryStream content = new("replacement"u8.ToArray());
		await vault.WriteNoteAsync("note.md", content);

		await Assert.That(File.ReadAllText(file)).IsEqualTo("replacement");
		await Assert.That(access.Files[NotePath]).IsEqualTo((GroupReadable, group));
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([file]);
	}

	/// <summary>A successful FSETSTAT response alone does not guarantee the server honored the change.</summary>
	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public async Task Overwrite_IgnoredMetadataLeavesOriginalInPlace(bool ignoreMode)
	{
		PosixAccess access = new() { IgnoreMode = ignoreMode, IgnoreGroup = !ignoreMode };
		access.Files[NotePath] = (GroupReadable, ReaderGroup);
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
		await Assert.That(access.Files[NotePath]).IsEqualTo((GroupReadable, ReaderGroup));
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([file]);
		await Assert.That(vault.Notes["note.md"]).IsSameReferenceAs(original);
		await Assert.That(events).IsEqualTo(0);
	}

	/// <summary>Servers that already apply the desired mode and group need no metadata writes.</summary>
	[Test]
	public async Task Overwrite_MatchingAccessSkipsAttributeChanges()
	{
		PosixAccess access = new();
		access.Files[NotePath] = (0x180, 1000); // 0600
		await using var server = new SftpServerFixture(writable: true) { Access = access };
		File.WriteAllText(Path.Join(server.VaultDirectory, "note.md"), "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		using MemoryStream content = new("replacement"u8.ToArray());
		await vault.WriteNoteAsync("note.md", content);
		await Assert.That(access.AttributeWrites).IsEqualTo(0);
	}
}
#endif
