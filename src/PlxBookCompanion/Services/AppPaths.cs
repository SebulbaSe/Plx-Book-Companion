namespace PlxBookCompanion.Services;

/// <summary>
/// Where the app keeps its own files: ~/Library on macOS (the platform folder is ~/Library itself, so a
/// subfolder is used) and AppData\Local\PlxBook Companion in Windows.
/// </summary>
public static class AppPaths
{
    private static readonly string Windows =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PlxBook Companion");

    /// <summary>Settings and local backups.</summary>
    public static string Data { get; } = Create(OperatingSystem.IsMacCatalyst()
        ? Path.Combine(FileSystem.AppDataDirectory, "Application Support", "PlxBook Companion")
        : Path.Combine(Windows, "Data"));

    public static string Logs { get; } = Create(OperatingSystem.IsMacCatalyst()
        ? Path.Combine(FileSystem.AppDataDirectory, "Logs", "PlxBook Companion")
        : Path.Combine(Windows, "Logs"));

    /// <summary>The browser component's own files. Next to the program, its default, may be write protected.</summary>
    public static string WebView { get; } = Path.Combine(Windows, "WebView2");

    private static string Create(string path)
    {
        System.IO.Directory.CreateDirectory(path);
        return path;
    }
}
