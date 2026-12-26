using System.Diagnostics;
using System.Text;

namespace PlxBookCompanion.Helpers;

/// <summary>Finds and starts ffmpeg and ffprobe, which the user installs.</summary>
public static class MediaTools
{
    public static string InstallCommand => OperatingSystem.IsWindows() ? "winget install Gyan.FFmpeg" : "brew install ffmpeg";

    public static string? Find(string tool)
    {
        var file = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        return Folders().Select(folder => PathIn(folder, file)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// ffmpeg and ffprobe write UTF-8; without saying so, Windows reads it in the console's code page
    /// and "Näcken" arrives as "N├ñcken".
    /// </summary>
    public static ProcessStartInfo Command(string tool, string arguments) => new()
    {
        FileName = tool,
        Arguments = arguments,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    private static IEnumerable<string> Folders()
    {
        if (!OperatingSystem.IsWindows())
            return new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin" }.Concat(Split(Environment.GetEnvironmentVariable("PATH")));

        // The user's and the computer's own PATH as well: this process keeps the one it started with,
        // so an ffmpeg installed while the app is open would not be found until a restart.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Split(Environment.GetEnvironmentVariable("PATH"))
            .Concat(Split(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User)))
            .Concat(Split(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)))
            .Append(Path.Combine(local, "Microsoft", "WinGet", "Links"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin"))
            .Append(@"C:\ffmpeg\bin");
    }

    private static IEnumerable<string> Split(string? path) =>
        (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"'));

    private static string PathIn(string folder, string file)
    {
        try { return Path.Combine(folder, file); }
        catch (ArgumentException) { return ""; }
    }
}
