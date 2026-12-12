using System.IO;
using System.Text.Json;

namespace PackDeck.Services;

/// <summary>Where PackDeck keeps its things: %AppData%\PackDeck (PACKDECK_DATA moves it, for a test copy).</summary>
internal static class Paths
{
    public static bool TestCopy => Environment.GetEnvironmentVariable("PACKDECK_DATA") is { Length: > 0 };

    public static string Data
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("PACKDECK_DATA") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PackDeck");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string ErrorLog => Path.Combine(Data, "error.log");

    /// <summary>Files opened or dragged out of archives are put here first; emptied when PackDeck closes and at start.</summary>
    public static string Temp => Path.Combine(System.IO.Path.GetTempPath(), "PackDeck");

    /// <summary>7-Zip's engine, next to PackDeck.exe.</summary>
    public static string SevenZipDll => Path.Combine(AppContext.BaseDirectory, "Native", "7z.dll");

    /// <summary>7-Zip's self-extractor, put in front of a 7z to make a self-extracting .exe.</summary>
    public static string SfxModule => Path.Combine(AppContext.BaseDirectory, "Native", "7z.sfx");

    /// <summary>Saved passwords, encrypted with the Windows account (DPAPI).</summary>
    public static string Passwords => Path.Combine(Data, "passwords.dat");
}

/// <summary>
/// Passwords the user chose to save: tried on locked archives before asking. Kept encrypted with the user's Windows account
/// (DPAPI, CurrentUser), so another account or PC can't read the file.
/// </summary>
internal static class Vault
{
    private static readonly object Gate = new();
    private static readonly byte[] Entropy = "PackDeck passwords v1"u8.ToArray();

    public static List<string> Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(Paths.Passwords)) return [];
                var plain = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(Paths.Passwords), Entropy,
                    System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return JsonSerializer.Deserialize<List<string>>(plain) ?? [];
            }
            catch (Exception e) { Log.Write(e, "Passwords"); return []; }
        }
    }

    public static void Save(List<string> passwords)
    {
        lock (Gate)
        {
            try
            {
                var list = passwords.Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
                if (list.Count == 0) { if (File.Exists(Paths.Passwords)) File.Delete(Paths.Passwords); return; }
                var data = System.Security.Cryptography.ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(list), Entropy,
                    System.Security.Cryptography.DataProtectionScope.CurrentUser);
                var tmp = Paths.Passwords + ".tmp";
                File.WriteAllBytes(tmp, data);
                File.Move(tmp, Paths.Passwords, true);
            }
            catch (Exception e) { Log.Write(e, "Save passwords"); }
        }
    }

    /// <summary>Adds a password at the front (most recently used first).</summary>
    public static void Add(string password)
    {
        var list = Load();
        list.Remove(password);
        list.Insert(0, password);
        Save(list);
    }

}

/// <summary>error.log in the data folder (kept under 1 MB).</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception e, string where) => Write($"{where}: {e}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var file = Paths.ErrorLog;
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
                File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>PackDeck's settings and recent archives.</summary>
internal sealed class Settings
{
    /// <summary>"zip" or "7z": the format a new archive starts with.</summary>
    public string Format { get; set; } = "zip";
    /// <summary>0 store, 1 fastest, 3 fast, 5 normal, 7 maximum, 9 ultra.</summary>
    public int Level { get; set; } = 5;
    public bool OpenFolderAfterExtract { get; set; } = true;
    public bool ShowPreview { get; set; } = true;
    /// <summary>The right-click menu is in Explorer (turned on at the first start).</summary>
    public bool ShellMenu { get; set; }
    public bool ShellAsked { get; set; }
    /// <summary>The <see cref="Shell.MenuVersion"/> last put in the menu.</summary>
    public int ShellVersion { get; set; } = 1;
    /// <summary>Asked when files already exist: one of <see cref="ExistingRules"/>.</summary>
    public string Existing { get; set; } = "ask";

    /// <summary>The choices for <see cref="Existing"/>, in the order the windows show them.</summary>
    public static readonly string[] ExistingRules = ["ask", "replace", "skip", "keep"];
    public static readonly string[] ExistingLabels = ["Ask me", "Replace it", "Skip it", "Keep both"];

    /// <summary>The rule a setting stands for (null = ask).</summary>
    public static Services.Existing? RuleFor(string rule) => rule switch
    {
        "replace" => Services.Existing.Replace,
        "skip" => Services.Existing.Skip,
        "keep" => Services.Existing.KeepBoth,
        _ => null
    };
    public List<string> Recent { get; set; } = [];
    public string? LastExtractFolder { get; set; }
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 740;
    public bool Maximized { get; set; }
    public string Sort { get; set; } = "Name";
    public bool SortDown { get; set; }
    /// <summary>Names/patterns left out when packing folders (null = the defaults, <see cref="Names.DefaultSkip"/>).</summary>
    public List<string>? Skip { get; set; }
    public bool SkipJunk { get; set; } = true;
    /// <summary>Offer "Delete the archive after extracting" ticked (Extract files… window).</summary>
    public bool DeleteAfterExtract { get; set; }
    /// <summary>Ask to save a password after it opened an archive.</summary>
    public bool OfferSavePassword { get; set; } = true;

    /// <summary>The skip list in effect (empty when switched off).</summary>
    public IReadOnlyList<string> SkipList => SkipJunk ? Skip ?? [.. Names.DefaultSkip] : [];
}

internal static class Store
{
    private static Settings? _current;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Current => _current ??= Load();

    private static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.Settings))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.Settings)) ?? new Settings();
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        return new Settings();
    }

    /// <summary>Changes the settings and saves them (several PackDeck windows can be open: the file is read again first).</summary>
    public static void Update(Action<Settings> change)
    {
        _current = Load();
        change(_current);
        try
        {
            var tmp = Paths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_current, Json));
            File.Move(tmp, Paths.Settings, true);
        }
        catch (Exception e) { Log.Write(e, "Save settings"); }
    }

    /// <summary>Puts an archive first in the recent list (12 kept).</summary>
    public static void AddRecent(string path) => Update(s =>
    {
        s.Recent.RemoveAll(r => string.Equals(r, path, StringComparison.OrdinalIgnoreCase));
        s.Recent.Insert(0, path);
        if (s.Recent.Count > 12) s.Recent.RemoveRange(12, s.Recent.Count - 12);
    });
}
