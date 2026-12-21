<p align="center"><img src="icon.png" alt="logo" width="256"/></p>
<h1 align="center">MoltenObsidian</h1>
<h3 align="center">.NET 10 and .NET 11 library for <a href="https://obsidian.md">Obsidian</a>-flavoured Markdown parsing, with support for vault mapping and Blazor.</h3>

<div align="center">
	<hr />
	<img alt="GitHub Actions Workflow Status" src="https://img.shields.io/github/actions/workflow/status/Nodsoft/MoltenObsidian/build.yml?style=flat&logo=github&label=test%2Fbuild">
	<img alt="NuGet Core Version" src="https://img.shields.io/nuget/v/Nodsoft.MoltenObsidian?style=flat&logo=nuget&label=core">
	<img alt="NuGet Core Preversion" src="https://img.shields.io/nuget/vpre/Nodsoft.MoltenObsidian?style=flat&logo=nuget&label=core%20(pre)">
	<img alt="NuGet Downloads" src="https://img.shields.io/nuget/dt/Nodsoft.MoltenObsidian?style=flat&logo=nuget">
 	<hr />
 </div>
 <div>&#8203;</div>

## Premise

Molten Obsidian is a high-performance library designed as an easily integrated and lightweight FOSS alternative to [Obsidian Publish](https://publish.obsidian.md). 
With extensibility and integration-oriented conception, this library makes it perfect for integrating Obsidian-flavoured markdown notes on your Blazor App, but also importing entire vaults as a navigation-ready area, with full routing support.

Furthermore, Molten Obisidian extends past the original [Obsidian specifications](https://help.obsidian.md/), aiming to supercharge your documentation/wiki applications and websites needs, using a customizable data source interface, and supercharged YAML frontmatter capabilities.

### Example

**Converting an Obsidian-flavoured Markdown note to HTML** is as simple as this : 
```csharp
using Nodsoft.MoltenObsidian;

// Create a new ObsidianText instance with the content to convert
ObsidianText obsidianMarkdown = new(@"
# Hello, world!   

This is a sample Markdown document.    
And a paragraph with **bold** and *italic* text.
");

// This is the HTML string you can then call in Blazor components as `@htmlText`.
MarkupString htmlText = obsidianMarkdown.ToHtml();
```
But that's just the basics. Under the hood, [Markdig](https://github.com/xoofx/markdig) is what makes it happen. Easy!


**Now let's open an Obsidian vault on the Filesystem, and wire it to a routable Blazor component :**  

*`Startup.cs`*
```csharp
using Nodsoft.MoltenObsidian.Blazor;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;

// First deal with the DI, by adding a Filesystem vault and the Blazor integration:
public void ConfigureServices(IServiceCollection services)
{
	services.AddMoltenObsidianFileSystemVault(new DirectoryInfo("/path/to/vault"));
	services.AddMoltenObsidianBlazorIntegration();
}
```
*`_Imports.razor`*
```razor
@using Nodsoft.MoltenObsidian.Blazor
@using Nodsoft.MoltenObsidian.Blazor.Helpers;
@using Nodsoft.MoltenObsidian.Vault;
```
*`VaultPage.razor`*
```razor
@page "/vault/{*VaultPath}"  
@inject IVault Vault   
  
<ObsidianVaultDisplay BasePath="@this.GetCallingBaseVaultPath()" CurrentPath="@VaultPath" />  
  
@code {  
   [Parameter]  
   public string VaultPath { get; set; }
}
```

In a matter of minutes, you've just created a web app integration for your own Obsidian Vault, for all to see. Congratulations!

Now, let's take it further.

## Customizations

### Vault sources (see: [Vaults](/Vaults))
Molten Obsidian is designed with extensibility at its core, and allows you to implement your own Vault source. Should the [**existing reference Vault providers**](/Vaults) not be suitable for your Vault storage needs, you can provide your own implementation. 

For notes and attachments stored in MongoDB, install `Nodsoft.MoltenObsidian.Vaults.MongoDB`. The [GridFS provider guide](nodsoft_moltenobsidian_web/vault/Library/Vaults%20Providers/MongoDB.md) shows how to publish a note with the MongoDB driver and how to edit a handbook through `IWritableVault`.

**A few examples of additional stores you can implement:**
 - SQL databases
 - Over-the-wire/Network-based (NFS, etc...)
 - VCS-based (Git repo)

If you're finding yourself implementing any of these, feel free to PR! We'll be more than happy to support new vault providers.

### Layouts
Molten Obsidian is meant to tailor itself to your app. As such, you can provide within the Blazor Component a series of `RenderFragment` delegates responsible for organizing the Vault display.

You can provide them in cascade, as such :
```razor
<ObsidianVaultDisplay BasePath="@this.GetCallingBaseVaultPath()" CurrentPath="@VaultPath">  
   <FoundFile Context="file">  
      <h1>Vault note: @file.NoteName</h1>  
      <a class="lead text-muted" href="@file.Parent?.Path">Return to @(file.Parent?.Name ?? "Root")</a>  
  
      <hr />  
  
      @(new MarkupString(file.ReadDocument().ToHtml()))  
   </FoundFile>  
  
   <NotFound>  
      <h3 class="text-warning">Sorry, there is nothing here.</h3>  
   </NotFound>  
</ObsidianVaultDisplay>
```

Alternatively, you can provide delegates, like so :
```razor
<ObsidianVaultDisplay BasePath="@this.GetCallingBaseVaultPath()" CurrentPath="@VaultPath"  
   FoundFile="OnFoundFile"  
   NotFound="OnNotFound"  
/>  

@code {  
   public static RenderFragment OnFoundFile(IVaultNote file) => __builder =>  
   {  
      <h1>Vault note: @file.NoteName</h1>  
      <a class="lead text-muted" href="@file.Parent?.Path">Return to @(file.Parent?.Name ?? "Root")</a>  

      <hr />  

      @(new MarkupString(file.ReadDocument().ToHtml()))  
   };  
     
   public static RenderFragment OnNotFound(string _) => static __builder =>  
   {  
      <h3 class="text-warning">Sorry, there's nothing here.</h3>  
   }; 
}
```


### On this page navigation

Use `ObsidianPageNavigation` to link to the headings of the current note. Calling `ToHtml(out ...)` builds the article and its outline from the same Markdown parse, so duplicate headings and custom IDs have matching link targets.

```razor
@using Nodsoft.MoltenObsidian
@using Nodsoft.MoltenObsidian.Blazor

<ObsidianPageNavigation Tree="_tree" />
<article>@_body</article>

@code {
    [Parameter, EditorRequired] public ObsidianText Document { get; set; }

    private PageTree? _tree;
    private MarkupString _body;

    protected override void OnParametersSet()
    {
        _body = new MarkupString(Document.ToHtml(out PageTree tree));
        _tree = tree;
    }
}
```

The component renders nested lists and marks the link matching the current URL fragment. It hides the navigation when there are no headings to display. Use `Label` to change “On this page”, pass HTML attributes such as `class` to the navigation element, or supply a `HeadingTemplate` for custom inline labels. The template receives a `PageHeading` and runs inside the existing link or text label.

## Export an editable vault

Use the [CLI tool](Nodsoft.MoltenObsidian.Tool/README.md#export-an-editable-vault) to create a ZIP, `.tar.gz`, `.tar.bz2` or Zstandard (`.tar.zst`) archive. Extract it into a new folder and open that folder in Obsidian.

```sh
moltenobsidian export archive --from-folder ./MyVault -o MyVault.zip
moltenobsidian export archive --from-folder ./MyVault -o MyVault.tar.zst --zstd-level=-3
moltenobsidian export archive --from-url https://example.com/vault/moltenobsidian.manifest.json -o MyVault.tar.gz
```

The CLI includes available `.obsidian` settings and plugins by default. Pass `--exclude-obsidian` to omit them before sharing.

In .NET, install `Nodsoft.MoltenObsidian.Export.Archive` and import `Nodsoft.MoltenObsidian.Export.Archive`. Given an `IVault`, export its visible files and folders to a stream or request a byte array.

```csharp
await using var output = File.Create("MyVault.zip");
await vault.ExportArchiveAsync(output);
byte[] bytes = await vault.ExportArchiveBytesAsync(VaultArchiveFormat.TarGZip);
byte[] zstd = await vault.ExportArchiveBytesAsync(VaultArchiveFormat.TarZstd, zstdLevel: 12);
```

The [library guide](nodsoft_moltenobsidian_web/vault/Library/Vault%20Archive%20Export.md) covers provider exclusions, temporary storage and an authorized ASP.NET Core download endpoint.

## Import a GitHub wiki

With Git on your `PATH` and the [CLI tool](Nodsoft.MoltenObsidian.Tool/README.md#import-a-github-wiki) installed, import a wiki into a new or empty folder and open it in Obsidian.

```sh
moltenobsidian import ghwiki https://github.com/owner/project/wiki ./ProjectVault
```

Omit `./ProjectVault` to use the current directory, which must be empty. Add `--obsidian-links` to convert simple page links to Obsidian wikilinks.

To import from .NET, reference `Nodsoft.MoltenObsidian.Import.GitHubWiki` and pass an empty `IWritableVault` to the importer.
This example uses `Nodsoft.MoltenObsidian.Vaults.InMemory`. Use `FileSystemVault.FromDirectory` with an empty directory to save a vault you can open in Obsidian.

```csharp
using Nodsoft.MoltenObsidian.Import.GitHubWiki;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

IWritableVault vault = new InMemoryVault("Project wiki");
var paths = await GitHubWikiImporter.ImportAsync("owner", "repository", vault, useObsidianLinks: true);
```

`ImportAsync` runs Git from `PATH` to shallow-clone the default branch of `https://github.com/owner/repository.wiki.git`.
The checkout is temporary. For private repositories, configure Git credentials in advance because the clone runs without prompts.
To import an existing checkout offline, use a fresh destination and call
`GitHubWikiImporter.ImportDirectoryAsync(new DirectoryInfo("project.wiki"), vault, "owner/repository")`.
The optional repository name lets the importer recognize absolute GitHub URLs for that wiki.

Both methods return a map from source paths to vault paths.

- `Home.md` becomes `index.md`. Headings and nested bullet lists in `_Sidebar.md`, then `_Footer.md`, determine the folders. The first matching entry wins. A linked parent becomes its folder's `index.md`. An unlinked parent creates a folder for its children.
- Navigation files supply the hierarchy and are omitted from the notes. Unlisted pages retain their source location. The importer converts `.md` and `.markdown` pages to `.md` and copies other files as attachments. It skips dot-prefixed entries, symbolic links and generated vault manifests.
- By default, local links and images use relative Markdown paths. Set `useObsidianLinks: true` to turn simple page links into vault wikilinks. Images, table cells, reference definitions and links with titles keep Markdown syntax. External and unresolved links stay unchanged.
- The importer rejects a nonempty destination or conflicting output paths before writing. There is no rollback if a write fails or the import is cancelled. Retry with an empty vault.
## CLI Tool
Our CLI tool aims at cutting down the menial tasks associated with implementing more advanced features of Molten Obsidian, allowing you to better focus on what matters, but also automating any of those integration tasks within you workflow.

### ***See: [Nodsoft.MoltenObsidian.Tool](/Nodsoft.MoltenObsidian.Tool)***

## Running tests

The library, Blazor and CLI test projects use [TUnit](https://tunit.dev/) and Microsoft.Testing.Platform.
Install the SDK selected by `global.json` and the .NET 10 SDK (or ASP.NET Core Runtime 10.0) to test both supported frameworks.
The CLI import test uses Git on `PATH` to clone a temporary local wiki without contacting GitHub.
From the repository root, run:

```shell
dotnet test --report-trx --minimum-expected-tests 1
```

This runs all three suites on .NET 10 and .NET 11 and writes reports under `TestResults`.
To run one project and framework, use:

```shell
dotnet test --project Nodsoft.MoltenObsidian.Tests --framework net11.0
```

Microsoft.Testing.Platform options go directly after `dotnet test`; no `--` separator is needed.
For coverage, add `--coverage --coverage-output-format cobertura`.
The shared build workflow uses the same runner and rejects runs that discover no tests before NuGet publication.

### MongoDB integration tests

The GridFS integration tests skip when `MOLTENOBSIDIAN_MONGODB_URI` is unset. Use an isolated MongoDB server for these tests. The test account must be able to create and drop temporary databases named `moltenobsidian_test_<guid>`, create indexes and read and write GridFS files and chunks.

The Linux CI job uses MongoDB 8.0. To start a disposable server locally, run this command in a separate terminal and leave it running until the tests finish.

```sh
docker run --rm --publish 127.0.0.1:27017:27017 mongo:8.0
```

Once MongoDB is listening on port 27017, run the following in PowerShell from the repository root.

```powershell
$env:MOLTENOBSIDIAN_MONGODB_URI = "mongodb://127.0.0.1:27017"
dotnet test --project Nodsoft.MoltenObsidian.Tests --treenode-filter '/*/*/GridFsVaultTests/*'
```

### Astro documentation site

The [Pages workflow](.github/workflows/deploy-astro-website.yml) tests the generated site on website pull requests and before uploading a deployment. Playwright checks the visible menu against the source vault, opens every article, follows internal links, and exercises desktop navigation, the mobile menu, fragment links and 404 recovery.

Use Node.js 22.12 or newer and pnpm 10.30.3. The Pages workflow installs the latest stable MoltenObsidian CLI. If you already have the CLI, run `dotnet tool update --global Nodsoft.MoltenObsidian.Tool` before testing.

From the repository root, install the dependencies once.

```shell
dotnet tool install --global Nodsoft.MoltenObsidian.Tool
pnpm --dir nodsoft_moltenobsidian_ssg_client install --prod --frozen-lockfile
cd nodsoft_moltenobsidian_web
pnpm install --frozen-lockfile
pnpm exec playwright install chromium
```

After changing the vault or site, run these commands from `nodsoft_moltenobsidian_web`.

```shell
pnpm run generate
pnpm exec astro check
pnpm run build
pnpm test
```

The tests start Astro preview for the built `dist` directory. Set `PLAYWRIGHT_BASE_URL` to an existing deployment to check that site instead. When adding, renaming or retiring a note, update the expected filenames and headings in [site.spec.mjs](nodsoft_moltenobsidian_web/tests/site.spec.mjs) so accidental removals fail the build.
