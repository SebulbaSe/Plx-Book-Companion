namespace PlxBookCompanion.Helpers;

/// <summary>Names of files and folders this computer can store.</summary>
public static class FileNames
{
    private static readonly HashSet<string> WindowsDevices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>
    /// The name of a book, an author or a series as part of a file or folder name: "Dune: Part 1"
    /// becomes "Dune - Part 1" everywhere, and Windows gets "_" for the other characters it refuses.
    /// </summary>
    public static string Sanitize(string name, bool? forWindows = null)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var windows = forWindows ?? OperatingSystem.IsWindows();
        var safe = name.Replace(":", " -").Replace('\\', '-').Replace('/', '_').Replace('\0', '_');
        return Finish(windows ? string.Concat(safe.Select(c => IsRefused(c) ? '_' : c)) : safe, windows);
    }

    /// <summary>The name without the characters the system refuses, for the tracks of a split book.</summary>
    public static string Strip(string name, bool? forWindows = null)
    {
        var windows = forWindows ?? OperatingSystem.IsWindows();
        return Finish(string.Concat(name.Where(c =>
            c is not ('/' or '\0') && !(windows && (c is '\\' or ':' || IsRefused(c))))), windows);
    }

    /// <summary>
    /// A path inside a zip as it is stored on disk, with "/" between the folders. Only Windows changes
    /// it. ".." is left as it is, for the unpacking to refuse.
    /// </summary>
    public static string Stored(string path, bool? forWindows = null) =>
        !(forWindows ?? OperatingSystem.IsWindows()) ? path
            : string.Join('/', path.Split('/').Select(name => name is "." or ".." ? name
                : Finish(string.Concat(name.Select(c => c is ':' || IsRefused(c) ? '_' : c)), windows: true)));

    private static bool IsRefused(char c) => c < ' ' || c is '*' or '?' or '"' or '<' or '>' or '|';

    /// <summary>Windows drops a dot or a space at the end of a name, and keeps some names for devices.</summary>
    private static string Finish(string name, bool windows)
    {
        name = name.Trim();
        if (!windows) return name;
        name = name.TrimEnd('.', ' ');
        return WindowsDevices.Contains(name.Split('.')[0]) ? "_" + name : name;
    }
}
