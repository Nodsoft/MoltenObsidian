using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Nodsoft.MoltenObsidian.Vaults.MongoDB;

/// <summary>Defines the bucket and the folder within it that is visible to the vault.</summary>
internal sealed class GridFsSource
{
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

	internal IAggregateFluent<BsonDocument> SelectRevisions(IMongoDatabase database)
	{
		// Use MongoDB's BSON ordering for _id, including application-supplied non-ObjectId keys.
		var files = database.GetCollection<BsonDocument>(BucketName + ".files");
		var query = files.Aggregate(new AggregateOptions { Collation = Collation.Simple, AllowDiskUse = true });
		if (_prefix.Length > 0)
			query = query.Match(Builders<BsonDocument>.Filter.Regex("filename", new BsonRegularExpression("^" + Regex.Escape(_prefix))));

		return query
			.Sort(new BsonDocument { { "filename", 1 }, { "uploadDate", -1 }, { "_id", -1 } })
			.Group<BsonDocument>(new BsonDocument
			{
				{ "_id", "$filename" },
				{ "fileId", new BsonDocument("$first", "$_id") },
				{ "contentType", new BsonDocument("$first", "$metadata.contentType") }
			});
	}
}
