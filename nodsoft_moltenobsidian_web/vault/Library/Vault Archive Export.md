# Export a vault in .NET

Install `Nodsoft.MoltenObsidian.Export.Archive` and your chosen vault provider. Export is read-only and works with any `IVault`. Files retain their original contents, paths and extensions. Extract into a new directory and choose **Open folder as vault** in Obsidian.

```sh
dotnet package add Nodsoft.MoltenObsidian.Export.Archive
dotnet package add Nodsoft.MoltenObsidian.Vaults.FileSystem
```

## Write an archive

```csharp
using Nodsoft.MoltenObsidian.Export.Archive;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;

var ignored = FileSystemVault.DefaultIgnoredFolders.Where(name => name != ".obsidian");
using var vault = FileSystemVault.FromDirectory(
    new DirectoryInfo("MyVault"), ignored, FileSystemVault.DefaultIgnoredFiles,
    watchForChanges: false);

await using var output = File.Create("MyVault.zip");
await vault.ExportArchiveAsync(output);
```

Keep the archive outside the source folder. This example indexes the vault once and includes `.obsidian`, so review plugin data and private settings before sharing the archive. Pass `FileSystemVault.DefaultIgnoredFolders` in place of `ignored` to omit settings.

For small vaults, `byte[] bytes = await vault.ExportArchiveBytesAsync();` returns the complete archive in memory. Both methods take an optional format and cancellation token.

| Format | File extension | Content type |
| --- | --- | --- |
| `VaultArchiveFormat.Zip` (default) | `.zip` | `application/zip` |
| `VaultArchiveFormat.TarGZip` | `.tar.gz` | `application/gzip` |
| `VaultArchiveFormat.TarBZip2` | `.tar.bz2` | `application/x-bzip2` |
| `VaultArchiveFormat.TarZstd` | `.tar.zst` | `application/zstd` |

## Choose a Zstandard level

Both export methods accept `zstdLevel` with `VaultArchiveFormat.TarZstd`. Omit it or pass `0` for the default level of `3`. The supported range is `-131072` through `22`. Negative levels favor speed. Higher positive levels can produce smaller files, with increased CPU and memory use, especially at levels 20–22.

```csharp
await using var archive = File.Create("MyVault.tar.zst");
await vault.ExportArchiveAsync(archive, VaultArchiveFormat.TarZstd, zstdLevel: 12);
byte[] bytes = await vault.ExportArchiveBytesAsync(VaultArchiveFormat.TarZstd, zstdLevel: -3);
```

An out-of-range level or a level supplied for another format fails before writing any bytes. To open a `.tar.zst` file, use an extractor that supports Zstandard-compressed TAR archives.

## Offer an ASP.NET Core download

Register your `IVault` and configure authentication and authorization first. Limit access to editors who can read the entire vault. Map this endpoint before starting the application.

```csharp
using Nodsoft.MoltenObsidian.Export.Archive;
using Nodsoft.MoltenObsidian.Vault;

app.MapGet("/vault/download", (IVault vault, HttpContext context) =>
    Results.Stream(
        output => vault.ExportArchiveAsync(output, ct: context.RequestAborted),
        contentType: "application/zip",
        fileDownloadName: "Vault.zip"))
    .RequireAuthorization();
```

The exporter leaves your stream open. If a read fails or the caller cancels, discard any partial output. To guarantee a complete download before sending headers, export to a temporary file first.

## What the archive contains

The exporter snapshots the provider's file and folder lists, including exposed empty directories. It reads file contents sequentially, so avoid editing the vault while exporting. Entries appear at the root of the archive without an extra enclosing directory.

Before writing, the exporter rejects unsafe paths and checks file and folder names for collisions after Unicode normalization (NFC) and case-insensitive comparison. It preserves the original spelling in the archive. If the .NET runtime disables Unicode normalization, only ASCII paths can be exported.

Files hidden by the provider are unavailable. A remote manifest describes files only, so empty directories and unlisted settings cannot be reconstructed. The CLI verifies supplied remote sizes and hashes. The library reads the bytes supplied by the provider.

ZIP streams directly. When a remote file cannot seek, a compressed TAR export temporarily stores that file on disk to determine its size. Allow temporary space for the largest such file.

For shell commands, see [[Tool/Vault Archives|Vault archives]].
