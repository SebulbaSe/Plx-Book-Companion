using System.Text;

namespace PlxBookCompanion.Helpers;

/// <summary>A file in a zip, or in the folder it was unpacked into: its path in there and its size.</summary>
public record ZipContent(string Path, long Bytes);

/// <summary>
/// Whether everything in a zip really is in the folder it was unpacked into - asked before the zip
/// the user picked is taken away. Follows the unpacking's own rules:
/// macOS and NAS junk is left out, and a single folder wrapping everything is taken away.
/// </summary>
public static class ZipContents
{
    /// <summary>The files unpacking a zip with these entries should give.</summary>
    public static List<ZipContent> Expected(IEnumerable<ZipContent> entries)
    {
        var files = entries
            .Select(e => e with { Path = e.Path.Replace('\\', '/') })
            .Where(e => !e.Path.EndsWith('/') && !IsJunk(e.Path))
            .ToList();
        var tops = files.Select(f => f.Path.IndexOf('/') is > 0 and var at ? f.Path[..at] : null).Distinct().ToList();
        return tops is [{ } top]
            ? files.Select(f => f with { Path = f.Path[(top.Length + 1)..] }).ToList()
            : files;
    }

    /// <summary>The expected files that are not in the folder, or are there with another size.</summary>
    public static List<string> Missing(IEnumerable<ZipContent> expected, IEnumerable<ZipContent> found, bool? forWindows = null)
    {
        // A Mac can hand back "o" and its dots as two characters where the zip has one.
        static string Key(string path) => path.Normalize(NormalizationForm.FormC);
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in found) sizes[Key(f.Path)] = f.Bytes;
        // Two entries can end up under one name ("a?.mp3" and "a*.mp3" in Windows): the later one wrote
        // over the first, so the first counts as missing.
        return expected.GroupBy(e => Key(FileNames.Stored(e.Path, forWindows)), StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => sizes.TryGetValue(g.Key, out var bytes) && bytes == g.Last().Bytes ? g.SkipLast(1) : g)
            .Select(e => e.Path).ToList();
    }

    private static bool IsJunk(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 || parts.Any(p => p is "__MACOSX" || p.StartsWith('.') && p != ".." || p.StartsWith('@'));
    }
}
