# Export a vault from the CLI

Create an archive from a local or remote vault. Extract it into an empty folder and open that folder in Obsidian. The archive preserves original Markdown, links, frontmatter and attachments. For rendered HTML, see [[Tool/Static Site Generation|Static Site Generation]].

## Usage

Specify exactly one source and an output file.

```
moltenobsidian export archive --from-folder <FOLDER> -o <FILE> [OPTIONS]
moltenobsidian export archive --from-url <URL> -o <FILE> [OPTIONS]
```

## Parameters

| Parameter | Description |
| --- | --- |
| `--from-folder <FOLDER>` | Local vault directory. The `.obsidian` folder is optional. The CLI rejects symbolic links and junctions. |
| `--from-url <URL>` | HTTP, HTTPS, FTP or FTPS manifest URL. A trailing `/` selects `moltenobsidian.manifest.json`. |
| `-o`, `--output <FILE>` | Required file in an existing directory outside the source vault. |
| `--format <FORMAT>` | Choose `zip`, `tar.gz`, `tar.bz2` or `tar.zst`. Defaults to the output suffix, or `zip` if absent. The CLI appends a missing suffix and rejects a conflicting one. |
| `--zstd-level <LEVEL>` | Only for `tar.zst`. Accepts integers from `-131072` to `22`. Omit this option or pass `0` for the default level of `3`. |
| `--exclude-obsidian` | Omit `.obsidian` settings and plugins, which the CLI includes by default when available. |
| `-f`, `--force` | Replace an existing file only after the new archive succeeds. |
| `-h`, `--help` | Show help for this command. |

## Examples

### Local vault

Create a ZIP for your own use or omit settings and private plugin data before sharing a compressed TAR file.

```sh
moltenobsidian export archive --from-folder ./MyVault -o MyVault.zip
moltenobsidian export archive --from-folder ./MyVault -o Notes.tar.gz --exclude-obsidian
```

Local exports skip `.git`, `.vs`, `.vscode`, `node_modules`, `.DS_Store` and `moltenobsidian.manifest.json`.

Local exports index the vault once without watching for changes. Avoid editing files during the export because the CLI reads their contents as it writes the archive. The CLI rejects file or folder names that collide after Unicode normalization and case-insensitive comparison.

### Zstandard compression

Use a negative level for faster exports. Higher positive levels can reduce archive size at the cost of more time and memory, especially at levels 20–22.

```sh
moltenobsidian export archive --from-folder ./MyVault -o Notes.tar.zst --zstd-level=-3
moltenobsidian export archive --from-folder ./MyVault --format tar.zst --zstd-level 12 -o Backup
```

To extract `Notes.tar.zst`, run `tar -xf Notes.tar.zst` in an empty directory with a Zstandard-capable version of `tar`. Some installations also require the `zstd` executable.

### Remote vault

The CLI resolves file paths relative to the manifest directory after any HTTP redirects.

```sh
moltenobsidian export archive --from-url https://example.com/vault/moltenobsidian.manifest.json -o Notes.tar.bz2
moltenobsidian export archive --from-url ftps://example.com/docs/index.json --format zip -o RemoteVault
```

Remote archives include only files listed in the [[Tool/Vault Manifests|vault manifest]]. The default manifest omits `.obsidian`. To include settings for a trusted private destination, generate the manifest with the following replacement folder exclusions. Make sure the files themselves are available beside the manifest.

```sh
moltenobsidian manifest generate ./MyVault --ignore-folder .git --ignore-folder .vs --ignore-folder .vscode --ignore-folder node_modules
```

The CLI checks each supplied file size and Base64 SHA-256 hash while downloading. Missing fields are allowed. A mismatch fails the export and leaves any previous archive intact. Regenerate a stale manifest after editing the source files.

Use HTTPS or FTPS for private vaults. FTP sends credentials and content in clear text. FTPS uses explicit TLS by default (port 21) and implicit TLS on port 990. The command accepts FTP user information in the URL. Avoid including secrets in shell history. For compressed TAR downloads, reserve temporary disk space for the largest file.

## File permissions

The CLI creates private temporary files and new archives. On Unix, only the owner can read or write them. A forced replacement retains any stricter owner permissions. On Windows, a replacement keeps the existing file's access control list.

For .NET applications, see [[Library/Vault Archive Export|Vault archive export]].
