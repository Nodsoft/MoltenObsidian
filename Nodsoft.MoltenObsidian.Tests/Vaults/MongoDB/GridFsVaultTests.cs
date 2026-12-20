using System.Collections.Concurrent;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.MongoDB;

/// <summary>Exercises the vault provider against a real GridFS bucket.</summary>
public sealed partial class GridFsVaultTests
{
    private const string BucketName = "handbooks";

    /// <summary>The registered vault exposes only valid descendants of the selected prefix.</summary>
    [Test]
    public async Task Registration_SelectsHandbookAndBuildsHierarchy()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("support/Guides/Start.md", "# Start"u8.ToArray());
        await fixture.Bucket.UploadFromBytesAsync("support/Guides/map.png", [1, 2]);
        await fixture.Bucket.UploadFromBytesAsync("support-archive/Guides/Start.md", "archive"u8.ToArray());
        await fixture.Bucket.UploadFromBytesAsync("Support/Private.md", []);
        await fixture.Bucket.UploadFromBytesAsync("support/../Private.md", []);
        await fixture.Bucket.UploadFromBytesAsync("support//Private.md", []);
        await fixture.Bucket.UploadFromBytesAsync(@"support/Guides\..\Private.md", []);

        using ServiceProvider services = new ServiceCollection()
            .AddSingleton(fixture.Database)
            .AddMoltenObsidianGridFsVault(sp => sp.GetRequiredService<IMongoDatabase>(),
                bucketName: BucketName, pathPrefix: "support/")
            .BuildServiceProvider();

        IVault vault = services.GetRequiredService<IVault>();
        await Assert.That(services.GetRequiredService<IVault>()).IsSameReferenceAs(vault);
        await Assert.That(services.GetRequiredService<IWritableVault>()).IsSameReferenceAs(vault);
        await Assert.That(vault.Files.Keys).IsEquivalentTo(new[] { "Guides/Start.md", "Guides/map.png" });
        await Assert.That(vault.Notes.Keys).IsEquivalentTo(new[] { "Guides/Start.md" });
        await Assert.That(vault.GetFile("../Private.md")).IsNull();
        await Assert.That(vault.GetFile("support-archive/Guides/Start.md")).IsNull();

        IVaultFolder guides = vault.GetFolder("Guides")!;
        await Assert.That(vault.Root.Subfolders.Single()).IsSameReferenceAs(guides);
        await Assert.That(guides.Parent).IsSameReferenceAs(vault.Root);
        await Assert.That(guides.Files.Select(file => file.Path)).IsEquivalentTo(vault.Files.Keys);
        foreach (var file in guides.Files)
            await Assert.That(file).IsSameReferenceAs(vault.Files[file.Path]);
        IVaultNote note = vault.Notes["Guides/Start.md"];
        await Assert.That(note).IsSameReferenceAs(vault.GetFile(note.Path));
        await Assert.That(note.ResolveRelativeLink("Guides/Start")).IsSameReferenceAs(note);
        await Assert.That(note.Parent).IsSameReferenceAs(guides);
        await Assert.That(note.Vault).IsSameReferenceAs(vault);
        await Assert.That(note.ContentType).IsEqualTo("text/markdown");
        await Assert.That(note.ResolveRelativeLink("map.png")).IsSameReferenceAs(vault.Files["Guides/map.png"]);
        await Assert.That(vault.Files["Guides/map.png"].ContentType).IsEqualTo("image/png");
        await Assert.That((await note.ReadDocumentAsync()).Text).IsEqualTo("# Start");
    }

    /// <summary>Each registration shares one vault across interfaces within its service provider.</summary>
    [Test]
    public async Task Registration_MultiplePrefixesResolveMatchingReadersAndWriters()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("support/Start.md", "Support"u8.ToArray());
        await fixture.Bucket.UploadFromBytesAsync("sales/Start.md", "Sales"u8.ToArray());
        var services = new ServiceCollection()
            .AddMoltenObsidianGridFsVault(_ => fixture.Database, BucketName, "support/")
            .AddMoltenObsidianGridFsVault(_ => fixture.Database, BucketName, "sales/");

        using var provider = services.BuildServiceProvider();
        var readers = provider.GetServices<IVault>().ToArray();
        var writers = provider.GetServices<IWritableVault>().ToArray();
        await Assert.That(readers.Length).IsEqualTo(2);
        await Assert.That(writers.Length).IsEqualTo(2);
        await Assert.That(readers[0]).IsSameReferenceAs(writers[0]);
        await Assert.That(readers[1]).IsSameReferenceAs(writers[1]);
        await Assert.That((await readers[0].Notes["Start.md"].ReadDocumentAsync()).Text).IsEqualTo("Support");
        await Assert.That((await readers[1].Notes["Start.md"].ReadDocumentAsync()).Text).IsEqualTo("Sales");

        using var otherProvider = services.BuildServiceProvider();
        await Assert.That(ReferenceEquals(otherProvider.GetRequiredService<IVault>(), readers[1])).IsFalse();
    }

    /// <summary>Browsing never touches chunks, and each stream reads only the requested file.</summary>
    [Test]
    public async Task OpenReadAsync_StreamsOnlySelectedAttachmentOnDemand()
    {
        await using var fixture = new Fixture(monitorReads: true);
        byte[] bytes = new byte[8193];
        new Random(42).NextBytes(bytes);
        ObjectId id = await fixture.Bucket.UploadFromBytesAsync("media/video.bin", bytes, new GridFSUploadOptions
        {
            ChunkSizeBytes = 1024,
            Metadata = new BsonDocument("contentType", "video/mp4")
        });
        await fixture.Bucket.UploadFromBytesAsync("media/other.bin", bytes);
        fixture.Reads.Clear();

        IVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        IVaultFile video = vault.Files["media/video.bin"];
        await Assert.That(vault.GetFolder("media")!.Files).Count().IsEqualTo(2);
        await Assert.That(video.ContentType).IsEqualTo("video/mp4");
        await Assert.That(fixture.Reads.Select(r => r.Collection).Distinct())
            .IsEquivalentTo(new[] { BucketName + ".files" });

        await using Stream first = await video.OpenReadAsync();
        await Assert.That(fixture.Reads.Any(r => r.Collection == BucketName + ".chunks")).IsFalse();
        await Assert.That(first.ReadByte()).IsEqualTo((int)bytes[0]);
        await Assert.That((await video.ReadBytesAsync()).SequenceEqual(bytes)).IsTrue();
        byte[] remainder = new byte[bytes.Length - 1];
        await first.ReadExactlyAsync(remainder);
        await Assert.That(remainder.SequenceEqual(bytes.Skip(1))).IsTrue();
        var chunkIds = fixture.Reads.Where(r => r.Collection == BucketName + ".chunks")
            .Select(r => r.FileId.AsObjectId).Distinct();
        await Assert.That(chunkIds.Single()).IsEqualTo(id);
    }

    /// <summary>Note identity is independent of the selected revision's content type.</summary>
    [Test]
    public async Task OpenAsync_MapsNestedNotesAndHandlesMissingContentTypes()
    {
        await using var fixture = new Fixture();
        const string prefix = "products/v1.0 [en]+/";
        await fixture.Bucket.UploadFromBytesAsync(prefix + "Guides/More/Start.MD", "hello"u8.ToArray(),
            new GridFSUploadOptions { Metadata = new BsonDocument("contentType", "text/plain") });
        await fixture.Bucket.UploadFromBytesAsync(prefix + "Guides/map.png", [],
            new GridFSUploadOptions { Metadata = new BsonDocument("contentType", 42) });
        await fixture.Bucket.UploadFromBytesAsync(prefix + "unknown", [],
            new GridFSUploadOptions { Metadata = new BsonDocument("contentType", " ") });

        IVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, prefix);
        IVaultNote note = vault.Notes["Guides/More/Start.MD"];
        await Assert.That(note.NoteName).IsEqualTo("Start");
        await Assert.That(note.ContentType).IsEqualTo("text/plain");
        await Assert.That(note.Parent!.Parent).IsSameReferenceAs(vault.GetFolder("Guides"));
        await Assert.That(note.ResolveRelativeLink("map.png")).IsSameReferenceAs(vault.Files["Guides/map.png"]);
        await Assert.That(vault.Files["Guides/map.png"].ContentType).IsEqualTo("image/png");
        await Assert.That(vault.Root.Files.Single().ContentType).IsEqualTo("application/octet-stream");
    }

    /// <summary>Only the implicit Markdown suffix is case-insensitive, and exact files take precedence.</summary>
    [Test]
    public async Task GetFile_QualifiedWikilinksMatchMixedCaseMarkdownExtensions()
    {
        await using var fixture = new Fixture();
        foreach (var name in new[] { "Start.MD", "Next.Md", "End.mD", "Map", "Map.MD", "Both.md", "Both.MD" })
            await fixture.Bucket.UploadFromBytesAsync("Guides/" + name, []);

        IVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        var note = vault.Notes["Guides/Next.Md"];
        await Assert.That(note.ResolveRelativeLink("Guides/Start")).IsSameReferenceAs(vault.Notes["Guides/Start.MD"]);
        await Assert.That(vault.GetFile("Guides/Next")).IsSameReferenceAs(note);
        await Assert.That(vault.GetFile("Guides/End")).IsSameReferenceAs(vault.Notes["Guides/End.mD"]);
        await Assert.That(vault.GetFile("guides/Start")).IsNull();
        await Assert.That(vault.GetFile("Guides/start")).IsNull();
        await Assert.That(vault.GetFile("Guides/Map")).IsSameReferenceAs(vault.Files["Guides/Map"]);
        await Assert.That(vault.GetFile("Guides/Both")).IsSameReferenceAs(vault.Notes["Guides/Both.md"]);
        await Assert.That(vault.GetFile("Guides/Both.MD")).IsSameReferenceAs(vault.Notes["Guides/Both.MD"]);
    }

    /// <summary>Reopening sees replacements, and deleting a pinned revision reports its vault path.</summary>
    [Test]
    public async Task OpenAsync_PinsOriginalRevisionUntilReopened()
    {
        await using var fixture = new Fixture();
        const string filename = "support/Guides/Start.md";
        const string path = "Guides/Start.md";
        ObjectId original = ObjectId.Parse("000000000000000000000002");
        ObjectId replacement = ObjectId.Parse("000000000000000000000001");
        await fixture.Bucket.UploadFromBytesAsync(original, filename, "first"u8.ToArray());
        await fixture.BackdateUploadsAsync();
        IVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");

        await fixture.Bucket.UploadFromBytesAsync(replacement, filename, "second"u8.ToArray());
        IVault reopened = await GridFsVault.OpenAsync(fixture.Database, BucketName, "support");
        await Assert.That((await vault.Notes[path].ReadDocumentAsync()).Text).IsEqualTo("first");
        await Assert.That((await reopened.Notes[path].ReadDocumentAsync()).Text).IsEqualTo("second");

        await using Stream pending = await vault.Notes[path].OpenReadAsync();
        using Stream pendingSync = await vault.Notes[path].OpenReadAsync();
        await fixture.Bucket.DeleteAsync(original);
        await Assert.That(async () => await vault.Notes[path].OpenReadAsync())
            .Throws<FileNotFoundException>().WithMessageContaining(path);
        await Assert.That(async () => await pending.ReadAsync(new byte[8]))
            .Throws<IOException>().WithMessageContaining(path);
        await Assert.That(() => pendingSync.ReadByte()).Throws<IOException>().WithMessageContaining(path);
    }

    /// <summary>Numeric IDs distinguish MongoDB sort order from lexical and insertion order.</summary>
    [Test]
    public async Task OpenAsync_EqualUploadDatesSelectHighestBsonId()
    {
        await using var fixture = new Fixture();
        var bucket = new GridFSBucket<BsonValue>(fixture.Database, new GridFSBucketOptions { BucketName = BucketName });
        await bucket.UploadFromBytesAsync(10, "note.md", "ten"u8.ToArray());
        await bucket.UploadFromBytesAsync(2, "note.md", "two"u8.ToArray());
        await fixture.BackdateUploadsAsync();

        IVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName);
        await Assert.That((await vault.Notes["note.md"].ReadDocumentAsync()).Text).IsEqualTo("ten");
    }

    /// <summary>A prefix is a literal directory boundary, even when it contains regex metacharacters.</summary>
    [Test]
    public async Task OpenAsync_UnmatchedPrefixProducesEmptyRoot()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("v1x0/Start.md", []);
        await fixture.Bucket.UploadFromBytesAsync("v1.0-archive/Start.md", []);

        IVault vault = await GridFsVault.OpenAsync(fixture.Database, BucketName, "v1.0");
        await Assert.That(vault.Files).IsEmpty();
        await Assert.That(vault.Notes).IsEmpty();
        await Assert.That(vault.Folders).IsEmpty();
        await Assert.That(vault.Root.Files).IsEmpty();
        await Assert.That(vault.Root.Subfolders).IsEmpty();
        await Assert.That(vault.GetFolder(null)).IsSameReferenceAs(vault.Root);
    }

    /// <summary>Ambiguous file and directory names cannot form a vault tree.</summary>
    [Test]
    public async Task OpenAsync_FileOverlapsFolder_Throws()
    {
        await using var fixture = new Fixture();
        await fixture.Bucket.UploadFromBytesAsync("Guides", []);
        await fixture.Bucket.UploadFromBytesAsync("Guides/Start.md", []);

        await Assert.That(async () => await GridFsVault.OpenAsync(fixture.Database, BucketName))
            .Throws<InvalidDataException>();
    }

    private static ConcurrentQueue<VaultUpdateEventArgs> TrackEvents(IVault vault)
    {
        ConcurrentQueue<VaultUpdateEventArgs> events = new();
        vault.VaultUpdate += (_, update) =>
        {
            events.Enqueue(update);
            return ValueTask.CompletedTask;
        };
        return events;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly MongoClient _client;
        private readonly string _name = $"moltenobsidian_test_{Guid.NewGuid():N}";

        public IMongoDatabase Database { get; }
        public GridFSBucket Bucket { get; }
        public IMongoCollection<BsonDocument> Files => Database.GetCollection<BsonDocument>(BucketName + ".files");
        public IMongoCollection<BsonDocument> Chunks => Database.GetCollection<BsonDocument>(BucketName + ".chunks");
        public ConcurrentQueue<(string Collection, BsonValue FileId)> Reads { get; } = new();

        public Fixture(bool monitorReads = false)
        {
            string? uri = Environment.GetEnvironmentVariable("MOLTENOBSIDIAN_MONGODB_URI");
            Skip.Unless(!string.IsNullOrWhiteSpace(uri), "Set MOLTENOBSIDIAN_MONGODB_URI to run GridFS integration tests.");
            MongoClientSettings settings = MongoClientSettings.FromConnectionString(uri);
            if (monitorReads)
            {
                settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(command =>
                {
                    if (command.DatabaseNamespace.DatabaseName != _name || command.CommandName is not ("find" or "aggregate"))
                        return;

                    string collection = command.Command[command.CommandName].AsString;
                    BsonValue id = command.Command.GetValue("filter", BsonNull.Value) is BsonDocument filter
                        ? filter.GetValue("files_id", BsonNull.Value)
                        : BsonNull.Value;
                    Reads.Enqueue((collection, id));
                });
            }

            _client = new MongoClient(settings);
            Database = _client.GetDatabase(_name);
            Bucket = new GridFSBucket(Database, new GridFSBucketOptions { BucketName = BucketName });
        }

        public Task BackdateUploadsAsync() => Files
            .UpdateManyAsync(FilterDefinition<BsonDocument>.Empty, Builders<BsonDocument>.Update.Set("uploadDate", DateTime.UnixEpoch));

        public async ValueTask DisposeAsync()
        {
            using (_client)
                await _client.DropDatabaseAsync(_name);
        }
    }
}
