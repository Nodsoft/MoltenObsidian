# Import a GitHub wiki from the CLI

Copy a GitHub wiki's pages and attachments into a local vault. Git must be on your `PATH`. For private repositories, configure Git credentials in advance because the clone runs without prompts.

## Usage

```
moltenobsidian import ghwiki <LINK> [LOCATION] [OPTIONS]
```

## Parameters

| Parameter | Description |
| --- | --- |
| `<LINK>` | Required HTTPS URL on `github.com`. A wiki, wiki page, repository or clone URL (`.git` or `.wiki.git`) imports the entire wiki. |
| `[LOCATION]` | Destination folder. Defaults to the current directory (`.`). The CLI creates it if needed. An existing folder must be empty, including hidden files and folders. |
| `--obsidian-links` | Use Obsidian wikilinks for simple internal page links. By default, the importer writes relative Markdown links. |
| `-h`, `--help` | Show help for this command. |

## Examples

Replace `owner` and `project` with the GitHub account and repository name. Open `ProjectVault` in Obsidian after the import.

```sh
moltenobsidian import ghwiki https://github.com/owner/project/wiki ./ProjectVault
```

To import into the current directory with wikilinks, start in an empty folder.

```sh
moltenobsidian import ghwiki https://github.com/owner/project.wiki.git --obsidian-links
```

If a failure or cancellation leaves a partial import, retry in a fresh directory. See [[Library/GitHub Wiki Import|the importer guide]] for details on how pages, folders and links change.
