# Molten Obsidian - CLI Tool

Use [`Nodsoft.MoltenObsidian.Tool`](https://www.nuget.org/packages/Nodsoft.MoltenObsidian.Tool) to import, export and publish Obsidian vaults from the command line.

## Commands

- `export archive` — [[Tool/Vault Archives|Export an editable vault]] as a ZIP or compressed TAR file.
- `import ghwiki` — [[Tool/GitHub Wiki Import|Import a GitHub wiki]] into a local vault.
- `manifest generate` — [[Tool/Vault Manifests|Generate a vault manifest]] for remote clients.
- `ssg generate` — [[Tool/Static Site Generation|Render a static site]] with HTML, YAML and attachments.

## Installation

Install the [.NET SDK](https://dotnet.microsoft.com/en-us/download/dotnet), then install the [tool](https://learn.microsoft.com/en-us/dotnet/core/tools/) globally.

```sh
dotnet tool install --global Nodsoft.MoltenObsidian.Tool
```

For a project-local installation, run these commands in the project directory. Skip the first command if you already have a tool manifest.

```sh
dotnet new tool-manifest
dotnet tool install --local Nodsoft.MoltenObsidian.Tool
```

### Update

Run the command that matches your installation.

```sh
dotnet tool update --global Nodsoft.MoltenObsidian.Tool
dotnet tool update --local Nodsoft.MoltenObsidian.Tool
```

## Usage

For a local installation, replace `moltenobsidian` in the examples with `dotnet tool run moltenobsidian --`. The final `--` passes options such as `--help` through to Molten Obsidian.

```sh
moltenobsidian --help
moltenobsidian manifest generate --help
```

## Parameters

| Parameter | Description |
| --- | --- |
| `<COMMAND>` | Choose a command above. Each command has its own parameters and examples. |
| `-h`, `--help` | List commands or show help for a specific command. |
| `-v`, `--version` | Print the installed CLI version. |
