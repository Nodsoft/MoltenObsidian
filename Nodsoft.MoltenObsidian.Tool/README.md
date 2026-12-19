# Molten Obsidian - CLI Tool
#### Package: [`Nodsoft.MoltenObsidian.Tool`](https://www.nuget.org/packages/Nodsoft.MoltenObsidian.Tool)

## Premise
Molten Obsidian vaults require some extra steps before using them in your projects, depending on the use case and data source. To remedy the menial tasks, we provided a CLI Tool to assist developers with rapidly building their solutions around Molten Obsidian.

## Installation
Installing the tool is extremely straightforward, given the [`dotnet` CLI tool](https://learn.microsoft.com/en-us/dotnet/core/tools/) framework. First be sure to have the [.NET SDK ](https://dotnet.microsoft.com/en-us/download/dotnet) installed.

Then, it's a one-line matter, to install globally :
```sh  
dotnet tool install --global Nodsoft.MoltenObsidian.Tool
```  

Or, if you prefer installing it locally within the scope of your project/solution :
```sh  
dotnet new tool-manifest # if you are setting up this repo
dotnet tool install --local Nodsoft.MoltenObsidian.Tool
```  

### Update
Updating the tool is just as easy, using one command (depending on your install path) :
```sh  
dotnet tool update -g Nodsoft.MoltenObsidian.Tool # Tool was setup on Global
dotnet tool update -l Nodsoft.MoltenObsidian.Tool # Tool was setup on Local
```


## Usage
Using this tool is very easy and intuitive.  
The integrated help provides a syntax check, as such :

```sh  
moltenobsidian -h
```  

All subsequent commands follow the conventional POSIX structure :
```sh  
moltenobsidian <command> [subcommand] [-a|--arguments [value]]  
```


# Features

## Export an editable vault

Create an archive from a local folder or a remote vault manifest. Extract it into an empty folder and open that folder in Obsidian. The archive preserves original Markdown, links, frontmatter and attachments. Use `ssg generate` for rendered HTML.

```sh
moltenobsidian export archive --from-folder ./MyVault -o MyVault.zip
moltenobsidian export archive --from-folder ./MyVault -o Notes.tar.gz --exclude-obsidian
moltenobsidian export archive --from-folder ./MyVault -o Notes.tar.zst --zstd-level=-3
moltenobsidian export archive --from-folder ./MyVault --format tar.zst --zstd-level 12 -o Backup
moltenobsidian export archive --from-url https://example.com/vault/moltenobsidian.manifest.json -o Notes.tar.bz2
moltenobsidian export archive --from-url ftps://example.com/docs/index.json --format zip -o RemoteVault
```

| Option | Behaviour |
| --- | --- |
| `--from-folder <FOLDER>` | Local vault. A settings directory is optional. Symbolic links and junctions are rejected. |
| `--from-url <URL>` | Full HTTP, HTTPS, FTP or FTPS manifest URL. Files are relative to the manifest directory after any HTTP redirects. |
| `-o`, `--output <FILE>` | Required file in an existing directory outside the source vault. |
| `--format <FORMAT>` | `zip`, `tar.gz`, `tar.bz2` or `tar.zst`. A filename with no extension gains the chosen suffix, defaulting to `.zip`. An explicit suffix must match. |
| `--zstd-level <LEVEL>` | Only for `tar.zst`. Accepts integers from `-131072` to `22`. Omit this option or pass `0` for the default level of `3`. |
| `--exclude-obsidian` | Omit Obsidian settings and plugins. Use this when sharing a vault that contains private plugin data. |
| `-f`, `--force` | Replace an existing file after the new archive succeeds. |

The CLI creates private temporary files and new archives. On Unix, only the owner can read or write them. A forced replacement retains any stricter owner permissions. On Windows, a replacement keeps the existing file's access control list.

Specify exactly one source. Local exports include `.obsidian` by default and retain the other filesystem exclusions (`.git`, `.vs`, `.vscode`, `node_modules`, `.DS_Store` and `moltenobsidian.manifest.json`).

Local exports index the vault once without watching for changes. Avoid editing files during the export because the CLI reads their contents as it writes the archive. The CLI rejects file or folder names that collide after Unicode normalization and case-insensitive comparison.

For faster Zstandard exports, use a negative level such as `--zstd-level=-3`. Higher positive levels can reduce archive size at the cost of more time and memory, especially at levels 20–22. To extract `Notes.tar.zst`, run `tar -xf Notes.tar.zst` in an empty directory with a Zstandard-capable version of `tar`. Some installations also require the `zstd` executable.

Remote archives include only files listed in the manifest. The default manifest omits `.obsidian`. To include settings for a trusted private destination, generate the manifest with the following replacement folder exclusions. Make sure the files themselves are available beside the manifest.

```sh
moltenobsidian manifest generate ./MyVault --ignore-folder .git --ignore-folder .vs --ignore-folder .vscode --ignore-folder node_modules
```

The CLI checks each supplied file size and Base64 SHA-256 hash while downloading. Missing fields are allowed. A mismatch fails the export and leaves any previous archive intact. Regenerate a stale manifest after editing the source files.

Use HTTPS or FTPS for private vaults. FTP sends credentials and content in clear text. FTPS uses explicit TLS by default (port 21) and implicit TLS on port 990. The command accepts FTP user information in the URL. Avoid including secrets in shell history. For compressed TAR downloads, reserve temporary disk space for the largest file.

## Import a GitHub wiki

Import the wiki's pages and attachments into a local vault. Install Git on your `PATH` and configure Git credentials in advance for private repositories. The clone runs without prompts.

```text
moltenobsidian import ghwiki <link> [location] [--obsidian-links]
```

Replace `owner` and `project` with the GitHub account and repository name. This command creates `ProjectVault` if needed. Open that folder in Obsidian after the import.

```sh
moltenobsidian import ghwiki https://github.com/owner/project/wiki ./ProjectVault
```

You can also use a wiki page URL, the repository URL (`https://github.com/owner/project` with or without `.git`), or the wiki clone URL (`https://github.com/owner/project.wiki.git`). All forms import the entire wiki.

Omit `location` to import into the current directory (`./`). An existing destination must be completely empty, including hidden files and folders. If a failure or cancellation leaves a partial import, retry in a fresh directory.

`Home.md` becomes `index.md`. The importer uses the sidebar and footer to organize pages into folders and rewrites local links as relative Markdown paths. To use Obsidian wikilinks for simple page links, run this from an empty directory.

```sh
moltenobsidian import ghwiki https://github.com/owner/project/wiki --obsidian-links
```


## Vault Manifest management

### Premise
A vault manifest lists files for clients that cannot browse the remote directory. Each entry reserves `path`, `size`, `hash` (SHA-256) and `contentType`. The generator copies other frontmatter fields into the entry and ignores reserved names regardless of case. The note itself keeps all its frontmatter. Regenerate older manifests if a frontmatter field conflicted with a generated value.

This is a process that is fully automated using the CLI Tool, and that we plan to also export to a GitHub Actions CI step in the near future.

### Usage
Creating a manifest goes as follows:
```sh  
moltenobsidian manifest generate "/path/to/vault/root/"
```  

The given path will then be checked for the existence of the `./.obsidian/` folder, indicative of the presence of an Obsidian Vault. While the creation of a manifest is not contingent on the presence of this folder (as it will be ignored anyways), it is preferred, to ensure that an invalid path was not specified.  
Nonetheless, if you're adamant on the location, you can bypass the checks by running the same command with the `-f|--force` argument, which will force the creation of a manifest, regardless of that validating folder's presence.

Similarly, there may be cases where you need to output the manifest to a separate folder. In these edge cases, specifying the `-o|--output <output-folder>` argument will allow you to output the manifest in a different folder (all while retaining the conventionally contingent `moltenobsidian.manifest.json` filename).

Use `--ignore-folder` or `--ignore-file` to replace the corresponding default list. Each option accepts a name that matches at any depth in the vault. Repeat the option to ignore multiple names.
```sh  
moltenobsidian manifest generate "/path/to/vault/root" --ignore-folder ".obsidian" --ignore-folder ".git" --ignore-folder ".github"
```  
```sh  
moltenobsidian manifest generate "/path/to/vault/root" --ignore-file "document.md" --ignore-file "secrets.json"
```  

For reference, these are the default exclusions:

| **Entity Type** | **Exclusions** |  
| --- | --- |  
| **Folders** | `.obsidian` `.git` `.vs` `.vscode` `node_modules` |  
| **Files** | `.DS_Store` `moltenobsidian.manifest.json` |


### Page trees

Use `--include-page-trees` to add a Markdown heading outline for each note. By default, the manifest omits the `pageTrees` section.

```sh
moltenobsidian manifest generate "/path/to/vault" --include-page-trees
moltenobsidian ssg generate --from-folder "/path/to/vault" -o "/destination/directory" --generate-manifest --include-page-trees
```

Look up a note by its exact file path, for example `pageTrees["Docs/Guide.md"].roots`. Each heading has a `level`, plain-text `title`, Markdown `displayTitle`, optional HTML `id`, and `children` in document order. Notes without headings have an empty `roots` array. Attachments have no entry.

## Static HTML export

### Premise
Sometimes you would like to use your vault in non-ASP.NET applications.  
This feature allows you to export a vault to static html files to be used where you like.

### Usage
Exporting a local MoltenObsidian vault to a specified directory goes as follows :
```sh  
moltenobsidian ssg generate --from-folder "/path/to/local/vault" -o "/destination/directory"
```  

The `ssg` command also supports exporting remote vaults from HTTP or FTP :
```sh  
moltenobsidian ssg generate --from-url "https://url/to/remote/vault/moltenobsidian.manifest.json" -o "/destination/directory"
moltenobsidian ssg generate --from-url "ftp://url/to/remote/vault/moltenobsidian.manifest.json" -o "/destination/directory"
```

> [!NOTE]
> If the `-o` flag is not specified, the command will output to the current working directory.

Default ignored file and folders are the same as in `moltenobsidian manifest generate`

### Supported Protocols
Below are the protocols currently supported for vault exports :

| Protocol | URI segment           |
| -------- | --------------------- |
| HTTP     | `http://`, `https://` |
| FTP      | `ftp://`, `ftps://`   | 
