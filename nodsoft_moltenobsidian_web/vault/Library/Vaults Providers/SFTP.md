# SFTP Vault Provider

Use the SFTP provider in a server-side .NET app to serve a published vault or edit files over SSH. Both modes reuse one SSH connection per vault and fetch file contents on demand.

```sh
dotnet package add Nodsoft.MoltenObsidian.Vaults.Sftp
```

## Choose what the app can see

- **Read-only** `SftpRemoteVault` loads `moltenobsidian.manifest.json` once. Only the listed files appear in `IVault`. Use this for a documentation site.
- **Writable** `WritableSftpRemoteVault` scans the remote directory when opened. It includes empty folders and unpublished files. Use this for a trusted editor.

Confine each SFTP account to the vault on the server. Give the site a read-only account and the editor a separate account with write access. Neither needs an interactive shell. Set `RootPath` to the absolute path **as seen by that account**. If [ChrootDirectory](https://man.openbsd.org/sshd_config.5#ChrootDirectory) makes the handbook the account's root, use `/`.

Both modes reject symbolic links. Server-side restrictions matter because paths can change between a check and a file operation.

## Publish a read-only vault

Install the [[Tool/Index|CLI]] and generate a [[Tool/Vault Manifests|vault manifest]] in your local vault. Review the file list and any note frontmatter in the manifest before publishing.

```sh
moltenobsidian manifest generate ./Handbook
```

Upload the listed files with your publishing account. Keep their paths relative to the vault root and upload `moltenobsidian.manifest.json` last. For a handbook with two files, run `sftp publisher@docs.example.org` and enter these commands at the [SFTP prompt](https://man.openbsd.org/sftp.1). This example assumes the remote `Guides` directory already exists.

```text
lcd Handbook
cd /srv/handbook
put Guides/Start.md Guides/Start.md
put Guides/map.png Guides/map.png
put moltenobsidian.manifest.json
bye
```

## Verify the server

Ask the server administrator for the host key fingerprint over a trusted channel. For example, an administrator can use [ssh-keygen](https://man.openbsd.org/ssh-keygen.1) on the server to display the fingerprint of its Ed25519 host key.

```sh
ssh-keygen -l -E sha256 -f /etc/ssh/ssh_host_ed25519_key.pub
```

Copy the `SHA256:…` field, including the prefix, into `Handbook:HostKeyFingerprint` in your app configuration. Use the host key the server presents to the app. The provider checks it before sending credentials. If the key changes, confirm the new fingerprint with the administrator before updating it.

## Register a read-only vault

In an ASP.NET Core app, set `Handbook:PrivateKeyPath` to the local path of the reader's OpenSSH private key. Keep it outside the published vault. Supply `Handbook:PrivateKeyPassphrase` from a secret store if the key is encrypted.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Nodsoft.MoltenObsidian.Vaults.Sftp;

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration.GetSection("Handbook");

void ConfigureVault(SftpVaultOptions options)
{
    options.Host = "docs.example.org";
    options.Port = 22;
    options.Username = "docs-reader";
    options.RootPath = "/srv/handbook";
    options.HostKeyFingerprint = settings["HostKeyFingerprint"]
        ?? throw new InvalidOperationException("Missing SSH host fingerprint.");
    options.PrivateKeyPath = settings["PrivateKeyPath"];
    options.PrivateKeyPassphrase = settings["PrivateKeyPassphrase"];
}

builder.Services.AddMoltenObsidianSftpVault(ConfigureVault);
```

For password authentication, replace both private key assignments with `options.Password = settings["Password"];` and supply `Handbook:Password` from a secret store. Configure exactly one authentication method.

## Read a file

Inject `IVault` into your components. The DI container opens the vault on first use and disposes it on shutdown. Each call to `OpenReadAsync()` gets an independent file handle. Dispose each stream after reading.

```csharp
using Nodsoft.MoltenObsidian.Vault;

static async Task CopyMapAsync(IVault vault, Stream destination)
{
    await using var map = await vault.Files["Guides/map.png"].OpenReadAsync();
    await map.CopyToAsync(destination);
}
```

`Guides/Start.md` appears in both `Notes` and `Files`. The image appears only in `Files`. If a listed file disappears, opening it reports its vault-relative path.

## Edit the remote vault

In the editor app, update `ConfigureVault` with the editor's username and credentials. Replace the read-only registration with this call.

```csharp
builder.Services.AddMoltenObsidianWritableSftpVault(ConfigureVault);
```

`WritableSftpRemoteVault` derives from `SftpRemoteVault` and implements `IWritableVault`. Injecting either `IVault` or `IWritableVault` returns the **same singleton**. Both interfaces expose the editor's tree, including unpublished files.

To manage the lifetime yourself, call `WritableSftpRemoteVault.OpenAsync(options)` with an optional cancellation token. This example creates or replaces a note.

```csharp
var options = new SftpVaultOptions();
ConfigureVault(options);
using var editor = await WritableSftpRemoteVault.OpenAsync(options);
using var content = new MemoryStream("# Getting started"u8.ToArray());
await editor.WriteNoteAsync("Guides/Start.md", content);
```

The editor skips entries named `.obsidian`, `.git`, `.vs`, `.vscode`, `node_modules`, `.DS_Store` or `moltenobsidian.manifest.json` and reserves the prefix `.moltenobsidian-sftp-`. It matches these names and the prefix without regard to case, even on case-sensitive servers. Writes to these paths are blocked.

The root directory must already exist. The editor creates an empty manifest only if the root is completely empty. Even an ignored entry or an empty subfolder prevents this. A populated directory needs no manifest, and the editor leaves any existing manifest untouched.

Use the exact directory names shown in `Folders`, including capitalization, even on a case-insensitive server. Reopen the vault to see changes made by other clients, including any new directories you want to write to.

Successful edits update the editor's tree and raise `VaultUpdate` in commit order. A handler can await another edit. The editor queues that edit's notification until all handlers finish processing the current event.

Use `VaultUpdateEventArgs.Path` for the vault-relative path recorded at commit time. `Entity` points to the live object, which may have moved by the time your handler runs.

**Folder deletion can partially succeed.** The editor refuses to move or delete a folder containing excluded or unindexed entries. If a recursive deletion fails partway through, the editor cannot restore the entries already deleted. It raises a `VaultUpdate` event with `UpdateType.Remove` for each child it actually removed.

If a subscriber also fails while handling these removals, `DeleteFolderAsync` throws an `AggregateException`. Its `InnerExceptions` collection lists the original I/O error first, followed by the subscriber error.

**Overwrites can briefly leave a file unavailable.** The editor uploads a temporary file alongside the original. Before renaming either file, it verifies that the replacement has the original file's POSIX permissions, owner (UID) and group (GID). If the server prevents the editor from preserving these attributes, the overwrite fails and the original stays in place.

After verification, the editor renames the original to a backup, then moves the replacement into place. If that move fails, the editor tries to restore the backup.

## Publish edits and refresh readers

Edits change remote files immediately. Readers can see new contents at an already published path on the next read. Moving or deleting a published file can break its old path before you refresh the manifest.

To publish the updated tree, sync the files you want to share into a clean local `Handbook` directory. Run `moltenobsidian manifest generate ./Handbook --force` and upload the reviewed manifest to the remote root. The CLI's `--force` option skips the `.obsidian` check and overwrites an existing manifest.

Restart the read-only app to recreate its singleton. For manual use, reopen with the reader's settings and dispose the old instance when you're done with it.

```csharp
var options = new SftpVaultOptions();
ConfigureVault(options);
using var vault = await SftpRemoteVault.OpenAsync(options);
```

## Troubleshooting

A host key mismatch raises `AuthenticationException`. Rejected credentials raise `UnauthorizedAccessException`. A missing or invalid manifest raises `InvalidDataException` when opening a read-only vault. Check the reader's root and permissions if it cannot load the manifest.

If a writable vault raises `InvalidDataException` while scanning a directory, check the server's `READDIR` responses. Each entry must include its size, owner and group IDs (UID and GID), file mode, and access and modification timestamps.
