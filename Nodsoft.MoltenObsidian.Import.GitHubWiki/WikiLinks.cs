using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Nodsoft.MoltenObsidian.Import.GitHubWiki;

internal sealed class WikiLinks(IReadOnlyDictionary<string, WikiFile> files, string? repositoryFullName)
{
    // Both navigation and prose must resolve against the original checkout, before relocation.
    public WikiFile? Resolve(string? url, string source = "")
    {
        if (string.IsNullOrWhiteSpace(url) || url[0] is '#' or '?' || url.StartsWith("//"))
        {
            return null;
        }

        int suffix = url.IndexOfAny(['#', '?']);
        string path = suffix < 0 ? url : url[..suffix];
        if (path.StartsWith('/'))
        {
            path = StripWikiPrefix(path, $"/{repositoryFullName}/wiki") ?? path.TrimStart('/');
        }
        else if (Uri.TryCreate(path, UriKind.Absolute, out Uri? uri))
        {
            if (repositoryFullName is null || uri.Scheme is not ("http" or "https"))
            {
                return null;
            }

            string? local = uri.Host switch
            {
                "github.com" => StripWikiPrefix(uri.AbsolutePath, $"/{repositoryFullName}/wiki"),
                "raw.githubusercontent.com" => StripWikiPrefix(uri.AbsolutePath, $"/wiki/{repositoryFullName}"),
                _ => null
            };
            if (local is null)
            {
                return null;
            }

            path = local;
        }
        else if (path.StartsWith("../wiki/", StringComparison.OrdinalIgnoreCase))
        {
            path = path[8..];
        }
        else
        {
            path = source[..(source.LastIndexOf('/') + 1)] + path;
        }

        List<string> parts = [];
        foreach (string part in Uri.UnescapeDataString(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is ".")
            {
                continue;
            }

            if (part is "..")
            {
                if (parts.Count is 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(part);
            }
        }
        string name = string.Join('/', parts);
        return Find(name) ?? (name.StartsWith("wiki/", StringComparison.OrdinalIgnoreCase) ? Find(name[5..]) : null);
    }

    private WikiFile? Find(string name)
    {
        return Lookup(name) ?? Lookup(name.Replace(' ', '-')) ?? Lookup(name.Replace('-', ' '));

        WikiFile? Lookup(string key) => files.GetValueOrDefault(key)
            ?? files.GetValueOrDefault(key + ".md") ?? files.GetValueOrDefault(key + ".markdown");
    }

    private static string? StripWikiPrefix(string path, string prefix)
    {
        if (path.TrimEnd('/').Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return "Home";
        }

        return path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase) ? path[(prefix.Length + 1)..] : null;
    }

    public string Rewrite(WikiFile current, string markdown, bool useObsidianLinks)
    {
        MarkdownDocument document = Markdown.Parse(markdown, WikiNavigation.Pipeline);
        Dictionary<SourceSpan, string> replacements = [];
        
        foreach (LinkInline link in document.Descendants<LinkInline>())
        {
            if (link.Url is not { } url)
            {
                continue;
            }

            var wikiLink = link as WikiLinkInline;
            string? label = wikiLink?.Display;
            WikiFile? target = Resolve(url, current.Source);
            
            if (target is null && wikiLink?.AlternateTarget is { } alternate && !Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                // Some wikis use the reverse [[label|target]] convention.
                target = Resolve(alternate, current.Source);
                label = url;
                url = alternate;
            }
            
            if (target is null)
            {
                continue;
            }

            int suffixStart = url.IndexOfAny(['#', '?']);
            string suffix = suffixStart < 0 ? "" : url[suffixStart..];
            
            if (useObsidianLinks && target.IsPage && CanUseWikiLink(link, target.Destination, suffix))
            {
                // Destinations are vault-relative, even when the linking note is in a subfolder.
                string root = current.Destination.Contains('/') ? "/" : "";
                label ??= ((LiteralInline)link.FirstChild!).Content.ToString();
                replacements[link.Span] = $"[[{root}{target.Destination}{suffix}|{label}]]";
                continue;
            }

            string relative = RelativeUrl(current.Destination, target.Destination) + suffix;
            
            if (wikiLink is not null)
            {
                replacements[link.Span] = $"[{label}]({relative})";
            }
            else
            {
                replacements[link.Reference?.UrlSpan ?? link.UrlSpan] = relative;
            }
        }

        // A reference definition can serve several links. Replace it once, without
        // re-serializing the document or changing any offsets still to be used.
        if (replacements.Count == 0)
        {
            return markdown;
        }

        StringBuilder result = new(markdown);
        
        foreach ((SourceSpan span, string value) in replacements.OrderByDescending(pair => pair.Key.Start))
        {
            result.Remove(span.Start, span.Length).Insert(span.Start, value);
        }

        return result.ToString();
    }

    private static bool CanUseWikiLink(LinkInline link, string destination, string suffix)
    {
        // Wikilink headings are normalized as text, so percent escapes would be lost.
        if (link.IsImage || link.Reference is not null || link.Title is not null
            || link.FirstChild is not LiteralInline { NextSibling: null } literal
            || literal.Content.AsSpan().ContainsAny('|', '[', ']') || destination.AsSpan().ContainsAny('#', '[', ']')
            || suffix.StartsWith('?') || suffix.AsSpan().ContainsAny("%|[]"))
        {
            return false;
        }

        // The alias separator in a wikilink would introduce another table cell.
        ContainerInline parent = link;
        
        while (parent.Parent is not null)
        {
            parent = parent.Parent;
        }

        return parent.ParentBlock?.Parent is not TableCell;
    }

    private static string RelativeUrl(string current, string target)
    {
        string[] from = current.Split('/');
        string[] to = target.Split('/');
        int shared = 0;
        
        while (shared < from.Length - 1 && shared < to.Length - 1 && from[shared] == to[shared])
        {
            shared++;
        }

        return string.Join('/', Enumerable.Repeat("..", from.Length - 1 - shared)
            .Concat(to.Skip(shared).Select(Uri.EscapeDataString)));
    }
}
