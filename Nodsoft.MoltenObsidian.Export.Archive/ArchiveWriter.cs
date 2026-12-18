using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.ZStandard;

namespace Nodsoft.MoltenObsidian.Export.Archive;

internal abstract class ArchiveWriter : IAsyncDisposable
{
	public static async Task<ArchiveWriter> CreateAsync(Stream destination, VaultArchiveFormat format, int? zstdLevel, CancellationToken ct)
		=> format switch
		{
			VaultArchiveFormat.Zip => await ZipWriter.OpenAsync(destination, ct),
			VaultArchiveFormat.TarGZip => new TarArchiveWriter(new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true)),
			VaultArchiveFormat.TarBZip2 => new TarArchiveWriter(await BZip2Stream.CreateAsync(destination,
				SharpCompress.Compressors.CompressionMode.Compress, decompressConcatenated: false, leaveOpen: true, cancellationToken: ct)),
			VaultArchiveFormat.TarZstd => new TarArchiveWriter(new CompressionStream(destination,
				level: zstdLevel is null or 0 ? Compressor.DefaultCompressionLevel : zstdLevel.Value, leaveOpen: true)),
			_ => throw new ArgumentOutOfRangeException(nameof(format))
		};

	public abstract Task WriteAsync(string path, Stream? source, CancellationToken ct);
	public abstract ValueTask DisposeAsync();

	private sealed class ZipWriter(ZipArchive zip, Stream destination) : ArchiveWriter
	{
		public static async Task<ZipWriter> OpenAsync(Stream destination, CancellationToken ct)
		{
#if NET10_0
			if (!destination.CanSeek) destination = new AsyncZipOutput(destination);
#endif
			var zip = await ZipArchive.CreateAsync(destination, ZipArchiveMode.Create,
				leaveOpen: true, entryNameEncoding: null, ct);
			return new ZipWriter(zip, destination);
		}

		public override async Task WriteAsync(string path, Stream? source, CancellationToken ct)
		{
			var entry = zip.CreateEntry(source is null ? path + "/" : path);
			await using Stream output = await entry.OpenAsync(ct);
			if (source is not null)
				await source.CopyToAsync(output, ct);
		}

		public override async ValueTask DisposeAsync()
		{
			await zip.DisposeAsync();
			await destination.FlushAsync();
		}
	}

#if NET10_0
	// .NET 10 ZipArchiveEntry wraps the entry stream with synchronous disposal,
	// even after OpenAsync. Stage just those headers and trailers for async-only responses.
	private sealed class AsyncZipOutput(Stream destination) : MemoryStream
	{
		public override bool CanSeek => false;

		public override async Task FlushAsync(CancellationToken cancellationToken)
		{
			if (Length > 0)
			{
				await destination.WriteAsync(GetBuffer().AsMemory(0, (int)Length), cancellationToken);
				SetLength(0);
			}
		}

		public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		{
			await FlushAsync(cancellationToken);
			await destination.WriteAsync(buffer, cancellationToken);
		}

		public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
			=> WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
	}
#endif

	private sealed class TarArchiveWriter(Stream compressed) : ArchiveWriter
	{
		private readonly TarWriter _tar = new(compressed, leaveOpen: true);
		private bool _hasEntries;

		public override async Task WriteAsync(string path, Stream? source, CancellationToken ct)
		{
			_hasEntries = true;
			if (source is null)
			{
				await _tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, path + "/"), ct);
				return;
			}

			var entry = new PaxTarEntry(TarEntryType.RegularFile, path);
			if (source.CanSeek)
			{
				entry.DataStream = source;
				await _tar.WriteEntryAsync(entry, ct);
				return;
			}

			// A compressed stream cannot seek back to fill the TAR size field.
			FileStreamOptions options = new()
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.ReadWrite,
				Share = FileShare.None,
				Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan
			};
			if (!OperatingSystem.IsWindows())
				options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
			await using var spool = new FileStream(Path.Join(Path.GetTempPath(), Path.GetRandomFileName()), options);
			await source.CopyToAsync(spool, ct);
			spool.Position = 0;
			entry.DataStream = spool;
			await _tar.WriteEntryAsync(entry, ct);
		}

		public override async ValueTask DisposeAsync()
		{
			await using (compressed)
			{
				await _tar.DisposeAsync();
				// TarWriter omits the two terminating zero records if no entries were written.
				if (!_hasEntries)
					await compressed.WriteAsync(new byte[1024]);
			}
		}
	}
}
