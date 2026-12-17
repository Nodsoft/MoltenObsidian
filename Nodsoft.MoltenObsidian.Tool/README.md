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
Some remote vaults do not support directory listing. As such, one efficient way we've overcome this issue is by creating a conventional file called a Vault Manifest, tasked with listing all files in a vault, along with the path, size, SHA256 checksum, and any frontmatter associated within the file.

This is a process that is fully automated using the CLI Tool, and that we plan to also export to a GitHub Actions CI step in the near future.

### Usage
Creating a manifest goes as follows:
```sh  
moltenobsidian manifest generate "/path/to/vault/root/"
```  

The given path will then be checked for the existence of the `./.obsidian/` folder, indicative of the presence of an Obsidian Vault. While the creation of a manifest is not contingent on the presence of this folder (as it will be ignored anyways), it is preferred, to ensure that an invalid path was not specified.  
Nonetheless, if you're adamant on the location, you can bypass the checks by running the same command with the `-f|--force` argument, which will force the creation of a manifest, regardless of that validating folder's presence.

Similarly, there may be cases where you need to output the manifest to a separate folder. In these edge cases, specifying the `-o|--output <output-folder>` argument will allow you to output the manifest in a different folder (all while retaining the conventionally contingent `moltenobsidian.manifest.json` filename).

Finally, if the default list of excluded folders/files is not sufficient, you can overwrite the list using the `--exclude-folder` and `--exclude-file` arguments. These can be invoked multiple times in the same command, like so:
```sh  
moltenobsidian manifest generate "/path/to/vault/root"--exclude-folder ".obsidian" --exclude-folder ".git" --exclude-folder ".github"
```  
```sh  
moltenobsidian manifest generate "/path/to/vault/root"--exclude-file "my/secret/document.md" --exclude-file "secrets.json"
```  

For reference, these are the default exclusions:

| **Entity Type** | **Exclusions** |  
| --- | --- |  
| **Folders** | `.obsidian` `.git` `.vs` `.vscode` `node_modules` |  
| **Files** | `.DS_STORE` |  


### Page trees

Use `--include-page-trees` to add a Markdown heading outline for each note. By default, the manifest omits the `pageTrees` section.

```sh
moltenobsidian manifest generate "/path/to/vault" --include-page-trees
moltenobsidian ssg generate --from-folder "/path/to/vault" -o "/destination/directory" --generate-manifest --include-page-trees
```

Look up a note by its exact file path, for example `pageTrees["Docs/Guide.md"].roots`. Each heading has a `level`, plain-text `title`, Markdown `displayTitle`, optional HTML `id`, and `children` in document order. Notes without headings have an empty `roots` array. Attachments have no entry.

## Vault export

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
