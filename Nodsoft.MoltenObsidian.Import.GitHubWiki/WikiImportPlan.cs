namespace Nodsoft.MoltenObsidian.Import.GitHubWiki;

internal sealed class WikiFile(string source, bool isPage)
{
    public string Source { get; } = source;
    public bool IsPage { get; } = isPage;
    public string Destination { get; set; } = isPage ? Path.ChangeExtension(source, ".md") : source;
}

internal sealed class WikiImportPlan
{
    private readonly Dictionary<string, WikiFile> _files = new(StringComparer.OrdinalIgnoreCase);
    public IEnumerable<WikiFile> Files => _files.Values;
    public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public WikiLinks Links { get; }

    private WikiImportPlan(string? repositoryFullName) => Links = new(_files, repositoryFullName);

    public static async Task<WikiImportPlan> CreateAsync(DirectoryInfo directory, string? repositoryFullName, CancellationToken ct)
    {
        WikiImportPlan plan = new(repositoryFullName);
        Dictionary<string, FileInfo> navigation = new(StringComparer.OrdinalIgnoreCase);
        foreach (FileInfo file in EnumerateFiles(directory, ct))
        {
            string source = Path.GetRelativePath(directory.FullName, file.FullName);
            if (Path.DirectorySeparatorChar == '\\')
            {
                source = source.Replace('\\', '/');
            }

            bool isPage = file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase)
                || file.Extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
            string stem = Path.ChangeExtension(source, null);
            if (isPage && (stem.Equals("_Sidebar", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("_Footer", StringComparison.OrdinalIgnoreCase)))
            {
                if (!navigation.TryAdd(stem, file))
                {
                    throw new InvalidDataException($"Duplicate wiki navigation file: {source}");
                }

                continue;
            }

            if (!plan._files.TryAdd(source, new(source, isPage)))
            {
                throw new InvalidDataException($"Ambiguous wiki source path: {source}");
            }
        }

        // Establish all destinations before rewriting any links, including forward references.
        HashSet<WikiFile> placed = [];
        if ((plan._files.GetValueOrDefault("Home.md") ?? plan._files.GetValueOrDefault("Home.markdown")) is { } home)
        {
            home.Destination = "index.md";
            placed.Add(home);
        }

        foreach (string name in new[] { "_Sidebar", "_Footer" })
        {
            if (!navigation.TryGetValue(name, out FileInfo? file))
            {
                continue;
            }

            string text = await File.ReadAllTextAsync(file.FullName, ct);
            foreach (WikiNavigationEntry entry in WikiNavigation.Parse(text))
            {
                WikiFile? page = plan.Links.Resolve(entry.Target) ?? plan.Links.Resolve(entry.AlternateTarget);
                if (page is not { IsPage: true } || !placed.Add(page))
                {
                    continue;
                }

                // A linked parent is its folder's index. Foo.md alongside Foo/ would
                // otherwise create two identical extensionless routes in Molten Obsidian.
                string leaf = entry.ChildFolder is null
                    ? Path.GetFileName(page.Destination)
                    : FolderName(entry.ChildFolder) + "/index.md";
                page.Destination = string.Join('/', entry.Folders.Select(FolderName).Append(leaf));
            }
        }

        plan.ValidatePaths();
        return plan;
    }

    private static IEnumerable<FileInfo> EnumerateFiles(DirectoryInfo directory, CancellationToken ct)
    {
        foreach (FileSystemInfo item in directory.EnumerateFileSystemInfos().OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            
            if (item.Name.StartsWith('.') 
                || item.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || item.Name.Equals("moltenobsidian.manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (item is DirectoryInfo folder)
            {
                foreach (FileInfo file in EnumerateFiles(folder, ct))
                {
                    yield return file;
                }
            }
            else if (item is FileInfo file)
            {
                yield return file;
            }
        }
    }

    private void ValidatePaths()
    {
        foreach (WikiFile file in Files)
        {
            string path = file.Destination;
            if (path.Split('/').Any(s 
                    => string.IsNullOrWhiteSpace(s) 
                    || s.StartsWith('.') 
                    || s.EndsWith('.')
                    || s.EndsWith(' ') 
                    || s.Any(InvalidCharacter)))
            {
                throw new InvalidDataException($"Invalid vault path for {file.Source}: {path}");
            }

            for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
            {
                string folder = path[..i];
                if (Folders.TryGetValue(folder, out string? existing) && existing != folder)
                {
                    throw new InvalidDataException($"Inconsistent folder names: {folder} and {existing}");
                }

                Folders.Add(folder);
            }
        }

        HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> routes = new(Folders, StringComparer.OrdinalIgnoreCase);
        
        foreach (WikiFile file in Files)
        {
            if (file.IsPage && Folders.TryGetValue(file.Destination[..^3], out string? folder))
            {
                file.Destination = folder + "/index.md";
            }

            string route = file.IsPage ? file.Destination[..^3] : file.Destination;
            if (Folders.Contains(file.Destination) || !files.Add(file.Destination) || !routes.Add(route))
            {
                throw new InvalidDataException($"Conflicting vault path: {file.Destination}");
            }
        }
    }

    // A heading or list label represents exactly one folder, never a path.
    private static string FolderName(string label)
    {
        string name = new string(label.Select(c => InvalidCharacter(c) ? '-' : c).ToArray()).Trim(' ', '.');
        if (string.IsNullOrWhiteSpace(name))
        {
            return "_";
        }

        // Windows reserves device names even with extensions such as NUL.tar.gz.
        string stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]));
        return reserved ? "_" + name : name;
    }

    private static bool InvalidCharacter(char c) => char.IsControl(c) || c is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*';
}
