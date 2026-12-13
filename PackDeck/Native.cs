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

    /// <summary>Moves files to the Recycle Bin (no questions, no progress window); true when Windows did it.</summary>
    public static bool Recycle(IEnumerable<string> paths)
    {
        var list = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (list.Count == 0) return true;
        var op = new FileOp
        {
            Func = 3,   // FO_DELETE
            From = string.Join('\0', list) + "\0\0",
            Flags = 0x40 | 0x10 | 0x04 | 0x400   // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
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
