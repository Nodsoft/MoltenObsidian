# MongoDB GridFS Vault Provider

Use [`Nodsoft.MoltenObsidian.Vaults.MongoDB`](https://www.nuget.org/packages/Nodsoft.MoltenObsidian.Vaults.MongoDB) to serve notes and attachments from an existing GridFS bucket. A path prefix lets several handbooks share one bucket. The provider builds the folder tree from file metadata and streams each file when you open it. You do not need a manifest or a local copy.

## Upload and read a note

Start with the .NET 10 or 11 SDK and a local MongoDB server listening on port 27017. The example uses the `moltenobsidian_demo` database and needs permission to upload files and create GridFS indexes. To use a different test server, set the `MOLTENOBSIDIAN_MONGODB_URI` environment variable to its connection string.

```sh
dotnet new console -o Handbook
cd Handbook
dotnet package add Nodsoft.MoltenObsidian.Vaults.MongoDB
dotnet package add Microsoft.Extensions.DependencyInjection
```

Replace `Program.cs` with the following code. The vault is read-only, so the example uploads the note with the MongoDB .NET driver included as a dependency.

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

Run `dotnet run`. The console prints `# Welcome to support`. Each run uploads another revision. If your application already publishes files to GridFS, skip the upload and register its existing database. Keep the MongoDB client alive while the vault or any open streams are in use.

## Map GridFS filenames to vault paths

Store each path in the GridFS `filename` field, using forward slashes between folders. With `pathPrefix: "support/"`, the provider removes `support/` from the start of each matching filename.

| GridFS filename | Vault path | Where it appears |
| --- | --- | --- |
| `support/Guides/Start.md` | `Guides/Start.md` | `Notes` and `Files` |
| `support/Guides/map.png` | `Guides/map.png` | `Files` only |
| `support-archive/Guides/Start.md` | Outside the prefix | Excluded |

For these files, `vault.GetFolder("Guides")` contains both the note and the image. Prefixes and paths are case-sensitive. `support` and `support/` select the same folder. Omit `pathPrefix` to include the whole bucket. A prefix with no matches yields an empty root.

Use relative paths without backslashes, empty segments, `.` or `..`. An invalid prefix raises `ArgumentException`. The provider skips malformed filenames. If one path names both a file and an implied folder, as in `Guides` and `Guides/Start.md`, opening the vault raises `InvalidDataException`.

## Read attachments and content types

The `.md` extension identifies notes regardless of case or MIME type. For every file, `IVaultFile.ContentType` uses the nonblank string in `metadata.contentType`, falling back to the filename extension and then `application/octet-stream` for unknown types.

Browsing folders reads no file chunks. If your bucket also contains `support/Guides/map.png`, append this code to stream the image to a new file.

```csharp
await using var image = await vault.Files["Guides/map.png"].OpenReadAsync();
await using var output = File.Open("map.png", FileMode.CreateNew, FileAccess.Write);
await image.CopyToAsync(output);
```

## Reopen the vault after publishing

The first time your application resolves `IVault`, it gets a singleton with the latest revision of each filename. The provider selects the greatest `uploadDate`. For equal dates, the highest `_id` in MongoDB sort order wins.

The vault reads that exact ID for its lifetime. Uploading a replacement leaves the open vault unchanged. If you delete a selected revision, a read reports the affected vault path and never switches to a different revision.

To pick up new uploads without restarting the application, open a fresh vault directly. This leaves the registered singleton unchanged.

```csharp
using Nodsoft.MoltenObsidian.Vaults.MongoDB;

IVault refreshed = await GridFsVault.OpenAsync(
    database, bucketName: "handbooks", pathPrefix: "support/");
```
