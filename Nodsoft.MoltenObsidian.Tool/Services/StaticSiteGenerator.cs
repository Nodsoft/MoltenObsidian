using Nodsoft.MoltenObsidian.Tool.Commands.SSG;
using System.Runtime.CompilerServices;
using System.Text;
using YamlDotNet.Serialization;
using Nodsoft.MoltenObsidian.Vault;
using Nodsoft.MoltenObsidian.Vaults.FileSystem;
using System.Diagnostics.Contracts;

namespace Nodsoft.MoltenObsidian.Tool.Services;

public static class StaticSiteGenerator
{
    private static ISerializer YamlSerializer { get; } = new SerializerBuilder()
        .WithNewLine(Environment.NewLine)
        .Build();

    internal static async Task<VaultSource> CreateReadVaultAsync(GenerateStaticSiteCommandSettings settings, CancellationToken ct)
    {
        if (settings.RemoteManifestUri is { } uri)
            return await VaultSource.OpenRemoteAsync(uri, excludeObsidian: false, ct);
        if (settings.LocalVaultPath is not { Exists: true } path)
            throw new ArgumentException("Failed to create vault. Specify --from-url or --from-folder.", nameof(settings));

        var vault = FileSystemVault.FromDirectory(path);
        return new(vault, vault);
    }

    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsIgnored(string path, IEnumerable<string> ignoredFolders, IEnumerable<string> ignoredFiles)
        => ignoredFiles.Contains(path) || ignoredFolders.Any(folder => path.StartsWith(folder + "/", StringComparison.Ordinal));

    /// <summary>
    /// Creates the output file, if a <see cref="IVaultNote"></see> is encountered convert to html.
    /// <paramref name="outputDir"/>
    /// <paramref name="inputFile"/>
    /// <returns>A new <see cref="FileInfo"/> to be written to and a buffer containing the file data.</returns>
    /// </summary>
    public static async ValueTask<List<InfoDataPair>> CreateOutputFilesAsync(string outputDir, KeyValuePair<string, IVaultFile> inputFile, CancellationToken ct = default)
    {
        // Keep the entire filename under the output directory, even when the name is just an extension.
        string path = Path.Combine(outputDir, inputFile.Key.Replace('/', Path.DirectorySeparatorChar));

        if (inputFile.Value is IVaultNote note)
        {
            ObsidianText text = await note.ReadDocumentAsync(ct);
            InfoDataPair html = new(new(Path.ChangeExtension(path, ".html")), Encoding.UTF8.GetBytes(text.ToHtml()));
            return text.Frontmatter is { Count: not 0 }
                ? [new(new(Path.ChangeExtension(path, ".yaml")), Encoding.UTF8.GetBytes(YamlSerializer.Serialize(text.Frontmatter))), html]
                : [html];
        }
        
        // Otherwise it's a file. Save it.
        return [new(new(path), await inputFile.Value.ReadBytesAsync(ct))];
    }
}
