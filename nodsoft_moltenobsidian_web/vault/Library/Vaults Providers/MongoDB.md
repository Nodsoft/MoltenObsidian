# MongoDB GridFS Vault Provider

Use [`Nodsoft.MoltenObsidian.Vaults.MongoDB`](https://www.nuget.org/packages/Nodsoft.MoltenObsidian.Vaults.MongoDB) to read and edit notes and attachments in GridFS. A path prefix lets several handbooks share one bucket. The provider builds the folder tree from file metadata and streams each file when you open it. You do not need a manifest or a local copy.

## Set up the examples

Start with the .NET 10 or 11 SDK and a local MongoDB server listening on port 27017. To use a different test server, set the `MOLTENOBSIDIAN_MONGODB_URI` environment variable to its connection string. Both examples write to the `handbooks` bucket in the `moltenobsidian_demo` database.

```sh
dotnet new console -o Handbook
cd Handbook
dotnet package add Nodsoft.MoltenObsidian.Vaults.MongoDB
dotnet package add Microsoft.Extensions.DependencyInjection
```

Readers need access to the bucket's `handbooks.files` and `handbooks.chunks` collections. For full editing, grant permission to insert, update and delete records and to create GridFS indexes. Keep the MongoDB client alive while the vault or any open streams are in use.

## Upload with the MongoDB driver

Replace `Program.cs` with this example. It uploads a note using the MongoDB .NET driver included as a dependency, then reads it through `IVault`. If your application already publishes files to GridFS, skip the upload and register its existing database.

```csharp
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using Nodsoft.MoltenObsidian;
using Nodsoft.MoltenObsidian.Vault;

var uri = Environment.GetEnvironmentVariable("MOLTENOBSIDIAN_MONGODB_URI")
    ?? "mongodb://127.0.0.1:27017";
using var client = new MongoClient(uri);
var database = client.GetDatabase("moltenobsidian_demo");
var bucket = new GridFSBucket(database, new GridFSBucketOptions { BucketName = "handbooks" });

await bucket.UploadFromBytesAsync(
    "support/Guides/Start.md",
    Encoding.UTF8.GetBytes("# Welcome to support"),
    new GridFSUploadOptions { Metadata = new BsonDocument("contentType", "text/markdown") });

var services = new ServiceCollection();
services.AddSingleton<IMongoDatabase>(database);
services.AddMoltenObsidianGridFsVault(
    sp => sp.GetRequiredService<IMongoDatabase>(),
    bucketName: "handbooks",
    pathPrefix: "support/");

using var provider = services.BuildServiceProvider();
var vault = provider.GetRequiredService<IVault>();
var note = await vault.Notes["Guides/Start.md"].ReadDocumentAsync();
Console.WriteLine(note.Text);
```

Run `dotnet run`. The console prints `# Welcome to support`. Each run uploads another revision.

## Write through the vault

To let the application publish notes, replace `Program.cs` with this standalone example. The registration provides the same singleton through `IWritableVault` and `IVault`, so readers see edits made through the writer immediately.

```csharp
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Nodsoft.MoltenObsidian;
using Nodsoft.MoltenObsidian.Vault;

var uri = Environment.GetEnvironmentVariable("MOLTENOBSIDIAN_MONGODB_URI")
    ?? "mongodb://127.0.0.1:27017";
using var client = new MongoClient(uri);
var database = client.GetDatabase("moltenobsidian_demo");
var services = new ServiceCollection();
services.AddSingleton<IMongoDatabase>(database);
services.AddMoltenObsidianGridFsVault(
    sp => sp.GetRequiredService<IMongoDatabase>(),
    bucketName: "handbooks",
    pathPrefix: "support/");

using var provider = services.BuildServiceProvider();
var writer = provider.GetRequiredService<IWritableVault>();
var vault = provider.GetRequiredService<IVault>();
const string path = "Guides/Start.md";
using var content = new MemoryStream(Encoding.UTF8.GetBytes("# Getting started"));
await writer.WriteNoteAsync(path, content);
Console.WriteLine((await vault.Notes[path].ReadDocumentAsync()).Text);
```

Run `dotnet run` to print `# Getting started`. The write creates `Guides` if needed. Subsequent writes to the same path add a new revision and keep the previous ones.

## Map GridFS filenames to vault paths

Store each path in the GridFS `filename` field, using forward slashes between folders. With `pathPrefix: "support/"`, the provider removes `support/` from the start of each matching filename.

| GridFS filename | Vault path | Where it appears |
| --- | --- | --- |
| `support/Guides/Start.md` | `Guides/Start.md` | `Notes` and `Files` |
| `support/Guides/map.png` | `Guides/map.png` | `Files` only |
| `support-archive/Guides/Start.md` | Outside the prefix | Excluded |

For these files, `vault.GetFolder("Guides")` contains both the note and the image. Prefixes and paths are case-sensitive. `support` and `support/` select the same folder. Omit `pathPrefix` to include the whole bucket. A prefix with no matches yields an empty root.

Use relative paths without backslashes, empty segments, `.` or `..`. The editing methods also accept one leading slash relative to the vault root. An invalid prefix raises `ArgumentException`. The provider skips malformed filenames. If one path names both a file and a folder, as in `Guides` and `Guides/Start.md`, opening the vault raises `InvalidDataException`.

The provider infers folders from filenames. It preserves empty folders with a zero-byte GridFS entry whose name ends in a slash and whose `metadata.moltenObsidianFolder` flag is the Boolean `true`. For example, a marker named `support/Guides/` represents the `Guides` folder and stays out of `Files`. Before deleting a child or moving it to another folder, the vault ensures its original parent has a marker, even if other children are still visible. The vault root needs no marker.

## Read attachments and content types

The `.md` extension identifies notes regardless of case or MIME type. For every file, `IVaultFile.ContentType` uses the nonblank string in `metadata.contentType`, falling back to the filename extension and then `application/octet-stream` for unknown types.

Browsing folders reads no file chunks. If your bucket also contains `support/Guides/map.png`, append this code to stream the image to a new file.

```csharp
await using var image = await vault.Files["Guides/map.png"].OpenReadAsync();
await using var output = File.Open("map.png", FileMode.CreateNew, FileAccess.Write);
await image.CopyToAsync(output);
```

## Manage edits and revision history

Use **one writer** for a bucket or any overlapping prefixes. Each vault serializes its own edits and reads from the primary. Separate instances do not share a lock. When the vault opens, it selects the greatest `uploadDate` for each filename. For equal dates, the highest `_id` in MongoDB sort order wins.

- `WriteNoteAsync` and `WriteFileAsync` stream content to GridFS. An overwrite updates the existing file object to read the new revision. Use `CreateFolderAsync` to create an empty folder.
- `MoveNoteAsync`, `MoveFileAsync` and `MoveFolderAsync` move all revisions. The destination parent must exist and the destination must be free. A folder move includes its descendants.
- `DeleteNoteAsync`, `DeleteFileAsync` and `DeleteFolderAsync` **permanently delete all revisions** of the selected path. Folder deletion includes the entire subtree.

Each successful change raises one `VaultUpdate` event on that vault. Creating a folder or file raises `Add`, overwriting raises `Update`, moving raises `Move` and deleting raises `Remove`. Automatically created parents raise no separate events. Calling `CreateFolderAsync` for an existing folder returns it without raising an event.

A move or deletion spanning multiple revisions can fail partway through. The vault attempts to reload its indexes from GridFS and throws `IOException`. Check the stored paths before retrying because some revisions may already have moved or been deleted. After a reload, look up the affected files and folders again.

## Reopen after external changes

Each vault keeps the ordered revision IDs for each file and folder marker in memory. External uploads, including writes through another vault instance, leave that selection unchanged and raise no events. If a selected revision disappears, reading it reports the affected vault path and never switches to another revision.

An edit raises `IOException` if it detects a change to the revision history, even if only an older revision was replaced, or an unexpected child in the affected subtree. Edits also check for files blocking the configured prefix or its parent folders. For example, a file named `support` prevents creating `support/Guides/Start.md`. Resolve any conflict and reopen the vault before retrying. Opening a fresh vault directly leaves the registered singleton unchanged.

```csharp
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

IVault refreshed = await GridFsVault.OpenAsync(
    database, bucketName: "handbooks", pathPrefix: "support/");
```
