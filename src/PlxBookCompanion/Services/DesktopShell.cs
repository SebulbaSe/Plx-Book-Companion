using System.Diagnostics;

namespace PlxBookCompanion.Services;

/// <summary>Opens folders and web pages outside the app.</summary>
public static class DesktopShell
{
    public static string FileManager => OperatingSystem.IsWindows() ? "File Explorer" : "Finder";

    /// <summary>
    /// Shows the folder, or where the missing one can be connected: the mounted disks on a Mac, This PC
    /// in Windows.
    /// </summary>
    public static void OpenFolder(string path)
    {
        if (OperatingSystem.IsWindows())
            Start("explorer.exe", Directory.Exists(path) ? path : "shell:MyComputerFolder");
        else
            Start("open", Directory.Exists(path) ? path : "/Volumes");
    }

    private static void Start(string program, string argument)
    {
        try
        {
            var start = new ProcessStartInfo { FileName = program, UseShellExecute = false };
            start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Shell] {program} \"{argument}\": {ex.Message}");
        }
    }
}
