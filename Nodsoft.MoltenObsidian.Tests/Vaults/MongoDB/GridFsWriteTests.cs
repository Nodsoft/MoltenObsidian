using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Import.GitHubWiki;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.MongoDB;

public sealed partial class GridFsVaultTests
{
    /// <summary>A multi-chunk upload starts at the caller's current position and leaves the stream open.</summary>
    [Test]
    public async Task WriteFileAsync_StreamsFromCurrentPosition()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        byte[] bytes = new byte[1024 * 1024];
        new Random(42).NextBytes(bytes);
        using MemoryStream source = new(bytes) { Position = 17 };

        IVaultFile file = await vault.WriteFileAsync("/media/map.png", source);

        await Assert.That(source.CanRead).IsTrue();
        await Assert.That(file.Path).IsEqualTo("media/map.png");
        await Assert.That(file.ContentType).IsEqualTo("image/png");
        await Assert.That(file.Parent!.Files.Single()).IsSameReferenceAs(file);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsGreaterThan(1L);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var stored = reopened.Files["support/media/map.png"];
        await Assert.That((await stored.ReadBytesAsync()).SequenceEqual(bytes.Skip(17))).IsTrue();

        await vault.DeleteFileAsync(file.Path);
        await Assert.That(vault.Files).IsEmpty();
        await Assert.That(async () => await stored.OpenReadAsync()).Throws<FileNotFoundException>();
    }

    /// <summary>Edits update existing references while independent snapshots keep their selected revision.</summary>
    [Test]
    public async Task WriteNoteAsync_OverwritesInPlaceAndDeleteRemovesEveryRevision()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var events = TrackEvents(vault);
        const string path = "Guides/Start.MD";
        using MemoryStream first = new("first"u8.ToArray());
        IVaultNote note = await vault.WriteNoteAsync(path, first);
        IVault snapshot = await GridFsVault.OpenAsync(fixture.Database, BucketName);

        IVaultFile updated = await vault.WriteFileAsync(path, "second"u8.ToArray());

        await Assert.That(updated).IsSameReferenceAs(note);
        await Assert.That(vault.Notes[path]).IsSameReferenceAs(note);
        await Assert.That(vault.Files[path]).IsSameReferenceAs(note);
        await Assert.That(note.Parent!.Files.Single()).IsSameReferenceAs(note);
        await Assert.That((await note.ReadDocumentAsync()).Text).IsEqualTo("second");
        await Assert.That((await snapshot.Notes[path].ReadDocumentAsync()).Text).IsEqualTo("first");
        var revisions = new BsonDocument("filename", path);
        await Assert.That(await fixture.Files.CountDocumentsAsync(revisions)).IsEqualTo(2L);

        await vault.DeleteNoteAsync(path);

        await Assert.That(vault.Notes).IsEmpty();
        await Assert.That(vault.Files).IsEmpty();
        await Assert.That(vault.Folders["Guides"].Files).IsEmpty();
        await Assert.That(await fixture.Files.CountDocumentsAsync(revisions)).IsEqualTo(0L);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(0L);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(reopened.Files).IsEmpty();
        await Assert.That(reopened.Folders["Guides"].Files).IsEmpty();
        await Assert.That(events.Select(e => e.Type).SequenceEqual([UpdateType.Add, UpdateType.Update, UpdateType.Remove])).IsTrue();
        await Assert.That(events.All(e => ReferenceEquals(e.Entity, note))).IsTrue();
    }

    /// <summary>Driver-created revisions with custom IDs retain their MIME override and move with new uploads.</summary>
    [Test]
    public async Task WriteFileAsync_PreservesExplicitMimeTypeAcrossMixedIdHistory()
    {
        await using var fixture = new Fixture();
        var bucket = new GridFSBucket<BsonValue>(fixture.Database, new GridFSBucketOptions { BucketName = BucketName });
        await bucket.UploadFromBytesAsync(10, "data.bin", [1], new GridFSUploadOptions
        {
            Metadata = new BsonDocument("contentType", "application/x-map")
        });
        await fixture.BackdateUploadsAsync();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);

        var file = await vault.WriteFileAsync("data.bin", new byte[] { 2 });
        await Assert.That(file.ContentType).IsEqualTo("application/x-map");
        await vault.MoveFileAsync("data.bin", "map.png");

        IWritableVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(reopened.Files.Keys.Single()).IsEqualTo("map.png");
        await Assert.That(reopened.Files["map.png"].ContentType).IsEqualTo("application/x-map");
        await Assert.That((await reopened.Files["map.png"].ReadBytesAsync()).Single()).IsEqualTo((byte)2);
        await Assert.That(await fixture.Files.CountDocumentsAsync(new BsonDocument("filename", "map.png"))).IsEqualTo(2L);
        await reopened.DeleteFileAsync("map.png");
        await Assert.That(await fixture.Files.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(0L);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(0L);
    }

    /// <summary>A source failure after several chunks leaves no partial upload or local notification.</summary>
    [Test]
    public async Task WriteFileAsync_InterruptedUploadPreservesExistingFile()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        byte[] content = [1, 2, 3];
        IVaultFile original = await vault.WriteFileAsync("guide.bin", content);
        var events = TrackEvents(vault);
        using var source = new InterruptedUpload();

        await Assert.That(async () => await vault.WriteFileAsync("guide.bin", source)).Throws<IOException>();

        await Assert.That(events).IsEmpty();
        await Assert.That(vault.Files["guide.bin"]).IsSameReferenceAs(original);
        await Assert.That(await fixture.Files.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(1L);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(1L);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That((await reopened.Files["guide.bin"].ReadBytesAsync()).SequenceEqual(content)).IsTrue();
    }

    /// <summary>When the server rejects the final metadata insert, the new chunks must be removed.</summary>
    [Test]
    public async Task WriteFileAsync_FailedFinalInsertCleansUpOnlyTheNewUpload()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("asset.bin", [42]);
        await fixture.Files.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("filename"), new CreateIndexOptions { Unique = true }));
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var updates = TrackEvents(vault);

        await Assert.That(async () => await vault.WriteFileAsync("asset.bin", new byte[600000]))
            .Throws<IOException>().WithMessageContaining("asset.bin");

        await Assert.That(updates).IsEmpty();
        await Assert.That((await vault.Files["asset.bin"].ReadBytesAsync()).Single()).IsEqualTo((byte)42);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(1L);
    }

    /// <summary>Empty folders persist as marked entries and stay out of the file and note indexes.</summary>
    [Test]
    public async Task CreateFolderAsync_PersistsNestedEmptyFoldersIdempotently()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("support/unmarked/", []);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support/");
        var events = TrackEvents(vault);

        IVaultFolder folder = await vault.CreateFolderAsync("/Guides/Empty");
        await Assert.That(await vault.CreateFolderAsync("Guides/Empty")).IsSameReferenceAs(folder);

        await Assert.That(events.Single().Type).IsEqualTo(UpdateType.Add);
        await Assert.That(events.Single().Entity).IsSameReferenceAs(folder);
        var marker = await fixture.Files.Find(new BsonDocument("filename", "support/Guides/Empty/")).SingleAsync();
        await Assert.That(marker["length"].ToInt64()).IsEqualTo(0L);
        await Assert.That(marker["metadata"]["moltenObsidianFolder"].AsBoolean).IsTrue();
        IWritableVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(reopened.Files).IsEmpty();
        await Assert.That(reopened.Notes).IsEmpty();
        await Assert.That(reopened.Folders.Keys).IsEquivalentTo(new[] { "Guides", "Guides/Empty" });
        await Assert.That(reopened.Folders["Guides"].Subfolders.Single()).IsSameReferenceAs(reopened.Folders["Guides/Empty"]);

        await reopened.DeleteFolderAsync("Guides/Empty");
        IVault remaining = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(remaining.Folders.Keys.Single()).IsEqualTo("Guides");
    }

    /// <summary>Two snapshots can each remove a different child without losing the parent on reopen.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RemovingSiblingsFromSeparateVaults_PreservesParentOnce(bool moveLast)
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("support/docs/a.md", [1]);
        await fixture.Bucket.UploadFromBytesAsync("support/docs/b.md", [2]);
        IWritableVault first = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        IWritableVault second = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");

        await first.DeleteNoteAsync("docs/a.md");
        if (moveLast)
            await second.MoveNoteAsync("docs/b.md", "b.md");
        else
            await second.DeleteNoteAsync("docs/b.md");

        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(reopened.Folders.Keys.Single()).IsEqualTo("docs");
        await Assert.That(reopened.Folders["docs"].Files).IsEmpty();
        await Assert.That(reopened.Files.ContainsKey("b.md")).IsEqualTo(moveLast);
        await Assert.That(await fixture.Files.CountDocumentsAsync(new BsonDocument("filename", "support/docs/"))).IsEqualTo(1L);
    }

    /// <summary>A cached marker that disappeared cannot keep a folder alive in GridFS.</summary>
    [Test]
    public async Task DeleteLastChild_ReplacesMissingParentMarker()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await vault.CreateFolderAsync("docs");
        await vault.WriteNoteAsync("docs/a.md", Stream.Null);
        var marker = await fixture.Files.Find(new BsonDocument("filename", "docs/")).SingleAsync();
        await fixture.Bucket.DeleteAsync(marker["_id"]);
        ObjectId unrelated = await fixture.Bucket.UploadFromBytesAsync("docs/", [42]);

        await vault.DeleteNoteAsync("docs/a.md");

        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(reopened.Folders.Keys.Single()).IsEqualTo("docs");
        await Assert.That(reopened.Files).IsEmpty();
        await Assert.That((await fixture.Bucket.DownloadAsBytesAsync(unrelated)).Single()).IsEqualTo((byte)42);
    }

    /// <summary>Only empty entries with a Boolean marker belong to a folder's revision history.</summary>
    [Test]
    public async Task DeleteFolderAsync_PreservesUnrelatedEntriesWithTheSameTrailingSlash()
    {
        await using var fixture = new Fixture();
        const string filename = "support/Guides/";
        IWritableVault writer = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await writer.CreateFolderAsync("Guides");
        await fixture.BackdateUploadsAsync();
        ObjectId arrayFlag = await fixture.Bucket.UploadFromBytesAsync(filename, [], new GridFSUploadOptions
        {
            Metadata = new BsonDocument("moltenObsidianFolder", new BsonArray { true })
        });
        ObjectId unmarked = await fixture.Bucket.UploadFromBytesAsync(filename, []);
        ObjectId nonempty = await fixture.Bucket.UploadFromBytesAsync(filename, [42], new GridFSUploadOptions
        {
            Metadata = new BsonDocument("moltenObsidianFolder", true)
        });

        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(vault.Folders.Keys.Single()).IsEqualTo("Guides");
        await vault.DeleteFolderAsync("Guides");

        await AssertRevisionIdsAsync(fixture, filename, arrayFlag, unmarked, nonempty);
        await Assert.That((await fixture.Bucket.DownloadAsBytesAsync(nonempty)).Single()).IsEqualTo((byte)42);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That(reopened.Folders).IsEmpty();
        await Assert.That(reopened.Files).IsEmpty();
    }

    /// <summary>Recursive deletion removes the selected subtree without touching neighboring prefixes.</summary>
    [Test]
    public async Task DeleteFolderAsync_RemovesDescendantsAndHistoryWithinPrefixOnly()
    {
        await using var fixture = new Fixture();
        const string prefix = "v1.0/";
        string[] adjacent = ["v1.0/Guides-old/Start.md", "v1x0/Guides/Start.md", "v1.0-archive/Guides/Start.md"];
        foreach (string filename in adjacent)
            await fixture.Bucket.UploadFromBytesAsync(filename, [1]);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, prefix);
        await vault.CreateFolderAsync("Guides/Empty");
        await vault.WriteNoteAsync("Guides/More/Start.md", "first"u8.ToArray());
        await vault.WriteNoteAsync("Guides/More/Start.md", "second"u8.ToArray());
        await vault.WriteFileAsync("Guides/map.png", new byte[] { 2 });
        IVaultFolder folder = vault.Folders["Guides"];
        var events = TrackEvents(vault);

        await vault.DeleteFolderAsync("/Guides");

        await Assert.That(events.Single().Type).IsEqualTo(UpdateType.Remove);
        await Assert.That(events.Single().Entity).IsSameReferenceAs(folder);
        await Assert.That(vault.Folders.Keys.Single()).IsEqualTo("Guides-old");
        await Assert.That(vault.Root.Subfolders.Single()).IsSameReferenceAs(vault.Folders["Guides-old"]);
        await Assert.That(vault.Files.Keys.Single()).IsEqualTo("Guides-old/Start.md");
        await Assert.That(vault.Notes.Keys.Single()).IsEqualTo("Guides-old/Start.md");
        var stored = await fixture.Files.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        await Assert.That(stored.Select(f => f["filename"].AsString)).IsEquivalentTo(adjacent);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(3L);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(reopened.Files.Keys).IsEquivalentTo(adjacent);
    }

    /// <summary>Mutations validate exact paths and never use the extensionless note lookup fallback.</summary>
    [Test]
    public async Task Mutations_RejectInvalidPathsAndCollisionsBeforeWriting()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await vault.WriteNoteAsync("Guides/Start.md", Stream.Null);
        var events = TrackEvents(vault);
        foreach (string path in new[] { "/", "//name", "../private", "a//b", @"x\y", "C:/file" })
        {
            await Assert.That(async () => await vault.WriteFileAsync(path, Stream.Null)).Throws<ArgumentException>();
            await Assert.That(async () => await vault.CreateFolderAsync(path)).Throws<ArgumentException>();
            await Assert.That(async () => await vault.DeleteFolderAsync(path)).Throws<ArgumentException>();
        }
        await Assert.That(async () => await vault.WriteNoteAsync("file.txt", Stream.Null)).Throws<ArgumentException>();
        await Assert.That(async () => await vault.WriteNoteAsync("file.txt", Array.Empty<byte>())).Throws<ArgumentException>();
        await Assert.That(async () => await vault.DeleteNoteAsync("file.txt")).Throws<ArgumentException>();
        await Assert.That(async () => await vault.DeleteFileAsync("Guides/Start")).Throws<FileNotFoundException>();
        await Assert.That(async () => await vault.DeleteFolderAsync("Missing")).Throws<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.WriteFileAsync("Guides", Stream.Null)).Throws<InvalidOperationException>();
        await Assert.That(async () => await vault.CreateFolderAsync("Guides/Start.md/sub")).Throws<InvalidOperationException>();
        await Assert.That(events).IsEmpty();
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That(reopened.Files.Keys.Single()).IsEqualTo("support/Guides/Start.md");
    }

    /// <summary>A file occupying the prefix or one of its ancestors blocks all new descendants.</summary>
    [Test]
    [Arguments("support/", "support")]
    [Arguments("products/support/", "products")]
    [Arguments("products/support/", "products/support")]
    public async Task Mutations_RejectFileBlockingConfiguredPrefix(string prefix, string blocker)
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync(blocker, [42]);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, prefix);
        var events = TrackEvents(vault);
        using var content = new MemoryStream([1]);

        await Assert.That(async () => await vault.WriteFileAsync("Start.md", content)).Throws<IOException>();
        await Assert.That(async () => await vault.CreateFolderAsync("Empty")).Throws<IOException>();

        await Assert.That(content.Position).IsEqualTo(0L);
        await Assert.That(events).IsEmpty();
        await Assert.That(await fixture.Files.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(1L);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That((await reopened.Files[blocker].ReadBytesAsync()).Single()).IsEqualTo((byte)42);
    }

    /// <summary>Another writer's replacement and newly added child are protected from stale writes and deletes.</summary>
    [Test]
    public async Task Mutations_RejectStaleFilesAndSubtrees()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("Start.md", "old"u8.ToArray());
        await fixture.Bucket.UploadFromBytesAsync("media/map.png", [1]);
        await fixture.BackdateUploadsAsync();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var events = TrackEvents(vault);
        await fixture.Bucket.UploadFromBytesAsync("Start.md", "external"u8.ToArray());
        await fixture.Bucket.UploadFromBytesAsync("media/new.png", [2]);

        await Assert.That(async () => await vault.WriteNoteAsync("Start.md", Stream.Null)).Throws<IOException>();
        await Assert.That(async () => await vault.DeleteFileAsync("Start.md")).Throws<IOException>();
        await Assert.That(async () => await vault.DeleteFolderAsync("media")).Throws<IOException>();

        await Assert.That(events).IsEmpty();
        await Assert.That((await vault.Notes["Start.md"].ReadDocumentAsync()).Text).IsEqualTo("old");
        await Assert.That(vault.GetFile("media/new.png")).IsNull();
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That((await reopened.Notes["Start.md"].ReadDocumentAsync()).Text).IsEqualTo("external");
        await Assert.That(reopened.Folders["media"].Files).Count().IsEqualTo(2);
    }

    /// <summary>A publisher replacing the file during streaming invalidates only the in-flight upload.</summary>
    [Test]
    public async Task WriteFileAsync_ExternalOverwriteDuringUploadRemovesOnlyTheAttemptedRevision()
    {
        await using var fixture = new Fixture();
        const string filename = "support/Start.md";
        ObjectId first = await fixture.Bucket.UploadFromBytesAsync(filename, [1]);
        ObjectId second = await fixture.Bucket.UploadFromBytesAsync(filename, [2]);
        await fixture.BackdateUploadsAsync();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        var updates = TrackEvents(vault);
        ObjectId external = ObjectId.GenerateNewId();
        using var source = new RacingUpload(() =>
            fixture.Bucket.UploadFromBytesAsync(external, filename, "external"u8.ToArray()));

        await Assert.That(async () => await vault.WriteFileAsync("Start.md", source))
            .Throws<IOException>().WithMessageContaining("Start.md");

        await Assert.That(updates).IsEmpty();
        await AssertRevisionIdsAsync(fixture, filename, first, second, external);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(3L);
        await Assert.That((await fixture.Bucket.DownloadAsBytesAsync(first)).Single()).IsEqualTo((byte)1);
        await Assert.That((await fixture.Bucket.DownloadAsBytesAsync(second)).Single()).IsEqualTo((byte)2);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That((await reopened.Notes["Start.md"].ReadDocumentAsync()).Text).IsEqualTo("external");
    }

    /// <summary>Even a swap that leaves the previous winner unchanged must invalidate an in-flight write.</summary>
    [Test]
    public async Task WriteFileAsync_RejectsHistoricalReplacementDuringUpload()
    {
        await using var fixture = new Fixture();
        const string filename = "Start.md";
        ObjectId old = await fixture.Bucket.UploadFromBytesAsync(filename, [1]);
        ObjectId replacement = await fixture.Bucket.UploadFromBytesAsync("other.md", [2]);
        await fixture.BackdateUploadsAsync();
        ObjectId latest = await fixture.Bucket.UploadFromBytesAsync(filename, [3]);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var updates = TrackEvents(vault);
        using var source = new RacingUpload(async () =>
        {
            await fixture.Bucket.DeleteAsync(old);
            await fixture.Bucket.RenameAsync(replacement, filename);
        });

        await Assert.That(async () => await vault.WriteNoteAsync(filename, source)).Throws<IOException>();

        await Assert.That(updates).IsEmpty();
        await AssertRevisionIdsAsync(fixture, filename, latest, replacement);
        await Assert.That(await fixture.Chunks.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).IsEqualTo(2L);
    }

    /// <summary>Concurrent writes through a single instance serialize without duplicating the file or its parents.</summary>
    [Test]
    public async Task WriteFileAsync_ConcurrentWritesShareOneCanonicalFile()
    {
        await using var fixture = new Fixture();
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var events = TrackEvents(vault);
        const string path = "media/asset.bin";

        var writes = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(i => vault.WriteFileAsync(path, new[] { (byte)i }).AsTask()));

        IVaultFile file = vault.Files[path];
        await Assert.That(writes.All(w => ReferenceEquals(w, file))).IsTrue();
        await Assert.That(vault.Root.Subfolders.Single().Files.Single()).IsSameReferenceAs(file);
        await Assert.That(events.Count(e => e.Type == UpdateType.Add)).IsEqualTo(1);
        await Assert.That(events.Count(e => e.Type == UpdateType.Update)).IsEqualTo(5);
        await Assert.That(await fixture.Files.CountDocumentsAsync(new BsonDocument("filename", path))).IsEqualTo(6L);
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That((await reopened.Files[path].ReadBytesAsync()).Single()).IsEqualTo((await file.ReadBytesAsync()).Single());
    }

    /// <summary>The GitHub Wiki importer can populate an empty prefix with notes and binary attachments.</summary>
    [Test]
    public async Task ImportDirectoryAsync_PersistsNotesAndAttachments()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("other/index.md", []);
        IWritableVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "wiki");
        DirectoryInfo source = Directory.CreateTempSubdirectory("MoltenGridFsWiki-");
        byte[] image = [0, 1, 255, 8];
        try
        {
            await File.WriteAllTextAsync(Path.Join(source.FullName, "Home.md"), "![map](img/map.png)");
            DirectoryInfo assets = source.CreateSubdirectory("img");
            await File.WriteAllBytesAsync(Path.Join(assets.FullName, "map.png"), image);
            await GitHubWikiImporter.ImportDirectoryAsync(source, vault);
        }
        finally
        {
            source.Delete(recursive: true);
        }

        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "wiki");
        await Assert.That(reopened.Files.Keys).IsEquivalentTo(new[] { "index.md", "img/map.png" });
        await Assert.That((await reopened.Notes["index.md"].ReadDocumentAsync()).Text).IsEqualTo("![map](img/map.png)");
        await Assert.That((await reopened.Files["img/map.png"].ReadBytesAsync()).SequenceEqual(image)).IsTrue();
    }

    private sealed class RacingUpload(Func<Task> publish) : MemoryStream(new byte[600_000])
    {
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            await base.CopyToAsync(destination, bufferSize, cancellationToken);
            await publish();
        }
    }

    private sealed class InterruptedUpload : Stream
    {
        private int _remaining = 1024 * 1024;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining == 0) throw new IOException("Upload interrupted.");
            int read = Math.Min(_remaining, count);
            buffer.AsSpan(offset, read).Clear();
            _remaining -= read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
