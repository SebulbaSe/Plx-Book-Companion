using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace PlxBookCompanion.Services;

/// <summary>Which programs on this computer have a file open, from the Windows Restart Manager.</summary>
internal static class WindowsFileLocks
{
    private const int MoreData = 234;

    public static List<FileLockHolder> Holders(string file)
    {
        var holders = new List<FileLockHolder>();
        if (RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return holders;
        try
        {
            if (RmRegisterResources(session, 1, [file], 0, null, 0, null) != 0) return holders;

            uint count = 0, reasons = 0;
            var result = RmGetList(session, out var needed, ref count, null, ref reasons);
            // The list can grow between asking for its length and reading it.
            for (var attempt = 0; result == MoreData && attempt < 3; attempt++)
            {
                count = needed;
                var processes = new ProcessInfo[needed];
                result = RmGetList(session, out needed, ref count, processes, ref reasons);
                if (result == 0)
                    holders.AddRange(processes.Take((int)count).Select(p => new FileLockHolder(p.Process.Id, p.Name, file)));
            }
            return holders;
        }
        finally
        {
            RmEndSession(session);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public int Id;
        public FILETIME Started;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type;
        public uint Status;
        public uint SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[] files,
        uint applicationCount, UniqueProcess[]? applications, uint serviceCount, string[]? services);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count,
        [In, Out] ProcessInfo[]? processes, ref uint rebootReasons);
}
