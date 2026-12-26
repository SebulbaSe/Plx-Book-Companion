namespace PlxBookCompanion.Services;

/// <summary>
/// Simple file-based logging service for the entire app.
/// Writes to a log file in the log folder.
/// </summary>
public class LogService
{
    private readonly string _logFilePath;
    private readonly object _lock = new();

    public LogService()
    {
        var logDir = AppPaths.Logs;

        _logFilePath = Path.Combine(logDir, $"plxbookcompanion-{DateTime.Now:yyyy-MM-dd}.log");
        CleanupOldLogs(logDir, 90);
    }

    public string LogFilePath => _logFilePath;

    public void Log(string category, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] [{category}] {message}";
        Console.WriteLine(line);
        lock (_lock)
        {
            try { File.AppendAllText(_logFilePath, line + "\n"); } catch { }
        }
    }

    public void Info(string category, string message) => Log(category, message);

    public void Error(string category, string message, Exception? ex = null)
    {
        var line = ex != null ? $"{message}: {ex.Message}" : message;
        var fullLine = $"[{DateTime.Now:HH:mm:ss}] [{category}] ERROR: {line}";
        Console.WriteLine(fullLine);
        lock (_lock)
        {
            try
            {
                File.AppendAllText(_logFilePath, fullLine + "\n");
                if (ex?.StackTrace != null)
                    File.AppendAllText(_logFilePath, $"  {ex.StackTrace}\n");
            }
            catch { }
        }
    }

    private static void CleanupOldLogs(string logDir, int keepDays)
    {
        try
        {
            foreach (var file in Directory.GetFiles(logDir, "plxbookcompanion-*.log"))
            {
                if (File.GetCreationTime(file) < DateTime.Now.AddDays(-keepDays))
                    File.Delete(file);
            }
        }
        catch { }
    }
}
