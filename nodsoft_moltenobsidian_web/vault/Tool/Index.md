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

## Export an editable vault

Use `moltenobsidian export archive --from-folder ./Vault -o Vault.zip` to create a copy you can open in Obsidian. See [[Tool/Vault Archives|Vault archives]] for remote sources, compressed TAR files and settings.

## Import a GitHub wiki

Use the CLI to copy a wiki's pages and attachments into a local vault. Git must be on your `PATH`. For private repositories, configure Git credentials in advance because the clone runs without prompts.

```text
moltenobsidian import ghwiki <link> [location] [--obsidian-links]
```

Replace `owner` and `project` with the GitHub account and repository name. This example creates `ProjectVault` if needed. Open the folder in Obsidian after the import.

```sh
moltenobsidian import ghwiki https://github.com/owner/project/wiki ./ProjectVault
```

The command also accepts a wiki page URL, the repository URL (`https://github.com/owner/project` with or without `.git`), or the wiki clone URL (`https://github.com/owner/project.wiki.git`). Each imports the entire wiki.

Omit `location` to use the current directory (`./`). An existing directory must be completely empty, including hidden files and folders. If a failure or cancellation leaves a partial import, retry in a fresh directory.

Local links use relative Markdown paths by default. From an empty directory, run the following command to convert simple page links to Obsidian wikilinks.

```sh
moltenobsidian import ghwiki https://github.com/owner/project/wiki --obsidian-links
```

See [[Library/GitHub Wiki Import|the importer guide]] for details on how pages, folders and links change.

