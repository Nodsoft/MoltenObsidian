#if NET11_0_OR_GREATER
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using Nodsoft.MoltenObsidian.Vaults.Sftp;
using static Nodsoft.MoltenObsidian.Tests.Vaults.Sftp.SftpServerFixture;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Exercises the writable provider against an isolated disk-backed SFTP server.</summary>
public sealed class WritableSftpIntegrationTests
{
	private static CancellationToken Cancellation => TestContext.Current!.Execution.CancellationToken;
	private const string ManifestName = RemoteVaultManifest.ManifestFileName;

	/// <summary>Both service interfaces share one writer. The read-only provider still sees only published files.</summary>
	[Test]
	public async Task Registration_InitializesEmptyRootOnce()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var services = new ServiceCollection().AddMoltenObsidianWritableSftpVault(server.Configure).BuildServiceProvider();
		var writer = services.GetRequiredService<IWritableVault>();
		await Assert.That(services.GetRequiredService<IVault>()).IsSameReferenceAs(writer);
		await Assert.That(writer).IsTypeOf<WritableSftpRemoteVault>();
		await Assert.That(writer.Name).IsEqualTo("handbook");
		await Assert.That(writer.Files).IsEmpty();
		await Assert.That(writer.Folders).IsEmpty();
		string path = Path.Join(server.VaultDirectory, ManifestName);
		string initialManifest = await File.ReadAllTextAsync(path, Cancellation);

		using MemoryStream content = new("draft"u8.ToArray());
		await writer.WriteNoteAsync(Note, content);
		await Assert.That(await File.ReadAllTextAsync(path, Cancellation)).IsEqualTo(initialManifest);
		await Assert.That(server.Connections).IsEqualTo(1);

		using var readOnly = new ServiceCollection().AddMoltenObsidianSftpVault(server.Configure).BuildServiceProvider();
		IVault published = readOnly.GetRequiredService<IVault>();
		await Assert.That(published is IWritableVault).IsFalse();
		await Assert.That(readOnly.GetService<IWritableVault>()).IsNull();
		await Assert.That(published.Files).IsEmpty();
		await Assert.That(published.Name).IsEqualTo(writer.Name);
	}

	/// <summary>The scan lists unpublished files and empty folders without reading their content or the manifest.</summary>
	[Test]
	public async Task Open_ScansDirectoriesWithDefaultExclusions()
	{
		await using var server = new SftpServerFixture(writable: true) { Symlink = Root + "/linked" };
		string root = server.VaultDirectory;
		Directory.CreateDirectory(Path.Join(root, "Guides/Empty"));
		File.WriteAllText(Path.Join(root, Note), "draft");
		File.WriteAllBytes(Path.Join(root, Image), [42]);
		File.WriteAllText(Path.Join(root, "Guides/.git"), "gitdir: ../outside");
		File.WriteAllText(Path.Join(root, ".moltenobsidian-sftp-backup"), "recoverable");
		Directory.CreateDirectory(Path.Join(root, "linked"));
		File.WriteAllText(Path.Join(root, "linked/secret.md"), "secret");
		foreach (string name in FileSystemVault.DefaultIgnoredFolders)
			Directory.CreateDirectory(Path.Join(root, name));
		foreach (string name in FileSystemVault.DefaultIgnoredFiles)
			File.WriteAllText(Path.Join(root, name), "ignored");

		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await Assert.That(vault.Files.Keys).IsEquivalentTo([Note, Image]);
		await Assert.That(vault.Notes.Keys).IsEquivalentTo([Note]);
		await Assert.That(vault.Files[Image].ContentType).IsEqualTo("image/png");
		await Assert.That(vault.Folders.Keys).IsEquivalentTo(["Guides", "Guides/Empty"]);
		await Assert.That(vault.Folders["Guides/Empty"].Parent).IsSameReferenceAs(vault.Folders["Guides"]);
		await Assert.That(server.Opens).IsEmpty();
		await Assert.That(File.ReadAllText(Path.Join(root, ManifestName))).IsEqualTo("ignored");
	}

	/// <summary>Writes reject unsafe paths, reserved metadata and entries replaced by links after opening.</summary>
	[Test]
	public async Task Write_RechecksTargetAndProtectsMetadata()
	{
		await using var server = new SftpServerFixture(writable: true);
		string original = Path.Join(server.VaultDirectory, "original.bin");
		File.WriteAllBytes(original, [42]);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		server.Symlink = Root + "/original.bin";
		using MemoryStream content = new([0]);
		foreach (string path in new[] { ManifestName, ".git", ".GIT/config", ".Obsidian/note.md", ".moltenobsidian-sftp-backup", "original.bin" })
			await Assert.That(async () => await vault.WriteFileAsync(path, content)).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(async () => await vault.WriteFileAsync("../outside", content)).ThrowsExactly<ArgumentException>();
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([original]);
		await Assert.That(File.ReadAllBytes(original).Single()).IsEqualTo((byte)42);
	}

	/// <summary>Excluded entries and empty directories still count as contents during initialization.</summary>
	[Test]
	[Arguments(".obsidian")]
	[Arguments("Empty")]
	[Arguments("linked")]
	public async Task Open_NonemptyDirectoryDoesNotGainManifest(string folder)
	{
		await using var server = new SftpServerFixture(writable: true);
		Directory.CreateDirectory(Path.Join(server.VaultDirectory, folder));
		if (folder == "linked") server.Symlink = Root + "/linked";
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await Assert.That(File.Exists(Path.Join(server.VaultDirectory, ManifestName))).IsFalse();
	}

	/// <summary>Incomplete directory metadata fails the scan without exposing the server path or writing a manifest.</summary>
	[Test]
	public async Task Open_IncompleteListingFailsWithoutPublishing()
	{
		await using var server = new SftpServerFixture(writable: true) { OmitOwnership = true };
		File.WriteAllText(Path.Join(server.VaultDirectory, "existing.md"), "existing");
		var error = await Assert.That(async () => await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation))
			.ThrowsExactly<InvalidDataException>();
		await Assert.That(error!.ToString()).DoesNotContain(Root);
		await Assert.That(File.Exists(Path.Join(server.VaultDirectory, ManifestName))).IsFalse();
	}

	/// <summary>Opening a missing vault root does not create it.</summary>
	[Test]
	public async Task Open_RequiresExistingRoot()
	{
		await using var server = new SftpServerFixture(writable: true);
		var options = server.Options();
		options.RootPath += "/missing";
		await Assert.That(async () => await WritableSftpRemoteVault.OpenAsync(options, Cancellation))
			.ThrowsExactly<DirectoryNotFoundException>();
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEmpty();
	}

	/// <summary>Writes, replacements and deletes update disk, references and the requested entity's events.</summary>
	[Test]
	public async Task Mutations_CommitBeforeNotifying()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		List<(UpdateType, string)> events = [];
		vault.VaultUpdate += (_, e) =>
		{
			events.Add((e.Type, e.Entity.Path));
			bool exists = Path.Exists(Path.Join(server.VaultDirectory, e.Entity.Path));
			if (exists != (e.Type != UpdateType.Remove)) throw new InvalidOperationException("Event preceded disk change.");
			return ValueTask.CompletedTask;
		};

		using MemoryStream first = new("first draft"u8.ToArray());
		IVaultNote created = await vault.WriteNoteAsync(Note, first);
		await Assert.That(created.Parent).IsSameReferenceAs(vault.Folders["Guides"]);
		await Assert.That(created).IsSameReferenceAs(vault.Files[Note]);
		using MemoryStream replacement = new("skipfinal"u8.ToArray()) { Position = 4 };
		IVaultNote updated = await vault.WriteNoteAsync(Note, replacement);
		await Assert.That(vault.Notes[Note]).IsSameReferenceAs(updated);
		await Assert.That(File.ReadAllText(Path.Join(server.VaultDirectory, Note))).IsEqualTo("final");
		await Assert.That((await updated.ReadDocumentAsync(Cancellation)).Text).IsEqualTo("final");

		using MemoryStream bytes = new([0, 255, 42]);
		await vault.WriteFileAsync(Image, bytes);
		await Assert.That(File.ReadAllBytes(Path.Join(server.VaultDirectory, Image)).SequenceEqual(bytes.ToArray())).IsTrue();
		await vault.DeleteFileAsync(Image);
		await vault.DeleteNoteAsync(Note);
		await vault.CreateFolderAsync("Guides/Empty");
		await vault.DeleteFolderAsync("Guides");
		await Assert.That(vault.Files).IsEmpty();
		await Assert.That(vault.Folders).IsEmpty();
		await Assert.That(vault.Notes).IsEmpty();
		await Assert.That(events.SequenceEqual([
			(UpdateType.Add, Note), (UpdateType.Update, Note), (UpdateType.Add, Image),
			(UpdateType.Remove, Image), (UpdateType.Remove, Note),
			(UpdateType.Add, "Guides/Empty"), (UpdateType.Remove, "Guides")
		])).IsTrue();
	}

	/// <summary>A subscriber can await a nested delete without sending Remove ahead of Add to later subscribers.</summary>
	[Test]
	public async Task Notifications_ReentrantDeletePreservesCommitOrder()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		List<UpdateType> events = [];
		HashSet<string> cache = [];
		vault.VaultUpdate += async (_, e) =>
		{
			if (e.Type == UpdateType.Add) await vault.DeleteNoteAsync(e.Entity.Path);
		};
		vault.VaultUpdate += (_, e) =>
		{
			events.Add(e.Type);
			if (e.Type == UpdateType.Add) cache.Add(e.Entity.Path);
			if (e.Type == UpdateType.Remove) cache.Remove(e.Entity.Path);
			return ValueTask.CompletedTask;
		};

		using MemoryStream content = new("draft"u8.ToArray());
		await vault.WriteNoteAsync(Note, content).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
		await Assert.That(events.SequenceEqual([UpdateType.Add, UpdateType.Remove])).IsTrue();
		await Assert.That(cache).IsEmpty();
		await Assert.That(vault.Notes).IsEmpty();
		await Assert.That(File.Exists(Path.Join(server.VaultDirectory, Note))).IsFalse();
	}

	/// <summary>A nested move preserves the path of the original Add while both events refer to the moved note.</summary>
	[Test]
	public async Task Notifications_ReentrantMovePreservesEachCommittedPath()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		List<VaultUpdateEventArgs> events = [];
		vault.VaultUpdate += async (_, e) =>
		{
			if (e.Type == UpdateType.Add) await vault.MoveNoteAsync(e.Path, "B.md");
		};
		vault.VaultUpdate += (_, e) => { events.Add(e); return ValueTask.CompletedTask; };

		using MemoryStream content = new("draft"u8.ToArray());
		await vault.WriteNoteAsync("A.md", content).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
		await Assert.That(events.Select(e => (e.Type, e.Path)).SequenceEqual([
			(UpdateType.Add, "A.md"), (UpdateType.Move, "B.md")
		])).IsTrue();
		await Assert.That(events[0].Entity).IsSameReferenceAs(vault.Notes["B.md"]);
		await Assert.That(events[1].Entity).IsSameReferenceAs(vault.Notes["B.md"]);
		await Assert.That(events[0].Entity.Path).IsEqualTo("B.md");
	}

	/// <summary>A failing subscriber cannot strand queued notifications or block future dispatch.</summary>
	[Test]
	public async Task Notifications_SubscriberFailureStillDrainsQueue()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		List<UpdateType> events = [];
		vault.VaultUpdate += async (_, e) =>
		{
			events.Add(e.Type);
			if (e.Type == UpdateType.Add && e.Entity.Path == Note)
			{
				await vault.DeleteNoteAsync(Note);
				throw new InvalidOperationException("Subscriber failed.");
			}
		};

		using MemoryStream content = new("draft"u8.ToArray());
		await Assert.That(async () => await vault.WriteNoteAsync(Note, content).AsTask()
			.WaitAsync(TimeSpan.FromSeconds(10), Cancellation)).ThrowsExactly<InvalidOperationException>();
		await Assert.That(events.SequenceEqual([UpdateType.Add, UpdateType.Remove])).IsTrue();
		await vault.CreateFolderAsync("Next").AsTask().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
		await Assert.That(events.SequenceEqual([UpdateType.Add, UpdateType.Remove, UpdateType.Add])).IsTrue();
	}

	/// <summary>An independent writer waits for its own subscribers and observes only its own error.</summary>
	[Test]
	public async Task Notifications_ConcurrentAndNestedWritesKeepCommitOrder()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var timeout = TimeSpan.FromSeconds(10);
		List<string> events = [];
		vault.VaultUpdate += async (_, e) =>
		{
			if (e.Entity.Path == "First")
			{
				entered.SetResult();
				await resume.Task.WaitAsync(timeout, Cancellation);
				await vault.CreateFolderAsync("Nested");
			}
			if (e.Entity.Path == "Second") throw new InvalidOperationException("Second subscriber failed.");
		};
		vault.VaultUpdate += (_, e) => { events.Add(e.Entity.Path); return ValueTask.CompletedTask; };

		var first = vault.CreateFolderAsync("First").AsTask();
		await entered.Task.WaitAsync(timeout, Cancellation);
		var second = vault.CreateFolderAsync("Second").AsTask();
		resume.SetResult();
		await first.WaitAsync(timeout, Cancellation);
		await Assert.That(async () => await second.WaitAsync(timeout, Cancellation)).ThrowsExactly<InvalidOperationException>();
		await Assert.That(events.SequenceEqual(["First", "Second", "Nested"])).IsTrue();
	}

	/// <summary>A failed install restores the original file and leaves no staged content or events.</summary>
	[Test]
	public async Task Overwrite_FailedRenameRollsBack()
	{
		await using var server = new SftpServerFixture(writable: true);
		string file = Path.Join(server.VaultDirectory, "note.md");
		File.WriteAllText(file, "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		var original = vault.Notes["note.md"];
		int events = 0;
		vault.VaultUpdate += (_, _) => { events++; return ValueTask.CompletedTask; };
		server.FailNextRenameTo = Root + "/note.md";
		using MemoryStream content = new("replacement"u8.ToArray());
		var error = await Assert.That(async () => await vault.WriteNoteAsync("note.md", content)).ThrowsExactly<IOException>();
		await Assert.That(error!.ToString()).DoesNotContain(Root);
		await Assert.That(server.FailNextRenameTo).IsNull();
		await Assert.That(server.Access.Renames).IsEqualTo(2);
		await Assert.That(File.ReadAllText(file)).IsEqualTo("original");
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([file]);
		await Assert.That(vault.Notes["note.md"]).IsSameReferenceAs(original);
		await Assert.That(events).IsEqualTo(0);
	}

	/// <summary>An interrupted upload leaves no partial file, new directories or notifications.</summary>
	[Test]
	[Arguments("original.md")]
	[Arguments("new/nested/note.md")]
	public async Task Write_InterruptedInputRestoresPriorState(string path)
	{
		await using var server = new SftpServerFixture(writable: true);
		string original = Path.Join(server.VaultDirectory, "original.md");
		File.WriteAllText(original, "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		int events = 0;
		vault.VaultUpdate += (_, _) => { events++; return ValueTask.CompletedTask; };
		using var content = new InterruptedInput();
		await Assert.That(async () => await vault.WriteNoteAsync(path, content)).ThrowsExactly<IOException>();
		await Assert.That(Directory.GetFileSystemEntries(server.VaultDirectory)).IsEquivalentTo([original]);
		await Assert.That(File.ReadAllText(original)).IsEqualTo("original");
		await Assert.That(vault.Files.Keys).IsEquivalentTo(["original.md"]);
		await Assert.That(vault.Folders).IsEmpty();
		await Assert.That(events).IsEqualTo(0);
	}

	private sealed class InterruptedInput : Stream
	{
		private bool _started;
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
		public override int Read(byte[] buffer, int offset, int count)
		{
			if (count == 0) return 0;
			if (_started) throw new IOException("Input interrupted.");
			_started = true;
			buffer[offset] = 42;
			return 1;
		}
		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>Creating the same directory twice preserves its identity and emits only one add.</summary>
	[Test]
	public async Task CreateFolder_IsIdempotent()
	{
		await using var server = new SftpServerFixture(writable: true);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		List<VaultUpdateEventArgs> events = [];
		vault.VaultUpdate += (_, e) => { events.Add(e); return ValueTask.CompletedTask; };
		var folder = await vault.CreateFolderAsync("Guides");
		await Assert.That(await vault.CreateFolderAsync("/Guides")).IsSameReferenceAs(folder);
		await Assert.That(vault.Root.Subfolders.Single()).IsSameReferenceAs(folder);
		await Assert.That(events.Single().Entity).IsSameReferenceAs(folder);
		await Assert.That(events.Single().Type).IsEqualTo(UpdateType.Add);
	}

	/// <summary>A successful lookup under a different spelling must not add an alias to the index.</summary>
	[Test]
	public async Task Create_RejectsAlternateDirectorySpellings()
	{
		await using var server = new SftpServerFixture(writable: true) { CaseInsensitiveDirectory = Root + "/Guides" };
		string directory = Path.Join(server.VaultDirectory, "Guides");
		Directory.CreateDirectory(directory);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		var original = vault.Folders["Guides"];
		int events = 0;
		vault.VaultUpdate += (_, _) => { events++; return ValueTask.CompletedTask; };
		await Assert.That(async () => await vault.CreateFolderAsync("guides")).ThrowsExactly<InvalidOperationException>();
		await Assert.That(async () => await vault.CreateFolderAsync("GUIDES/More")).ThrowsExactly<InvalidOperationException>();
		using MemoryStream content = new([42]);
		await Assert.That(async () => await vault.WriteNoteAsync("guides/More/start.md", content)).ThrowsExactly<InvalidOperationException>();
		await Assert.That(vault.Folders.Keys).IsEquivalentTo(["Guides"]);
		await Assert.That(vault.Root.Subfolders.Single()).IsSameReferenceAs(original);
		await Assert.That(vault.Files).IsEmpty();
		await Assert.That(Directory.GetFileSystemEntries(directory)).IsEmpty();
		await Assert.That(events).IsEqualTo(0);
	}

	/// <summary>Note-only operations must not edit a binary attachment.</summary>
	[Test]
	public async Task NoteOperations_RequireMarkdownPaths()
	{
		await using var server = new SftpServerFixture(writable: true);
		Directory.CreateDirectory(Path.Join(server.VaultDirectory, "Guides"));
		string file = Path.Join(server.VaultDirectory, Image);
		File.WriteAllBytes(file, [42]);
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		using MemoryStream content = new([0]);
		await Assert.That(async () => await vault.WriteNoteAsync(Image, content)).ThrowsExactly<ArgumentException>();
		await Assert.That(async () => await vault.DeleteNoteAsync(Image)).ThrowsExactly<ArgumentException>();
		await Assert.That(vault.Notes).IsEmpty();
		await Assert.That(File.ReadAllBytes(file).Single()).IsEqualTo((byte)42);
	}

	/// <summary>New files from another publisher block destructive changes to their enclosing subtree.</summary>
	[Test]
	public async Task FolderMutations_RejectNewUnindexedFiles()
	{
		await using var server = new SftpServerFixture(writable: true);
		string folder = Path.Join(server.VaultDirectory, "Guides/Nested");
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Join(server.VaultDirectory, Note), "tracked");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		string added = Path.Join(folder, "new.md");
		File.WriteAllText(added, "external");
		await Assert.That(async () => await vault.MoveFolderAsync("Guides", "Moved")).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(async () => await vault.DeleteFolderAsync("Guides")).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(File.ReadAllText(added)).IsEqualTo("external");
		await Assert.That(File.ReadAllText(Path.Join(server.VaultDirectory, Note))).IsEqualTo("tracked");
		await Assert.That(vault.Files.Keys).IsEquivalentTo([Note]);
	}

	/// <summary>Disposing the writer rejects further edits while its existing stream can finish reading.</summary>
	[Test]
	public async Task Dispose_StopsMutationsAndLetsReadersFinish()
	{
		await using var server = new SftpServerFixture(writable: true);
		File.WriteAllText(Path.Join(server.VaultDirectory, "note.md"), "original");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await using (Stream stream = await vault.Files["note.md"].OpenReadAsync())
		{
			vault.Dispose();
			await Assert.That(async () => await vault.DeleteNoteAsync("note.md")).ThrowsExactly<ObjectDisposedException>();
			using StreamReader reader = new(stream, leaveOpen: true);
			await Assert.That(await reader.ReadToEndAsync(Cancellation)).IsEqualTo("original");
		}
		await server.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
	}

	/// <summary>The reader account can scan but a denied upload cannot add a file to the tree.</summary>
	[Test]
	public async Task Write_PermissionDeniedLeavesTreeUnchanged()
	{
		await using var server = new SftpServerFixture(writable: true) { DenyWrites = true };
		Directory.CreateDirectory(Path.Join(server.VaultDirectory, "Guides"));
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		using MemoryStream content = new([1]);
		var error = await Assert.That(async () => await vault.WriteFileAsync(Image, content)).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(error!.ToString()).DoesNotContain(Root);
		await Assert.That(vault.Files).IsEmpty();
		await Assert.That(File.Exists(Path.Join(server.VaultDirectory, Image))).IsFalse();
	}

	/// <summary>Excluded or linked descendants block both direct access and destructive subtree operations.</summary>
	[Test]
	[Arguments(".obsidian")]
	[Arguments("linked")]
	public async Task Mutations_RejectProtectedSubtree(string child)
	{
		await using var server = new SftpServerFixture(writable: true);
		string hidden = $"Guides/{child}";
		Directory.CreateDirectory(Path.Join(server.VaultDirectory, hidden));
		string path = hidden + "/secret.md";
		string file = Path.Join(server.VaultDirectory, path);
		File.WriteAllText(file, "secret");
		if (child == "linked") server.Symlink = Root + "/" + hidden;
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await Assert.That(vault.Folders.Keys).IsEquivalentTo(["Guides"]);
		using MemoryStream content = new([42]);
		await Assert.That(async () => await vault.WriteNoteAsync(path, content)).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(async () => await vault.MoveFolderAsync("Guides", "Moved")).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(async () => await vault.DeleteFolderAsync("Guides")).ThrowsExactly<UnauthorizedAccessException>();
		await Assert.That(File.ReadAllText(file)).IsEqualTo("secret");
		await Assert.That(vault.Folders.Keys).IsEquivalentTo(["Guides"]);
	}

	/// <summary>A failed final directory removal still reports files already deleted through the IVault event.</summary>
	[Test]
	public async Task DeleteFolder_PartialFailureReportsActualChanges()
	{
		await using var server = new SftpServerFixture(writable: true) { FailRemoveDirectory = Root + "/Guides" };
		Directory.CreateDirectory(Path.Join(server.VaultDirectory, "Guides"));
		File.WriteAllText(Path.Join(server.VaultDirectory, Note), "draft");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		var removed = vault.Notes[Note];
		List<VaultUpdateEventArgs> events = [];
		((IVault)vault).VaultUpdate += (_, e) => { events.Add(e); return ValueTask.CompletedTask; };
		await Assert.That(async () => await vault.DeleteFolderAsync("Guides")).ThrowsExactly<IOException>();
		await Assert.That(vault.Notes).IsEmpty();
		await Assert.That(vault.Folders["Guides"].Files).IsEmpty();
		await Assert.That(Directory.GetFileSystemEntries(Path.Join(server.VaultDirectory, "Guides"))).IsEmpty();
		await Assert.That(events.Single().Entity).IsSameReferenceAs(removed);
		await Assert.That(events.Single().Type).IsEqualTo(UpdateType.Remove);
	}

	/// <summary>A subscriber failure during a partial deletion preserves the original storage error first.</summary>
	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task DeleteFolder_PartialFailureAndSubscriberFailureReportBothErrors(bool reentrant)
	{
		await using var server = new SftpServerFixture(writable: true) { FailRemoveDirectory = Root + "/Guides" };
		Directory.CreateDirectory(Path.Join(server.VaultDirectory, "Guides"));
		File.WriteAllText(Path.Join(server.VaultDirectory, Note), "draft");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		var subscriberError = new InvalidOperationException("Subscriber failed.");
		vault.VaultUpdate += async (_, e) =>
		{
			if (e.Type == UpdateType.Add) await vault.DeleteFolderAsync("Guides");
			if (e.Type == UpdateType.Remove) throw subscriberError;
		};

		Task mutation = reentrant ? vault.CreateFolderAsync("Trigger").AsTask() : vault.DeleteFolderAsync("Guides").AsTask();
		var error = await Assert.That(async () => await mutation.WaitAsync(TimeSpan.FromSeconds(10), Cancellation))
			.ThrowsExactly<AggregateException>();
		await Assert.That(error!.InnerExceptions.Count).IsEqualTo(2);
		await Assert.That(error.InnerExceptions[0]).IsTypeOf<IOException>();
		await Assert.That(error.InnerExceptions[1]).IsSameReferenceAs(subscriberError);
		await Assert.That(vault.Folders["Guides"].Files).IsEmpty();
	}

	/// <summary>Concurrent uploads and reads share one connection. A new scan sees all successful writes.</summary>
	[Test]
	public async Task ConcurrentOperations_PersistAcrossReopen()
	{
		await using var server = new SftpServerFixture(writable: true);
		File.WriteAllText(Path.Join(server.VaultDirectory, "existing.md"), "existing");
		using var vault = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
		{
			using MemoryStream content = new([(byte)i]);
			IVaultFile file = await vault.WriteFileAsync($"batch/{i}.bin", content);
			await Assert.That((await file.ReadBytesAsync(Cancellation)).Single()).IsEqualTo((byte)i);
			await Assert.That((await vault.Notes["existing.md"].ReadDocumentAsync(Cancellation)).Text).IsEqualTo("existing");
		}));
		await Assert.That(server.Connections).IsEqualTo(1);
		using var reopened = await WritableSftpRemoteVault.OpenAsync(server.Options(), Cancellation);
		await Assert.That(reopened.Files.Keys).IsEquivalentTo(["existing.md", "batch/0.bin", "batch/1.bin", "batch/2.bin", "batch/3.bin"]);
		await reopened.DeleteFolderAsync("batch");
		await Assert.That(Directory.Exists(Path.Join(server.VaultDirectory, "batch"))).IsFalse();
		await Assert.That(reopened.Files.Keys).IsEquivalentTo(["existing.md"]);
	}
}
#endif
