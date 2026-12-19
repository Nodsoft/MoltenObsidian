# PageTree

`PageTree` is a read-only outline of the Markdown headings in one note. The **On this page** menu on this site uses a page tree. You can also use one to search for sections or preview a note's contents before downloading it.

## Build a table of contents

With the `Nodsoft.MoltenObsidian` package, call `GetPageTree()` on an `ObsidianText` to read the outline without rendering HTML. Start at `Roots` and follow each heading's `Children` to preserve the nesting.

```csharp
using Nodsoft.MoltenObsidian;

ObsidianText note = new("""
    # CLI guide
    ## Windows
    #### **Update**
    ## Linux
    #### **Update**
    ## Support {#help}
    """);

PageTree tree = note.GetPageTree();
foreach (PageHeading root in tree.Roots)
    PrintHeading(root, "");

static void PrintHeading(PageHeading heading, string indent)
{
    Console.WriteLine(indent + heading.Title);
    foreach (PageHeading child in heading.Children)
        PrintHeading(child, indent + "  ");
}
```

Each heading belongs to the nearest preceding heading with a smaller level number. Both **Update** headings keep their original `Level` of 4 and sit directly under their level 2 parents. Skipping level 3 leaves no gap in the outline.

```
CLI guide
  Windows
    Update
  Linux
    Update
  Support
```

For a note in a [[Library/Vaults Providers/Index|vault]], call `ReadDocumentAsync()` on the `IVaultNote` so wikilinks in headings resolve in that vault. A note without headings has empty `Roots` and `Headings` collections.

## Find and link to a section

`Headings` lists the same headings in document order. Use it for a search box or section picker. Search `Title` for plain text (`Update`) and use `DisplayTitle` when you need the inline Markdown (`**Update**`).

If you're also displaying the note, use `ToHtml(out ...)` in place of `GetPageTree()`. It builds the HTML and outline from one parse, so every link target matches the rendered heading.

```csharp
string html = note.ToHtml(out PageTree outline);

foreach (PageHeading heading in outline.Headings)
{
    if (heading.Title == "Update" && heading.Id is { Length: > 0 } id)
        Console.WriteLine("#" + Uri.EscapeDataString(id));
}
```

The default converter produces `#update` for Windows and `#update-1` for Linux. The explicit ID on **Support** gives it the target `#help`. Use `Id` to build links because titles can repeat. It contains the HTML ID without the leading `#` and can be `null` if the pipeline assigns no ID.

Both methods accept a [[Library/Markdown Conversion#Customizing the converter|custom converter]]. If you already have a Markdig `MarkdownDocument`, use `PageTree.FromDocument(document, source: markdown)` to reuse it. Passing the original Markdown preserves the spelling of inline formatting in `DisplayTitle`.

## Add navigation in Blazor

The `Nodsoft.MoltenObsidian.Blazor` package provides `ObsidianPageNavigation`. Pass the current note's outline to its `Tree` parameter. In this example, `NoteWithOutline.razor` takes a trusted note as `Document` and updates the navigation and article together when the note changes.

```
@using Microsoft.AspNetCore.Components
@using Nodsoft.MoltenObsidian
@using Nodsoft.MoltenObsidian.Blazor

<ObsidianPageNavigation Tree="_tree" Label="On this page" />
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

The navigation marks the link matching the current URL fragment with `aria-current="location"`. Headings without IDs appear as text. By default, blank headings give way to their children and the menu stays hidden if there are no labels to show.

Set `Label` to change the menu title and accessible name. For custom labels, supply a `HeadingTemplate` that accepts a `PageHeading`. The component places your template inside the existing link or text label.

## Preview notes from a manifest

To let a remote client browse sections before fetching a note, include page trees when generating a manifest with `Nodsoft.MoltenObsidian.Manifest`. Given an `IVault` named `vault`, look up each note by its exact vault-relative path, including the `.md` extension.

```csharp
using Nodsoft.MoltenObsidian.Manifest;

var manifest = await VaultManifestGenerator
    .GenerateManifestAsync(vault, includePageTrees: true);

const string path = "Docs/Guide.md";
if (manifest.PageTrees is { } trees && trees.TryGetValue(path, out var guide))
{
    foreach (var heading in guide.Headings)
        Console.WriteLine(heading.Title);
}
```

`PageTrees` is `null` by default. When enabled, each note gets an entry, even if its outline is empty. Attachments have no entry. The JSON stores the hierarchy under `roots` and `children`. .NET rebuilds `Headings` when it reads the manifest.

For command-line examples, see [[Tool/Vault Manifests#Page trees|Vault Manifests]] and [[Tool/Static Site Generation#Local vault|Static Site Generation]].
