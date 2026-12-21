using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.MongoDB;

public sealed partial class GridFsVaultTests
{
    /// <summary>A rename moves every revision by ID and keeps the now-empty source folder.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task MoveFileOrNote_PreservesReferencesRevisionsAndExplicitMimeType(bool note)
    {
        await using var fixture = new Fixture();
        string source = note ? "drafts/old.md" : "drafts/old.png";
        string destination = note ? "published.MD" : "published.bin";
        ObjectId first = await fixture.Bucket.UploadFromBytesAsync("support/" + source, "old"u8.ToArray());
        await fixture.BackdateUploadsAsync();
        ObjectId latest = await fixture.Bucket.UploadFromBytesAsync("support/" + source, "current"u8.ToArray(),
            new GridFSUploadOptions { Metadata = new BsonDocument("contentType", "application/x-custom") });
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        IVaultFile original = vault.Files[source];
        IVaultFolder drafts = original.Parent!;
        var updates = TrackEvents(vault);

        IVaultFile moved = note
            ? await vault.MoveNoteAsync("/" + source, "/" + destination)
            : await vault.MoveFileAsync(source, destination);

        await Assert.That(moved).IsSameReferenceAs(original);
        await Assert.That(moved.Name).IsEqualTo(destination);
        await Assert.That(moved.Path).IsEqualTo(destination);
        await Assert.That(moved.Parent).IsSameReferenceAs(vault.Root);
        await Assert.That(vault.Root.Files.Single()).IsSameReferenceAs(moved);
        await Assert.That(drafts.Files).IsEmpty();
        await Assert.That(vault.Files[destination]).IsSameReferenceAs(moved);
        await Assert.That(vault.Files.ContainsKey(source)).IsFalse();
        await Assert.That(vault.Notes.ContainsKey(source)).IsFalse();
        if (note)
        {
            await Assert.That(vault.Notes[destination]).IsSameReferenceAs(moved);
            await Assert.That(vault.Notes[destination].NoteName).IsEqualTo("published");
        }
        await Assert.That(moved.ContentType).IsEqualTo("application/x-custom");
        await Assert.That((await moved.ReadBytesAsync()).SequenceEqual("current"u8.ToArray())).IsTrue();
        var update = await Assert.That(updates).HasSingleItem();
        await Assert.That(update.Type).IsEqualTo(UpdateType.Move);
        await Assert.That(update.Entity).IsSameReferenceAs(moved);

        await AssertRevisionIdsAsync(fixture, "support/" + destination, first, latest);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support/");
        await Assert.That(reopened.Folders["drafts"].Files).IsEmpty();
        await Assert.That(reopened.Files.Keys.Single()).IsEqualTo(destination);
        await Assert.That(reopened.Files[destination].ContentType).IsEqualTo("application/x-custom");
        await Assert.That((await reopened.Files[destination].ReadBytesAsync()).SequenceEqual("current"u8.ToArray())).IsTrue();
    }

    /// <summary>Changing extensions updates the note index and inferred MIME type, including after reopen.</summary>
    [Test]
    public async Task MoveFile_ChangingExtensionReclassifiesNewlyWrittenFile()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await vault.CreateFolderAsync("target");
        await vault.WriteFileAsync("asset.bin", "content"u8.ToArray());
        var updates = TrackEvents(vault);

        IVaultFile note = await vault.MoveFileAsync("asset.bin", "target/asset.MD");
        await Assert.That(vault.Notes["target/asset.MD"]).IsSameReferenceAs(note);
        await Assert.That(note.ContentType).IsEqualTo("text/markdown");
        await Assert.That((await vault.Notes[note.Path].ReadDocumentAsync()).Text).IsEqualTo("content");

        IVaultFile file = await vault.MoveFileAsync("target/asset.MD", "target/asset.txt");
        await Assert.That(file is IVaultNote).IsFalse();
        await Assert.That(file.ContentType).IsEqualTo("text/plain");
        await Assert.That(vault.Notes).IsEmpty();
        await Assert.That(vault.Folders["target"].Files.Single()).IsSameReferenceAs(file);
        await Assert.That(updates.Select(e => e.Type)).IsEquivalentTo(new[] { UpdateType.Move, UpdateType.Move });
        await Assert.That(updates.First().Entity).IsSameReferenceAs(note);
        await Assert.That(updates.Last().Entity).IsSameReferenceAs(file);

        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(reopened.Files.Keys.Single()).IsEqualTo("target/asset.txt");
        await Assert.That(reopened.Files[file.Path].ContentType).IsEqualTo("text/plain");
        await Assert.That((await reopened.Files[file.Path].ReadBytesAsync()).SequenceEqual("content"u8.ToArray())).IsTrue();
    }

    /// <summary>Only valid descendants of the selected subtree move, including empty folders and old revisions.</summary>
    [Test]
    public async Task MoveFolder_RelocatesSubtreeAndMarkersWithinPrefix()
    {
        await using var fixture = new Fixture();
        const string filename = "support/old/Guide+/nested/Start.md";
        ObjectId first = await fixture.Bucket.UploadFromBytesAsync(filename, "first"u8.ToArray());
        await fixture.BackdateUploadsAsync();
        ObjectId latest = await fixture.Bucket.UploadFromBytesAsync(filename, "latest"u8.ToArray());
        const string sibling = "support/old/Guide+Extra/Stay.md";
        const string outside = "support-archive/old/Guide+/nested/Start.md";
        const string malformed = "support/old/Guide+/../Stay.md";
        ObjectId siblingId = await fixture.Bucket.UploadFromBytesAsync(sibling, []);
        ObjectId outsideId = await fixture.Bucket.UploadFromBytesAsync(outside, []);
        ObjectId malformedId = await fixture.Bucket.UploadFromBytesAsync(malformed, []);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support/");
        IVaultFolder empty = await vault.CreateFolderAsync("old/Guide+/empty");
        IVaultFolder target = await vault.CreateFolderAsync("target");
        IVaultFolder original = vault.Folders["old/Guide+"];
        IVaultFolder nested = vault.Folders["old/Guide+/nested"];
        IVaultNote note = vault.Notes["old/Guide+/nested/Start.md"];
        var updates = TrackEvents(vault);

        IVaultFolder moved = await vault.MoveFolderAsync("/old/Guide+", "/target/renamed");

        await Assert.That(moved).IsSameReferenceAs(original);
        await Assert.That(moved.Parent).IsSameReferenceAs(target);
        await Assert.That(target.Subfolders.Single()).IsSameReferenceAs(moved);
        await Assert.That(vault.Folders["old"].Subfolders.Single().Name).IsEqualTo("Guide+Extra");
        await Assert.That(vault.Folders["target/renamed/nested"]).IsSameReferenceAs(nested);
        await Assert.That(nested.Parent).IsSameReferenceAs(moved);
        await Assert.That(vault.Folders["target/renamed/empty"]).IsSameReferenceAs(empty);
        await Assert.That(note.Path).IsEqualTo("target/renamed/nested/Start.md");
        await Assert.That(vault.Files[note.Path]).IsSameReferenceAs(note);
        await Assert.That(vault.Notes[note.Path]).IsSameReferenceAs(note);
        await Assert.That(vault.GetFolder("old/Guide+")).IsNull();
        await Assert.That(vault.GetFile("old/Guide+/nested/Start.md")).IsNull();
        var update = await Assert.That(updates).HasSingleItem();
        await Assert.That(update.Type).IsEqualTo(UpdateType.Move);
        await Assert.That(update.Entity).IsSameReferenceAs(moved);

        await AssertRevisionIdsAsync(fixture, "support/" + note.Path, first, latest);
        await AssertRevisionIdsAsync(fixture, sibling, siblingId);
        await AssertRevisionIdsAsync(fixture, outside, outsideId);
        await AssertRevisionIdsAsync(fixture, malformed, malformedId);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(reopened.GetFolder("old/Guide+")).IsNull();
        await Assert.That(reopened.Folders["target/renamed/empty"].Files).IsEmpty();
        await Assert.That(reopened.Files.Keys).IsEquivalentTo(new[] { note.Path, "old/Guide+Extra/Stay.md" });
        await Assert.That((await reopened.Notes[note.Path].ReadDocumentAsync()).Text).IsEqualTo("latest");
    }

    /// <summary>Rejected moves leave both stored and visible entries unchanged and emit no events.</summary>
    [Test]
    public async Task Move_InvalidPathsMissingParentsAndCollisionsLeaveVaultUnchanged()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("support/docs/Start.md", "start"u8.ToArray());
        await fixture.Bucket.UploadFromBytesAsync("support/data.bin", []);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await vault.CreateFolderAsync("empty");
        var updates = TrackEvents(vault);

        await Assert.That(async () => await vault.MoveFolderAsync("/", "other")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.MoveFolderAsync("docs", "docs/nested")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.MoveFileAsync("data.bin", "../outside")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.MoveFileAsync(@"docs\Start.md", "other")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.MoveNoteAsync("docs/Start.md", "new.txt")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.MoveNoteAsync("data.bin", "new.md")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.MoveNoteAsync("missing.md", "new.md")).Throws<FileNotFoundException>();
        await Assert.That(async () => await vault.MoveFolderAsync("missing", "new")).Throws<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.MoveFileAsync("data.bin", "missing/new")).Throws<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.MoveFolderAsync("docs", "missing/new")).Throws<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.MoveFileAsync("data.bin", "docs/Start.md")).Throws<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFileAsync("data.bin", "empty")).Throws<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFolderAsync("docs", "data.bin")).Throws<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFolderAsync("docs", "empty")).Throws<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveNoteAsync("docs/Start.md", "docs/Start.md")).Throws<InvalidOperationException>();

        await Assert.That(updates).IsEmpty();
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(reopened.Folders.Keys).IsEquivalentTo(new[] { "docs", "empty" });
        await Assert.That(reopened.Files.Keys).IsEquivalentTo(new[] { "docs/Start.md", "data.bin" });
        await Assert.That((await reopened.Notes["docs/Start.md"].ReadDocumentAsync()).Text).IsEqualTo("start");
        await Assert.That(await reopened.Files["data.bin"].ReadBytesAsync()).IsEmpty();
    }

    /// <summary>A stale writer cannot move a replacement revision or overwrite a newly occupied destination.</summary>
    [Test]
    [Arguments("draft.md")]
    [Arguments("final.md")]
    public async Task MoveNote_ChangedSourceOrDestinationRejectsStaleMove(string externalPath)
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("support/draft.md", "draft"u8.ToArray());
        await fixture.BackdateUploadsAsync();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        var updates = TrackEvents(vault);
        await fixture.Bucket.UploadFromBytesAsync("support/" + externalPath, "external"u8.ToArray());

        await Assert.That(async () => await vault.MoveNoteAsync("draft.md", "final.md")).Throws<IOException>();

        await Assert.That(updates).IsEmpty();
        await Assert.That(vault.Notes.Keys.Single()).IsEqualTo("draft.md");
        await Assert.That((await vault.Notes["draft.md"].ReadDocumentAsync()).Text).IsEqualTo("draft");
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That((await reopened.Notes[externalPath].ReadDocumentAsync()).Text).IsEqualTo("external");
        await Assert.That(reopened.Notes.ContainsKey("draft.md")).IsTrue();
        await Assert.That(reopened.Notes.ContainsKey("final.md")).IsEqualTo(externalPath == "final.md");
    }

    /// <summary>Replacing an older revision leaves the winner and count unchanged but invalidates destructive edits.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DeleteNoteOrMoveFolder_ReplacedHistoricalRevisionRejectsStaleEdit(bool moveFolder)
    {
        await using var fixture = new Fixture();
        const string filename = "support/draft/Start.md";
        ObjectId old = await fixture.Bucket.UploadFromBytesAsync(filename, [1]);
        ObjectId replacement = await fixture.Bucket.UploadFromBytesAsync("archive/Start.md", [2]);
        await fixture.BackdateUploadsAsync();
        ObjectId latest = await fixture.Bucket.UploadFromBytesAsync(filename, [3]);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        var updates = TrackEvents(vault);
        await fixture.Bucket.DeleteAsync(old);
        await fixture.Bucket.RenameAsync(replacement, filename);

        if (moveFolder)
            await Assert.That(async () => await vault.MoveFolderAsync("draft", "final")).Throws<IOException>();
        else
            await Assert.That(async () => await vault.DeleteNoteAsync("draft/Start.md")).Throws<IOException>();

        await Assert.That(updates).IsEmpty();
        await Assert.That(vault.Notes.Keys.Single()).IsEqualTo("draft/Start.md");
        await Assert.That((await vault.Notes["draft/Start.md"].ReadBytesAsync()).Single()).IsEqualTo((byte)3);
        await AssertRevisionIdsAsync(fixture, filename, latest, replacement);
        await Assert.That((await fixture.Bucket.DownloadAsBytesAsync(replacement)).Single()).IsEqualTo((byte)2);
        await Assert.That(await fixture.Files.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(2L);
    }

    /// <summary>New children under either subtree prevent a stale folder move before any file is renamed.</summary>
    [Test]
    [Arguments("draft/new.md")]
    [Arguments("final/new.md")]
    public async Task MoveFolder_UnexpectedChildRejectsStaleMove(string externalPath)
    {
        await using var fixture = new Fixture();
        ObjectId original = await fixture.Bucket.UploadFromBytesAsync("draft/existing.md", []);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var updates = TrackEvents(vault);
        ObjectId external = await fixture.Bucket.UploadFromBytesAsync(externalPath, []);

        await Assert.That(async () => await vault.MoveFolderAsync("draft", "final")).Throws<IOException>();

        await Assert.That(updates).IsEmpty();
        await Assert.That(vault.Files.Keys.Single()).IsEqualTo("draft/existing.md");
        await AssertRevisionIdsAsync(fixture, "draft/existing.md", original);
        await AssertRevisionIdsAsync(fixture, externalPath, external);
    }

    /// <summary>A rejected second rename leaves the instance consistent with the actual GridFS filenames.</summary>
    [Test]
    public async Task MoveNote_PartialFailureReloadsMetadata()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("draft.md", [1]);
        await fixture.Bucket.UploadFromBytesAsync("draft.md", [2]);
        // Force the server to accept only one revision at the destination.
        await fixture.Files.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("filename"), new CreateIndexOptions<BsonDocument>
            {
                Unique = true,
                PartialFilterExpression = new BsonDocument("filename", "final.md")
            }));
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var updates = TrackEvents(vault);

        await Assert.That(async () => await vault.MoveNoteAsync("draft.md", "final.md"))
            .Throws<IOException>().WithMessageContaining("draft.md");

        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(updates).IsEmpty();
        await Assert.That(vault.Notes.Keys).IsEquivalentTo(new[] { "draft.md", "final.md" });
        foreach (var note in reopened.Notes.Values)
            await Assert.That(await vault.Files[note.Path].ReadBytesAsync()).IsEquivalentTo(await note.ReadBytesAsync());
    }

    private static async Task AssertRevisionIdsAsync(Fixture fixture, string filename, params ObjectId[] ids)
    {
        var revisions = await fixture.Files.Find(new BsonDocument("filename", filename)).ToListAsync();
        await Assert.That(revisions.Select(row => row["_id"].AsObjectId).ToHashSet().SetEquals(ids)).IsTrue();
    }
}
