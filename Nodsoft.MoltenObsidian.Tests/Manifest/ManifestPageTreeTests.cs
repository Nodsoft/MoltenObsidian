using System.Text.Json;
using Nodsoft.MoltenObsidian.Manifest;
using Nodsoft.MoltenObsidian.Vaults.InMemory;

namespace Nodsoft.MoltenObsidian.Tests.Manifest;

/// <summary>Tests the optional page trees in a remote vault manifest.</summary>
public sealed class ManifestPageTreeTests
{
    /// <summary>Existing callers and manifests keep the original file-only format.</summary>
    [Test]
    public async Task GenerateManifest_OmitsPageTreesByDefault()
    {
        InMemoryVault vault = new("Vault");
        await vault.WriteNoteAsync("Guide.md", "# Guide"u8.ToArray());

        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(vault, default);
        JsonElement json = JsonSerializer.SerializeToElement(manifest, JsonSerializerOptions.Web);

        await Assert.That(manifest.PageTrees).IsNull();
        await Assert.That(json.TryGetProperty("pageTrees", out _)).IsFalse();
        RemoteVaultManifest restored = json.Deserialize<RemoteVaultManifest>(JsonSerializerOptions.Web)!;
        await Assert.That(restored.PageTrees).IsNull();
        await Assert.That(restored.Files.Single().Path).IsEqualTo("Guide.md");
    }

    /// <summary>Each note gets its own outline, independent of file metadata and attachments.</summary>
    [Test]
    public async Task GenerateManifest_IndexesOnlyNotesByVaultPath()
    {
        InMemoryVault vault = new("Vault");
        await vault.WriteNoteAsync("Guide.md", "---\npageTrees: custom\n---\n# See [[Details|Setup]]"u8.ToArray());
        await vault.WriteNoteAsync("Details.md", "No headings."u8.ToArray());
        await vault.WriteNoteAsync("Folder/Guide.md", Stream.Null);
        await vault.WriteFileAsync("asset.txt", "# Not a note"u8.ToArray());
        await vault.WriteFileAsync(RemoteVaultManifest.ManifestFileName, Stream.Null);

        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(
            vault, includePageTrees: true, TestContext.Current!.Execution.CancellationToken);

        await Assert.That(manifest.Files.Count).IsEqualTo(4);
        await Assert.That(manifest.Files.Single(f => f.Path == "Guide.md").Metadata["pageTrees"]).IsEqualTo("custom");
        await Assert.That(manifest.PageTrees!.Keys).IsEquivalentTo(vault.Notes.Keys);
        await Assert.That(manifest.PageTrees["Guide.md"].Roots.Single().Title).IsEqualTo("See Setup");
        await Assert.That(manifest.PageTrees["Details.md"].Roots).IsEmpty();
        await Assert.That(manifest.PageTrees["Folder/Guide.md"].Roots).IsEmpty();
    }

    /// <summary>Excluded files are absent from both sections of an export.</summary>
    [Test]
    public async Task GenerateManifest_UsesOnlySelectedFiles()
    {
        InMemoryVault vault = new("Vault");
        var guide = await vault.WriteNoteAsync("Guide.md", "# Guide"u8.ToArray());
        await vault.WriteNoteAsync("Private/Notes.md", "# Draft"u8.ToArray());

        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(
            vault.Name, [guide], includePageTrees: true, TestContext.Current!.Execution.CancellationToken);

        await Assert.That(manifest.Files.Single().Path).IsEqualTo(guide.Path);
        await Assert.That(manifest.PageTrees!.Keys.Single()).IsEqualTo(guide.Path);
    }

    /// <summary>A Markdown pipeline can omit the HTML anchor.</summary>
    [Test]
    public async Task DeserializeManifest_AllowsHeadingsWithoutIds()
    {
        const string json = """
            {
                "files": [{ "path": "Guide.md" }],
                "pageTrees": {
                    "Guide.md": {
                        "roots": [{ "level": 1, "title": "Guide", "displayTitle": "Guide", "children": [] }]
                    }
                }
            }
            """;
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };
        RemoteVaultManifest manifest = JsonSerializer.Deserialize<RemoteVaultManifest>(json, options)!;

        await Assert.That(manifest.PageTrees!["Guide.md"].Roots.Single().Id).IsNull();
    }

    /// <summary>JSON stores the hierarchy once and restores the flat view in document order.</summary>
    [Test]
    public async Task GenerateManifest_RoundTripsHeadingHierarchyAndTargets()
    {
        InMemoryVault vault = new("Vault");
        const string path = "Docs/Guide.md";
        await vault.WriteNoteAsync(path, "# **Intro**\n### Next {#custom}\n# Intro"u8.ToArray());
        RemoteVaultManifest manifest = await VaultManifestGenerator.GenerateManifestAsync(
            vault, includePageTrees: true, TestContext.Current!.Execution.CancellationToken);

        JsonElement json = JsonSerializer.SerializeToElement(manifest, JsonSerializerOptions.Web);
        JsonElement outline = json.GetProperty("pageTrees").GetProperty(path);
        await Assert.That(outline.TryGetProperty("headings", out _)).IsFalse();
        await Assert.That(outline.GetProperty("roots")[0].GetProperty("children")[0].GetProperty("id").GetString()).IsEqualTo("custom");

        RemoteVaultManifest restored = json.Deserialize<RemoteVaultManifest>(JsonSerializerOptions.Web)!;
        PageTree tree = restored.PageTrees![path];
        await Assert.That(tree.Roots.Count).IsEqualTo(2);
        await Assert.That(tree.Roots[0].Title).IsEqualTo("Intro");
        await Assert.That(tree.Roots[0].DisplayTitle).IsEqualTo("**Intro**");
        await Assert.That(tree.Roots[0].Id).IsEqualTo("intro");
        PageHeading child = await Assert.That(tree.Roots[0].Children).HasSingleItem();
        await Assert.That(child.Level).IsEqualTo(3);
        await Assert.That(child.Id).IsEqualTo("custom");
        await Assert.That(child.Children).IsEmpty();
        await Assert.That(tree.Roots[1].Id).IsEqualTo("intro-1");
        await Assert.That(tree.Headings.Count).IsEqualTo(3);
        await Assert.That(tree.Headings[1]).IsSameReferenceAs(child);
        await Assert.That(tree.Headings[2]).IsSameReferenceAs(tree.Roots[1]);
    }
}
