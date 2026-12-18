using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Export.Archive;

/// <summary>Supported containers for a complete, editable vault.</summary>
public enum VaultArchiveFormat
{
	/// <summary>ZIP with deflated file entries.</summary>
	Zip,
	/// <summary>POSIX TAR compressed with gzip.</summary>
	TarGZip,
	/// <summary>POSIX TAR compressed with bzip2.</summary>
	TarBZip2
}

/// <summary>Exports the original files and folders exposed by a vault.</summary>
public static class VaultArchiveExtensions
{
	/// <summary>Writes an archive at the current position of a writable stream, leaving it open.</summary>
	/// <remarks>
	/// The entry list is captured before writing. File contents are read on demand.
	/// Discard partial output on error or cancellation. Non-seekable TAR inputs require temporary storage.
	/// </remarks>
	/// <exception cref="InvalidDataException">A path is unsafe or conflicts with another entry.</exception>
	public static async Task ExportArchiveAsync(this IVault vault, Stream destination,
		VaultArchiveFormat format = VaultArchiveFormat.Zip, CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(vault);
		ArgumentNullException.ThrowIfNull(destination);
		if (!destination.CanWrite)
			throw new ArgumentException("The destination must be writable.", nameof(destination));
		if (!Enum.IsDefined(format))
			throw new ArgumentOutOfRangeException(nameof(format));

		ct.ThrowIfCancellationRequested();
		var entries = Snapshot(vault, ct);
		await using ArchiveWriter writer = await ArchiveWriter.CreateAsync(destination, format, ct);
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
	public static async Task<byte[]> ExportArchiveBytesAsync(this IVault vault,
		VaultArchiveFormat format = VaultArchiveFormat.Zip, CancellationToken ct = default)
	{
		using MemoryStream buffer = new();
		await vault.ExportArchiveAsync(buffer, format, ct);
		return buffer.ToArray();
	}

	private static SortedDictionary<string, IVaultFile?> Snapshot(IVault vault, CancellationToken ct)
	{
		// Root can expose entries excluded from the provider's dictionaries.
		SortedDictionary<string, IVaultFile?> entries = new(StringComparer.Ordinal);
		Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
		foreach (var path in vault.Folders.Keys)
			Add(path, null);
		foreach (var (path, file) in vault.Files)
			Add(path, file);
		return entries;

		void Add(string path, IVaultFile? file)
		{
			ct.ThrowIfCancellationRequested();
			foreach (var segment in path.Split('/'))
			{
				if (segment is "" or "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.')
				    || segment.Any(char.IsControl) || segment.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) >= 0
				    || IsDeviceName(segment))
					throw new InvalidDataException($"Unsafe archive path '{path}'.");
			}

			// Track implied parent directories as well, even for flat custom providers.
			for (int index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
			{
				string parent = path[..index];
				CheckSpelling(parent);
				if (entries.TryGetValue(parent, out var ancestor) && ancestor is not null)
					throw new InvalidDataException($"A file conflicts with directory '{parent}'.");
			}

			if (file is not null && paths.ContainsKey(path))
				throw new InvalidDataException($"Conflicting archive path '{path}'.");
			CheckSpelling(path);
			if (!entries.TryAdd(path, file))
				throw new InvalidDataException($"Duplicate archive path '{path}'.");
		}

		void CheckSpelling(string path)
		{
			if (!paths.TryAdd(path, path) && paths[path] != path)
				throw new InvalidDataException($"Conflicting archive paths '{paths[path]}' and '{path}'.");
		}
	}

	private static bool IsDeviceName(string segment)
	{
		string stem = segment.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
		return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
			|| (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]));
	}
}
