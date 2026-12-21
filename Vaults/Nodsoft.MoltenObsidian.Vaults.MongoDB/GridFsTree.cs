using System.Collections.Concurrent;
using MongoDB.Bson;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

/// <summary>Maintains the vault's path indexes and the corresponding parent and child references.</summary>
internal sealed class GridFsTree
{
	private readonly GridFSBucket _bucket;
	private readonly ConcurrentDictionary<string, IVaultFolder> _folders = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, IVaultFile> _files = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, IVaultNote> _notes = new(StringComparer.Ordinal);

	internal GridFsFolder Root { get; }
	internal IReadOnlyDictionary<string, IVaultFolder> Folders { get; }
	internal IReadOnlyDictionary<string, IVaultFile> Files { get; }
	internal IReadOnlyDictionary<string, IVaultNote> Notes { get; }

	internal GridFsTree(IVault vault, GridFSBucket bucket)
	{
		_bucket = bucket;
		Root = new GridFsFolder(vault, "", null);
		Folders = _folders.AsReadOnly();
		Files = _files.AsReadOnly();
		Notes = _notes.AsReadOnly();
	}

	internal void Load(GridFsSource source, IEnumerable<BsonDocument> rows)
	{
		foreach (var row in rows)
		{
			if (source.GetKey(row.GetValue("filename", BsonNull.Value)) is not { } key) continue;
			GridFsEntity? entry = key.EndsWith('/') ? EnsureFolder(key[..^1]) : (GridFsFile?)_files.GetValueOrDefault(key);
			if (entry?.Revision is { } existing)
			{
				// Revisions arrive newest first, possibly across multiple cursor batches.
				existing.AddOlderId(row["_id"]);
				continue;
			}
			string? type = row.GetValue("contentType", BsonNull.Value) is BsonString mime && !string.IsNullOrWhiteSpace(mime.Value)
				? mime.Value : null;
			var revision = new GridFsRevision([row["_id"]], type);
			if (entry is GridFsFolder folder) folder.Revision = revision;
			else AddFile(key, revision);
		}
	}

	internal GridFsFolder EnsureFolder(string path)
	{
		var parent = Root;
		if (path.Length == 0) return parent;
		foreach (var segment in path.AsSpan().Split('/'))
		{
			string folderPath = path[..segment.End];
			if (_files.ContainsKey(folderPath)) throw PathConflict(folderPath);
			if (_folders.TryGetValue(folderPath, out var existing))
			{
				parent = (GridFsFolder)existing;
				continue;
			}
			var child = new GridFsFolder(Root.Vault, folderPath, parent);
			parent.Attach(child);
			_folders[folderPath] = child;
			parent = child;
		}
		return parent;
	}

	internal static string ParentPath(string path)
	{
		int separator = path.LastIndexOf('/');
		return separator < 0 ? "" : path[..separator];
	}

	internal GridFsFile AddFile(string path, GridFsRevision revision)
	{
		if (_folders.ContainsKey(path)) throw PathConflict(path);
		var parent = EnsureFolder(ParentPath(path));
		GridFsFile file = path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
			? new GridFsNote(path, parent, _bucket) : new GridFsFile(path, parent, _bucket);
		file.Revision = revision;
		parent.Attach(file);
		Index(file);
		return file;
	}

	private void Index(GridFsEntity entity)
	{
		if (entity is GridFsFolder folder) _folders[folder.Path] = folder;
		else
		{
			_files[entity.Path] = (GridFsFile)entity;
			if (entity is IVaultNote note) _notes[entity.Path] = note;
		}
	}

	internal void Remove(GridFsEntity entity)
	{
		entity.Parent!.Detach(entity);
		foreach (var item in entity.Subtree())
		{
			if (item is GridFsFolder) _folders.TryRemove(item.Path, out _);
			else
			{
				_files.TryRemove(item.Path, out _);
				_notes.TryRemove(item.Path, out _);
			}
		}
	}

	internal GridFsEntity Move(GridFsEntity entity, string destination, GridFsFolder parent)
	{
		Remove(entity);
		if (entity is GridFsFile && (entity is IVaultNote) != destination.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			return AddFile(destination, entity.Revision!);

		int sourceLength = entity.Path.Length;
		entity.Parent = parent;
		foreach (var item in entity.Subtree())
		{
			item.Path = destination + item.Path[sourceLength..];
			Index(item);
		}
		parent.Attach(entity);
		return entity;
	}

	private static InvalidDataException PathConflict(string path)
		=> new($"GridFS path '{path}' is both a file and a folder.");
}
