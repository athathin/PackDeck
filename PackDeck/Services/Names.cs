using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace PackDeck.Services;

/// <summary>File-name and size rules (pure, tested): which files are archives, names for new folders and archives, sizes.</summary>
internal static partial class Names
{
    /// <summary>What PackDeck opens (7-Zip's engine reads more; these are the ones worth a right-click menu).</summary>
    public static readonly string[] ArchiveExtensions =
    [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz", ".zst", ".lz", ".lzma",
        ".cab", ".iso", ".wim", ".arj", ".lzh", ".z", ".001"
    ];

    /// <summary>A tar inside gzip/bzip2/xz, by its name: ".tar.gz", ".tgz", ".tar.bz2", ".tbz", ".tbz2", ".tar.xz", ".txz".</summary>
    public static bool IsCompressedTar(string path)
    {
        var n = Path.GetFileName(path).ToLowerInvariant();
        return n.EndsWith(".tar.gz") || n.EndsWith(".tgz") || n.EndsWith(".tar.bz2") || n.EndsWith(".tbz") || n.EndsWith(".tbz2")
            || n.EndsWith(".tar.xz") || n.EndsWith(".txz");
    }

    /// <summary>What's left out when packing folders unless the user changes it.</summary>
    public static readonly string[] DefaultSkip = ["Thumbs.db", "desktop.ini", ".DS_Store", "node_modules", ".git", ".vs", "bin", "obj", "__pycache__", "*.tmp"];

    /// <summary>True when the name matches the skip list (names, or patterns with * and ?; case ignored).</summary>
    public static bool IsJunk(string name, IReadOnlyList<string>? skip)
    {
        if (name.StartsWith(".PackDeck-", StringComparison.Ordinal)) return true;   // PackDeck's own working files
        if (skip is null || skip.Count == 0) return false;
        foreach (var raw in skip)
        {
            var s = raw.Trim();
            if (s.Length == 0) continue;
            if (s.Contains('*') || s.Contains('?'))
            {
                if (Regex.IsMatch(name, "^" + Regex.Escape(s).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase)) return true;
            }
            else if (string.Equals(name, s, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>A usable name for a file or folder: not empty, no \ / : * ? " &lt; &gt; |, not "." or "..".</summary>
    public static bool ValidName(string name) =>
        name.Trim().Length > 0 && name.Trim() is not ("." or "..") && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0
        && !name.Any(c => c < 32) && !name.EndsWith('.') && !name.EndsWith(' ');

    public static bool IsArchive(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (VolumeNumber().IsMatch(name)) return true;
        return ArchiveExtensions.Contains(Path.GetExtension(name));
    }

    /// <summary>
    /// The name an archive's own folder gets: "photos.zip" → "photos", "logs.tar.gz" → "logs", "big.7z.001" → "big",
    /// "movie.part1.rar" → "movie".
    /// </summary>
    public static string BaseName(string archivePath)
    {
        var name = Path.GetFileName(archivePath);
        var m = VolumeNumber().Match(name);
        if (m.Success) name = name[..m.Index];   // "big.7z.001" → "big.7z"
        var part = RarPart().Match(name);
        if (part.Success) name = name[..part.Index] + ".rar";   // "movie.part1.rar" → "movie.rar"
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        stem = stem.Trim().TrimEnd('.');
        return stem.Length > 0 ? stem : "Archive";
    }

    /// <summary>The first part of a split archive ("x.7z.003" → "x.7z.001", "x.part3.rar" → "x.part1.rar"), or the path itself.</summary>
    public static string FirstPart(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileName(path);
        var m = VolumeNumber().Match(name);
        if (m.Success)
            return Path.Combine(dir, name[..m.Index] + "." + new string('0', m.Groups[1].Length - 1) + "1");
        var part = RarPart().Match(name);
        if (part.Success)
        {
            var digits = part.Groups[1].Value.Length;
            return Path.Combine(dir, name[..part.Index] + ".part" + 1.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0') + ".rar");
        }
        return path;
    }

    /// <summary>The name a new archive of these files gets (without extension): the one item's name, else the folder they're in.</summary>
    public static string ArchiveNameFor(IReadOnlyList<string> sources)
    {
        if (sources.Count == 0) return "Archive";
        if (sources.Count == 1)
        {
            var one = sources[0].TrimEnd('\\', '/');
            var name = Directory.Exists(one) ? Path.GetFileName(one) : Path.GetFileNameWithoutExtension(one);
            if (string.IsNullOrWhiteSpace(name)) name = one.Length >= 2 && one[1] == ':' ? "Drive " + one[0] : "Archive";
            return name;
        }
        var parent = Path.GetFileName(Path.GetDirectoryName(sources[0].TrimEnd('\\', '/')) ?? "");
        return string.IsNullOrWhiteSpace(parent) ? "Archive" : parent;
    }

    /// <summary>A path that doesn't exist yet: "name.zip", else "name (2).zip", "name (3).zip"…</summary>
    public static string Unique(string path, bool folder = false, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        if (!exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var file = Path.GetFileName(path);
        // the number goes before the extension, keeping ".tar.gz" and ".7z.001" together; a folder's dots are its name
        string stem = file, ext = "";
        if (!folder)
        {
            var two = DoubleExtension().Match(file);
            ext = two.Success ? two.Value : Path.GetExtension(file);
            stem = file[..^ext.Length];
            if (stem.Length == 0) (stem, ext) = (file, "");
        }
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!exists(candidate)) return candidate;
        }
    }

    /// <summary>
    /// An entry's path made safe to put under a folder: no drive, no leading slash, no "..", no characters Windows refuses
    /// (made "_"). Null when nothing is left.
    /// </summary>
    public static string? SafeRelative(string entryPath)
    {
        var parts = new List<string>();
        foreach (var raw in entryPath.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (part is "." or "") continue;
            if (part == "..") return null;
            if (parts.Count == 0 && part.Length == 2 && part[1] == ':') continue;   // "C:"
            var clean = string.Concat(part.Select(c => c < 32 || "<>:\"|?*".Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            if (clean.Length == 0) clean = "_";
            parts.Add(clean);
        }
        return parts.Count == 0 ? null : string.Join('\\', parts);
    }

    /// <summary>"4 GB", "700M", "4.7 GB", "1000 KB", "650" (MB) → bytes; null when it isn't a size (or under 64 KB).</summary>
    public static long? ParseSize(string text)
    {
        var m = SizeText().Match(text.Trim());
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        var unit = m.Groups[2].Value.ToUpperInvariant();
        double mult = unit switch
        {
            "B" => 1,
            "K" or "KB" => 1024,
            "" or "M" or "MB" => 1024 * 1024,
            "G" or "GB" => 1024d * 1024 * 1024,
            "T" or "TB" => 1024d * 1024 * 1024 * 1024,
            _ => 0
        };
        var bytes = n * mult;
        return bytes >= 64 * 1024 && bytes < long.MaxValue ? (long)bytes : null;
    }

    /// <summary>"0 bytes", "512 bytes", "14.2 KB", "3.4 MB", "1.25 GB".</summary>
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return (v >= 100 ? v.ToString("0", CultureInfo.CurrentCulture) : v >= 10 ? v.ToString("0.#", CultureInfo.CurrentCulture) : v.ToString("0.##", CultureInfo.CurrentCulture)) + " " + units[i];
    }

    /// <summary>A file count in words: "1 file", "12 files".</summary>
    public static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n:N0} {many}";

    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".jfif", ".heic"];

    public static readonly string[] TextExtensions =
    [
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".css", ".js", ".ts", ".tsx", ".jsx", ".cs",
        ".py", ".java", ".kt", ".c", ".h", ".cpp", ".hpp", ".go", ".rs", ".rb", ".php", ".sh", ".ps1", ".bat", ".cmd", ".ini",
        ".cfg", ".conf", ".yml", ".yaml", ".toml", ".sql", ".nfo", ".srt", ".vtt", ".gitignore", ".xaml", ".csproj", ".sln",
        ".props", ".targets", ".lua", ".swift", ".dart", ".gradle", ".properties", ".env", ".reg", ".inf", ".svg", ".tex"
    ];

    public static bool IsImage(string name) => ImageExtensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    public static bool IsText(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return TextExtensions.Contains(ext) || ext.Length == 0 && Path.GetFileName(name) is { Length: > 0 } n && n.ToUpperInvariant() is "README" or "LICENSE" or "MAKEFILE" or "DOCKERFILE" or "CHANGELOG";
    }

    /// <summary>Text when the first bytes have no zero bytes (UTF-16 has them, but a BOM says so).</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> start)
    {
        if (start.Length >= 2 && (start[0] == 0xFF && start[1] == 0xFE || start[0] == 0xFE && start[1] == 0xFF)) return true;
        var n = Math.Min(start.Length, 8000);
        var odd = 0;
        for (var i = 0; i < n; i++)
        {
            var b = start[i];
            if (b == 0) return false;
            if (b < 32 && b is not (9 or 10 or 13 or 12 or 27)) odd++;
        }
        return odd <= n / 100;
    }

    /// <summary>The Type column: "Folder", "PNG image", "Text document", "ZIP archive", else "XYZ file".</summary>
    public static string Kind(string name, bool folder)
    {
        if (folder) return "Folder";
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (ext.Length == 0) return "File";
        if (ImageExtensions.Contains("." + ext)) return ext.ToUpperInvariant() + " image";
        if (IsArchive(name)) return ext.ToUpperInvariant() + " archive";
        return ext switch
        {
            "txt" => "Text document",
            "md" => "Markdown",
            "pdf" => "PDF document",
            "doc" or "docx" => "Word document",
            "xls" or "xlsx" => "Excel sheet",
            "ppt" or "pptx" => "PowerPoint",
            "exe" => "Program",
            "msi" => "Installer",
            "dll" => "Library",
            "mp3" or "flac" or "wav" or "ogg" or "m4a" or "aac" or "opus" => ext.ToUpperInvariant() + " audio",
            "mp4" or "mkv" or "avi" or "mov" or "webm" or "wmv" => ext.ToUpperInvariant() + " video",
            _ => ext.ToUpperInvariant() + " file"
        };
    }

    [GeneratedRegex(@"\.(\d{3,})$")]
    private static partial Regex VolumeNumber();

    [GeneratedRegex(@"\.part(\d+)\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex RarPart();

    [GeneratedRegex(@"\.(tar\.(gz|bz2|xz|zst)|(7z|zip|rar)\.\d{3,})$", RegexOptions.IgnoreCase)]
    private static partial Regex DoubleExtension();

    [GeneratedRegex(@"^(\d+(?:[.,]\d+)?)\s*([a-zA-Z]{0,2})$")]
    private static partial Regex SizeText();
}
