using System.Runtime.CompilerServices;
using System.Text;
using Nodsoft.MoltenObsidian.Vault;
using SharpCompress.Compressors.ZStandard;

namespace Nodsoft.MoltenObsidian.Export.Archive;

/// <summary>Supported containers for a complete, editable vault.</summary>
public enum VaultArchiveFormat
{
	/// <summary>ZIP with deflated file entries.</summary>
	Zip,
	/// <summary>POSIX TAR compressed with gzip.</summary>
	TarGZip,
	/// <summary>POSIX TAR compressed with bzip2.</summary>
	TarBZip2,
	/// <summary>POSIX TAR compressed with Zstandard.</summary>
	TarZstd
}

/// <summary>Exports the original files and folders exposed by a vault.</summary>
public static class VaultArchiveExtensions
{
	// In globalization-invariant mode Normalize can silently return its input unchanged.
	private static readonly bool CanNormalize = "e\u0301".Normalize(NormalizationForm.FormC) == "\u00e9";

	/// <summary>Writes an archive at the current position of a writable stream, leaving it open.</summary>
	/// <remarks>
	/// The entry list is captured before writing. File contents are read on demand.
	/// Discard partial output on error or cancellation. Non-seekable TAR inputs require temporary storage.
	/// </remarks>
	/// <exception cref="InvalidDataException">A path is unsafe or conflicts with another entry.</exception>
	public static Task ExportArchiveAsync(this IVault vault, Stream destination,
		VaultArchiveFormat format = VaultArchiveFormat.Zip, CancellationToken ct = default)
		=> ExportCoreAsync(vault, destination, format, null, ct);

	/// <summary>Writes a Zstandard-compressed TAR, leaving the destination open.</summary>
	/// <remarks>Negative levels favor speed. Zero selects the default level (3).</remarks>
	/// <exception cref="ArgumentException">The format is not <see cref="VaultArchiveFormat.TarZstd"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The level is outside the Zstandard range.</exception>
	// Keep calls such as ExportArchiveAsync(output, format, default) bound to the cancellation overload.
	[OverloadResolutionPriority(-1)]
	public static Task ExportArchiveAsync(this IVault vault, Stream destination,
		VaultArchiveFormat format, int zstdLevel, CancellationToken ct = default)
		=> ExportCoreAsync(vault, destination, format, zstdLevel, ct);

	private static async Task ExportCoreAsync(IVault vault, Stream destination,
		VaultArchiveFormat format, int? zstdLevel, CancellationToken ct)
	{
		ArgumentNullException.ThrowIfNull(vault);
		ArgumentNullException.ThrowIfNull(destination);
		if (!destination.CanWrite)
			throw new ArgumentException("The destination must be writable.", nameof(destination));
		if (!Enum.IsDefined(format))
			throw new ArgumentOutOfRangeException(nameof(format));
		if (zstdLevel is int level)
		{
			if (format != VaultArchiveFormat.TarZstd)
				throw new ArgumentException("A Zstandard level requires the TarZstd format.", nameof(zstdLevel));
			ArgumentOutOfRangeException.ThrowIfLessThan(level, Compressor.MinCompressionLevel, nameof(zstdLevel));
			ArgumentOutOfRangeException.ThrowIfGreaterThan(level, Compressor.MaxCompressionLevel, nameof(zstdLevel));
		}

		ct.ThrowIfCancellationRequested();
		var entries = Snapshot(vault, ct);
		await using ArchiveWriter writer = await ArchiveWriter.CreateAsync(destination, format, zstdLevel, ct);
		foreach (var (path, file) in entries)
		{
			ct.ThrowIfCancellationRequested();
			if (file is null)
			{
				await writer.WriteAsync(path, null, ct);
				continue;
			}

			await using Stream source = await OpenAsync(file, ct);
			ct.ThrowIfCancellationRequested();
			await writer.WriteAsync(path, source, ct);
		}
		ct.ThrowIfCancellationRequested();
	}

	private static async ValueTask<Stream> OpenAsync(IVaultFile file, CancellationToken ct)
	{
		var read = file.OpenReadAsync();
		if (read.IsCompleted || !ct.CanBeCanceled) return await read;

		// IVaultFile has no cancellation parameter. Stop waiting without abandoning
		// ownership of a provider stream that may still arrive after cancellation.
		Task<Stream> pending = read.AsTask();
		try
		{
			return await pending.WaitAsync(ct);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			_ = DisposeLateStreamAsync(pending);
			throw;
		}

		static async Task DisposeLateStreamAsync(Task<Stream> pending)
		{
			try
			{
				Stream stream = await pending.ConfigureAwait(false);
				await stream.DisposeAsync().ConfigureAwait(false);
			}
			catch (Exception)
			{
				// The caller already received cancellation. Observe any late provider failure.
			}
		}
	}

	/// <summary>Returns the entire archive in memory. Prefer the stream overload for large vaults.</summary>
	public static Task<byte[]> ExportArchiveBytesAsync(this IVault vault,
		VaultArchiveFormat format = VaultArchiveFormat.Zip, CancellationToken ct = default)
		=> ExportBytesCoreAsync(vault, format, null, ct);

	/// <summary>Returns a Zstandard-compressed TAR in memory at the requested level.</summary>
	/// <remarks>Negative levels favor speed. Zero selects the default level (3).</remarks>
	/// <exception cref="ArgumentException">The format is not <see cref="VaultArchiveFormat.TarZstd"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The level is outside the Zstandard range.</exception>
	[OverloadResolutionPriority(-1)]
	public static Task<byte[]> ExportArchiveBytesAsync(this IVault vault,
		VaultArchiveFormat format, int zstdLevel, CancellationToken ct = default)
		=> ExportBytesCoreAsync(vault, format, zstdLevel, ct);

	private static async Task<byte[]> ExportBytesCoreAsync(IVault vault, VaultArchiveFormat format,
		int? zstdLevel, CancellationToken ct)
	{
		using MemoryStream buffer = new();
		await ExportCoreAsync(vault, buffer, format, zstdLevel, ct);
		return buffer.ToArray();
	}

	private static SortedDictionary<string, IVaultFile?> Snapshot(IVault vault, CancellationToken ct)
	{
		// Root can expose entries excluded from the provider's dictionaries.
		SortedDictionary<string, IVaultFile?> entries = new(StringComparer.Ordinal);
		Dictionary<string, (string Path, bool IsFile)> paths = new(StringComparer.OrdinalIgnoreCase);
		foreach (var path in vault.Folders.Keys)
			Add(path, null);
		foreach (var (path, file) in vault.Files)
			Add(path, file);
		return entries;

		void Add(string path, IVaultFile? file)
		{
			ct.ThrowIfCancellationRequested();
			if (!CanNormalize && !Ascii.IsValid(path))
				throw new InvalidDataException("Non-ASCII archive paths require Unicode normalization. Enable .NET globalization support.");

			foreach (var segment in path.Split('/'))
			{
				if (segment is "" or "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.')
				    || segment.Any(char.IsControl) || segment.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) >= 0
				    || IsDeviceName(segment))
					throw new InvalidDataException($"Unsafe archive path '{path}'.");
			}

			// Track implied parent directories as well, even for flat custom providers.
			for (int index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
				TrackPath(path[..index], isFile: false);

			TrackPath(path, isFile: file is not null);
			if (!entries.TryAdd(path, file))
				throw new InvalidDataException($"Duplicate archive path '{path}'.");
		}

		void TrackPath(string path, bool isFile)
		{
			// Use NFC only for collision detection. Archive entries keep their original spelling.
			string key = path.Normalize(NormalizationForm.FormC);
			if (paths.TryAdd(key, (path, isFile))) return;
			var previous = paths[key];
			if (previous.Path != path)
				throw new InvalidDataException($"Conflicting archive paths '{previous.Path}' and '{path}'.");
			if (previous.IsFile || isFile)
				throw new InvalidDataException($"A file conflicts with directory '{path}'.");
		}
	}

	private static bool IsDeviceName(string segment)
	{
		string stem = segment.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
		return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
			|| (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]));
	}
}
