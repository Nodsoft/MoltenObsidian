using System.Text;
using System.Text.Json;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.InMemory;
using Nodsoft.MoltenObsidian.Vaults.Sftp;

namespace Nodsoft.MoltenObsidian.Tests.Vaults.Sftp;

/// <summary>Verifies the read-only SFTP snapshot independently of the SSH transport.</summary>
public sealed class SftpTreeTests
{
	private static async Task<SftpRemoteVault> ReadAsync(string json, Func<string, ValueTask<Stream>>? openRead = null)
	{
		using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
		openRead ??= _ => throw new InvalidOperationException("Unexpected file read.");
		return await SftpRemoteVault.FromManifestAsync(input, openRead, TestContext.Current!.Execution.CancellationToken);
	}

	/// <summary>The CLI format preserves note identity, hierarchy and file names without prefetching content.</summary>
	[Test]
	public async Task GeneratedManifest_CreatesTreeAndOpensLiteralPathsOnDemand()
	{
		const string path = "Guides/日本語/Start #1 %.md";
		InMemoryVault source = new("Handbook");
		await source.WriteNoteAsync(path, "---\ntags: [guide]\n---\n# Start"u8.ToArray());
		await source.WriteFileAsync("Guides/日本語/map.png", Stream.Null);
		await source.WriteFileAsync("cover.png", Stream.Null);
		var manifest = await VaultManifestGenerator.GenerateManifestAsync(source, includePageTrees: true,
			TestContext.Current!.Execution.CancellationToken);
		List<string> reads = [];
		using var vault = await ReadAsync(JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web), file =>
		{
			reads.Add(file);
			return ValueTask.FromResult(Stream.Null);
		});

		IVaultFolder guides = vault.Root.Subfolders.Single();
		IVaultFolder nested = guides.Subfolders.Single();
		IVaultNote note = vault.Notes.Single().Value;
		await Assert.That(vault.Name).IsEqualTo("Handbook");
		await Assert.That(vault.Root.Name).IsEqualTo(vault.Name);
		await Assert.That(vault.Root.Path).IsEmpty();
		await Assert.That(vault.Root.Parent).IsNull();
		await Assert.That(vault.Root.Files.Single().Name).IsEqualTo("cover.png");
		await Assert.That(vault.Folders["Guides/日本語"]).IsSameReferenceAs(nested);
		await Assert.That(guides.Parent).IsSameReferenceAs(vault.Root);
		await Assert.That(guides.Files).IsEmpty();
		await Assert.That(nested.Parent).IsSameReferenceAs(guides);
		await Assert.That(nested.Files.Select(f => f.Path)).IsEquivalentTo([path, "Guides/日本語/map.png"]);
		await Assert.That(note.Name).IsEqualTo("Start #1 %.md");
		await Assert.That(note.Vault).IsSameReferenceAs(vault);
		await Assert.That(note.Parent).IsSameReferenceAs(nested);
		await Assert.That(vault.Files[path]).IsSameReferenceAs(note);
		await Assert.That(vault.Files["cover.png"].ContentType).IsEqualTo("image/png");
		await Assert.That(reads).IsEmpty();

		await using var stream = await note.OpenReadAsync();
		await Assert.That(reads.Single()).IsEqualTo(path);
	}

	/// <summary>POSIX case distinctions survive while Markdown recognition ignores case and MIME parameters.</summary>
	[Test]
	public async Task Files_AreIndexedByExactPath()
	{
		using var vault = await ReadAsync("""
			{"files":[
				{"path":"Intro.MD", "contentType":"text/plain"},
				{"path":"intro.md"},
				{"path":"chapter.txt", "contentType":"Text/Markdown; charset=utf-8"},
				{"path":"asset"}
			]}
			""");

		await Assert.That(vault.Notes.Keys).IsEquivalentTo(["Intro.MD", "intro.md", "chapter.txt"]);
		await Assert.That(vault.Notes["Intro.MD"].NoteName).IsEqualTo("Intro");
		await Assert.That(vault.Files["intro.md"].ContentType).IsEqualTo("text/markdown");
		await Assert.That(vault.Files["asset"].ContentType).IsEqualTo("application/octet-stream");
	}

	/// <summary>An explicitly empty list is valid.</summary>
	[Test]
	public async Task EmptyManifest_CreatesOnlyRoot()
	{
		using var vault = await ReadAsync("""{"files":[]}""");
		await Assert.That(vault.Folders).IsEmpty();
		await Assert.That(vault.Files).IsEmpty();
		await Assert.That(vault.Notes).IsEmpty();
	}

	/// <summary>Reject malformed or ambiguous trees as a whole, regardless of entry order.</summary>
	[Test]
	[Arguments("{")]
	[Arguments("null")]
	[Arguments("{}")]
	[Arguments("""{"files":null}""")]
	[Arguments("""{"files":[{}]}""")]
	[Arguments("""{"files":[{"path":null}]}""")]
	[Arguments("""{"files":[{"path":"x","path":"y"}]}""")]
	[Arguments("""{"files":[{"path":"x"},{"path":"x"}]}""")]
	[Arguments("""{"files":[{"path":"x"},{"path":"x/y"}]}""")]
	[Arguments("""{"files":[{"path":"x/y"},{"path":"x"}]}""")]
	public async Task InvalidManifest_FailsBeforeReadingContent(string json)
		=> await Assert.That(async () => await ReadAsync(json)).ThrowsExactly<InvalidDataException>();

	/// <summary>Unsafe manifest paths fail consistently on every operating system.</summary>
	[Test]
	[Arguments("")]
	[Arguments("/secret")]
	[Arguments("C:/secret")]
	[Arguments(@"a\b")]
	[Arguments("../secret")]
	[Arguments("a/../secret")]
	[Arguments("a/./b")]
	[Arguments("a//b")]
	[Arguments("a/")]
	[Arguments("a\nb")]
	public async Task UnsafePath_RejectsManifest(string path)
	{
		string json = JsonSerializer.Serialize(new { files = new[] { new { path } } });
		await Assert.That(async () => await ReadAsync(json)).ThrowsExactly<InvalidDataException>();
	}
}
