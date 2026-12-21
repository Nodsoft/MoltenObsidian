using System.Collections.Concurrent;
using System.Text;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.InMemory;
#if NET11_0_OR_GREATER
using Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;
using Nodsoft.MoltenObsidian.Vaults.Sftp;
#endif

namespace Nodsoft.MoltenObsidian.Tests.Vaults;

/// <summary>Verifies the move contract across all writable vault providers.</summary>
public sealed class VaultMoveTests
{
    /// <summary>Writable providers available on the current target framework.</summary>
    public enum Provider
    {
        /// <summary>In-memory vault.</summary>
        InMemory,
        /// <summary>Local filesystem vault.</summary>
        FileSystem,
#if NET11_0_OR_GREATER
        /// <summary>Loopback SFTP vault.</summary>
        Sftp,
#endif
    }

    /// <summary>Moving a subtree updates every index and parent reference.</summary>
    [Test, MatrixDataSource]
    public async Task MoveFolder_UpdatesDescendantsAndHierarchy(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        IVaultFolder oldParent = vault.Folders["source"];
        IVaultFolder child = vault.Folders["source/tree/child"];
        IVaultFile file = vault.Files["source/tree/child/note.md"];
        var updates = TrackMoves(vault);

        IVaultFolder moved = await vault.MoveFolderAsync("/source/tree", "/target/renamed");

        await Assert.That(moved.Name).IsEqualTo("renamed");
        await Assert.That(moved.Path).IsEqualTo("target/renamed");
        await Assert.That(moved.Parent).IsSameReferenceAs(vault.Folders["target"]);
        await Assert.That(oldParent.Subfolders).DoesNotContain(moved);
        await Assert.That(moved.Parent!.Subfolders).Contains(moved);
        await Assert.That(vault.Folders["target/renamed"]).IsSameReferenceAs(moved);
        await Assert.That(vault.Folders["target/renamed/child"]).IsSameReferenceAs(child);
        await Assert.That(child.Parent).IsSameReferenceAs(moved);
        await Assert.That(child.Path).IsEqualTo("target/renamed/child");
        await Assert.That(vault.Files["target/renamed/child/note.md"]).IsSameReferenceAs(file);
        await Assert.That(vault.Notes[file.Path]).IsSameReferenceAs(file);
        await Assert.That(await ReadAsync(file)).IsEqualTo("note content");
        await Assert.That(vault.Folders.ContainsKey("source/tree")).IsFalse();
        await Assert.That(vault.Folders.Keys).DoesNotContain(x => x.StartsWith("source/tree/", StringComparison.Ordinal));
        await Assert.That(vault.Files.Keys).DoesNotContain(x => x.StartsWith("source/tree/", StringComparison.Ordinal));
        await Assert.That(vault.Notes.Keys).DoesNotContain(x => x.StartsWith("source/tree/", StringComparison.Ordinal));
        await Assert.That(vault.Files["target/renamed/child/asset.bin"].Path).IsEqualTo("target/renamed/child/asset.bin");
        await Assert.That(vault.Folders.ContainsKey("source/treehouse")).IsTrue();
        await Assert.That((await Assert.That(updates).HasSingleItem()).Entity).IsSameReferenceAs(moved);
        await fixture.AssertPhysicalMove("source/tree", "target/renamed", directory: true);

        // A second move exercises the relocated physical directory and updated indexes.
        await vault.MoveFolderAsync("target/renamed/child", "child");
        await Assert.That(await ReadAsync(vault.Notes["child/note.md"])).IsEqualTo("note content");
        await Assert.That(moved.Subfolders).IsEmpty();
    }

    /// <summary>Files and notes can move between folders and the root without losing content.</summary>
    [Test, MatrixDataSource]
    public async Task MoveFileOrNote_PreservesContentAndUpdatesParents(Provider provider, bool note)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        string source = note ? "source/tree/child/note.md" : "source/tree/child/asset.bin";
        string destination = note ? "target/renamed.MD" : "renamed.bin";
        IVaultFile original = vault.Files[source];
        IVaultFolder parent = original.Parent!;
        var updates = TrackMoves(vault);

        IVaultFile moved = note
            ? await vault.MoveNoteAsync("/" + source, "/" + destination)
            : await vault.MoveFileAsync(source, destination);

        await Assert.That(moved).IsSameReferenceAs(original);
        await Assert.That(moved.Path).IsEqualTo(destination);
        await Assert.That(moved.Name).IsEqualTo(destination.Split('/')[^1]);
        await Assert.That(moved.Parent).IsSameReferenceAs(note ? vault.Folders["target"] : vault.Root);
        await Assert.That(parent.Files).DoesNotContain(moved);
        await Assert.That(moved.Parent!.Files).HasSingleItem(x => ReferenceEquals(x, moved));
        await Assert.That(vault.Files.ContainsKey(source)).IsFalse();
        await Assert.That(vault.Notes.ContainsKey(source)).IsFalse();
        await Assert.That(vault.Files[destination]).IsSameReferenceAs(moved);
        await Assert.That(await ReadAsync(moved)).IsEqualTo(note ? "note content" : "binary content");
        if (note) await Assert.That(vault.Notes[destination]).IsSameReferenceAs(moved);
        await Assert.That((await Assert.That(updates).HasSingleItem()).Entity).IsSameReferenceAs(moved);
        await fixture.AssertPhysicalMove(source, destination);
    }

    /// <summary>File moves across Markdown extensions keep note types and indexes consistent.</summary>
    [Test, MatrixDataSource]
    public async Task MoveFile_ChangingExtensionUpdatesNoteTypeAndIndex(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        IVaultFile note = await vault.MoveFileAsync("source/tree/child/asset.bin", "target/asset.MD");
        await Assert.That(note).IsAssignableTo<IVaultNote>();
        await Assert.That(vault.Notes["target/asset.MD"]).IsSameReferenceAs(note);
        await Assert.That(note.ContentType).IsEqualTo("text/markdown");
        await Assert.That(await ReadAsync(note)).IsEqualTo("binary content");

        IVaultFile file = await vault.MoveFileAsync("target/asset.MD", "target/asset.txt");
        await Assert.That(file is IVaultNote).IsFalse();
        await Assert.That(vault.Notes.ContainsKey("target/asset.MD")).IsFalse();
        await Assert.That(vault.Notes.ContainsKey("target/asset.txt")).IsFalse();
        await Assert.That(file.ContentType).IsEqualTo("text/plain");
        await Assert.That(await ReadAsync(file)).IsEqualTo("binary content");
        await Assert.That(vault.Folders["target"].Files).HasSingleItem();
    }

    /// <summary>Moving an empty file, including changing its type, preserves its zero length.</summary>
    [Test, MatrixDataSource]
    public async Task MoveFile_EmptyContentIsPreserved(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        await fixture.Vault.MoveFileAsync("empty.bin", "target/empty.MD");
        await Assert.That(await ReadAsync(fixture.Vault.Notes["target/empty.MD"])).IsEqualTo("");
    }

    /// <summary>Entities created through the writable API can be moved immediately.</summary>
    [Test, MatrixDataSource]
    public async Task Move_NewlyWrittenEntitiesKeepCanonicalReferences(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        await vault.CreateFolderAsync("new/nested/folder");
        using MemoryStream content = new(Encoding.UTF8.GetBytes("new content"));
        IVaultNote original = await vault.WriteNoteAsync("new/nested/folder/new.md", content);
        await Assert.That(vault.Notes[original.Path]).IsSameReferenceAs(original);
        IVaultNote moved = await vault.MoveNoteAsync(original.Path, "new/nested/renamed.md");
        await Assert.That(moved).IsSameReferenceAs(original);
        await Assert.That(vault.Folders["new/nested"].Files).HasSingleItem();
        await Assert.That(vault.Folders["new/nested/folder"].Files).IsEmpty();
        await vault.MoveFolderAsync("new/nested", "target/new");
        await Assert.That(await ReadAsync(vault.Notes["target/new/renamed.md"])).IsEqualTo("new content");
        await Assert.That(vault.Folders["target/new/folder"].Path).IsEqualTo("target/new/folder");
    }

    /// <summary>Destination collisions never overwrite the existing source or destination.</summary>
    [Test, MatrixDataSource]
    public async Task Move_ExistingDestinationsNeverOverwrite(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        var updates = TrackMoves(vault);
        const string note = "source/tree/child/note.md";
        const string file = "source/tree/child/asset.bin";
        await Assert.That(async () => await vault.MoveFileAsync(file, note)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveNoteAsync(note, note)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFileAsync(file, "target")).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFolderAsync("source/tree", "target")).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFolderAsync("target", file)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await vault.MoveFolderAsync("source/tree", "source/tree")).ThrowsExactly<InvalidOperationException>();
        await Assert.That(await ReadAsync(vault.Notes[note])).IsEqualTo("note content");
        await Assert.That(await ReadAsync(vault.Files[file])).IsEqualTo("binary content");
        await Assert.That(updates).IsEmpty();
    }

    /// <summary>Missing sources and parents fail without changing the vault.</summary>
    [Test, MatrixDataSource]
    public async Task Move_MissingSourceOrParentLeavesVaultUnchanged(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        var updates = TrackMoves(vault);
        await Assert.That(async () => await vault.MoveFileAsync("missing.bin", "new.bin")).ThrowsExactly<FileNotFoundException>();
        await Assert.That(async () => await vault.MoveNoteAsync("missing.md", "new.md")).ThrowsExactly<FileNotFoundException>();
        await Assert.That(async () => await vault.MoveFolderAsync("missing", "new")).ThrowsExactly<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.MoveFolderAsync("source/tree", "missing/new")).ThrowsExactly<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.MoveFileAsync("source/tree/child/asset.bin", "missing/new.bin")).ThrowsExactly<DirectoryNotFoundException>();
        await Assert.That(async () => await vault.MoveNoteAsync("source/tree/child/note.md", "missing/new.md")).ThrowsExactly<DirectoryNotFoundException>();
        await Assert.That(await ReadAsync(vault.Notes["source/tree/child/note.md"])).IsEqualTo("note content");
        await Assert.That(vault.Folders.ContainsKey("source/tree")).IsTrue();
        await Assert.That(updates).IsEmpty();
    }

    /// <summary>Invalid paths and attempts to move a folder inside itself are rejected.</summary>
    [Test, MatrixDataSource]
    public async Task Move_InvalidPathsAndDescendantMovesAreRejected(Provider provider)
    {
        using var fixture = await MoveFixture.CreateAsync(provider);
        IWritableVault vault = fixture.Vault;
        var updates = TrackMoves(vault);
        string?[] invalidPaths = [null, "", " ", "/", "//target", "../outside", "target/../outside", "target/./new", "target//new", "target/", "C:/outside", @"target\new", "bad\0name", "target/new."];
        foreach (string? path in invalidPaths)
        {
            await Assert.That(async () => await vault.MoveFolderAsync(path!, "new")).ThrowsExactly<ArgumentException>();
            await Assert.That(async () => await vault.MoveFolderAsync("source/tree", path!)).ThrowsExactly<ArgumentException>();
            await Assert.That(async () => await vault.MoveFileAsync(path!, "new.bin")).ThrowsExactly<ArgumentException>();
            await Assert.That(async () => await vault.MoveFileAsync("source/tree/child/asset.bin", path!)).ThrowsExactly<ArgumentException>();
            await Assert.That(async () => await vault.MoveNoteAsync(path!, "new.md")).ThrowsExactly<ArgumentException>();
            await Assert.That(async () => await vault.MoveNoteAsync("source/tree/child/note.md", path!)).ThrowsExactly<ArgumentException>();
        }
        await Assert.That(async () => await vault.MoveFolderAsync("source/tree", "source/tree/child/new")).ThrowsExactly<ArgumentException>();
        await Assert.That(async () => await vault.MoveNoteAsync("source/tree/child/asset.bin", "new.md")).ThrowsExactly<ArgumentException>();
        await Assert.That(async () => await vault.MoveNoteAsync("source/tree/child/note.md", "new.txt")).ThrowsExactly<ArgumentException>();
        await Assert.That(vault.Folders.ContainsKey("source/tree")).IsTrue();
        await Assert.That(await ReadAsync(vault.Notes["source/tree/child/note.md"])).IsEqualTo("note content");
        await Assert.That(updates).IsEmpty();
    }

    /// <summary>Setup mode suppresses move notifications just like other writes.</summary>
    [Test]
    public async Task InMemory_SetupSuppressesMoveNotifications()
    {
        using var fixture = await MoveFixture.CreateAsync(Provider.InMemory);
        var vault = (InMemoryVault)fixture.Vault;
        vault.Setup = true;
        var updates = TrackMoves(vault);
        await vault.MoveNoteAsync("source/tree/child/note.md", "note.md");
        await vault.MoveFileAsync("source/tree/child/asset.bin", "asset.bin");
        await vault.MoveFolderAsync("source/tree", "tree");
        await Assert.That(updates).IsEmpty();
    }

    /// <summary>External filesystem renames update cached descendants and raise a move event.</summary>
    [Test]
    public async Task FileSystem_ExternalRenameUpdatesDescendantsAndEmitsOneMove()
    {
        using var fixture = await MoveFixture.CreateAsync(Provider.FileSystem);
        IWritableVault vault = fixture.Vault;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = TrackMoves(vault);
        vault.VaultUpdate += (_, e) =>
        {
            if (e.Type == UpdateType.Move) completion.TrySetResult();
            return ValueTask.CompletedTask;
        };
        Directory.Move(Path.Join(fixture.DirectoryPath, "source/tree"), Path.Join(fixture.DirectoryPath, "source/renamed"));
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current!.Execution.CancellationToken);
        await Assert.That((await Assert.That(updates).HasSingleItem()).Entity.Path).IsEqualTo("source/renamed");
        await Assert.That(vault.Folders.ContainsKey("source/tree/child")).IsFalse();
        await Assert.That(await ReadAsync(vault.Notes["source/renamed/child/note.md"])).IsEqualTo("note content");
        await Assert.That(vault.Folders["source"].Subfolders).Contains(vault.Folders["source/renamed"]);
    }

    private static ConcurrentQueue<VaultUpdateEventArgs> TrackMoves(IVault vault)
    {
        ConcurrentQueue<VaultUpdateEventArgs> events = new();
        vault.VaultUpdate += (_, e) =>
        {
            if (e.Type == UpdateType.Move) events.Enqueue(e);
            return ValueTask.CompletedTask;
        };
        return events;
    }

    private static async Task<string> ReadAsync(IVaultFile file)
    {
        await using Stream stream = await file.OpenReadAsync();
        using StreamReader reader = new(stream);
        return await reader.ReadToEndAsync();
    }

    private sealed class MoveFixture(IWritableVault vault, string? directoryPath, IDisposable? server = null) : IDisposable
    {
        public IWritableVault Vault { get; } = vault;
        public string? DirectoryPath { get; } = directoryPath;

        public static async Task<MoveFixture> CreateAsync(Provider provider)
        {
            string[] folders = ["source/tree/child", "source/treehouse", "target"];
            var files = new Dictionary<string, string>
            {
                ["source/tree/child/note.md"] = "note content",
                ["source/tree/child/asset.bin"] = "binary content",
                ["empty.bin"] = ""
            };
            async Task PopulateDirectoryAsync(string path)
            {
                foreach (string folder in folders) Directory.CreateDirectory(Path.Join(path, folder));
                foreach (var file in files) await File.WriteAllTextAsync(Path.Join(path, file.Key), file.Value);
            }

            if (provider == Provider.FileSystem)
            {
                string path = Path.Join(Path.GetTempPath(), "MoltenObsidian-Move-" + Guid.NewGuid().ToString("N"));
                await PopulateDirectoryAsync(path);
                return new(FileSystemVault.FromDirectory(new(path)), path);
            }
#if NET11_0_OR_GREATER
            if (provider == Provider.Sftp)
            {
                var sftp = new SftpServerFixture(writable: true);
                try
                {
                    await PopulateDirectoryAsync(sftp.VaultDirectory);
                    var remote = await WritableSftpRemoteVault.OpenAsync(sftp.Options(), TestContext.Current!.Execution.CancellationToken);
                    return new(remote, sftp.VaultDirectory, sftp);
                }
                catch
                {
                    await sftp.DisposeAsync();
                    throw;
                }
            }
#endif
            var memory = new InMemoryVault("Move tests", setup: true);
            foreach (string folder in folders) await memory.CreateFolderAsync(folder);
            foreach (var file in files)
            {
                using MemoryStream content = new(Encoding.UTF8.GetBytes(file.Value));
                await memory.WriteFileAsync(file.Key, content);
            }
            memory.Setup = false;
            return new(memory, null);
        }

        public async Task AssertPhysicalMove(string source, string destination, bool directory = false)
        {
            if (DirectoryPath is null) return;
            await Assert.That(Path.Exists(Path.Join(DirectoryPath, source))).IsFalse();
            await Assert.That(directory ? Directory.Exists(Path.Join(DirectoryPath, destination)) : File.Exists(Path.Join(DirectoryPath, destination))).IsTrue();
        }

        public void Dispose()
        {
            if (Vault is IDisposable disposable) disposable.Dispose();
            foreach (IDisposable file in Vault.Files.Values.OfType<IDisposable>()) file.Dispose();
            if (server is not null) server.Dispose();
            else if (DirectoryPath is not null) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
