using System.Collections.Concurrent;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.InMemory.Data;

namespace Nodsoft.MoltenObsidian.Vaults.InMemory;

/// <summary>
/// Represents an in-memory vault.
/// </summary>
[PublicAPI]
public sealed class InMemoryVault : IWritableVault
{
    private readonly ConcurrentDictionary<string, IVaultFolder> _folders = [];
    private readonly ConcurrentDictionary<string, IVaultFile> _files = [];
    private readonly ConcurrentDictionary<string, IVaultNote> _notes = [];
    
    /// <summary>
    /// Indicates whether the vault is currently in setup mode.
    /// </summary>
    /// <remarks>
    /// When in setup mode, no events are raised for changes to the vault.
    /// </remarks>
    public bool Setup { get; set; }
    
    /// <inheritdoc />
    public string Name { get; private set; }
    
    /// <inheritdoc />
    public IVaultFolder Root { get; private set; }
    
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
        if (!_folders.TryGetValue(sourcePath, out IVaultFolder? source))
            throw new DirectoryNotFoundException("The source folder does not exist.");
        if (destinationPath.StartsWith(sourcePath + "/", StringComparison.Ordinal))
            throw new ArgumentException("A folder cannot be moved inside itself.", nameof(destinationPath));
        InMemoryVaultFolder parent = GetMoveParent(destinationPath);
        var folders = _folders.Where(x => x.Key == sourcePath || x.Key.StartsWith(sourcePath + "/", StringComparison.Ordinal)).ToArray();
        var files = _files.Where(x => x.Key.StartsWith(sourcePath + "/", StringComparison.Ordinal)).ToArray();
        InMemoryVaultFolder folder = (InMemoryVaultFolder)source;
        folder.Parent!.DeleteChildReference(folder);
        folder.Name = destinationPath[(destinationPath.LastIndexOf('/') + 1)..];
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
        if (!Setup && VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Move, folder));
        return folder;
    }

    /// <inheritdoc />
    public async ValueTask<IVaultFile> MoveFileAsync(string sourcePath, string destinationPath)
    {
        sourcePath = NormalizeMovePath(sourcePath);
        destinationPath = NormalizeMovePath(destinationPath);
        if (!_files.TryGetValue(sourcePath, out IVaultFile? source))
            throw new FileNotFoundException("The source file does not exist.", sourcePath);
        InMemoryVaultFolder parent = GetMoveParent(destinationPath);
        string name = destinationPath[(destinationPath.LastIndexOf('/') + 1)..];
        InMemoryVaultFile file = (InMemoryVaultFile)source;
        // Changing the Markdown extension also changes the entity's runtime type.
        if ((file is IVaultNote) != destinationPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            using Stream content = await file.OpenReadAsync();
            InMemoryVaultFile replacement = InMemoryVaultFile.Create(name, content, parent, this);
            file.DeleteFile();
            file = replacement;
        }
        else
        {
            file.Parent!.DeleteChildReference(file);
            file.Name = name;
            file.Parent = parent;
        }
        parent.AddChildReference(file);
        _files.TryRemove(sourcePath, out _);
        _notes.TryRemove(sourcePath, out _);
        _files[destinationPath] = file;
        if (file is IVaultNote note) _notes[destinationPath] = note;
        if (!Setup && VaultUpdate is not null) await VaultUpdate(this, new(UpdateType.Move, file));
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

    private InMemoryVaultFolder GetMoveParent(string destinationPath)
    {
        if (_files.ContainsKey(destinationPath) || _folders.ContainsKey(destinationPath))
            throw new InvalidOperationException("An entity already exists at the destination.");
        int separator = destinationPath.LastIndexOf('/');
        return separator < 0 ? (InMemoryVaultFolder)Root
            : _folders.TryGetValue(destinationPath[..separator], out IVaultFolder? parent) ? (InMemoryVaultFolder)parent
            : throw new DirectoryNotFoundException("The destination parent does not exist.");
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
    /// Initializes a new instance of the <see cref="InMemoryVault"/> class with a specified name and cache.
    /// </summary>
    /// <param name="name">The name of the vault.</param>
    /// <param name="setup">Indicates whether the vault is in setup mode.</param>
    [PublicAPI]
    public InMemoryVault(string name, bool setup = false) 
    {
        Name = name;
        Setup = setup;
        Root = new InMemoryVaultFolder("/", null, this);
    }
    
    /// <inheritdoc />
    public async ValueTask<IVaultFolder> CreateFolderAsync(string path)
    {
        // First checks : Strip leading slashes and make sure the path is valid
        path = NormalizePath(path);

        // Second checks : Does the folder already exist?
        if (Folders.TryGetValue(path, out IVaultFolder? existing))
        {
            return existing;
        }
        
        // Walk from the root, reusing existing parents.
        string[] segments = path.Split('/');
        IVaultFolder furthestFolder = Root;

        for (int i = 0; i < segments.Length; i++)
        {
            string currentPath = string.Join('/', segments[..(i+1)]);
			
            if (!_folders.TryGetValue(currentPath, out IVaultFolder? existingFolder))
            {
                existingFolder = InMemoryVaultFolder.CreateFolder(segments[i], (InMemoryVaultFolder)furthestFolder, this);
                _folders.TryAdd(currentPath, existingFolder);
            }
            furthestFolder = existingFolder;
        }

        if (!Setup && VaultUpdate is not null)
        {
            // Raise the vault update event
            await VaultUpdate.Invoke(this, new(UpdateType.Add, furthestFolder));
        }
        
        return furthestFolder;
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
        ((InMemoryVaultFolder)folder).DeleteFolder();

        if (!Setup && VaultUpdate is not null)
        {
            // Raise the vault update event
            await VaultUpdate.Invoke(this, new(UpdateType.Remove, folder));
        }
        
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
    public async ValueTask<IVaultFile> WriteFileAsync(string path, Stream content)
    {
        // First checks : Strip leading slashes and make sure the path is valid
        path = NormalizePath(path);
        
        // Does the parent folder exist? If not, create it.
        // Luckily, we can use the CreateFolderAsync method for this.
        IVaultFolder parent = path.Contains('/') ? await CreateFolderAsync(path[..path.LastIndexOf('/')]) : Root;
		
        // Write to file
        InMemoryVaultFile created = await InMemoryVaultFile.WriteFileAsync(path[(path.LastIndexOf('/') + 1)..], content, (InMemoryVaultFolder)parent, this);
        _files.TryAdd(path, created);
		
        if (created is IVaultNote note)
        {
            _notes.TryAdd(path, note);
        }
		
        if (!Setup && VaultUpdate is not null)
        {
            // Raise the vault update event
            await VaultUpdate.Invoke(this, new(UpdateType.Add, created));
        }
        
        return created;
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
        ((InMemoryVaultFile)file).DeleteFile();
        
        if (!Setup && VaultUpdate is not null)
        {
            // Raise the vault update event
            await VaultUpdate.Invoke(this, new(UpdateType.Remove, file));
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
    public async ValueTask DeleteNoteAsync(string path)
    {
        // This is just a wrapper around DeleteFileAsync with a check for the extension.
        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The specified path does not point to a Markdown file.", nameof(path));
        }
		
        await DeleteFileAsync(path);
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
