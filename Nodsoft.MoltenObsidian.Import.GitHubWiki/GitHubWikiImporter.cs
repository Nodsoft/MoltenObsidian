using System.Text;
using JetBrains.Annotations;
using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Import.GitHubWiki;

/// <summary>Imports GitHub wiki pages and attachments into an empty writable vault.</summary>
/// <remarks>
/// Home becomes index.md. The first matching sidebar or footer entry determines a page's folder.
/// A failed or cancelled write can leave a partial import. The caller retains ownership of the vault.
/// </remarks>
[PublicAPI]
public static class GitHubWikiImporter
{
    /// <summary>Shallow-clones a GitHub wiki using Git on PATH and imports its default branch.</summary>
    /// <param name="owner">The GitHub user or organization.</param>
    /// <param name="repository">The repository name without the .wiki.git suffix.</param>
    /// <param name="destination">An empty vault.</param>
    /// <param name="useObsidianLinks">Convert simple internal page links to Obsidian wikilinks.</param>
    /// <param name="cancellationToken">Cancels cloning or stops the import between writes.</param>
    /// <returns>A map from repository-relative source paths to vault-relative paths.</returns>
    public static Task<IReadOnlyDictionary<string, string>> ImportAsync(
        string owner, string repository, IWritableVault destination,
        bool useObsidianLinks = false, CancellationToken cancellationToken = default)
    {
        EnsureEmpty(destination);
        return WikiRepository.WithCloneAsync(owner, repository,
            path => ImportDirectoryAsync(new(path), destination, $"{owner}/{repository}", useObsidianLinks, cancellationToken),
            cancellationToken);
    }

    /// <summary>Imports a local wiki checkout without invoking Git or accessing the network.</summary>
    /// <param name="directory">The directory containing the wiki pages.</param>
    /// <param name="destination">An empty vault.</param>
    /// <param name="repositoryFullName">Optional owner/repository used to recognize absolute GitHub wiki URLs.</param>
    /// <param name="useObsidianLinks">Convert simple internal page links to Obsidian wikilinks.</param>
    /// <param name="ct">Stops the import between writes.</param>
    /// <returns>A map from repository-relative source paths to vault-relative paths.</returns>
    public static async Task<IReadOnlyDictionary<string, string>> ImportDirectoryAsync(
        DirectoryInfo directory, IWritableVault destination, string? repositoryFullName = null,
        bool useObsidianLinks = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(directory);
        EnsureEmpty(destination);
        ct.ThrowIfCancellationRequested();
        var plan = await WikiImportPlan.CreateAsync(directory, repositoryFullName, ct);
        
        foreach (string folder in plan.Folders.OrderBy(path => path.Count(c => c is '/')))
        {
            ct.ThrowIfCancellationRequested();
            await destination.CreateFolderAsync(folder);
        }

        foreach (WikiFile file in plan.Files)
        {
            ct.ThrowIfCancellationRequested();
            string path = Path.Join(directory.FullName, file.Source);
            
            if (file.IsPage)
            {
                string text = await File.ReadAllTextAsync(path, ct);
                string rewritten = plan.Links.Rewrite(file, text, useObsidianLinks);
                using MemoryStream content = new(Encoding.UTF8.GetBytes(rewritten));
                await destination.WriteNoteAsync(file.Destination, content);
            }
            else
            {
                await using FileStream content = File.OpenRead(path);
                await destination.WriteFileAsync(file.Destination, content);
            }
        }

        return plan.Files.ToDictionary(file => file.Source, file => file.Destination);
    }

    private static void EnsureEmpty(IWritableVault destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        
        if (destination is not { Files.Count: 0, Folders.Count: 0, Notes.Count: 0 })
        {
            throw new InvalidOperationException("The destination vault must be empty.");
        }
    }
}
