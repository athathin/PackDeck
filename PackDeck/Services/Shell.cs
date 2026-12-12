using Microsoft.Win32;

namespace PackDeck.Services;

/// <summary>
/// PackDeck's right-click menu in File Explorer (classic menu verbs under HKCU\Software\Classes; the user's PC shows the
/// classic menu). Archives get a "PackDeck" submenu with Open / Extract here / Extract to own folder / Extract files… /
/// Test / Add to archive…; other files and folders get Add to archive… / Add to .zip / Add to .7z. Also an "Open with"
/// entry for archives (not made the default app).
/// </summary>
internal static class Shell
{
    private const string Classes = @"Software\Classes\";
    private const string Verb = "PackDeck";

    private static readonly (string Key, string Label, string Command, bool SeparatorBefore)[] ArchiveItems =
    [
        ("01open", "Open with PackDeck", "", false),
        ("02here", "Extract here", "--extract-here", true),
        ("03folder", "Extract to own folder", "--extract-folder", false),
        ("04choose", "Extract files…", "--extract", false),
        ("05test", "Test archive", "--test", true),
        ("06convert", "Save as .7z…", "--convert", false),
        ("07hash", "Checksum", "--hash", false),
        ("08add", "Add to archive…", "--add", true)
    ];

    private static readonly (string Key, string Label, string Command, bool SeparatorBefore)[] FileItems =
    [
        ("01add", "Add to archive…", "--add", false),
        ("02zip", "Add to .zip", "--add-zip", true),
        ("03sevenz", "Add to .7z", "--add-7z", false),
        ("04exe", "Make a self-extracting .exe…", "--add-exe", false),
        ("05hash", "Checksum", "--hash", true)
    ];

    public static bool Installed
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Classes + @"*\shell\" + Verb + @"\shell\01add\command");
            return key?.GetValue("") is string cmd && Environment.ProcessPath is { } exe && cmd.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Raised when the menu's items change, so an updated PackDeck puts the new ones in.</summary>
    public const int MenuVersion = 2;

    public static void Install()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("PackDeck's own path is unknown.");
        Remove();
        var notArchives = "NOT (" + string.Join(" OR ", Names.ArchiveExtensions.Select(e => "System.FileExtension:=" + e)) + ")";
        Menu(Classes + @"*\shell\" + Verb, exe, FileItems, notArchives);
        Menu(Classes + @"Directory\shell\" + Verb, exe, FileItems.Where(i => i.Command != "--hash").ToArray(), null);
        foreach (var ext in Names.ArchiveExtensions)
        {
            Menu(Classes + @"SystemFileAssociations\" + ext + @"\shell\" + Verb, exe, ArchiveItems, null);
            using var with = Registry.CurrentUser.CreateSubKey(Classes + ext + @"\OpenWithList\PackDeck.exe");
        }
        using (var app = Registry.CurrentUser.CreateSubKey(Classes + @"Applications\PackDeck.exe"))
        {
            app.SetValue("FriendlyAppName", "PackDeck");
            using (var cmd = app.CreateSubKey(@"shell\open\command")) cmd.SetValue("", $"\"{exe}\" \"%1\"");
            using var types = app.CreateSubKey("SupportedTypes");
            foreach (var ext in Names.ArchiveExtensions) types.SetValue(ext, "");
        }
        Refresh();
    }

    private static void Menu(string path, string exe, (string Key, string Label, string Command, bool SeparatorBefore)[] items, string? appliesTo)
    {
        using var root = Registry.CurrentUser.CreateSubKey(path);
        root.SetValue("MUIVerb", "PackDeck");
        root.SetValue("Icon", $"\"{exe}\",0");
        root.SetValue("SubCommands", "");
        if (appliesTo is not null) root.SetValue("AppliesTo", appliesTo);
        foreach (var (key, label, command, separator) in items)
        {
            using var item = root.CreateSubKey(@"shell\" + key);
            item.SetValue("MUIVerb", label);
            item.SetValue("MultiSelectModel", "Player");
            if (separator) item.SetValue("CommandFlags", 0x20, RegistryValueKind.DWord);   // ECF_SEPARATORBEFORE
            using var cmd = item.CreateSubKey("command");
            cmd.SetValue("", command.Length > 0 ? $"\"{exe}\" {command} \"%1\"" : $"\"{exe}\" \"%1\"");
        }
    }

    public static void Remove()
    {
        void Delete(string path)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
            catch (Exception e) { Log.Write(e, "Remove " + path); }
        }
        Delete(Classes + @"*\shell\" + Verb);
        Delete(Classes + @"Directory\shell\" + Verb);
        foreach (var ext in Names.ArchiveExtensions)
        {
            Delete(Classes + @"SystemFileAssociations\" + ext + @"\shell\" + Verb);
            Delete(Classes + ext + @"\OpenWithList\PackDeck.exe");
        }
        Delete(Classes + @"Applications\PackDeck.exe");
        Refresh();
    }

    /// <summary>Tells Explorer that file associations changed.</summary>
    private static void Refresh()
    {
        try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
