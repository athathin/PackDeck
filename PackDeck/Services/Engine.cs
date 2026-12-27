using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using SevenZip;
using CompressionLevel = SevenZip.CompressionLevel;
using CompressionMode = SevenZip.CompressionMode;

namespace PackDeck.Services;

/// <summary>One file or folder inside an archive. Folders that are only implied by their files' paths have Index -1.</summary>
internal sealed record Entry(int Index, string Path, bool IsFolder, long Size, DateTime Modified, bool Encrypted, string Method)
{
    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];
    public string Parent => ParentOf(Path);

    /// <summary>"a\\b\\c.txt" → "a\\b"; "c.txt" → "".</summary>
    public static string ParentOf(string path) => path.LastIndexOf('\\') is var i and >= 0 ? path[..i] : "";

    /// <summary>A folder that's only implied by the paths of the files in it.</summary>
    public static Entry ImpliedFolder(string path) => new(-1, path, true, 0, default, false, "");
}

/// <summary>The archive needs a password (<see cref="Wrong"/>: the one given didn't work).</summary>
internal sealed class PasswordException(bool wrong) : Exception(wrong ? "That password didn't work." : "This archive is locked with a password.")
{
    public bool Wrong { get; } = wrong;
}

/// <summary>The file isn't an archive PackDeck can read, or it's damaged.</summary>
internal sealed class NotArchiveException(string message) : Exception(message);

/// <summary>Progress: how far (0..1, null = can't tell) and the file being worked on.</summary>
internal readonly record struct Step(double? Fraction, string? Name);

/// <summary>What happens when a file being extracted is already there.</summary>
internal enum Existing { Replace, Skip, KeepBoth }

internal sealed record ExtractResult(int Files, int Skipped, int Unsafe, IReadOnlyList<string> TopLevel);

internal sealed record TestResult(int Files, IReadOnlyList<string> Damaged, bool Whole, bool Ok);

internal sealed record RescueResult(int Saved, IReadOnlyList<string> Lost, string Folder);

/// <summary>
/// A new archive: <see cref="Format"/> "zip", "7z", "tar" or "exe" (a self-extracting 7z). <see cref="ZipCrypto"/> = the
/// old zip lock Windows can open (weak). <see cref="Skip"/> = names/patterns left out when packing folders.
/// </summary>
internal sealed record CreateOptions(string Target, string Format, int Level, string? Password, bool HideNames, long VolumeSize,
    IReadOnlyList<string> Sources, bool ZipCrypto = false, IReadOnlyList<string>? Skip = null);

/// <summary>An opened archive: its entries (and every folder, implied ones too), format and password.</summary>
internal sealed class Archive
{
    /// <summary>The user's file (the first part of a split archive).</summary>
    public required string Path { get; init; }
    /// <summary>What 7-Zip reads: the file itself, or for a .tar.gz/.tar.bz2/.tar.xz the .tar unpacked into %Temp%.</summary>
    public string ReadPath { get; init; } = "";
    public string Source => ReadPath.Length > 0 ? ReadPath : Path;
    public string? Password { get; set; }
    /// <summary>"zip", "7z", "rar", "tar", "gzip", … (for a .tar.gz: "tar", with <see cref="Wrap"/> "gzip").</summary>
    public required string Format { get; init; }
    /// <summary>The compression around a tar ("gzip", "bzip2", "xz"), or null.</summary>
    public string? Wrap { get; init; }
    /// <summary>A self-extracting .exe (7z with 7-Zip's extractor in front).</summary>
    public bool Sfx { get; init; }
    public bool Solid { get; init; }
    /// <summary>The file names are hidden until the password is given (7z/RAR).</summary>
    public bool NamesHidden { get; init; }
    public required IReadOnlyList<Entry> Entries { get; init; }
    /// <summary>Every folder path, including ones only implied by a file's path.</summary>
    public required IReadOnlySet<string> Folders { get; init; }
    public required IReadOnlyList<string> Volumes { get; init; }
    public long Packed { get; init; }
    // the entries never change after opening: the totals are worked out once
    private long? _size;
    private int? _fileCount;
    private bool? _anyEncrypted;
    private HashSet<string>? _paths;
    public long Size => _size ??= Entries.Where(e => !e.IsFolder).Sum(e => e.Size);
    public int FileCount => _fileCount ??= Entries.Count(e => !e.IsFolder);
    public bool AnyEncrypted => NamesHidden || (_anyEncrypted ??= Entries.Any(e => e.Encrypted));
    public bool NeedsPassword => AnyEncrypted && Password is null;
    /// <summary>The format changes are written in: zip, 7z or tar (a .tar.gz is a tar inside); null = read-only (rar, iso, exe…).</summary>
    public string? WriteFormat => Sfx ? null : Wrap is not null ? "tar" : Format is "zip" or "7z" or "tar" ? Format : null;
    public bool CanEdit => WriteFormat is not null;
    /// <summary>The size of each part of a split archive (0 = one file).</summary>
    public long PartSize => Volumes.Count > 1 && File.Exists(Volumes[0]) ? new FileInfo(Volumes[0]).Length : 0;
    public bool ZipCrypto => Format == "zip" && Entries.Any(e => e.Encrypted && !e.Method.Contains("AES", StringComparison.OrdinalIgnoreCase));
    public string Name => System.IO.Path.GetFileName(Path);
    /// <summary>"ZIP", "7Z", "TAR.GZ", "7Z (self-extracting)".</summary>
    public string FormatText => (Wrap is { } w ? "TAR." + (w switch { "gzip" => "GZ", "bzip2" => "BZ2", _ => w.ToUpperInvariant() }) : Format.ToUpperInvariant()) + (Sfx ? " (self-extracting)" : "");

    /// <summary>What's directly inside a folder ("" = the top): its folders (implied ones too) and files.</summary>
    public IEnumerable<Entry> Children(string folder) =>
        Items(p => string.Equals(Entry.ParentOf(p), folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every file and folder (implied folders too, each folder once) whose path passes <paramref name="where"/>.</summary>
    public IEnumerable<Entry> Items(Func<string, bool>? where = null)
    {
        var explicitFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries)
        {
            if (where is not null && !where(e.Path)) continue;
            if (e.IsFolder && !explicitFolders.Add(e.Path)) continue;
            yield return e;
        }
        foreach (var f in Folders)
            if (!explicitFolders.Contains(f) && (where is null || where(f))) yield return Entry.ImpliedFolder(f);
    }

    /// <summary>Files and folders, folders opened up into everything inside them (each once).</summary>
    public List<Entry> Expand(IEnumerable<Entry> items)
    {
        var seen = new HashSet<int>();
        var list = new List<Entry>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.IsFolder) folders.Add(item.Path);
            else if (seen.Add(item.Index)) list.Add(item);
        }
        if (folders.Count == 0) return list;
        // one pass over the archive: an entry is inside a chosen folder when it or one of its parents was chosen
        foreach (var e in Entries)
        {
            if (seen.Contains(e.Index)) continue;
            for (var p = e.Path; p.Length > 0; p = Entry.ParentOf(p))
                if (folders.Contains(p)) { seen.Add(e.Index); list.Add(e); break; }
        }
        return list;
    }

    /// <summary>Whether a file or folder of that path is in the archive.</summary>
    public bool Has(string path) =>
        Folders.Contains(path) || (_paths ??= Entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)).Contains(path);

    /// <summary>How many different names are at the top (1 = everything is in one folder, or it's one file).</summary>
    public int TopItems => Entries.Select(e => e.Path.Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

/// <summary>
/// Everything PackDeck does to archives, through 7-Zip's engine (7z.dll via SevenZipSharp).
/// Changes never touch the archive itself: they're made on a hidden working copy next to it, which must open before it
/// replaces the original. zip/7z changes are made in that copy directly (7z.dll's own update for 7z, .NET's zip code for
/// zip, because 7z.dll's update can delete a .zip when it fails); everything else (tar, .tar.gz, split archives, locked
/// zips) is unpacked into a hidden folder, changed there and packed again the same way.
/// </summary>
internal static class Engine
{
    private static readonly object InitGate = new();
    private static bool _ready;

    public static void Init()
    {
        lock (InitGate)
        {
            if (_ready) return;
            SevenZipBase.SetLibraryPath(Paths.SevenZipDll);
            _ready = true;
        }
    }

    /// <summary>7-Zip's reader for an archive; files with an unusual extension are opened by their contents.</summary>
    private sealed class Reader : IDisposable
    {
        public SevenZipExtractor X { get; }
        private readonly Stream? _held;

        public Reader(string path, string? password)
        {
            Init();
            try
            {
                X = password is null ? new SevenZipExtractor(path) : new SevenZipExtractor(path, password);
            }
            catch (ArgumentException)
            {
                // the extension isn't one 7-Zip knows: let it look at the file's first bytes (the stream stays open:
                // SevenZipSharp would otherwise close it after reading the list)
                _held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                X = password is null ? new SevenZipExtractor(_held, true) : new SevenZipExtractor(_held, password, true);
            }
        }

        public void Dispose()
        {
            X.Dispose();
            _held?.Dispose();
        }
    }

    // ---------- opening ----------

    /// <summary>Reads an archive's list. Throws <see cref="PasswordException"/> when its names are locked, <see cref="NotArchiveException"/>.</summary>
    public static Archive Open(string path, string? password = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The file isn't there any more.", path);
        var a = Read(path, password);
        // a .tar.gz / .tgz / .tar.bz2 / .tar.xz: show the tar inside (unpacked into %Temp%) as the archive
        if (a.Format is "gzip" or "bzip2" or "xz" && a.Entries.Count == 1 && !a.Entries[0].IsFolder
            && (a.Entries[0].Name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) || Names.IsCompressedTar(path)))
        {
            var dir = Directory.CreateDirectory(NewTempFolder()).FullName;
            var tar = Path.Combine(dir, Names.BaseName(path) + ".tar");
            using (var r = new Reader(path, null))
            using (var f = File.Create(tar))
                r.X.ExtractFile(a.Entries[0].Index, f);
            var inner = Read(tar, null);
            return new Archive
            {
                Path = path, ReadPath = tar, Format = "tar", Wrap = a.Format, Entries = inner.Entries, Folders = inner.Folders,
                Volumes = [path], Packed = new FileInfo(path).Length
            };
        }
        return a;
    }

    private static Archive Read(string path, string? password)
    {
        try
        {
            using var r = new Reader(path, password);
            var data = r.X.ArchiveFileData;
            var entries = new List<Entry>(data.Count);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in data)
            {
                var p = (f.FileName ?? "").Replace('/', '\\').Trim('\\');
                if (p.Length == 0) p = Names.BaseName(path) + (Names.IsCompressedTar(path) ? ".tar" : "");   // a .gz holds one nameless file
                entries.Add(new Entry(f.Index, p, f.IsDirectory, (long)f.Size, f.LastWriteTime, f.Encrypted, f.Method ?? ""));
                if (f.IsDirectory) folders.Add(p);
                for (var i = p.LastIndexOf('\\'); i > 0; i = p.LastIndexOf('\\', i - 1))
                    if (!folders.Add(p[..i])) break;
            }
            var volumes = r.X.VolumeFileNames?.ToList() is { Count: > 0 } v ? v : [path];
            var format = FormatName(r.X.Format);
            return new Archive
            {
                Path = path,
                Password = password,
                Format = format,
                Sfx = format == "7z" && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                Solid = SafeGet(() => r.X.IsSolid),
                NamesHidden = password is not null && HidesNames(path) && !OpensWithout(path),
                Entries = entries,
                Folders = folders,
                Volumes = volumes,
                Packed = volumes.Sum(x => File.Exists(x) ? new FileInfo(x).Length : 0)
            };
        }
        catch (SevenZipException) when (HidesNames(path))
        {
            throw new PasswordException(password is not null);
        }
        catch (Exception e) when (e is SevenZipException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            Log.Write(e, "Open " + path);
            throw new NotArchiveException("PackDeck can't read this file. It isn't an archive, or it's damaged.");
        }
    }

    private static bool OpensWithout(string path)
    {
        try
        {
            using var r = new Reader(path, null);
            _ = r.X.ArchiveFileData;
            return true;
        }
        catch { return false; }
    }

    private static T SafeGet<T>(Func<T> get)
    {
        try { return get(); }
        catch { return default!; }
    }

    /// <summary>7z and RAR can hide their file names behind the password: these start with "7z¼¯'" or "Rar!" (or are a 7z .exe).</summary>
    private static bool HidesNames(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[6];
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (f.Read(head) < 6) return false;
            if (head.SequenceEqual(SevenZipSignature) || head[..4].SequenceEqual("Rar!"u8)) return true;
            // a self-extracting 7z: 7-Zip's extractor, then the 7z data
            if (!head[..2].SequenceEqual("MZ"u8) || new FileInfo(Paths.SfxModule) is not { Exists: true } module || f.Length <= module.Length + 6) return false;
            f.Position = module.Length;
            return f.Read(head) == 6 && head.SequenceEqual(SevenZipSignature);
        }
        catch { return false; }
    }

    private static ReadOnlySpan<byte> SevenZipSignature => [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    /// <summary>7-Zip reports a wrong zip password in the message.</summary>
    private static bool IsPasswordError(SevenZipException e) => e.Message.Contains("password", StringComparison.OrdinalIgnoreCase);

    private static string FormatName(InArchiveFormat f) => f switch
    {
        InArchiveFormat.SevenZip => "7z",
        InArchiveFormat.Zip => "zip",
        InArchiveFormat.Rar or InArchiveFormat.Rar4 => "rar",
        InArchiveFormat.Tar => "tar",
        InArchiveFormat.GZip => "gzip",
        InArchiveFormat.BZip2 => "bzip2",
        InArchiveFormat.XZ => "xz",
        InArchiveFormat.Iso => "iso",
        InArchiveFormat.Cab => "cab",
        _ => f.ToString().ToLowerInvariant()
    };

    /// <summary>True when the password opens the archive's locked files (tried on the smallest one).</summary>
    public static bool PasswordWorks(Archive a, string password)
    {
        if (a.NamesHidden) return true;   // opening already checked it
        var probe = a.Entries.Where(e => e.Encrypted && !e.IsFolder).OrderBy(e => e.Size).FirstOrDefault();
        if (probe is null) return true;
        try
        {
            using var r = new Reader(a.Source, password);
            r.X.ExtractFile(probe.Index, new Counter());
            return true;
        }
        catch (Exception e)
        {
            if (e is not (SevenZipException or IOException)) Log.Write(e, "Password check");
            return false;
        }
    }

    // ---------- extracting ----------

    /// <summary>Where a file would go (made safe, the current folder <paramref name="prefix"/> taken off).</summary>
    private static string? TargetOf(Entry e, string prefix, string dest)
    {
        var rel = Names.SafeRelative(e.Path);
        if (rel is null) return null;
        var cut = Names.SafeRelative(prefix);
        if (cut is not null && rel.StartsWith(cut + "\\", StringComparison.OrdinalIgnoreCase)) rel = rel[(cut.Length + 1)..];
        return Path.Combine(dest, rel);
    }

    /// <summary>How many of the files would land on a file that's already there.</summary>
    public static int Conflicts(Archive a, IReadOnlyCollection<Entry>? items, string prefix, string dest)
    {
        var chosen = items is null ? a.Entries : a.Expand(items);
        return chosen.Count(e => !e.IsFolder && TargetOf(e, prefix, dest) is { } t && File.Exists(t));
    }

    /// <summary>
    /// Extracts the chosen files and folders (null = everything) into <paramref name="dest"/>. 7-Zip writes into a hidden
    /// folder inside the destination first; then the files are moved into place, applying <paramref name="existing"/> and
    /// taking the current folder <paramref name="prefix"/> off their paths. Names that would leave the folder ("..\") are
    /// skipped and counted.
    /// </summary>
    public static ExtractResult Extract(Archive a, IReadOnlyCollection<Entry>? items, string prefix, string dest, Existing existing, IProgress<Step>? progress, CancellationToken ct)
    {
        var chosen = items is null ? a.Entries.ToList() : a.Expand(items);
        var safe = chosen.Where(e => Names.SafeRelative(e.Path) is not null && e.Index >= 0).ToList();
        var unsafeCount = chosen.Count(e => Names.SafeRelative(e.Path) is null);
        Directory.CreateDirectory(dest);
        var staging = Hidden(dest);
        try
        {
            if (safe.Count > 0) Run7z(a, staging, items is null && unsafeCount == 0 ? null : safe.Select(e => e.Index).ToArray(), progress, ct);
            ct.ThrowIfCancellationRequested();
            progress?.Report(new Step(null, "Putting the files in place…"));
            var from = staging;
            if (Names.SafeRelative(prefix) is { } cut && Directory.Exists(Path.Combine(staging, cut))) from = Path.Combine(staging, cut);
            var counts = new int[2];
            var top = new List<string>();
            MoveInto(new DirectoryInfo(from), dest, existing, counts, top, ct);
            return new ExtractResult(counts[0], counts[1], unsafeCount, top);
        }
        finally { Remove(staging); }
    }

    private static void Run7z(Archive a, string to, int[]? indexes, IProgress<Step>? progress, CancellationToken ct, Action<int>? finished = null)
    {
        using var r = new Reader(a.Source, a.Password);
        var x = r.X;
        string? current = null;
        x.FileExtractionStarted += (_, e) =>
        {
            if (ct.IsCancellationRequested) { e.Cancel = true; return; }
            current = e.FileInfo.FileName;
            progress?.Report(new Step(e.PercentDone / 100.0, current));
        };
        if (finished is not null) x.FileExtractionFinished += (_, e) => finished(e.FileInfo.Index);
        x.Extracting += (_, e) => progress?.Report(new Step(e.PercentDone / 100.0, current));
        try
        {
            if (indexes is null) x.ExtractArchive(to);
            else x.ExtractFiles(to, indexes);
        }
        catch (SevenZipException e) when (IsPasswordError(e))
        {
            throw new PasswordException(true);
        }
        catch (SevenZipException e) when (ct.IsCancellationRequested)
        {
            Log.Write("Extract cancelled: " + e.Message);
        }
        catch (SevenZipException) when (a.AnyEncrypted && !a.NamesHidden && a.Password is { } pw && !PasswordWorks(a, pw))
        {
            // a wrong 7z password shows up as a data error
            throw new PasswordException(true);
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Moves a folder's contents into another one, merging folders and applying the rule for files already there.</summary>
    private static void MoveInto(DirectoryInfo from, string to, Existing existing, int[] counts, List<string>? top, CancellationToken ct)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in from.EnumerateDirectories())
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(to, dir.Name);
            if (File.Exists(target)) target = Names.Unique(target, folder: true);
            if (!Directory.Exists(target))
            {
                var files = dir.EnumerateFiles("*", SearchOption.AllDirectories).Count();
                dir.MoveTo(target);
                counts[0] += files;
            }
            else MoveInto(dir, target, existing, counts, null, ct);
            top?.Add(target);
        }
        foreach (var file in from.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(to, file.Name);
            if (Directory.Exists(target)) target = Names.Unique(target);
            else if (File.Exists(target))
            {
                if (existing == Existing.Skip) { counts[1]++; continue; }
                if (existing == Existing.KeepBoth) target = Names.Unique(target);
                else
                {
                    var old = new FileInfo(target);
                    if (old.IsReadOnly) old.IsReadOnly = false;
                }
            }
            file.MoveTo(target, overwrite: true);
            counts[0]++;
            top?.Add(target);
        }
    }

    /// <summary>Extracts into a new folder under %Temp%\PackDeck (for opening, dragging, checksums); returns what's at its top.</summary>
    public static IReadOnlyList<string> ExtractToTemp(Archive a, IReadOnlyCollection<Entry> items, string prefix, IProgress<Step>? progress, CancellationToken ct) =>
        Extract(a, items, prefix, NewTempFolder(), Existing.Replace, progress, ct).TopLevel;

    /// <summary>Reads one file into memory (for the preview).</summary>
    public static byte[] Read(Archive a, Entry e)
    {
        using var r = new Reader(a.Source, a.Password);
        using var ms = new MemoryStream((int)Math.Min(e.Size, 64 * 1024 * 1024));
        r.X.ExtractFile(e.Index, ms);
        return ms.ToArray();
    }

    // ---------- testing and rescuing ----------

    /// <summary>
    /// Reads every file without writing anything. Archives packed as one block (solid) can only be checked as a whole;
    /// others file by file, so the damaged ones are named.
    /// </summary>
    public static TestResult Test(Archive a, IProgress<Step>? progress, CancellationToken ct)
    {
        var files = a.Entries.Where(e => !e.IsFolder).ToList();
        if (a.Solid)
        {
            progress?.Report(new Step(null, "Checking the whole archive…"));
            using var r = new Reader(a.Source, a.Password);
            var ok = r.X.Check();
            return new TestResult(files.Count, [], true, ok);
        }
        var damaged = new List<string>();
        var total = Math.Max(1, files.Sum(f => f.Size));
        long done = 0;
        var reader = new Reader(a.Source, a.Password);
        try
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new Step((double)done / total, f.Path));
                try
                {
                    var counter = new Counter(n => progress?.Report(new Step((double)(done + n) / total, f.Path)));
                    reader.X.ExtractFile(f.Index, counter);
                }
                catch (SevenZipException e) when (IsPasswordError(e))
                {
                    throw new PasswordException(true);
                }
                catch (Exception e) when (e is SevenZipException or IOException)
                {
                    damaged.Add(f.Path);
                    reader.Dispose();
                    reader = new Reader(a.Source, a.Password);
                }
                done += f.Size;
            }
        }
        finally { reader.Dispose(); }
        return new TestResult(files.Count, damaged, false, damaged.Count == 0);
    }

    /// <summary>
    /// Gets every readable file out of a damaged archive into <paramref name="dest"/> (a new folder): 7-Zip carries on past
    /// broken files where the format allows it; files it didn't finish are thrown away and listed as lost.
    /// </summary>
    public static RescueResult Rescue(Archive a, string dest, IProgress<Step>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(dest);
        var staging = Hidden(dest);
        var finished = new HashSet<int>();
        try
        {
            try { Run7z(a, staging, null, progress, ct, i => { lock (finished) finished.Add(i); }); }
            catch (Exception e) when (e is SevenZipException or IOException) { Log.Write("Rescue: " + e.Message); }
            ct.ThrowIfCancellationRequested();
            var lost = new List<string>();
            var released = false;
            foreach (var e in a.Entries.Where(e => !e.IsFolder && !finished.Contains(e.Index)))
            {
                lost.Add(e.Path);
                if (Names.SafeRelative(e.Path) is not { } rel || !File.Exists(Path.Combine(staging, rel))) continue;
                try { File.Delete(Path.Combine(staging, rel)); }
                catch (IOException) when (!released)
                {
                    // SevenZipSharp leaves the broken file's stream open after the error: let it be collected, then try again
                    released = true;
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    File.Delete(Path.Combine(staging, rel));
                }
            }
            var counts = new int[2];
            MoveInto(new DirectoryInfo(staging), dest, Existing.KeepBoth, counts, null, ct);
            return new RescueResult(counts[0], lost, dest);
        }
        finally { Remove(staging); }
    }

    // ---------- checksums ----------

    /// <summary>SHA-256 of files inside the archive (unpacked into %Temp% one batch at a time, then removed).</summary>
    public static List<(string Path, string Sha256)> Checksums(Archive a, IReadOnlyCollection<Entry> items, IProgress<Step>? progress, CancellationToken ct)
    {
        var files = a.Expand(items).Where(e => !e.IsFolder).ToList();
        var dest = NewTempFolder();
        try
        {
            Extract(a, files, "", dest, Existing.Replace, progress, ct);
            var list = new List<(string, string)>();
            var total = Math.Max(1, files.Sum(f => f.Size));
            long done = 0;
            foreach (var f in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new Step((double)done / total, "Checking " + f.Name));
                var disk = Names.SafeRelative(f.Path) is { } rel ? Path.Combine(dest, rel) : null;
                if (disk is null || !File.Exists(disk)) continue;
                using (var s = File.OpenRead(disk)) list.Add((f.Path, System.Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant()));
                done += f.Size;
            }
            return list;
        }
        finally { Remove(dest); }
    }

    /// <summary>SHA-256, SHA-1 and MD5 of a file, in one read.</summary>
    public static (string Sha256, string Sha1, string Md5) HashFile(string path, IProgress<Step>? progress, CancellationToken ct)
    {
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        var buffer = new byte[1 << 20];
        long done = 0;
        int n;
        while ((n = f.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha256.AppendData(buffer, 0, n);
            sha1.AppendData(buffer, 0, n);
            md5.AppendData(buffer, 0, n);
            done += n;
            progress?.Report(new Step(f.Length > 0 ? (double)done / f.Length : null, Path.GetFileName(path)));
        }
        static string Hex(IncrementalHash h) => System.Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
        return (Hex(sha256), Hex(sha1), Hex(md5));
    }

    // ---------- making archives ----------

    private static CompressionLevel Level(int level) => level switch
    {
        <= 0 => CompressionLevel.None,
        <= 2 => CompressionLevel.Fast,
        <= 4 => CompressionLevel.Low,
        <= 6 => CompressionLevel.Normal,
        <= 8 => CompressionLevel.High,
        _ => CompressionLevel.Ultra
    };

    private static SevenZipCompressor Compressor(string format, int level, string? password, bool hideNames, bool zipCrypto, IProgress<Step>? progress, CancellationToken ct)
    {
        Init();
        var c = new SevenZipCompressor
        {
            ArchiveFormat = format switch
            {
                "7z" or "exe" => OutArchiveFormat.SevenZip,
                "tar" => OutArchiveFormat.Tar,
                "gzip" => OutArchiveFormat.GZip,
                "bzip2" => OutArchiveFormat.BZip2,
                "xz" => OutArchiveFormat.XZ,
                _ => OutArchiveFormat.Zip
            },
            CompressionLevel = format == "tar" ? CompressionLevel.None : Level(level),
            IncludeEmptyDirectories = true,
            PreserveDirectoryRoot = true
        };
        if (password is not null)
        {
            if (format == "zip") c.ZipEncryptionMethod = zipCrypto ? ZipEncryptionMethod.ZipCrypto : ZipEncryptionMethod.Aes256;
            if (format is "7z" or "exe" && hideNames) c.EncryptHeaders = true;
        }
        string? current = null;
        c.FileCompressionStarted += (_, e) =>
        {
            if (ct.IsCancellationRequested) { e.Cancel = true; return; }
            current = e.FileName;
            progress?.Report(new Step(e.PercentDone / 100.0, current));
        };
        c.Compressing += (_, e) => progress?.Report(new Step(e.PercentDone / 100.0, current));
        return c;
    }

    /// <summary>The files to pack, by their name in the archive (folders keep their own name at the top); <paramref name="skip"/> leaves junk out.</summary>
    public static Dictionary<string, string> Gather(IReadOnlyList<string> sources, string intoFolder = "", IReadOnlyList<string>? skip = null)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prefix = intoFolder.Length > 0 ? intoFolder.TrimEnd('\\') + "\\" : "";
        void Add(string name, string path)
        {
            var key = prefix + name;
            if (map.ContainsKey(key)) key = Names.Unique(key, exists: map.ContainsKey);
            map[key] = path;
        }
        foreach (var s in sources)
        {
            var src = s.TrimEnd('\\');
            if (File.Exists(src)) { if (!Names.IsJunk(Path.GetFileName(src), skip)) Add(Path.GetFileName(src), src); }
            else if (Directory.Exists(src))
            {
                var root = Path.GetFileName(src);
                if (string.IsNullOrEmpty(root)) root = "Drive " + src[0];
                foreach (var f in Walk(src, skip))
                    Add(root + "\\" + Path.GetRelativePath(src, f), f);
            }
        }
        return map;
    }

    /// <summary>A folder's files, not going into junk folders.</summary>
    private static IEnumerable<string> Walk(string dir, IReadOnlyList<string>? skip)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            foreach (var f in Directory.EnumerateFiles(d, "*", options))
                if (!Names.IsJunk(Path.GetFileName(f), skip)) yield return f;
            foreach (var sub in Directory.EnumerateDirectories(d, "*", options))
                if (!Names.IsJunk(Path.GetFileName(sub), skip)) stack.Push(sub);
        }
    }

    /// <summary>True when the folder holds something the skip list leaves out.</summary>
    private static bool HasJunk(string dir, IReadOnlyList<string>? skip, bool setAside) =>
        (setAside || skip is { Count: > 0 }) && Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
            .Any(p => Names.IsJunk(Path.GetFileName(p), skip));

    /// <summary>Makes a new archive. A single folder keeps its empty folders; on cancel or failure nothing is left behind.</summary>
    public static void Create(CreateOptions o, IProgress<Step>? progress, CancellationToken ct)
    {
        using var old = new Aside(Outputs(o.Target), o.Sources);
        var sfx = o.Format == "exe";
        var target = sfx ? Hidden(Path.GetDirectoryName(o.Target)!, ".7z") : o.Target;
        var c = Compressor(o.Format, o.Level, o.Password, o.HideNames, o.ZipCrypto, progress, ct);
        if (o.VolumeSize > 0 && !sfx) c.VolumeSize = o.VolumeSize;
        try
        {
            progress?.Report(new Step(null, "Looking at the files…"));
            if (o.Sources.Count == 1 && Directory.Exists(o.Sources[0]) && Path.GetFileName(o.Sources[0].TrimEnd('\\')).Length > 0 && !HasJunk(o.Sources[0], o.Skip, old.Any))
                c.CompressDirectory(o.Sources[0].TrimEnd('\\'), target, o.Password ?? "");
            else
            {
                var files = Gather(o.Sources, "", o.Skip);
                if (files.Count == 0) throw new IOException("There are no files to pack (the folders are empty, or everything is on the skip list).");
                c.CompressFileDictionary(files, target, o.Password ?? "");
            }
            ct.ThrowIfCancellationRequested();
            if (sfx) MakeSfx(target, o.Target);
            old.Done();
        }
        catch
        {
            DeleteOutputs(o.Target);
            throw;
        }
        finally
        {
            if (sfx) try { File.Delete(target); } catch { }
        }
    }

    /// <summary>Packs what's inside a folder (not the folder itself) into an archive.</summary>
    private static void PackContents(string dir, string target, string format, int level, string? password, bool hideNames, bool zipCrypto, IProgress<Step>? progress, CancellationToken ct, long volumeSize = 0)
    {
        var entries = Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).ToList();
        if (entries.Count == 0) throw new InvalidOperationException(EmptyMessage);
        if (!entries.Any(File.Exists))
            throw new InvalidOperationException("Only empty folders would be left, and 7-Zip's engine can't pack just folders. Add a file to one of them, or delete them too.");
        var sfx = format == "exe";
        var output = sfx ? Hidden(Path.GetDirectoryName(target)!, ".7z") : target;
        try
        {
            var c = Compressor(format, level, password, hideNames, zipCrypto, progress, ct);
            c.PreserveDirectoryRoot = false;
            if (volumeSize > 0 && !sfx) c.VolumeSize = volumeSize;
            c.CompressDirectory(dir, output, password ?? "");
            ct.ThrowIfCancellationRequested();
            if (sfx) MakeSfx(output, target);
        }
        finally
        {
            if (sfx) try { File.Delete(output); } catch { }
        }
    }

    /// <summary>A self-extracting program: 7-Zip's extractor (7z.sfx) followed by the 7z archive.</summary>
    private static void MakeSfx(string sevenZip, string exe)
    {
        if (!File.Exists(Paths.SfxModule)) throw new FileNotFoundException("7-Zip's self-extractor (Native\\7z.sfx) is missing next to PackDeck.exe.");
        using var output = File.Create(exe);
        using (var module = File.OpenRead(Paths.SfxModule)) module.CopyTo(output);
        using var archive = File.OpenRead(sevenZip);
        archive.CopyTo(output);
    }

    /// <summary>The file to open of a new archive: its first part when it was split.</summary>
    public static string MainFile(string target) => !File.Exists(target) && File.Exists(target + ".001") ? target + ".001" : target;

    private static void DeleteOutputs(string target)
    {
        foreach (var part in Outputs(target).ToList()) try { File.Delete(part); } catch { }
    }

    /// <summary>
    /// The files a new archive replaces, kept under hidden names next to it until it is whole: <see cref="Done"/> deletes them,
    /// anything else (an error, Cancel) puts them back. Dispose it after the unfinished new files are gone.
    /// </summary>
    private sealed class Aside : IDisposable
    {
        private readonly List<(string From, string To)> _moved = [];

        public bool Any => _moved.Count > 0;

        public Aside(IEnumerable<string> files, IEnumerable<string> sources)
        {
            var list = files.ToList();
            if (list.FirstOrDefault(f => sources.Any(s => string.Equals(Path.GetFullPath(s), Path.GetFullPath(f), StringComparison.OrdinalIgnoreCase))) is { } self)
                throw new IOException($"\"{Path.GetFileName(self)}\" is one of the files being packed, so it can't be replaced by the new archive. Pick another name.");
            try
            {
                foreach (var f in list)
                {
                    var to = Hidden(Path.GetDirectoryName(f)!, ".old");
                    File.Move(f, to);
                    _moved.Add((f, to));
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Done()
        {
            foreach (var (_, to) in _moved)
                try { File.SetAttributes(to, FileAttributes.Normal); File.Delete(to); }
                catch (Exception e) { Log.Write(e, "Replaced " + to); }
            _moved.Clear();
        }

        public void Dispose()
        {
            foreach (var (from, to) in _moved)
                try { File.Move(to, from); }
                catch (Exception e) { Log.Write(e, "Put back " + from); }
            _moved.Clear();
        }
    }

    /// <summary>The archive and its parts when split ("x.7z", "x.7z.001", "x.7z.002"…).</summary>
    public static IEnumerable<string> Outputs(string target)
    {
        if (File.Exists(target)) yield return target;
        for (var i = 1; i < 100000; i++)
        {
            var part = target + "." + i.ToString("000");
            if (!File.Exists(part)) yield break;
            yield return part;
        }
    }

    /// <summary>
    /// Saves an archive in another format (rar → 7z, zip → 7z, 7z → self-extracting .exe…): unpacked into a hidden
    /// folder next to the new file and packed again. Unsafe names ("..\") are left out, as when extracting.
    /// </summary>
    public static void Convert(Archive a, CreateOptions o, IProgress<Step>? progress, CancellationToken ct)
    {
        using var old = new Aside(Outputs(o.Target), [a.Path, .. a.Volumes]);
        var work = Hidden(Path.GetDirectoryName(o.Target)!);
        try
        {
            var files = Path.Combine(work, "files");
            Extract(a, null, "", files, Existing.Replace, progress, ct);
            progress?.Report(new Step(null, "Packing again…"));
            PackContents(files, o.Target, o.Format, o.Level, o.Password, o.HideNames, o.ZipCrypto, progress, ct, o.VolumeSize);
            ct.ThrowIfCancellationRequested();
            old.Done();
        }
        catch
        {
            DeleteOutputs(o.Target);
            throw;
        }
        finally { Remove(work); }
    }

    // ---------- changing archives ----------

    public const string EmptyMessage = "That would leave the archive empty. To get rid of it, delete the archive file itself.";

    /// <summary>True when deleting these items would leave nothing in the archive.</summary>
    public static bool WouldEmpty(Archive a, IEnumerable<Entry> items)
    {
        var gone = a.Expand(items).Select(e => e.Index).ToHashSet();
        return a.Entries.All(e => gone.Contains(e.Index));
    }

    private static bool PlainZip(Archive a) => a.Format == "zip" && !a.AnyEncrypted;

    /// <summary>Adds files into a folder of an archive (same password and name-hiding). Names already there are replaced.</summary>
    public static void Add(Archive a, IReadOnlyList<string> sources, string intoFolder, int level, IProgress<Step>? progress, CancellationToken ct, IReadOnlyList<string>? skip = null)
    {
        var files = Gather(sources, intoFolder, skip);
        if (files.Count == 0) throw new IOException("There are no files to add (the folders are empty, or everything is on the skip list).");
        var replaced = a.Entries.Where(e => !e.IsFolder && files.ContainsKey(e.Path)).ToList();
        Change(a, level, progress, ct,
            fast: working =>
            {
                if (replaced.Count > 0)
                {
                    if (WouldEmpty(a, replaced)) File.Delete(working);   // every file is replaced: start afresh
                    else if (!DeleteIn(a, working, replaced)) return false;
                }
                var c = Compressor(a.Format, level, a.Password, a.NamesHidden, a.ZipCrypto, progress, ct);
                c.CompressionMode = File.Exists(working) ? CompressionMode.Append : CompressionMode.Create;
                c.CompressFileDictionary(files, working, a.Password ?? "");
                ct.ThrowIfCancellationRequested();
                return true;
            },
            slow: dir =>
            {
                foreach (var (name, path) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Names.SafeRelative(name) is not { } rel) continue;
                    var target = Path.Combine(dir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (Directory.Exists(target)) Directory.Delete(target, true);
                    File.Copy(path, target, overwrite: true);
                }
            });
    }

    /// <summary>Deletes files and folders from an archive.</summary>
    public static void Delete(Archive a, IReadOnlyCollection<Entry> items, IProgress<Step>? progress, CancellationToken ct)
    {
        var chosen = a.Expand(items);
        if (WouldEmpty(a, items)) throw new InvalidOperationException(EmptyMessage);
        Change(a, 5, progress, ct,
            fast: working => DeleteIn(a, working, chosen),
            slow: dir =>
            {
                foreach (var e in chosen.OrderByDescending(e => e.Path.Length))
                {
                    if (Names.SafeRelative(e.Path) is not { } rel) continue;
                    var p = Path.Combine(dir, rel);
                    if (File.Exists(p)) File.Delete(p);
                    else if (Directory.Exists(p)) Directory.Delete(p, true);
                }
                foreach (var f in items.Where(i => i.IsFolder))
                    if (Names.SafeRelative(f.Path) is { } rel && Directory.Exists(Path.Combine(dir, rel))) Directory.Delete(Path.Combine(dir, rel), true);
            });
    }

    /// <summary>Deletes entries inside a working copy of a zip or 7z; false when it can only be done by packing again (a locked zip).</summary>
    private static bool DeleteIn(Archive a, string working, IReadOnlyList<Entry> chosen)
    {
        if (chosen.Count == 0) return true;
        if (a.Format == "7z")
        {
            Modify7z(a, working, chosen.Where(e => e.Index >= 0).ToDictionary(e => e.Index, _ => (string)null!));
            return true;
        }
        if (!PlainZip(a)) return false;
        var names = chosen.Select(e => ZipName(e.Path)).ToHashSet(StringComparer.Ordinal);
        using var zip = ZipFile.Open(working, ZipArchiveMode.Update);
        foreach (var entry in zip.Entries.ToList())
            if (names.Contains(ZipName(entry.FullName))) entry.Delete();
        return true;
    }

    /// <summary>Deletes (new name null) or renames entries of a 7z in place, keeping its hidden names.</summary>
    private static void Modify7z(Archive a, string working, Dictionary<int, string> changes)
    {
        Init();
        new SevenZipCompressor { EncryptHeaders = a.NamesHidden }.ModifyArchive(working, changes, a.Password ?? "");
    }

    /// <summary>A path as a zip entry name, without the trailing "/" of a folder.</summary>
    private static string ZipName(string path) => path.Replace('\\', '/').TrimEnd('/');

    /// <summary>Renames a file or folder (a folder renames everything inside it).</summary>
    public static void Rename(Archive a, Entry item, string newName, IProgress<Step>? progress, CancellationToken ct)
    {
        if (!Names.ValidName(newName)) throw new InvalidOperationException("A name can't be empty or contain \\ / : * ? \" < > |.");
        var oldPath = item.Path;
        var newPath = item.Parent.Length > 0 ? item.Parent + "\\" + newName : newName;
        if (string.Equals(oldPath, newPath, StringComparison.Ordinal)) return;
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) && a.Has(newPath))
            throw new InvalidOperationException($"There's already something called \"{newName}\" there.");
        var affected = item.IsFolder ? a.Expand([item]) : [item];
        string Moved(string p) => newPath + p[oldPath.Length..];
        Change(a, 5, progress, ct,
            fast: working =>
            {
                if (a.Format == "7z")
                {
                    Modify7z(a, working, affected.Where(e => e.Index >= 0).ToDictionary(e => e.Index, e => Moved(e.Path)));
                    return true;
                }
                if (!PlainZip(a)) return false;
                var old = affected.Select(e => ZipName(e.Path)).ToHashSet(StringComparer.Ordinal);
                using var zip = ZipFile.Open(working, ZipArchiveMode.Update);
                foreach (var entry in zip.Entries.ToList())
                {
                    var name = ZipName(entry.FullName);
                    var isDir = entry.FullName.Replace('\\', '/').EndsWith('/');
                    if (!old.Contains(name)) continue;
                    var to = ZipName(Moved(name.Replace('/', '\\'))) + (isDir ? "/" : "");
                    var copy = zip.CreateEntry(to, System.IO.Compression.CompressionLevel.Optimal);
                    copy.LastWriteTime = entry.LastWriteTime;
                    if (!isDir)
                        using (var from = entry.Open())
                        using (var into = copy.Open())
                            from.CopyTo(into);
                    entry.Delete();
                }
                return true;
            },
            slow: dir =>
            {
                var from = Path.Combine(dir, Names.SafeRelative(oldPath) ?? throw new InvalidOperationException("That name can't be changed."));
                var to = Path.Combine(dir, Names.SafeRelative(newPath)!);
                if (Directory.Exists(from)) { if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) { Directory.Move(from, from + ".~"); from += ".~"; } Directory.Move(from, to); }
                else if (File.Exists(from)) File.Move(from, to, overwrite: string.Equals(from, to, StringComparison.OrdinalIgnoreCase));
            });
    }

    /// <summary>Makes an empty folder inside the archive.</summary>
    public static void NewFolder(Archive a, string path, IProgress<Step>? progress, CancellationToken ct)
    {
        if (a.Has(path)) throw new InvalidOperationException("There's already something with that name there.");
        Change(a, 5, progress, ct,
            fast: working =>
            {
                if (!PlainZip(a)) return false;
                using var zip = ZipFile.Open(working, ZipArchiveMode.Update);
                zip.CreateEntry(path.Replace('\\', '/') + "/");
                return true;
            },
            slow: dir => Directory.CreateDirectory(Path.Combine(dir, Names.SafeRelative(path) ?? throw new InvalidOperationException("That isn't a usable folder name."))));
    }

    /// <summary>
    /// The one way archives change: a hidden working copy next to the archive (split parts joined into one), changed in
    /// place by <paramref name="fast"/> when it's a zip or 7z and it can, else everything unpacked into a hidden folder,
    /// changed there by <paramref name="slow"/> and packed again in the same format (password, hidden names and zip lock
    /// kept). The result must open; only then does it replace the archive (compressed again for a .tar.gz, cut into the
    /// same part size for a split archive).
    /// </summary>
    private static void Change(Archive a, int level, IProgress<Step>? progress, CancellationToken ct, Func<string, bool>? fast, Action<string> slow)
    {
        if (a.WriteFormat is not { } format)
            throw new InvalidOperationException($"PackDeck can't change a .{a.Format} archive. Save it as .7z first.");
        var dir = Path.GetDirectoryName(a.Path)!;
        var working = Hidden(dir, ".tmp");
        var work = "";
        try
        {
            var done = false;
            if (fast is not null && a.Wrap is null && a.Format is "zip" or "7z")
            {
                progress?.Report(new Step(null, "Preparing…"));
                Join(a.Volumes, working);
                done = fast(working);
            }
            if (!done)
            {
                if (File.Exists(working)) File.Delete(working);
                work = Hidden(dir);
                var files = Path.Combine(work, "files");
                Extract(a, null, "", files, Existing.Replace, progress, ct);
                slow(files);
                progress?.Report(new Step(null, "Packing again…"));
                PackContents(files, working, format, level, a.Password, a.NamesHidden, a.ZipCrypto, progress, ct);
            }
            ct.ThrowIfCancellationRequested();
            progress?.Report(new Step(null, "Checking the result…"));
            using (var check = new Reader(working, a.Password)) _ = check.X.ArchiveFileData.Count;
            Finish(a, working, level);
        }
        finally
        {
            try { if (File.Exists(working)) File.Delete(working); } catch { }
            if (work.Length > 0) Remove(work);
        }
    }

    /// <summary>Puts a changed working copy in the archive's place: wrapped again (.tar.gz), cut into parts, or moved over it.</summary>
    private static void Finish(Archive a, string working, int level)
    {
        if (a.Wrap is { } wrap)
        {
            var box = Hidden(Path.GetDirectoryName(a.Path)!);
            try
            {
                // the tar inside gets its proper name ("logs.tar"), not the working copy's
                var tar = Path.Combine(box, Names.BaseName(a.Path) + ".tar");
                File.Move(working, tar);
                var outer = Path.Combine(box, "out");
                Compressor(wrap, level, null, false, false, null, CancellationToken.None).CompressFiles(outer, tar);
                Replace(outer, a.Path);
            }
            finally { Remove(box); }
            return;
        }
        if (a.Volumes.Count > 1)
        {
            var first = a.Volumes[0];
            var stem = first[..first.LastIndexOf('.')];   // "x.7z" from "x.7z.001"
            var size = Math.Max(64 * 1024, a.PartSize);
            var parts = new List<string>();
            using (var input = File.OpenRead(working))
            {
                var buffer = new byte[1 << 20];
                for (var n = 1; input.Position < input.Length; n++)
                {
                    var part = stem + "." + n.ToString("000") + ".new";
                    parts.Add(part);
                    using var output = File.Create(part);
                    long left = size;
                    int read;
                    while (left > 0 && (read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0)
                    {
                        output.Write(buffer, 0, read);
                        left -= read;
                    }
                }
            }
            var placed = new List<string>();
            using var old = new Aside(a.Volumes, []);
            try
            {
                foreach (var part in parts)
                {
                    File.Move(part, part[..^4]);
                    placed.Add(part[..^4]);
                }
                old.Done();
            }
            catch
            {
                foreach (var p in placed) try { File.Delete(p); } catch { }
                throw;
            }
            return;
        }
        Replace(working, a.Path);
    }

    private static void Replace(string from, string to)
    {
        if (File.Exists(to) && new FileInfo(to) is { IsReadOnly: true } old) old.IsReadOnly = false;
        File.SetAttributes(from, FileAttributes.Normal);
        File.Move(from, to, overwrite: true);
    }

    /// <summary>One file from the archive's parts (copied, or joined when split).</summary>
    private static void Join(IReadOnlyList<string> parts, string target)
    {
        using (var output = File.Create(target))
            foreach (var p in parts)
                using (var input = File.OpenRead(p))
                    input.CopyTo(output);
        File.SetAttributes(target, FileAttributes.Hidden);
    }

    /// <summary>A new hidden name next to the archive: a folder (".PackDeck-xxxxxxxx"), or a file name with <paramref name="ext"/>.</summary>
    private static string Hidden(string dir, string? ext = null)
    {
        var path = Path.Combine(dir, ".PackDeck-" + Guid.NewGuid().ToString("N")[..8] + (ext ?? ""));
        if (ext is null) Directory.CreateDirectory(path).Attributes |= FileAttributes.Hidden;
        return path;
    }

    /// <summary>A new folder name under %Temp%\\PackDeck, marked with this run's process id (cleared when PackDeck closes).</summary>
    private static string NewTempFolder() => Path.Combine(Paths.Temp, Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8]);

    private static void Remove(string dir)
    {
        for (var again = false; ; again = true)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                return;
            }
            catch (Exception e) when (!again && e is IOException or UnauthorizedAccessException)
            {
                // SevenZipSharp leaves the file it failed on open: let it be collected; read-only files don't go either
                GC.Collect();
                GC.WaitForPendingFinalizers();
                try
                {
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.IsReadOnly)) f.IsReadOnly = false;
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception e)
            {
                Log.Write(e, "Cleanup " + dir);
                return;
            }
        }
    }

    /// <summary>A stream that throws the bytes away and counts them (testing, password checks).</summary>
    private sealed class Counter(Action<long>? report = null) : Stream
    {
        private long _n;
        private long _last;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _n;
        public override long Position { get => _n; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            _n += count;
            if (report is not null && _n - _last > 1 << 20) { _last = _n; report(_n); }
        }
    }
}
