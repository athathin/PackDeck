using System.Runtime.InteropServices;
using System.IO;

namespace PackDeck;

/// <summary>The Windows calls PackDeck makes directly: the dark title bar and the Recycle Bin.</summary>
internal static class Native
{
    private const int DarkMode = 20;

    /// <summary>Windows' dark title bar for a window.</summary>
    public static void DarkTitleBar(IntPtr window) => Set(window, DarkMode, DeckUpdates.Theme.TitleBarDark);

    private static void Set(IntPtr window, int attribute, int value)
    {
        try { DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)); }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Moves files to the Recycle Bin (no progress window; Windows asks only if it can't keep one there); true when they
    /// went, false when they stay (in use, or a drive without a Recycle Bin).</summary>
    public static bool Recycle(IEnumerable<string> paths)
    {
        var list = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (list.Count == 0) return true;
        if (list.Any(p => DeckUpdates.RecycleBin.WhyNot(p) is not null)) return false;   // Windows would delete them for good
        var op = new FileOp
        {
            Func = 3,   // FO_DELETE
            From = string.Join('\0', list) + "\0\0",
            Flags = 0x40 | 0x10 | 0x04 | 0x400 | 0x4000   // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI | WANTNUKEWARNING
        };
        try { return SHFileOperation(ref op) == 0 && !op.Aborted && list.All(p => !File.Exists(p) && !Directory.Exists(p)); }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp
    {
        public IntPtr Window;
        public uint Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref FileOp op);
}
