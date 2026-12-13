using System.Collections.Concurrent;
using System.Text;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Tests.Vaults;

/// <summary>Verifies the move contract across all writable vault providers.</summary>
public sealed class VaultMoveTests
{
    /// <summary>Moving a subtree updates every index and parent reference.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveFolder_UpdatesDescendantsAndHierarchy(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        IVaultFolder oldParent = vault.Folders["source"];
        IVaultFolder child = vault.Folders["source/tree/child"];
        IVaultFile file = vault.Files["source/tree/child/note.md"];
        var updates = TrackMoves(vault);

        IVaultFolder moved = await vault.MoveFolderAsync("/source/tree", "/target/renamed");

        Assert.Equal("renamed", moved.Name);
        Assert.Equal("target/renamed", moved.Path);
        Assert.Same(vault.Folders["target"], moved.Parent);
        Assert.DoesNotContain(moved, oldParent.Subfolders);
        Assert.Contains(moved, moved.Parent!.Subfolders);
        Assert.Same(moved, vault.Folders["target/renamed"]);
        Assert.Same(child, vault.Folders["target/renamed/child"]);
        Assert.Same(moved, child.Parent);
        Assert.Equal("target/renamed/child", child.Path);
        Assert.Same(file, vault.Files["target/renamed/child/note.md"]);
        Assert.Same(file, vault.Notes[file.Path]);
        Assert.Equal("note content", await ReadAsync(file));
        Assert.False(vault.Folders.ContainsKey("source/tree"));
        Assert.DoesNotContain(vault.Folders.Keys, x => x.StartsWith("source/tree/", StringComparison.Ordinal));
        Assert.DoesNotContain(vault.Files.Keys, x => x.StartsWith("source/tree/", StringComparison.Ordinal));
        Assert.DoesNotContain(vault.Notes.Keys, x => x.StartsWith("source/tree/", StringComparison.Ordinal));
        Assert.Equal("target/renamed/child/asset.bin", vault.Files["target/renamed/child/asset.bin"].Path);
        Assert.True(vault.Folders.ContainsKey("source/treehouse"));
        Assert.Same(moved, Assert.Single(updates).Entity);
        fixture.AssertPhysicalMove("source/tree", "target/renamed", directory: true);

        // A second move exercises the relocated physical directory and updated indexes.
        await vault.MoveFolderAsync("target/renamed/child", "child");
        Assert.Equal("note content", await ReadAsync(vault.Notes["child/note.md"]));
        Assert.Empty(moved.Subfolders);
    }

    /// <summary>Files and notes can move between folders and the root without losing content.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MoveFileOrNote_PreservesContentAndUpdatesParents(bool fileSystem, bool note)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        string source = note ? "source/tree/child/note.md" : "source/tree/child/asset.bin";
        string destination = note ? "target/renamed.MD" : "renamed.bin";
        IVaultFile original = vault.Files[source];
        IVaultFolder parent = original.Parent!;
        var updates = TrackMoves(vault);

        IVaultFile moved = note
            ? await vault.MoveNoteAsync("/" + source, "/" + destination)
            : await vault.MoveFileAsync(source, destination);

        Assert.Same(original, moved);
        Assert.Equal(destination, moved.Path);
        Assert.Equal(destination.Split('/')[^1], moved.Name);
        Assert.Same(note ? vault.Folders["target"] : vault.Root, moved.Parent);
        Assert.DoesNotContain(moved, parent.Files);
        Assert.Single(moved.Parent!.Files, x => ReferenceEquals(x, moved));
        Assert.False(vault.Files.ContainsKey(source));
        Assert.False(vault.Notes.ContainsKey(source));
        Assert.Same(moved, vault.Files[destination]);
        Assert.Equal(note ? "note content" : "binary content", await ReadAsync(moved));
        if (note) Assert.Same(moved, vault.Notes[destination]);
        Assert.Same(moved, Assert.Single(updates).Entity);
        fixture.AssertPhysicalMove(source, destination);
    }

    /// <summary>File moves across Markdown extensions keep note types and indexes consistent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveFile_ChangingExtensionUpdatesNoteTypeAndIndex(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        IVaultFile note = await vault.MoveFileAsync("source/tree/child/asset.bin", "target/asset.MD");
        Assert.IsAssignableFrom<IVaultNote>(note);
        Assert.Same(note, vault.Notes["target/asset.MD"]);
        Assert.Equal("text/markdown", note.ContentType);
        Assert.Equal("binary content", await ReadAsync(note));

        IVaultFile file = await vault.MoveFileAsync("target/asset.MD", "target/asset.txt");
        Assert.False(file is IVaultNote);
        Assert.False(vault.Notes.ContainsKey("target/asset.MD"));
        Assert.False(vault.Notes.ContainsKey("target/asset.txt"));
        Assert.Equal("text/plain", file.ContentType);
        Assert.Equal("binary content", await ReadAsync(file));
        Assert.Single(vault.Folders["target"].Files);
    }

    /// <summary>Moving an empty file, including changing its type, preserves its zero length.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveFile_EmptyContentIsPreserved(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        await fixture.Vault.MoveFileAsync("empty.bin", "target/empty.MD");
        Assert.Equal("", await ReadAsync(fixture.Vault.Notes["target/empty.MD"]));
    }

    /// <summary>Entities created through the writable API can be moved immediately.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_NewlyWrittenEntitiesKeepCanonicalReferences(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        await vault.CreateFolderAsync("new/nested/folder");
        using MemoryStream content = new(Encoding.UTF8.GetBytes("new content"));
        IVaultNote original = await vault.WriteNoteAsync("new/nested/folder/new.md", content);
        Assert.Same(original, vault.Notes[original.Path]);
        IVaultNote moved = await vault.MoveNoteAsync(original.Path, "new/nested/renamed.md");
        Assert.Same(original, moved);
        Assert.Single(vault.Folders["new/nested"].Files);
        Assert.Empty(vault.Folders["new/nested/folder"].Files);
        await vault.MoveFolderAsync("new/nested", "target/new");
        Assert.Equal("new content", await ReadAsync(vault.Notes["target/new/renamed.md"]));
        Assert.Equal("target/new/folder", vault.Folders["target/new/folder"].Path);
    }

    /// <summary>Destination collisions never overwrite the existing source or destination.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_ExistingDestinationsNeverOverwrite(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        var updates = TrackMoves(vault);
        const string note = "source/tree/child/note.md";
        const string file = "source/tree/child/asset.bin";
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await vault.MoveFileAsync(file, note));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await vault.MoveNoteAsync(note, note));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await vault.MoveFileAsync(file, "target"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await vault.MoveFolderAsync("source/tree", "target"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await vault.MoveFolderAsync("target", file));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await vault.MoveFolderAsync("source/tree", "source/tree"));
        Assert.Equal("note content", await ReadAsync(vault.Notes[note]));
        Assert.Equal("binary content", await ReadAsync(vault.Files[file]));
        Assert.Empty(updates);
    }

    /// <summary>Missing sources and parents fail without changing the vault.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_MissingSourceOrParentLeavesVaultUnchanged(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        var updates = TrackMoves(vault);
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await vault.MoveFileAsync("missing.bin", "new.bin"));
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await vault.MoveNoteAsync("missing.md", "new.md"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await vault.MoveFolderAsync("missing", "new"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await vault.MoveFolderAsync("source/tree", "missing/new"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await vault.MoveFileAsync("source/tree/child/asset.bin", "missing/new.bin"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await vault.MoveNoteAsync("source/tree/child/note.md", "missing/new.md"));
        Assert.Equal("note content", await ReadAsync(vault.Notes["source/tree/child/note.md"]));
        Assert.True(vault.Folders.ContainsKey("source/tree"));
        Assert.Empty(updates);
    }

    /// <summary>Invalid paths and attempts to move a folder inside itself are rejected.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_InvalidPathsAndDescendantMovesAreRejected(bool fileSystem)
    {
        using var fixture = await MoveFixture.CreateAsync(fileSystem);
        IWritableVault vault = fixture.Vault;
        var updates = TrackMoves(vault);
        string?[] invalidPaths = [null, "", " ", "/", "//target", "../outside", "target/../outside", "target/./new", "target//new", "target/", "C:/outside", @"target\new", "bad\0name", "target/new."];
        foreach (string? path in invalidPaths)
        {
            await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveFolderAsync(path!, "new"));
            await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveFolderAsync("source/tree", path!));
            await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveFileAsync(path!, "new.bin"));
            await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveFileAsync("source/tree/child/asset.bin", path!));
            await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveNoteAsync(path!, "new.md"));
            await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveNoteAsync("source/tree/child/note.md", path!));
        }
        await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveFolderAsync("source/tree", "source/tree/child/new"));
        await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveNoteAsync("source/tree/child/asset.bin", "new.md"));
        await Assert.ThrowsAsync<ArgumentException>(async () => await vault.MoveNoteAsync("source/tree/child/note.md", "new.txt"));
        Assert.True(vault.Folders.ContainsKey("source/tree"));
        Assert.Equal("note content", await ReadAsync(vault.Notes["source/tree/child/note.md"]));
        Assert.Empty(updates);
    }

    /// <summary>Setup mode suppresses move notifications just like other writes.</summary>
    [Fact]
    public async Task InMemory_SetupSuppressesMoveNotifications()
    {
        using var fixture = await MoveFixture.CreateAsync(false);
        var vault = (InMemoryVault)fixture.Vault;
        vault.Setup = true;
        var updates = TrackMoves(vault);
        await vault.MoveNoteAsync("source/tree/child/note.md", "note.md");
        await vault.MoveFileAsync("source/tree/child/asset.bin", "asset.bin");
        await vault.MoveFolderAsync("source/tree", "tree");
        Assert.Empty(updates);
    }

    /// <summary>External filesystem renames update cached descendants and raise a move event.</summary>
    [Fact]
    public async Task FileSystem_ExternalRenameUpdatesDescendantsAndEmitsOneMove()
    {
        using var fixture = await MoveFixture.CreateAsync(true);
        IWritableVault vault = fixture.Vault;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = TrackMoves(vault);
        vault.VaultUpdate += (_, e) =>
        {
            if (e.Type == UpdateType.Move) completion.TrySetResult();
            return ValueTask.CompletedTask;
        };
        Directory.Move(Path.Join(fixture.DirectoryPath, "source/tree"), Path.Join(fixture.DirectoryPath, "source/renamed"));
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("source/renamed", Assert.Single(updates).Entity.Path);
        Assert.False(vault.Folders.ContainsKey("source/tree/child"));
        Assert.Equal("note content", await ReadAsync(vault.Notes["source/renamed/child/note.md"]));
        Assert.Contains(vault.Folders["source/renamed"], vault.Folders["source"].Subfolders);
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

    private sealed class MoveFixture(IWritableVault vault, string? directoryPath) : IDisposable
    {
        public IWritableVault Vault { get; } = vault;
        public string? DirectoryPath { get; } = directoryPath;

        public static async Task<MoveFixture> CreateAsync(bool fileSystem)
        {
            string[] folders = ["source/tree/child", "source/treehouse", "target"];
            var files = new Dictionary<string, string>
            {
                ["source/tree/child/note.md"] = "note content",
                ["source/tree/child/asset.bin"] = "binary content",
                ["empty.bin"] = ""
            };
            if (fileSystem)
            {
                string path = Path.Join(Path.GetTempPath(), "MoltenObsidian-Move-" + Guid.NewGuid().ToString("N"));
                foreach (string folder in folders) Directory.CreateDirectory(Path.Join(path, folder));
                foreach (var file in files) await File.WriteAllTextAsync(Path.Join(path, file.Key), file.Value);
                return new(FileSystemVault.FromDirectory(new(path)), path);
            }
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

        public void AssertPhysicalMove(string source, string destination, bool directory = false)
        {
            if (DirectoryPath is null) return;
            Assert.False(Path.Exists(Path.Join(DirectoryPath, source)));
            Assert.True(directory ? Directory.Exists(Path.Join(DirectoryPath, destination)) : File.Exists(Path.Join(DirectoryPath, destination)));
        }

        public void Dispose()
        {
            if (Vault is IDisposable disposable) disposable.Dispose();
            foreach (IDisposable file in Vault.Files.Values.OfType<IDisposable>()) file.Dispose();
            if (DirectoryPath is not null) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
