namespace PlxBookCompanion.Services;

/// <summary>Where the app keeps its own files.</summary>
public static class AppPaths
{
    /// <summary>Settings and local backups. On macOS the platform folder is ~/Library itself, so a subfolder is used.</summary>
    public static string Data { get; } = Create(OperatingSystem.IsMacCatalyst()
        ? Path.Combine(FileSystem.AppDataDirectory, "Application Support", "PlxBook Companion")
        : FileSystem.AppDataDirectory);

    public static string Logs { get; } = Create(OperatingSystem.IsMacCatalyst()
        ? Path.Combine(FileSystem.AppDataDirectory, "Logs", "PlxBook Companion")
        : Path.Combine(FileSystem.AppDataDirectory, "Logs"));

    private static string Create(string path)
    {
        System.IO.Directory.CreateDirectory(path);
        return path;
    }
}
