# Static Site Generation

Render a local or remote vault as HTML for a website. The CLI writes each note's frontmatter to a separate YAML file when present and copies attachments to their original relative paths.

> [!TIP]
> This site's [build workflow](https://github.com/Nodsoft/MoltenObsidian/blob/main/.github/workflows/deploy-astro-website.yml) uses `ssg generate` to turn the documentation vault into content for [Astro](https://github.com/Nodsoft/MoltenObsidian/tree/main/nodsoft_moltenobsidian_web).

## Usage

Specify exactly one source.

```
moltenobsidian ssg generate --from-folder <FOLDER> [OPTIONS]
moltenobsidian ssg generate --from-url <URL> [OPTIONS]
```

## Parameters

| Parameter | Description |
| --- | --- |
| `--from-folder <FOLDER>` | Local vault directory. |
| `--from-url <URL>` | HTTP, HTTPS, FTP or FTPS manifest URL. A trailing `/` selects `moltenobsidian.manifest.json`. |
| `-o`, `--output-path <FOLDER>` | Existing output directory. Defaults to the current working directory. |
| `--ignored-folders <PATH>` | Skip a folder and its contents. Repeat for each case-sensitive, vault-relative folder path, such as `Docs/Drafts`. |
| `--ignored-files <PATH>` | Skip a file. Repeat for each exact, case-sensitive path relative to the vault root, such as `Docs/Draft.md`. |
| `--generate-manifest` | Write `moltenobsidian.manifest.json` alongside the generated files. Local vaults only. |
| `--include-page-trees` | Include each note's heading tree in the manifest. Requires `--generate-manifest`. |
| `--watch` | Rebuild the site and any requested manifest when the vault changes. Local vaults only. |
| `--debug` | Print exclusions and the output path. Indent the JSON when generating a manifest. |
| `-h`, `--help` | Show help for this command. |

## Examples

### Local vault

Export to an existing `site` directory and include [[Tool/Vault Manifests#Page trees|page trees]] for on-page navigation.

```sh
moltenobsidian ssg generate --from-folder ./MyVault -o ./site --generate-manifest --include-page-trees
```

The local vault already skips the [[Tool/Vault Manifests#Ignored Files / Folders|default files and folders]]. This example also skips `Docs/Drafts` and `Docs/Draft.md` in both the site and its manifest.

```sh
moltenobsidian ssg generate --from-folder ./MyVault -o ./site --generate-manifest --ignored-folders Docs/Drafts --ignored-files Docs/Draft.md
```

### Remote vault

Use the URL of a published manifest or the directory containing the default manifest.

```sh
moltenobsidian ssg generate --from-url https://example.com/vault/moltenobsidian.manifest.json -o ./site
moltenobsidian ssg generate --from-url ftps://example.com/vault/ -o ./site
```
