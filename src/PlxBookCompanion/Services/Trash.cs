using System.Runtime.InteropServices;

namespace PlxBookCompanion.Services;

/// <summary>Moves a file the user picked on this computer to the Trash (Recycle Bin), where it can be taken back.</summary>
public static class Trash
{
    public static string Name => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    public static bool IsAvailable => OperatingSystem.IsMacCatalyst() || OperatingSystem.IsWindows();

    /// <summary>Null when the file is in the Trash, else why it is not. A network disk may have no Trash.</summary>
    public static string? Move(string path)
    {
        if (!System.IO.File.Exists(path)) return "the file is no longer there";
        if (OperatingSystem.IsWindows()) return Recycle(Path.GetFullPath(path));
#if MACCATALYST
        using var url = Foundation.NSUrl.CreateFileUrl(path, null);
        return Foundation.NSFileManager.DefaultManager.TrashItem(url, out _, out var error)
            ? null
            : error?.LocalizedDescription ?? "unknown error";
#else
        return "this device has no Trash";
#endif
    }

    /// <summary>
    /// Windows deletes for good what it cannot recycle, so only a file on a fixed disk is sent there,
    /// and Windows asks first when the file is too big for the bin.
    /// </summary>
    private static string? Recycle(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\") || new DriveInfo(root).DriveType != DriveType.Fixed)
            return "its disk has no Recycle Bin";

        var operation = new FileOperation
        {
            Function = Delete,
            From = path + "\0",    // a list, ended by an empty name
            Flags = AllowUndo | NoConfirmation | Silent | NoErrorUi | WarnBeforeDestroying
        };
        var result = SHFileOperation(ref operation);
        if (operation.Aborted) return "it was cancelled";
        if (result != 0) return $"Windows error {result}";
        return System.IO.File.Exists(path) ? "it is still in its folder" : null;
    }

    private const uint Delete = 3;
    private const ushort Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorUi = 0x400, WarnBeforeDestroying = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref FileOperation operation);
}
