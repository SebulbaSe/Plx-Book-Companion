using Microsoft.JSInterop;

namespace PlxBookCompanion.Services;

/// <summary>
/// Puts errors nobody caught in the log file. When a page fails, Blazor shows "An unhandled error has
/// occurred" and writes the exception only to the web view's console, which nobody sees. index.html
/// sends the console's errors here.
/// </summary>
public static class ErrorLog
{
    private const int MaxLength = 8000;
    private static LogService? _log;

    public static void Start(LogService log)
    {
        _log = log;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Log("Error", $"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => log.Log("Error", $"Unobserved task: {e.Exception}");
    }

    [JSInvokable("LogPageError")]
    public static void LogPageError(string message) =>
        _log?.Log("Error", $"Page: {(message.Length > MaxLength ? message[..MaxLength] : message)}");
}
