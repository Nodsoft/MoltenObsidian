using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Export.Archive;
using Nodsoft.MoltenObsidian.Tool.Services;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using SharpCompress.Compressors.ZStandard;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Nodsoft.MoltenObsidian.Tool.Commands.Export;

[PublicAPI]
public sealed class ExportArchiveSettings : CommandSettings
{
	[CommandOption("--from-folder <FOLDER>"), Description("Local vault directory.")]
	public string? FromFolder { get; set; }

	[CommandOption("--from-url <URL>"), Description("HTTP, HTTPS, FTP or FTPS vault manifest URL.")]
	public string? FromUrl { get; set; }

	[CommandOption("-o|--output <FILE>"), Description("Required archive file outside the source vault.")]
	public string? Output { get; set; }

	[CommandOption("--format <FORMAT>"), Description("zip, tar.gz, tar.bz2 or tar.zst. Defaults to the output suffix or zip.")]
	public string? Format { get; set; }

	[CommandOption("--zstd-level <LEVEL>"), Description("For tar.zst only, -131072 to 22. Negative levels favor speed. Zero selects the default (3).")]
	public string? ZstdLevel { get; set; }

	[CommandOption("--exclude-obsidian"), Description("Omit .obsidian settings and plugins, which are included when available.")]
	public bool ExcludeObsidian { get; set; }

	[CommandOption("-f|--force"), Description("Replace the destination only after a successful export.")]
	public bool Force { get; set; }

	internal DirectoryInfo? Folder { get; private set; }
	internal Uri? ManifestUri { get; private set; }
	internal FileInfo Destination { get; private set; } = null!;
	internal VaultArchiveFormat ArchiveFormat { get; private set; }
	internal int? ParsedZstdLevel { get; private set; }

	private static readonly Dictionary<string, VaultArchiveFormat> Formats = new(StringComparer.OrdinalIgnoreCase)
	{
		["zip"] = VaultArchiveFormat.Zip,
		["tar.gz"] = VaultArchiveFormat.TarGZip,
		["tar.bz2"] = VaultArchiveFormat.TarBZip2,
		["tar.zst"] = VaultArchiveFormat.TarZstd
	};

	public override ValidationResult Validate()
	{
		if ((FromFolder is null) == (FromUrl is null))
			return ValidationResult.Error("Specify exactly one of --from-folder and --from-url.");
		if (string.IsNullOrWhiteSpace(Output) || Path.GetFileName(Output) is "" or "." or ".." || Directory.Exists(Output))
			return ValidationResult.Error("Specify an archive file with --output.");
		string? suffix = Formats.Keys.FirstOrDefault(name => Output.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
		if ((suffix is null && Path.HasExtension(Output)) || !Formats.TryGetValue(Format ?? suffix ?? "zip", out var format))
			return ValidationResult.Error($"Supported archive formats are {string.Join(", ", Formats.Keys)}.");
		if (suffix is not null && Formats[suffix] != format)
			return ValidationResult.Error("--format conflicts with the output file extension.");
		ParsedZstdLevel = null;
		if (ZstdLevel is not null)
		{
			if (format != VaultArchiveFormat.TarZstd)
				return ValidationResult.Error("--zstd-level requires the tar.zst format.");
			if (!int.TryParse(ZstdLevel, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level)
			    || level < Compressor.MinCompressionLevel || level > Compressor.MaxCompressionLevel)
				return ValidationResult.Error($"--zstd-level must be an integer between {Compressor.MinCompressionLevel} and {Compressor.MaxCompressionLevel}.");
			ParsedZstdLevel = level;
		}

		if (FromFolder is not null)
		{
			if (!Directory.Exists(FromFolder))
				return ValidationResult.Error("The source vault directory does not exist.");
			Folder = new(FromFolder);
		}
		else
		{
			if (!Uri.TryCreate(FromUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ftp" or "ftps")
			    || string.IsNullOrEmpty(uri.Host) || !uri.IsWellFormedOriginalString())
				return ValidationResult.Error("--from-url must be an absolute HTTP, HTTPS, FTP or FTPS manifest URL.");
			ManifestUri = uri;
		}

		ArchiveFormat = format;
		Destination = new(suffix is null ? Output + "." + (Format ?? "zip").ToLowerInvariant() : Output);
		if (Destination.Directory is not { Exists: true } parent || Directory.Exists(Destination.FullName))
			return ValidationResult.Error("The output must name a file in an existing directory.");
		if (Folder is not null)
		{
			string relative = Path.GetRelativePath(Resolve(Folder), Resolve(parent));
			if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
				return ValidationResult.Error("The output must be outside the source vault.");
		}
		if (Destination.Exists && !Force)
			return ValidationResult.Error("The destination already exists. Use --force to replace it.");
		return ValidationResult.Success();
	}

	// Resolve aliases in the parent chain too, e.g. an output directory linked back into the vault.
	private static string Resolve(DirectoryInfo directory)
	{
		if (directory.Parent is null) return directory.FullName;
		if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 &&
		    directory.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target)
			return target.FullName;
		return Path.Join(Resolve(directory.Parent), directory.Name);
	}
}

[UsedImplicitly]
public sealed class ExportArchiveCommand : AsyncCommand<ExportArchiveSettings>
{
	public override ValidationResult Validate(CommandContext context, ExportArchiveSettings settings)
		=> context.Remaining.Parsed.Any() || context.Remaining.Raw.Any()
			? ValidationResult.Error("Unexpected arguments. Run 'moltenobsidian export archive --help' for usage.")
			: ValidationResult.Success();

	public override async Task<int> ExecuteAsync(CommandContext context, ExportArchiveSettings settings, CancellationToken ct)
	{
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
		ct = cancellation.Token;
		Console.CancelKeyPress += Cancel;
		try
		{
			Console.WriteLine("Loading vault...");
			await using var source = settings.Folder is { } folder
				? OpenLocal(folder, settings.ExcludeObsidian, ct)
				: await VaultSource.OpenRemoteAsync(settings.ManifestUri!, settings.ExcludeObsidian, ct);
			IVault vault = source.Manifest is { } manifest ? new VerifiedVault(source.Vault, manifest, ct) : source.Vault;
			int count = vault.Files.Count;
			string files = count == 1 ? "1 file" : $"{count} files";
			Console.WriteLine($"Archiving {files}...");
			long size = await WriteArchiveAsync(vault, settings, ct);
			Console.WriteLine($"Exported {files} ({size} bytes) to {settings.Destination.FullName}.");
			return 0;
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			Console.Error.WriteLine("Archive export cancelled.");
			return 1;
		}
		catch (Exception ex)
		{
			// Network exceptions can contain a manifest URL with credentials or a signed query.
			string detail = ex switch
			{
				HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}.",
				System.Text.Json.JsonException => "Invalid vault manifest. Check the JSON and its files list.",
				InvalidDataException or ArchiveOutputException => ex.Message,
				UnauthorizedAccessException => "Access denied. Check source and destination permissions.",
				IOException when settings.ManifestUri is not null => $"I/O failure. Check the transfer, disk space and output '{settings.Destination.FullName}'.",
				_ when settings.ManifestUri is not null => $"Check the remote URL, credentials and connection ({ex.GetType().Name}).",
				_ => ex.Message
			};
			Console.Error.WriteLine($"Archive export failed. {detail}");
			return 1;
		}
		finally
		{
			Console.CancelKeyPress -= Cancel;
		}

		void Cancel(object? sender, ConsoleCancelEventArgs e)
		{
			e.Cancel = true;
			cancellation.Cancel();
		}
	}

	private static VaultSource OpenLocal(DirectoryInfo root, bool excludeObsidian, CancellationToken ct)
	{
		// FileSystemVault builds the entire tree before filtering. Check links before it recurses.
		RejectLinks(root);
		var ignoredFolders = FileSystemVault.DefaultIgnoredFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (!excludeObsidian) ignoredFolders.Remove(".obsidian");
		var ignoredFiles = FileSystemVault.DefaultIgnoredFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
		ignoredFiles.Add(".git"); // Linked worktrees and submodules use a pointer file.
		var vault = FileSystemVault.FromDirectory(root, ignoredFolders, ignoredFiles, watchForChanges: false);
		return new(vault, vault);

		void RejectLinks(FileSystemInfo item)
		{
			ct.ThrowIfCancellationRequested();
			if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
				throw new InvalidDataException($"Cannot archive a symbolic link or junction: '{item.FullName}'.");
			if (item is DirectoryInfo directory)
				foreach (var child in directory.EnumerateFileSystemInfos())
					RejectLinks(child);
		}
	}

	// Set permissions at creation so even a partial archive is private in a shared directory.
	private static FileStream CreatePrivateArchive(string path)
	{
		const int bufferSize = 65536;
		if (OperatingSystem.IsWindows())
		{
			using var identity = WindowsIdentity.GetCurrent();
			var owner = identity.User ?? throw new UnauthorizedAccessException("Cannot identify the archive owner.");
			var security = new FileSecurity();
			security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
			security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
			return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None,
				bufferSize, FileOptions.Asynchronous, security);
		}

		return new FileStream(path, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
			BufferSize = bufferSize,
			Options = FileOptions.Asynchronous,
			UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
		});
	}

	internal static async Task<long> WriteArchiveAsync(IVault vault, ExportArchiveSettings settings, CancellationToken ct)
	{
		string path = Path.Join(settings.Destination.DirectoryName, Path.GetRandomFileName());
		string destination = settings.Destination.FullName;
		FileStream output;
		try
		{
			output = CreatePrivateArchive(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			throw new ArchiveOutputException($"Cannot create a temporary archive in '{settings.Destination.DirectoryName}'. Check permissions and disk space.", ex);
		}
		try
		{
			long size;
			bool replace;
			await using (output)
			{
				if (settings.ParsedZstdLevel is int level)
					await vault.ExportArchiveAsync(output, settings.ArchiveFormat, level, ct);
				else
					await vault.ExportArchiveAsync(output, settings.ArchiveFormat, ct);
				await output.FlushAsync(ct);
				size = output.Length;
				replace = settings.Force && File.Exists(destination);
				if (replace && !OperatingSystem.IsWindows())
				{
					// Unix rename retains the new inode's mode. Honor stricter permissions on
					// the previous archive without granting anything masked out at creation.
					var mode = File.GetUnixFileMode(output.SafeFileHandle);
					var restricted = mode & File.GetUnixFileMode(destination);
					if (restricted != mode) File.SetUnixFileMode(output.SafeFileHandle, restricted);
				}
			}
			ct.ThrowIfCancellationRequested();
			try
			{
				if (replace)
					File.Replace(path, destination, destinationBackupFileName: null); // Preserves the destination DACL on Windows.
				else
					File.Move(path, destination);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				throw new ArchiveOutputException($"Cannot publish '{settings.Destination.FullName}'. Check for an existing file or a locked destination.", ex);
			}
			return size;
		}
		catch
		{
			File.Delete(path);
			throw;
		}
	}

	private sealed class ArchiveOutputException(string message, Exception inner) : IOException(message, inner);
}
