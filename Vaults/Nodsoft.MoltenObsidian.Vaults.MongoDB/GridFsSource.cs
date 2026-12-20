using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

/// <summary>Defines the bucket and the folder within it that is visible to the vault.</summary>
internal sealed class GridFsSource
{
	internal const string Marker = "moltenObsidianFolder";
	private static readonly FilterDefinitionBuilder<BsonDocument> Filter = Builders<BsonDocument>.Filter;
	private readonly string _prefix;

	internal string BucketName { get; }
	internal string Name { get; }

	internal GridFsSource(string bucketName, string? pathPrefix)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
		BucketName = bucketName;
		if (string.IsNullOrEmpty(pathPrefix))
		{
			_prefix = "";
			Name = bucketName;
			return;
		}

		string folder = pathPrefix.EndsWith('/') ? pathPrefix[..^1] : pathPrefix;
		if (!IsRelativePath(folder))
			throw new ArgumentException("Expected a vault-relative folder path separated by '/'.", nameof(pathPrefix));

		_prefix = folder + "/";
		Name = folder[(folder.LastIndexOf('/') + 1)..];
	}

	internal string? GetRelativePath(string filename)
	{
		if (!filename.StartsWith(_prefix, StringComparison.Ordinal)) return null;
		string path = filename[_prefix.Length..];
		return IsRelativePath(path) ? path : null;
	}

	// GridFS names are literal, platform-independent strings. Never resolve a traversal
	// segment or convert a backslash into a separator when selecting published content.
	internal static bool IsRelativePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.Contains('\0')) return false;
		foreach (var range in path.AsSpan().Split('/'))
		{
			var segment = path.AsSpan(range);
			if (segment is "" or "." or "..") return false;
			if (segment is [var drive, ':', ..] && char.IsAsciiLetter(drive)) return false;
		}
		return true;
	}

	internal string Filename(string path) => _prefix + path;

	internal static string WritablePath(string path, bool requireNote = false)
	{
		if (string.IsNullOrEmpty(path)) throw new ArgumentException("Expected a vault-relative path.", nameof(path));
		if (path.StartsWith('/')) path = path[1..];
		if (!IsRelativePath(path) || path.Split('/').Any(s => string.IsNullOrWhiteSpace(s) || s.EndsWith('.') || s.EndsWith(' ')
			|| s.IndexOfAny([':', '<', '>', '"', '|', '?', '*']) >= 0))
			throw new ArgumentException("Invalid vault-relative path.", nameof(path));
		if (requireNote && !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("A note path must end in .md.", nameof(path));
		return path;
	}

	// A folder marker keeps its trailing slash in the storage key only.
	internal string? GetKey(BsonValue filename)
	{
		if (filename is not BsonString name) return null;
		if (!name.Value.EndsWith('/')) return GetRelativePath(name.Value);
		return GetRelativePath(name.Value[..^1]) is { } folder ? folder + "/" : null;
	}

	private static FilterDefinition<BsonDocument> Under(string prefix)
		=> Filter.Regex("filename", new BsonRegularExpression("^" + Regex.Escape(prefix)));

	private IAggregateFluent<BsonDocument> Entries(IMongoDatabase database, FilterDefinition<BsonDocument> scope)
	{
		// Exclude ordinary trailing-slash entries before sorting, even if they share a
		// filename with a marker. They must never be treated as part of its history.
		// Query equality alone would also match an array containing true.
		FilterDefinition<BsonDocument> marked = new BsonDocument("$expr",
			new BsonDocument("$eq", new BsonArray { "$metadata." + Marker, true }));
		var valid = !Filter.Regex("filename", new BsonRegularExpression(@"[/]\z"))
			| (Filter.Eq("length", 0) & marked);
		var files = database.GetCollection<BsonDocument>(BucketName + ".files");
		return files.Aggregate(new AggregateOptions { Collation = Collation.Simple, AllowDiskUse = true })
			.Match(scope & valid);
	}

	// Use MongoDB's BSON ordering even for application-supplied, non-ObjectId keys.
	private IAggregateFluent<BsonDocument> Revisions(IMongoDatabase database, FilterDefinition<BsonDocument> scope)
		=> Entries(database, scope)
			.Sort(new BsonDocument { { "filename", 1 }, { "uploadDate", -1 }, { "_id", -1 } });

	internal IAggregateFluent<BsonDocument> SelectRevisions(IMongoDatabase database)
		=> Revisions(database, _prefix.Length == 0 ? Filter.Empty : Under(_prefix))
			.Group<BsonDocument>(new BsonDocument
			{
				{ "_id", "$filename" },
				{ "fileId", new BsonDocument("$first", "$_id") },
				{ "count", new BsonDocument("$sum", 1) },
				{ "contentType", new BsonDocument("$first", "$metadata.contentType") }
			});

	// Only read historical IDs for the path being edited. Include exact ancestor
	// filenames so an externally-created file cannot be used as a parent folder.
	internal async Task<Dictionary<string, List<BsonValue>>> GetHistoryAsync(IMongoDatabase database, string path)
	{
		var names = new List<string> { Filename(path) };
		for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
			names.Add(Filename(path[..i]));

		var scope = Filter.In("filename", names) | Under(Filename(path) + "/");
		var history = new Dictionary<string, List<BsonValue>>(StringComparer.Ordinal);
		using var cursor = await Revisions(database, scope)
			.Project<BsonDocument>(new BsonDocument("filename", 1)).ToCursorAsync().ConfigureAwait(false);
		while (await cursor.MoveNextAsync().ConfigureAwait(false))
		{
			foreach (var row in cursor.Current)
			{
				if (GetKey(row["filename"]) is not { } key) continue;
				if (!history.TryGetValue(key, out var ids)) history.Add(key, ids = []);
				ids.Add(row["_id"]);
			}
		}
		return history;
	}

	internal async Task<bool> FolderExistsAsync(IMongoDatabase database, string path)
	{
		using var cursor = await Entries(database, Under(Filename(path) + "/"))
			.Project<BsonDocument>(new BsonDocument("filename", 1)).ToCursorAsync().ConfigureAwait(false);
		while (await cursor.MoveNextAsync().ConfigureAwait(false))
			if (cursor.Current.Any(row => GetKey(row["filename"]) is not null)) return true;
		return false;
	}
}
