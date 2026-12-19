# Vault Manifest management

## Premise
A vault manifest lists files for clients that cannot browse the remote directory. Each entry reserves `path`, `size`, `hash` (SHA-256) and `contentType`. The generator copies other frontmatter fields into the entry and ignores reserved names regardless of case. The note itself keeps all its frontmatter. Regenerate older manifests if a frontmatter field conflicted with a generated value.

This is a process that is fully automated using the CLI Tool, and that we plan to also export to a GitHub Actions CI step in the near future.

## Usage
Creating a manifest goes as follows:
```sh  
moltenobsidian manifest generate "/path/to/vault/root/"
```  

The given path will then be checked for the existence of the `./.obsidian/` folder, indicative of the presence of an Obsidian Vault. While the creation of a manifest is not contingent on the presence of this folder (as it will be ignored anyways), it is preferred, to ensure that an invalid path was not specified.  
Nonetheless, if you're adamant on the location, you can bypass the checks by running the same command with the `-f|--force` argument, which will force the creation of a manifest, regardless of that validating folder's presence.

### Page trees

To build on-page navigation without downloading each note, include its Markdown headings in the manifest. The `pageTrees` section is optional and omitted by default.

```sh
moltenobsidian manifest generate "/path/to/vault" --include-page-trees
```

For static site exports, use `--generate-manifest --include-page-trees` together. Both commands keep the option in effect during `--watch`.

The keys in `pageTrees` match the paths in `files`. For example, `pageTrees["Docs/Guide.md"].roots` contains the top-level headings for that note. Follow each heading's `children` in document order. A note without headings has an empty `roots` array. Attachments have no entry.

Each heading includes its original `level`, plain-text `title`, and inline Markdown `displayTitle`. When present, `id` matches the HTML heading's ID without the leading `#`.

In .NET, the generator returns a `PageTree` for each note. You can also use its `Headings` property to access all headings in document order.

```csharp
RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, includePageTrees: true);
PageTree guide = manifest.PageTrees!["Docs/Guide.md"];
```

### Ignored Files / Folders
Similarly, there may be cases where you need to output the manifest to a separate folder. In these edge cases, specifying the `-o|--output <output-folder>` argument will allow you to output the manifest in a different folder (all while retaining the conventionally contingent `moltenobsidian.manifest.json` filename).

Finally, if the default list of excluded folders/files is not sufficient, you can overwrite the list using the `--exclude-folder` and `--exclude-file` arguments. These can be invoked multiple times in the same command, like so:
```sh  
moltenobsidian manifest generate "/path/to/vault/root" --exclude-folder ".obsidian" --exclude-folder ".git" --exclude-folder ".github"
```  
```sh  
moltenobsidian manifest generate "/path/to/vault/root" --exclude-file "my/secret/document.md" --exclude-file "secrets.json"
```  

For reference, these are the default exclusions:

| **Entity Type** | **Exclusions**                                    |
| --------------- | ------------------------------------------------- |
| **Folders**     | `.obsidian` `.git` `.vs` `.vscode` `node_modules` |
| **Files**       | `.DS_STORE`                                       |

### Developer features
Some features of the manifest command are specifically oriented for development and automation purposes.  
Here is a detailed account of some of the extra features baked into this command :

| Flag      | Description                                                              | Notes                                  |
| --------- | ------------------------------------------------------------------------ | -------------------------------------- |
| `--force` | Forces any existing manifest found at the output path to be overwritten. |                                        |
| `--watch` | Continuously watches for changes and updates the manifest accordingly.   | Implicitly enables the `--force` flag. |
| `--debug` | Prints out extra information, similar to a verbose flag.                 |                                        |
