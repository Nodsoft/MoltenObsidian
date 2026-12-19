using System.Collections.Concurrent;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem.Data;

namespace Nodsoft.MoltenObsidian.Vaults.FileSystem;

/// <summary>
/// Provides a filesystem based implementation of the <see cref="IVault"/> interface.
/// </summary>
public sealed class FileSystemVault : IWritableVault, IDisposable
{
	private readonly ConcurrentDictionary<string, IVaultFile> _files;
	private readonly ConcurrentDictionary<string, IVaultFolder> _folders;
	private readonly ConcurrentDictionary<string, IVaultNote> _notes;

	private readonly FileSystemWatcher? _watcher;
	private readonly DirectoryInfo _directoryInfo;
	private readonly object _moveLock = new();

	/// <summary>Stops monitoring the vault for filesystem changes.</summary>
	public void Dispose() => _watcher?.Dispose();

	/// <summary>
	/// Defines the filesystem folders ignored by this vault.
	/// </summary>
	internal IEnumerable<string> ExcludedFolders { get; }
	
	/// <summary>
	/// Defines the filesystem files ignored by this vault.
	/// </summary>
	internal IEnumerable<string> ExcludedFiles { get; }
	
	
	/// <inheritdoc />
	public string Name => _directoryInfo.Name;

	/// <inheritdoc />
	public IVaultFolder Root { get; }

	/// <inheritdoc />
	public IVaultFolder? GetFolder(string? path) => path is null or "" ? Root : Folders.GetValueOrDefault(path);

	/// <inheritdoc />
	public IVaultFile? GetFile(string path) => Files.GetValueOrDefault(Path.HasExtension(path) ? path : Path.ChangeExtension(path, ".md"));

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFile> Files => _files;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultFolder> Folders => _folders;

	/// <inheritdoc />
	public IReadOnlyDictionary<string, IVaultNote> Notes => _notes;

	/// <inheritdoc />
	public event IVault.VaultUpdateEventHandler? VaultUpdate;

	/// <inheritdoc />
	public async ValueTask<IVaultFolder> MoveFolderAsync(string sourcePath, string destinationPath)
	{
		sourcePath = NormalizeMovePath(sourcePath);
		destinationPath = NormalizeMovePath(destinationPath);
		IVaultFolder folder;
		lock (_moveLock)
		{
			if (!_folders.ContainsKey(sourcePath))
				throw new DirectoryNotFoundException("The source folder does not exist.");
			if (destinationPath.StartsWith(sourcePath + "/", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
				throw new ArgumentException("A folder cannot be moved inside itself.", nameof(destinationPath));
			FileSystemVaultFolder parent = GetMoveParent(destinationPath);
			Directory.Move(PhysicalPath(sourcePath), PhysicalPath(destinationPath));
			folder = (IVaultFolder)ApplyMove(sourcePath, destinationPath, parent)!;
		}
		if (VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Move, folder));
		return folder;
	}

	/// <inheritdoc />
	public async ValueTask<IVaultFile> MoveFileAsync(string sourcePath, string destinationPath)
	{
		sourcePath = NormalizeMovePath(sourcePath);
		destinationPath = NormalizeMovePath(destinationPath);
		IVaultFile file;
		lock (_moveLock)
		{
			if (!_files.ContainsKey(sourcePath))
				throw new FileNotFoundException("The source file does not exist.", sourcePath);
			FileSystemVaultFolder parent = GetMoveParent(destinationPath);
			File.Move(PhysicalPath(sourcePath), PhysicalPath(destinationPath));
			file = (IVaultFile)ApplyMove(sourcePath, destinationPath, parent)!;
		}
		if (VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Move, file));
		return file;
	}

	/// <inheritdoc />
	public async ValueTask<IVaultNote> MoveNoteAsync(string sourcePath, string destinationPath)
	{
		sourcePath = NormalizeMovePath(sourcePath);
		destinationPath = NormalizeMovePath(destinationPath);
		if (!sourcePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("The source must be a Markdown file.", nameof(sourcePath));
		if (!destinationPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("The destination must be a Markdown file.", nameof(destinationPath));
		return (IVaultNote)await MoveFileAsync(sourcePath, destinationPath);
	}

	private string PhysicalPath(string path) => Path.Join(_directoryInfo.FullName, path);

	private FileSystemVaultFolder GetMoveParent(string destinationPath)
	{
		if (_files.ContainsKey(destinationPath) || _folders.ContainsKey(destinationPath)
		    || File.Exists(PhysicalPath(destinationPath)) || Directory.Exists(PhysicalPath(destinationPath)))
			throw new InvalidOperationException("An entity already exists at the destination.");
		return FindMoveParent(destinationPath);
	}

	private FileSystemVaultFolder FindMoveParent(string path)
	{
		int separator = path.LastIndexOf('/');
		return separator < 0 ? (FileSystemVaultFolder)Root
			: _folders.TryGetValue(path[..separator], out IVaultFolder? parent) ? (FileSystemVaultFolder)parent
			: throw new DirectoryNotFoundException("The destination parent does not exist.");
	}

	// Called under _moveLock by both the public API and the filesystem watcher.
	private IVaultEntity? ApplyMove(string sourcePath, string destinationPath, FileSystemVaultFolder parent)
	{
		string name = destinationPath[(destinationPath.LastIndexOf('/') + 1)..];
		if (_folders.TryGetValue(sourcePath, out IVaultFolder? sourceFolder))
		{
			var folders = _folders.Where(x => x.Key == sourcePath || x.Key.StartsWith(sourcePath + "/", StringComparison.Ordinal)).ToArray();
			var files = _files.Where(x => x.Key.StartsWith(sourcePath + "/", StringComparison.Ordinal)).ToArray();
			FileSystemVaultFolder folder = (FileSystemVaultFolder)sourceFolder;
			((FileSystemVaultFolder)folder.Parent!).DeleteChildReference(folder);
			folder.Name = name;
			folder.Parent = parent;
			parent.AddChildReference(folder);
			foreach (var item in folders) _folders.TryRemove(item.Key, out _);
			foreach (var item in files)
			{
				_files.TryRemove(item.Key, out _);
				_notes.TryRemove(item.Key, out _);
			}
			foreach (var item in folders) _folders[item.Value.Path] = item.Value;
			foreach (var item in files)
			{
				_files[item.Value.Path] = item.Value;
				if (item.Value is IVaultNote note) _notes[note.Path] = note;
			}
			return folder;
		}
		if (_files.TryRemove(sourcePath, out IVaultFile? sourceFile))
		{
			_notes.TryRemove(sourcePath, out _);
			FileSystemVaultFile file = (FileSystemVaultFile)sourceFile;
			((FileSystemVaultFolder)file.Parent!).DeleteChildReference(file);
			if ((file is IVaultNote) != destinationPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
				file = FileSystemVaultFile.Create(new(PhysicalPath(destinationPath)), parent, this);
			else
			{
				file.Name = name;
				file.Parent = parent;
			}
			parent.AddChildReference(file);
			_files[destinationPath] = file;
			if (file is IVaultNote note) _notes[destinationPath] = note;
			return file;
		}
		return null;
	}

	private static string NormalizeMovePath(string path)
	{
		path = NormalizePath(path);
		if (path.Split('/').Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".."
		        || segment.IndexOfAny(['\\', ':', '\0', '<', '>', '"', '|', '?', '*']) >= 0
		        || segment.EndsWith('.') || segment.EndsWith(' ')))
			throw new ArgumentException("The specified path is invalid.", nameof(path));
		return path;
	}

	/// <summary>
	/// Provides a dictionary of file change locks, by last datetime modified.
	/// This is used to mitigate duplicate dispatches of a given file change event.
	/// </summary>
	private readonly ConcurrentDictionary<string, (SemaphoreSlim, DateTime)> _fileChangeLocks = [];
	
	/// <summary>
	/// Debounce period between file changes.
	/// </summary>
	private static readonly TimeSpan DebouncePeriod = TimeSpan.FromMilliseconds(100);
	
	/// <summary>
	/// Gets the default list of folders to ignore when loading a vault.
	/// </summary>
	public static IEnumerable<string> DefaultIgnoredFolders { get; } = [".obsidian", ".git", ".vs", ".vscode", "node_modules"];
	
	/// <summary>
	/// Gets the default list of files to ignore when loading a vault.
	/// </summary>
	public static IEnumerable<string> DefaultIgnoredFiles { get; } = [".DS_Store", "moltenobsidian.manifest.json"];

	/// <summary>
	/// Creates a new <see cref="FileSystemVault"/> instance from the specified path.
	/// </summary>
	/// <param name="directoryInfo">The path to the vault directory.</param>
	/// <returns>A new <see cref="FileSystemVault"/> instance.</returns>
	/// <exception cref="DirectoryNotFoundException">The specified directory does not exist.</exception>
	/// <exception cref="IOException">An I/O error occurred while reading the vault directory.</exception>
	/// <exception cref="UnauthorizedAccessException">The caller does not have the required permission to access the vault directory.</exception>
	public static FileSystemVault FromDirectory(DirectoryInfo directoryInfo) => FromDirectory(directoryInfo, DefaultIgnoredFolders, DefaultIgnoredFiles);

	/// <summary>
	/// Creates a new <see cref="FileSystemVault"/> instance from the specified path.
	/// </summary>
	/// <param name="directory">The path to the vault directory.</param>
	/// <param name="excludedFolders">A list of folders to exclude from the vault.</param>
	/// <param name="excludedFiles">A list of files to exclude from the vault.</param>
	/// <returns>A new <see cref="FileSystemVault"/> instance.</returns>
	/// <exception cref="DirectoryNotFoundException">The specified directory does not exist.</exception>
	/// <exception cref="IOException">An I/O error occurred while reading the vault directory.</exception>
	/// <exception cref="UnauthorizedAccessException">The caller does not have the required permission to access the vault directory.</exception>
	[PublicAPI]
	public static FileSystemVault FromDirectory(DirectoryInfo directory, 
		IEnumerable<string> excludedFolders,
		IEnumerable<string> excludedFiles
	) => FromDirectory(directory, excludedFolders, excludedFiles, watchForChanges: true);

	/// <summary>Indexes a vault with optional monitoring for external changes.</summary>
	/// <param name="directory">The vault directory.</param>
	/// <param name="excludedFolders">Folder names to exclude from the index.</param>
	/// <param name="excludedFiles">File names to exclude from the index.</param>
	/// <param name="watchForChanges">Set to false for a one-time index. File contents are still read on demand.</param>
	[PublicAPI]
	public static FileSystemVault FromDirectory(DirectoryInfo directory,
		IEnumerable<string> excludedFolders,
		IEnumerable<string> excludedFiles,
		bool watchForChanges
	) => new(directory, excludedFolders, excludedFiles, watchForChanges);

	private FileSystemVault(
		DirectoryInfo directory,
		IEnumerable<string> excludedFolders,
		IEnumerable<string> excludedFiles,
		bool watchForChanges
	) {
		// First make sure the directory exists
		if (!directory.Exists)
		{
			throw new DirectoryNotFoundException("The specified directory does not exist.");
		}

		ExcludedFolders = excludedFolders;
		ExcludedFiles = excludedFiles;

		_directoryInfo = directory;
		Root = new FileSystemVaultFolder(_directoryInfo, null, this);

		// Now we need to load all the files and folders
		_folders = new(Root
			.GetFolders(SearchOption.AllDirectories)
			// Take into account any exclusions
			.Where(folder =>
			{
				string[] segments = folder.Key.Split("/");
				return !segments.Any(excludedFolders.Contains);
			})
		);

		// Load the files from the above folders
		_files = new(_folders.Values.Concat([Root])
			.SelectMany(f => f.GetFiles(SearchOption.TopDirectoryOnly))
			// Take into account any exclusions
			.Where(f =>
			{
				string lastSegment = f.Key.Split("/").Last();
				return !excludedFiles.Contains(lastSegment);
			})
		);

		// Now we need to get all the markdown files.
		// We can do this by filtering the Files dictionary, grabbing all the files that end with ".md".
		_notes = new(Files.Where(static x => x.Key.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			.Select(x => new KeyValuePair<string, IVaultNote>(x.Key, (IVaultNote)x.Value)));
		
		if (!watchForChanges) return;

        // Initialize the watcher
        _watcher = new(directory.FullName)
        {
            EnableRaisingEvents = true,
            IncludeSubdirectories = true
        };
        
        _watcher.Created += OnItemCreated;
        _watcher.Changed += OnItemChanged;
        _watcher.Deleted += OnItemDeleted;
        _watcher.Renamed += OnItemRenamed;
    }

	private string ToRelativePath(string fullPath) => fullPath[(_directoryInfo.FullName.Length + 1)..].Replace('\\', '/');
	
	private void OnItemCreated(object sender, FileSystemEventArgs e) => OnItemCreatedAsync(sender, e).AsTask().GetAwaiter().GetResult();
	private async ValueTask OnItemCreatedAsync(object sender, FileSystemEventArgs e)
	{
		string relativePath = ToRelativePath(e.FullPath);
		IVaultEntity entity;
		lock (_moveLock)
		{
			if (_folders.ContainsKey(relativePath) || _files.ContainsKey(relativePath)) return;
			if (!Path.Exists(e.FullPath)) return; // It may already have been moved or deleted.
			FileSystemVaultFolder parent = FindMoveParent(relativePath);
			if (Directory.Exists(e.FullPath))
			{
				FileSystemVaultFolder folder = new(new(e.FullPath), parent, this);
				_folders.TryAdd(relativePath, folder);
				entity = folder;
			}
			else
			{
				FileSystemVaultFile file = FileSystemVaultFile.Create(new(e.FullPath), parent, this);
				_files.TryAdd(relativePath, file);
				if (file is IVaultNote note) _notes.TryAdd(relativePath, note);
				entity = file;
			}
			if (!parent.Subfolders.Cast<IVaultEntity>().Concat(parent.Files).Any(x => x.Path == relativePath))
				parent.AddChildReference(entity);
		}
		if (VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Add, entity));
	}
	
	private void OnItemRenamed(object sender, RenamedEventArgs e) => OnItemRenamedAsync(sender, e).AsTask().GetAwaiter().GetResult();
	private async ValueTask OnItemRenamedAsync(object sender, RenamedEventArgs e)
	{
		string relativePath = ToRelativePath(e.FullPath);
		string oldRelativePath = ToRelativePath(e.OldFullPath);
		IVaultEntity? entity;
		lock (_moveLock)
		{
			// An API move has already updated the indexes before releasing the lock.
			if (!_folders.ContainsKey(oldRelativePath) && !_files.ContainsKey(oldRelativePath)) return;
			entity = ApplyMove(oldRelativePath, relativePath, FindMoveParent(relativePath));
		}
		if (entity is not null && VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Move, entity));
	}
	
	private void OnItemChanged(object sender, FileSystemEventArgs e) => OnItemChangedAsync(sender, e).AsTask().GetAwaiter().GetResult();
	private async ValueTask OnItemChangedAsync(object sender, FileSystemEventArgs e)
	{
		// There is nothing much to do here. All content changes are effective immediately through the FileSystemVault implementation.
		// We just need to pick up the modified item, and propagate the change through the VaultUpdate event.
		
		string relativePath = ToRelativePath(e.FullPath);
		
		if (!Path.Exists(e.FullPath)) return;
		if (Directory.Exists(e.FullPath))
		{
			if (_folders.TryGetValue(relativePath, out IVaultFolder? folder))
			{
				await (VaultUpdate?.Invoke(this, new(UpdateType.Update, folder)) ?? new());
			}
		}
		else
		{
			if (_files.TryGetValue(relativePath, out IVaultFile? file))
			{
				// Ensure hashes differ
				(SemaphoreSlim semaphore, _) = _fileChangeLocks.GetOrAdd(relativePath, _ => (new(1, 1), DateTime.UnixEpoch));

				if (semaphore.CurrentCount is 0)
				{
					return;
				}
				
				await semaphore.WaitAsync();
				
				try
				{
					// Update w/ reference hash at time of lock
					(_, DateTime lastChange) = _fileChangeLocks[relativePath];
					DateTime current = DateTime.UtcNow;
					
					if (lastChange.Add(DebouncePeriod) < current)
					{
						await (VaultUpdate?.Invoke(this, new(UpdateType.Update, file)) ?? new());
						_fileChangeLocks[relativePath] = new(semaphore, current);
					}
				}
				finally
				{
					semaphore.Release();
				}
			}
		}
	}

	private void OnItemDeleted(object sender, FileSystemEventArgs e) => OnItemDeletedAsync(sender, e).AsTask().GetAwaiter().GetResult();
	private async ValueTask OnItemDeletedAsync(object sender, FileSystemEventArgs e)
	{
		string relativePath = ToRelativePath(e.FullPath);
		IVaultEntity? entity = null;
		lock (_moveLock)
		{
			if (_folders.TryRemove(relativePath, out IVaultFolder? folder)) entity = folder;
			else if (_files.TryRemove(relativePath, out IVaultFile? file))
			{
				_notes.TryRemove(relativePath, out _);
				entity = file;
			}
		}
		if (entity is not null && VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Remove, entity));
	}
	
	/// <inheritdoc />
	public ValueTask<IVaultFolder> CreateFolderAsync(string path)
	{
		lock (_moveLock)
		{
			// First checks : Strip leading slashes and make sure the path is valid
			path = NormalizePath(path);
			
			// Second checks : Does the folder already exist?
			if (Folders.TryGetValue(path, out IVaultFolder? existing))
			{
				return ValueTask.FromResult(existing);
			}
			
			string[] segments = path.Split('/');
			IVaultFolder furthestFolder = Root;
			for (int i = 0; i < segments.Length; i++)
			{
				string currentPath = string.Join('/', segments[..(i + 1)]);
				if (!_folders.TryGetValue(currentPath, out IVaultFolder? existingFolder))
				{
					existingFolder = FileSystemVaultFolder.CreateFolder(currentPath, furthestFolder, this);
					_folders.TryAdd(currentPath, existingFolder);
				}
				furthestFolder = existingFolder;
			}
			return new(furthestFolder);
		}
	}

	/// <inheritdoc />
	public async ValueTask<IVaultFile> WriteFileAsync(string path, Stream content)
	{
		// First checks : Strip leading slashes and make sure the path is valid
		path = NormalizePath(path);
		
		// Does the parent folder exist? If not, create it.
		// Luckily, we can use the CreateFolderAsync method for this.
		IVaultFolder parent = path.Contains('/') ? await CreateFolderAsync(path[..path.LastIndexOf('/')]) : Root;
		
		// Write to file
		FileSystemVaultFile created = await FileSystemVaultFile.WriteFileAsync(path, content, parent, this);
		lock (_moveLock)
		{
			IVaultFile file = _files.GetOrAdd(path, created);
			if (!parent.Files.Contains(file)) ((FileSystemVaultFolder)parent).AddChildReference(file);
			if (file is IVaultNote note) _notes.TryAdd(path, note);
			return file;
		}
	}

	/// <inheritdoc />
	public async ValueTask<IVaultNote> WriteNoteAsync(string path, Stream content)
	{
		// This is just a wrapper around CreateFileAsync with a check for the extension.
		if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("The specified path does not point to a Markdown file.", nameof(path));
		}
		
		return (IVaultNote)await WriteFileAsync(path, content);
	}

	/// <inheritdoc />
	public async ValueTask DeleteFolderAsync(string path)
	{
		// First checks : Strip leading slashes and make sure the path is valid
		path = NormalizePath(path);

		// Second checks : Does the folder exist?
		if (!_folders.TryRemove(path, out IVaultFolder? folder))
		{
			throw new DirectoryNotFoundException("The specified directory does not exist inside the instantiated vault.");
		}
		
		// Cascade delete any downstream files
		_TraverseRemoveDownstream(folder);
		
		// Delete the folder
		((FileSystemVaultFolder)folder).DeleteFolder();
		
		await (VaultUpdate?.Invoke(this, new(UpdateType.Remove, folder)) ?? new());
		return;
		
		void _TraverseRemoveDownstream(IVaultFolder f)
		{
			foreach (IVaultFolder subfolder in f.Subfolders)
			{
				_TraverseRemoveDownstream(subfolder);
			}
			
			foreach (IVaultFile file in f.Files)
			{
				_files.Remove(file.Path, out _);
			}
		}
	}
	
	/// <inheritdoc />
	public async ValueTask DeleteFileAsync(string path)
	{
		// First checks : Strip leading slashes and make sure the path is valid
		path = NormalizePath(path);

		// Second checks : Does the file exist?
		if (!_files.TryRemove(path, out IVaultFile? file))
		{
			throw new FileNotFoundException("The specified file does not exist inside the instantiated vault.");
		}
		
		// Also remove from notes if it's a note
		if (file is IVaultNote)
		{
			_notes.TryRemove(path, out _);
		}
		
		// Delete the file
		((FileSystemVaultFile)file).DeleteFile();
		await (VaultUpdate?.Invoke(this, new(UpdateType.Remove, file)) ?? new());
		return;
	}
	
	/// <inheritdoc />
	public ValueTask DeleteNoteAsync(string path)
	{
		// This is just a wrapper around DeleteFileAsync with a check for the extension.
		if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("The specified path does not point to a Markdown file.", nameof(path));
		}
		
		return DeleteFileAsync(path);
	}
	
	/// <summary>
	/// Strips the leading slash from a path if present, and ensures it is valid.
	/// </summary>
	/// <returns>The normalized path.</returns>
	/// <exception cref="ArgumentException">Thrown if the path is null, empty or invalid.</exception>
	[Pure]
	private static string NormalizePath(string? path)
	{
		if (path is not null)
		{
			// Strip the leading slash if present
			if (path.StartsWith('/'))
			{
				path = path[1..];
			}
		}

		// Is this a valid path?
		if (string.IsNullOrWhiteSpace(path))
		{
			throw new ArgumentException("The specified path is invalid.", nameof(path));
		}

		return path;
	}
}
