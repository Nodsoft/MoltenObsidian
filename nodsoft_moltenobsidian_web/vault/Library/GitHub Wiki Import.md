# Import a GitHub wiki

Use `GitHubWikiImporter` to turn a GitHub wiki into an Obsidian vault. It copies pages and attachments, builds folders from the wiki navigation, and updates links to follow the new paths.

To import directly into a local folder from the command line, use `moltenobsidian import ghwiki` with the [[Tool/Index|CLI tool]].

## Set up the destination

The importer needs an **empty** `IWritableVault`. This example uses the [[Library/Vaults Providers/Filesystem|filesystem provider]] so you can open the result in Obsidian. Add both packages to your .NET project.

```sh
dotnet package add Nodsoft.MoltenObsidian.Import.GitHubWiki
dotnet package add Nodsoft.MoltenObsidian.Vaults.FileSystem
```

For a temporary vault, you can use the [[Library/Vaults Providers/InMemory|in-memory provider]] instead.

## Import from GitHub

`ImportAsync` uses Git to make a temporary shallow clone of the wiki's default branch. Make sure Git is on your `PATH`. For private repositories, configure Git credentials in advance because the clone runs without prompts.

Replace `owner` and `project` with the GitHub account and repository name. Omit the `.wiki.git` suffix.

```csharp
using Nodsoft.MoltenObsidian.Import.GitHubWiki;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;

var output = Directory.CreateDirectory("ProjectVault");
using var vault = FileSystemVault.FromDirectory(output);

var paths = await GitHubWikiImporter.ImportAsync("owner", "project", vault);

foreach (var (source, destination) in paths)
    Console.WriteLine($"{source} -> {destination}");
```

When the import finishes, open `ProjectVault` in Obsidian.

## Import a local checkout

If you already have the wiki in a folder named `project.wiki`, replace the `ImportAsync` line above with this call. Start with an empty output folder separate from the checkout.

```csharp
var paths = await GitHubWikiImporter.ImportDirectoryAsync(
    new DirectoryInfo("project.wiki"), vault,
    repositoryFullName: "owner/project");
```

`ImportDirectoryAsync` works offline without Git. The optional `repositoryFullName` lets the importer recognize absolute GitHub URLs for pages and raw attachments in this wiki.

> [!NOTE]
> Both methods reject a nonempty vault or conflicting paths before writing. For example, `Home.md` and `index.md` would both produce `index.md`. If a write fails or you cancel during the import, files already written remain in the vault. Retry with a fresh, empty destination.

## How pages become notes

The importer reads the root `_Sidebar.md` first, then `_Footer.md`. The first entry for a page determines its location. Neither navigation file becomes a note.

For example, suppose `_Sidebar.md` contains this heading and nested bullet list.

```md
# Docs
- [Setup](Start)
  - [Install](Install)
```

The heading creates the `Docs` folder. Because **Setup** has children, its label names a folder and its linked page becomes that folder's `index.md`. A parent without a link just groups its children in a folder.

The importer prefixes generated folder names reserved by Windows with `_` on every platform. For example, the heading `# CON` creates `_CON`. The importer checks for path conflicts after renaming folders and before writing to the vault.

Both methods return a dictionary mapping each imported file's wiki-relative path to its vault-relative path. Here's the output for a wiki with this sidebar, a home page, an unlisted FAQ, and an image.

```text
FAQ.markdown -> FAQ.md
Home.md -> index.md
Install.md -> Docs/Setup/Install.md
Start.md -> Docs/Setup/index.md
img/setup.png -> img/setup.png
```

`Home.md` becomes the vault's root `index.md`. Unlisted pages keep their source folders. Both `.md` and `.markdown` pages become `.md` notes. The importer copies other files as attachments and skips dot-prefixed files and folders, symbolic links, and `moltenobsidian.manifest.json`.

## How links change

By default, the importer rewrites local links and images as relative Markdown paths. In the example above, `[Install](Install#linux)` in `Home.md` becomes `[Install](Docs/Setup/Install.md#linux)` in `index.md`.

Pass `useObsidianLinks: true` to either method to convert simple page links to Obsidian wikilinks. In nested notes, generated wikilinks start at the vault root, as in `[[/Docs/Setup/Install.md|Install]]`. Images, links in tables, reference links, and links with titles or percent-encoded fragments keep Markdown syntax. External links and unresolved targets stay unchanged in both modes.

### Rendering links to accented headings

The importer preserves fragments such as `#caf%C3%A9` in both modes. The default HTML converter gives the heading `Café` the ID `cafe`. To match the decoded fragment `café`, use GitHub-style heading IDs when rendering the imported notes.

```csharp
using Markdig.Extensions.AutoIdentifiers;
using Nodsoft.MoltenObsidian;
using Nodsoft.MoltenObsidian.Converter;

var builder = new ObsidianPipelineBuilder();
builder.Extensions.Replace<AutoIdentifierExtension>(new AutoIdentifierExtension(AutoIdentifierOptions.GitHub));
var converter = new ObsidianHtmlConverter(builder.Build());
var note = await vault.Notes["index.md"].ReadDocumentAsync();
string html = note.ToHtml(converter);
```
