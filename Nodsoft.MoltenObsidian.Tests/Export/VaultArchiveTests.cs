using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Nodsoft.MoltenObsidian.Export.Archive;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.Http;
using Nodsoft.MoltenObsidian.Vaults.InMemory;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.ZStandard;

namespace Nodsoft.MoltenObsidian.Tests.Export;

/// <summary>Checks the archive API against real vault providers and standard archive readers.</summary>
public sealed class VaultArchiveTests
{
	/// <summary>Round-trip the original vault without rendering it.</summary>
	[Test]
	[Property("Description", "Extracting a buffer preserves Markdown, Unicode paths, empty directories, binary data and empty files in ordinal order.")]
	[Arguments(VaultArchiveFormat.Zip)]
	[Arguments(VaultArchiveFormat.TarGZip)]
	[Arguments(VaultArchiveFormat.TarBZip2)]
	[Arguments(VaultArchiveFormat.TarZstd)]
	public async Task Buffer_PreservesPathsAndBytes(VaultArchiveFormat format)
	{
		var vault = new InMemoryVault("No enclosing directory");
		await vault.CreateFolderAsync("Empty");
		await vault.CreateFolderAsync("資料");
		byte[] markdown = Encoding.UTF8.GetBytes("\uFEFF---\r\ntitle: Guide\r\n---\r\n![[資料/Logo.bin]]");
		byte[] binary = new byte[128 * 1024];
		new Random(12).NextBytes(binary);
		await vault.WriteFileAsync("資料/Logo.bin", binary);
		await vault.WriteFileAsync("zero", Array.Empty<byte>());
		await vault.WriteNoteAsync("My guide.md", markdown);
		byte[] archive = await vault.ExportArchiveBytesAsync(format);
		var files = Read(archive, format);
		await Assert.That(files.Keys.SequenceEqual(["Empty/", "My guide.md", "zero", "資料/", "資料/Logo.bin"])).IsTrue();
		await Assert.That(files["My guide.md"].SequenceEqual(markdown)).IsTrue();
		await Assert.That(files["資料/Logo.bin"].SequenceEqual(binary)).IsTrue();
		await Assert.That(files["zero"]).IsEmpty();
	}

	/// <summary>Empty vaults are valid even when there are no TAR headers.</summary>
	[Test]
	[Property("Description", "Each format finalizes an empty archive and leaves the caller's writable stream open.")]
	[Arguments(VaultArchiveFormat.Zip)]
	[Arguments(VaultArchiveFormat.TarGZip)]
	[Arguments(VaultArchiveFormat.TarBZip2)]
	[Arguments(VaultArchiveFormat.TarZstd)]
	public async Task EmptyVault_LeavesDestinationOpen(VaultArchiveFormat format)
	{
		using var output = new MemoryStream();
		await new InMemoryVault("Empty").ExportArchiveAsync(output, format);
		await Assert.That(output.CanWrite).IsTrue();
		await Assert.That(output.Length).IsGreaterThan(0);
		await Assert.That(Read(output.ToArray(), format)).IsEmpty();
	}

	/// <summary>Stream a remote vault through a real ASP.NET response.</summary>
	[Test]
	[Property("Description", "The ASP.NET streaming example handles a non-seekable HTTP source and async-only destination, fetching the source once per archive.")]
	[Arguments(VaultArchiveFormat.Zip)]
	[Arguments(VaultArchiveFormat.TarGZip)]
	[Arguments(VaultArchiveFormat.TarBZip2)]
	[Arguments(VaultArchiveFormat.TarZstd)]
	public async Task Download_StreamsThroughKestrel(VaultArchiveFormat format)
	{
		var ct = TestContext.Current!.Execution.CancellationToken;
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		await using var app = builder.Build();
		using var client = new HttpClient();
		int requests = 0;
		byte[] original = "A linked [[note]]"u8.ToArray();
		app.MapGet("/notes/start.md", () =>
		{
			Interlocked.Increment(ref requests);
			return Results.Bytes(original);
		});
		IVault vault = HttpRemoteVault.FromManifest(new() { Files = [new() { Path = "notes/start.md" }] }, client);
		Exception? serverError = null;
		app.MapGet("/download", (HttpContext context) => Results.Stream(
			async output =>
			{
				try { await vault.ExportArchiveAsync(output, format, context.RequestAborted); }
				catch (Exception ex) { serverError = ex; }
			}, "application/octet-stream", "vault"));
		await app.StartAsync(ct);
		client.BaseAddress = new(app.Urls.Single());
		byte[] archive = await client.GetByteArrayAsync("/download", ct);
		if (serverError is not null) throw new InvalidOperationException("Download failed.", serverError);
		await Assert.That(Read(archive, format)["notes/start.md"].SequenceEqual(original)).IsTrue();
		await Assert.That(requests).IsEqualTo(1);
	}

	/// <summary>Compare the exact TAR payload with a reference encoding at the requested level.</summary>
	[Test]
	[Property("Description", "Zstandard uses the selected fast or positive level. Zero and an omitted level both use level 3.")]
	[Arguments(null)]
	[Arguments(0)]
	[Arguments(-131072)]
	[Arguments(-3)]
	[Arguments(12)]
	public async Task Zstd_UsesRequestedLevel(int? level)
	{
		var vault = new InMemoryVault("Levels");
		var note = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Read [[Home]] and [[Index]].\n", 1024)));
		await vault.WriteNoteAsync("Intro.md", note);
		var bytes = level is int value
			? await vault.ExportArchiveBytesAsync(VaultArchiveFormat.TarZstd, value)
			: await vault.ExportArchiveBytesAsync(VaultArchiveFormat.TarZstd);
		await Assert.That(Read(bytes, VaultArchiveFormat.TarZstd)["Intro.md"].SequenceEqual(note)).IsTrue();

		// Reuse the original TAR bytes so that timestamps in its headers cannot affect this comparison.
		using var compressed = new MemoryStream(bytes);
		using var tar = new DecompressionStream(compressed);
		using var expected = new MemoryStream();
		await using (var encoder = new CompressionStream(expected, level is null or 0 ? 3 : level.Value))
			await tar.CopyToAsync(encoder);
		await Assert.That(bytes.SequenceEqual(expected.ToArray())).IsTrue();
	}

	/// <summary>Validate the highest level without reserving the encoder's large working buffers.</summary>
	[Test]
	[Property("Description", "The maximum Zstandard level passes validation and respects cancellation before any writes.")]
	public async Task Zstd_MaximumLevelHonorsCancellation()
	{
		using var output = new MemoryStream();
		var vault = new InMemoryVault("Cancelled");
		await Assert.That(() => vault.ExportArchiveAsync(output, VaultArchiveFormat.TarZstd, 22, new CancellationToken(true)))
			.ThrowsExactly<OperationCanceledException>();
		await Assert.That(output.Length).IsEqualTo(0);
	}

	/// <summary>Reject levels outside the codec's supported range.</summary>
	[Test]
	[Property("Description", "Both overloads reject out-of-range levels before creating an archive or writing to the destination.")]
	[Arguments(-131073)]
	[Arguments(23)]
	public async Task Zstd_RejectsInvalidLevel(int level)
	{
		var vault = new InMemoryVault("Invalid level");
		using var output = new MemoryStream();
		await Assert.That(() => vault.ExportArchiveAsync(output, VaultArchiveFormat.TarZstd, level))
			.ThrowsExactly<ArgumentOutOfRangeException>();
		await Assert.That(async () => { await vault.ExportArchiveBytesAsync(VaultArchiveFormat.TarZstd, level); })
			.ThrowsExactly<ArgumentOutOfRangeException>();
		await Assert.That(output.Length).IsEqualTo(0);
	}

	/// <summary>Check compatibility with calls using the default literal for cancellation.</summary>
	[Test]
	[Property("Description", "Existing formats still accept a default cancellation token and reject even an explicit zero Zstandard level.")]
	[Arguments(VaultArchiveFormat.Zip)]
	[Arguments(VaultArchiveFormat.TarGZip)]
	[Arguments(VaultArchiveFormat.TarBZip2)]
	public async Task OtherFormats_RejectZstdLevel(VaultArchiveFormat format)
	{
		var vault = new InMemoryVault("Compatibility");
		using var output = new MemoryStream();
		await Assert.That(() => vault.ExportArchiveAsync(output, format, zstdLevel: 0))
			.ThrowsExactly<ArgumentException>();
		await Assert.That(async () => { await vault.ExportArchiveBytesAsync(format, zstdLevel: 0); })
			.ThrowsExactly<ArgumentException>();
		await Assert.That(output.Length).IsEqualTo(0);

		await vault.ExportArchiveAsync(output, format, default);
		await Assert.That(output.Length).IsGreaterThan(0);
		await Assert.That((await vault.ExportArchiveBytesAsync(format, default)).Length).IsGreaterThan(0);
	}

	/// <summary>A provider can finish opening a stream after the caller cancelled.</summary>
	[Test]
	[Property("Description", "Cancelling a direct vault export stops waiting for HTTP headers and closes a late stream without touching the destination again.")]
	[Arguments(VaultArchiveFormat.Zip)]
	[Arguments(VaultArchiveFormat.TarZstd)]
	public async Task Cancelled_DuringFileOpenReleasesLateStream(VaultArchiveFormat format)
	{
		using var handler = new DelayedResponse();
		using var client = new HttpClient(handler) { BaseAddress = new("https://example.invalid/") };
		var vault = HttpRemoteVault.FromManifest(new() { Files = [new() { Path = "pending.bin" }] }, client);
		using var output = new MemoryStream();
		using var cancellation = new CancellationTokenSource();
		var export = vault.ExportArchiveAsync(output, format, cancellation.Token);
		await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await cancellation.CancelAsync();
		try
		{
			await Assert.That(async () => await export.WaitAsync(TimeSpan.FromSeconds(3)))
				.Throws<OperationCanceledException>();
		}
		finally
		{
			handler.Resume.TrySetResult();
		}
		long length = output.Length;
		await handler.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(output.Length).IsEqualTo(length);
		await Assert.That(output.CanWrite).IsTrue();
	}

	private sealed class DelayedResponse : HttpMessageHandler
	{
		public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Started.TrySetResult();
			await Resume.Task.WaitAsync(cancellationToken);
			return new HttpResponseMessage { Content = new StreamContent(new LateStream(Closed)) };
		}

		private sealed class LateStream(TaskCompletionSource closed) : MemoryStream
		{
			protected override void Dispose(bool disposing)
			{
				base.Dispose(disposing);
				if (disposing) closed.TrySetResult();
			}
		}
	}

	/// <summary>Preflight the whole entry list before opening streams or writing headers.</summary>
	[Test]
	[Property("Description", "Absolute, ambiguous, traversal and Windows device paths and collisions fail before archive bytes are written.")]
	[Arguments("../outside")]
	[Arguments("/rooted")]
	[Arguments("C:/escape")]
	[Arguments("notes\\bad")]
	[Arguments("notes/./bad")]
	[Arguments("notes//bad")]
	[Arguments("COM1.md")]
	[Arguments("unsafe./name")]
	[Arguments("Readme.md")]
	[Arguments("README.md/child")]
	public async Task UnsafePaths_FailBeforeWriting(string path)
	{
		using var client = new HttpClient();
		RemoteVaultManifest manifest = new() { Files = [new() { Path = "README.md" }, new() { Path = path }] };
		var vault = HttpRemoteVault.FromManifest(manifest, client);
		using var output = new MemoryStream();
		await Assert.That(() => vault.ExportArchiveAsync(output)).ThrowsExactly<InvalidDataException>();
		await Assert.That(output.Length).IsEqualTo(0);
	}

	/// <summary>Flat providers can imply a folder without listing it in the folder dictionary.</summary>
	[Test]
	[Property("Description", "Canonically equivalent filenames, implied folders and file/folder conflicts fail in either input order before writing any bytes.")]
	[Arguments("Caf\u00E9.md", "Cafe\u0301.md")]
	[Arguments("CAF\u00C9.md", "Cafe\u0301.md")]
	[Arguments("Caf\u00E9/one.md", "Cafe\u0301/two.md")]
	[Arguments("Caf\u00E9", "Cafe\u0301/child.md")]
	[Arguments("Cafe\u0301", "Cafe\u0301/child.md")]
	public async Task Unicode_RejectsConflictingPathsBeforeWriting(string first, string second)
	{
		using var client = new HttpClient();
		foreach (var (a, b) in new[] { (first, second), (second, first) })
		{
			RemoteVaultManifest manifest = new() { Files = [new() { Path = a }, new() { Path = b }] };
			var vault = new FlatVault(HttpRemoteVault.FromManifest(manifest, client));
			using var output = new MemoryStream();
			await Assert.That(() => vault.ExportArchiveAsync(output)).ThrowsExactly<InvalidDataException>();
			await Assert.That(output.Length).IsEqualTo(0);
		}
	}

	private sealed class FlatVault(IVault source) : IVault
	{
		public string Name => source.Name;
		public IVaultFolder Root => source.Root;
		public IReadOnlyDictionary<string, IVaultFile> Files => source.Files;
		public IReadOnlyDictionary<string, IVaultNote> Notes => source.Notes;
		public IReadOnlyDictionary<string, IVaultFolder> Folders { get; } = new Dictionary<string, IVaultFolder>();
		public event IVault.VaultUpdateEventHandler VaultUpdate
		{
			add => source.VaultUpdate += value;
			remove => source.VaultUpdate -= value;
		}
	}

	/// <summary>Only the comparison keys should change during normalization.</summary>
	[Test]
	[Property("Description", "A nonconflicting decomposed folder and filename retain the provider's original Unicode spelling in the archive.")]
	[Arguments(VaultArchiveFormat.Zip)]
	[Arguments(VaultArchiveFormat.TarGZip)]
	public async Task Unicode_PreservesDecomposedPaths(VaultArchiveFormat format)
	{
		const string folder = "Cafe\u0301/";
		const string path = folder + "Re\u0301sume\u0301.md";
		var vault = new InMemoryVault("Unicode");
		await vault.WriteNoteAsync(path, "Text"u8.ToArray());
		var files = Read(await vault.ExportArchiveBytesAsync(format), format);
		await Assert.That(files.Keys.SequenceEqual([folder, path], StringComparer.Ordinal)).IsTrue();
	}

	/// <summary>Reject cancellation before writing the first header.</summary>
	[Test]
	[Property("Description", "Pre-cancellation leaves the destination empty and available to the caller.")]
	public async Task Cancelled_LeavesDestinationUntouched()
	{
		using var output = new MemoryStream();
		var vault = new InMemoryVault("Cancelled");
		await Assert.That(() => vault.ExportArchiveAsync(output, ct: new CancellationToken(true)))
			.ThrowsExactly<OperationCanceledException>();
		await Assert.That(output.Length).IsEqualTo(0);
		await Assert.That(output.CanWrite).IsTrue();
	}

	private static Dictionary<string, byte[]> Read(byte[] archive, VaultArchiveFormat format)
	{
		using var input = new MemoryStream(archive);
		Dictionary<string, byte[]> files = [];
		if (format == VaultArchiveFormat.Zip)
		{
			using var zip = new ZipArchive(input);
			foreach (var entry in zip.Entries)
			{
				using Stream stream = entry.Open();
				files.Add(entry.FullName, Bytes(stream));
			}
		}
		else
		{
			using Stream decompressed = format switch
			{
				VaultArchiveFormat.TarGZip => new GZipStream(input, CompressionMode.Decompress),
				VaultArchiveFormat.TarBZip2 => BZip2Stream.Create(input, SharpCompress.Compressors.CompressionMode.Decompress, false),
				VaultArchiveFormat.TarZstd => new DecompressionStream(input),
				_ => throw new ArgumentOutOfRangeException(nameof(format))
			};
			using TarReader tar = new(decompressed);
			while (tar.GetNextEntry() is { } entry)
				files.Add(entry.Name, Bytes(entry.DataStream));
		}
		return files;

		static byte[] Bytes(Stream? source)
		{
			using MemoryStream bytes = new();
			source?.CopyTo(bytes);
			return bytes.ToArray();
		}
	}
}
