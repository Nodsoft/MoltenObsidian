# Vault Manifest management

A vault manifest lists files for clients that cannot browse the remote directory. The CLI writes the list to `moltenobsidian.manifest.json`.

## Usage

```
moltenobsidian manifest generate <VAULT_PATH> [OPTIONS]
```

## Parameters

| Parameter | Description |
| --- | --- |
| `<VAULT_PATH>` | Required path to an existing vault directory. The CLI checks for a `.obsidian` folder at its root. |
| `-o`, `--output <FOLDER>` | Existing directory for the manifest. Defaults to the vault root. |
| `-f`, `--force` | Skip the `.obsidian` check and overwrite an existing manifest without prompting. |
| `--ignore-folder <NAME>` | Replace the default folder exclusions. Repeat for each folder name to ignore at any depth. |
| `--ignore-file <NAME>` | Replace the default file exclusions. Repeat for each filename to ignore at any depth. |
| `--include-page-trees` | Add each note's heading tree to the manifest. The CLI omits `pageTrees` by default. |
| `--watch` | Regenerate on changes and overwrite without prompting. The `.obsidian` check still applies unless you also use `--force`. |
| `--debug` | Print diagnostics and indent the manifest JSON. |
| `-h`, `--help` | Show help for this command. |

## Examples

Generate a manifest in the vault root.

```sh
moltenobsidian manifest generate ./MyVault
```

Each entry reserves `path`, `size`, `hash` (SHA-256) and `contentType`. The generator copies other frontmatter fields into the entry and ignores reserved names regardless of case. The note itself keeps all its frontmatter. Regenerate older manifests if a frontmatter field conflicted with a generated value.

### Page trees

Include Markdown headings to build on-page navigation without downloading each note.

```sh
moltenobsidian manifest generate ./MyVault --include-page-trees
```

The keys in `pageTrees` match the paths in `files`. For example, `pageTrees["Docs/Guide.md"].roots` contains the top-level headings for that note. Follow each heading's `children` in document order. A note without headings has an empty `roots` array. Attachments have no entry.

Each heading includes its original `level`, plain-text `title`, and inline Markdown `displayTitle`. When present, `id` matches the HTML heading's ID without the leading `#`.

In .NET, the generator returns a `PageTree` for each note. You can also use its `Headings` property to access all headings in document order.

```csharp
RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, includePageTrees: true);
PageTree guide = manifest.PageTrees!["Docs/Guide.md"];
```

### Ignored Files / Folders

The default exclusions apply at every level of the vault.

| Type | Excluded names |
| --- | --- |
| Folders | `.obsidian`, `.git`, `.vs`, `.vscode`, `node_modules` |
| Files | `.DS_Store`, `moltenobsidian.manifest.json` |

To exclude `Draft.md` in every folder and keep the default exclusions, repeat the two default filenames alongside `Draft.md`. The folder list stays unchanged.

```sh
moltenobsidian manifest generate ./MyVault --ignore-file .DS_Store --ignore-file moltenobsidian.manifest.json --ignore-file Draft.md
```

To exclude just one path, such as `Docs/Draft.md`, use the filters in [[Tool/Static Site Generation|Static Site Generation]] when exporting a site.
