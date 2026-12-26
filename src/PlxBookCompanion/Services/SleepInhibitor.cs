using System.Runtime.InteropServices;

namespace PlxBookCompanion.Services;

/// <summary>
/// Prevents the system from going to idle sleep while held. The display can still
/// turn off — only system sleep is blocked — unless <c>keepDisplayOn</c> is set: the CD
/// ripper needs that, because the screen locks a while after the display sleeps and macOS
/// refuses to eject a disc from a locked session. The assertion is released automatically
/// on Dispose, and by the OS if the process terminates. Use with `using` so it can't
/// leak past the long-running operation.
/// </summary>
public sealed class SleepInhibitor : IDisposable
{
#if MACCATALYST
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint kIOPMAssertionLevelOn = 255;
    private const uint kCFStringEncodingUTF8 = 0x08000100;

    [DllImport(IOKit)]
    private static extern int IOPMAssertionCreateWithName(IntPtr assertionType, uint level, IntPtr assertionName, out uint assertionId);

    [DllImport(IOKit)]
    private static extern int IOPMAssertionRelease(uint assertionId);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, [MarshalAs(UnmanagedType.LPUTF8Str)] string str, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr cf);

    private uint _assertionId;
    private bool _active;
    private readonly string _reason;

    public SleepInhibitor(string reason, bool keepDisplayOn = false)
    {
        _reason = reason ?? "PlxBookCompanion background work";
        var assertionType = keepDisplayOn ? "PreventUserIdleDisplaySleep" : "PreventUserIdleSystemSleep";
        var typeStr = CFStringCreateWithCString(IntPtr.Zero, assertionType, kCFStringEncodingUTF8);
        var nameStr = CFStringCreateWithCString(IntPtr.Zero, _reason, kCFStringEncodingUTF8);
        try
        {
            var result = IOPMAssertionCreateWithName(typeStr, kIOPMAssertionLevelOn, nameStr, out _assertionId);
            _active = result == 0;
            Console.WriteLine(_active
                ? $"[SleepInhibitor] Acquired id={_assertionId} reason=\"{_reason}\""
                : $"[SleepInhibitor] Acquire FAILED rc={result} reason=\"{_reason}\"");
        }
        catch (Exception ex)
        {
            _active = false;
            Console.WriteLine($"[SleepInhibitor] Acquire threw: {ex.Message} reason=\"{_reason}\"");
        }
        finally
        {
            if (typeStr != IntPtr.Zero) CFRelease(typeStr);
            if (nameStr != IntPtr.Zero) CFRelease(nameStr);
        }
    }

    public void Dispose()
    {
        if (_active)
        {
            try
            {
                IOPMAssertionRelease(_assertionId);
                Console.WriteLine($"[SleepInhibitor] Released id={_assertionId} reason=\"{_reason}\"");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SleepInhibitor] Release threw: {ex.Message} id={_assertionId}");
            }
            _active = false;
        }
    }
#elif WINDOWS
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    public SleepInhibitor(string reason, bool keepDisplayOn = false)
    {
        // ES_SYSTEM_REQUIRED prevents idle system sleep but allows the display to turn off.
        // ES_DISPLAY_REQUIRED only on request; never ES_AWAYMODE_REQUIRED.
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | (keepDisplayOn ? ES_DISPLAY_REQUIRED : 0));
        Console.WriteLine($"[SleepInhibitor] Acquired (Windows) reason=\"{reason}\"");
    }

    public void Dispose()
    {
        SetThreadExecutionState(ES_CONTINUOUS);
        Console.WriteLine("[SleepInhibitor] Released (Windows)");
    }
#else
    public SleepInhibitor(string reason, bool keepDisplayOn = false) { }
    public void Dispose() { }
#endif
}
