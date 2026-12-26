using System.Diagnostics;

namespace PlxBookCompanion.Services;

public record FileLockHolder(int Pid, string Process, string File);

/// <summary>
/// Answers "who is holding this?" when a delete fails with "Resource busy". On macOS that is almost
/// always a file still open in some app — Preview with a cover image, a player with a track. Over SMB
/// such a file even survives its own deletion as an ".smbdeleteXXXX" placeholder until the handle
/// closes.
/// Uses lsof (the Restart Manager in Windows), which only sees processes on this computer: an empty answer for a placeholder means another
/// computer, or the file server itself, holds it.
/// </summary>
public static class FileLockInspector
{
    public static bool IsSmbDeletePlaceholder(string fileName) =>
        fileName.StartsWith(".smbdelete", StringComparison.OrdinalIgnoreCase);

    public static async Task<List<FileLockHolder>> WhoHoldsAsync(string folderPath, TimeSpan? timeout = null)
    {
        var holders = new List<FileLockHolder>();
        if (OperatingSystem.IsWindows())
            return Directory.Exists(folderPath) ? await Task.Run(() => WindowsHolders(folderPath)) : holders;

        var lsof = new[] { "/usr/sbin/lsof", "/usr/bin/lsof" }.FirstOrDefault(System.IO.File.Exists);
        if (lsof == null || !Directory.Exists(folderPath))
            return holders;

        try
        {
            // -F: machine-readable fields (p = pid, c = command, n = file name); +D: everything below the folder
            var startInfo = new ProcessStartInfo
            {
                FileName = lsof,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-Fpcn");
            startInfo.ArgumentList.Add("+D");
            startInfo.ArgumentList.Add(folderPath);

            using var process = Process.Start(startInfo);
            if (process == null) return holders;

            // Drain both pipes while waiting — an unread pipe blocks the child (see M4bSplitterService)
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(); } catch { }
                return holders;
            }
            var output = await stdoutTask;
            await stderrTask;

            var pid = 0;
            var command = "";
            foreach (var line in output.Split('\n'))
            {
                if (line.Length < 2) continue;
                switch (line[0])
                {
                    case 'p': int.TryParse(line[1..], out pid); command = ""; break;
                    case 'c': command = line[1..]; break;
                    case 'n': holders.Add(new FileLockHolder(pid, command, line[1..])); break;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Locks] lsof failed: {ex.Message}");
        }

        return holders
            .Where(h => h.Pid != Environment.ProcessId)
            .DistinctBy(h => (h.Pid, h.File))
            .ToList();
    }

    /// <summary>Windows is asked file by file; a book has some hundred at the most.</summary>
    private static List<FileLockHolder> WindowsHolders(string folderPath)
    {
        try
        {
            return Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories)
                .Take(500)
                .SelectMany(WindowsFileLocks.Holders)
                .Where(h => h.Pid != Environment.ProcessId)
                .DistinctBy(h => (h.Pid, h.File))
                .ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Locks] Restart Manager failed: {ex.Message}");
            return new List<FileLockHolder>();
        }
    }
}
