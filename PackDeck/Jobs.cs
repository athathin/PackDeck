using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PackDeck.Services;

namespace PackDeck;

/// <summary>Where "extract" puts the files.</summary>
internal enum Where { Here, OwnFolder, Choose }

/// <summary>
/// The jobs with their questions (password, files already there, options) and messages: used by the right-click commands
/// (no main window: the cards stand alone on the screen) and by the main window.
/// </summary>
internal static class Jobs
{
    /// <summary>Passwords that worked during this run: tried first on the next archive of a batch.</summary>
    private static readonly List<string> Known = [];

    private static void Remember(string password, bool save)
    {
        Known.Remove(password);
        Known.Insert(0, password);
        if (save) Vault.Add(password);
    }

    /// <summary>Passwords to try before asking: this run's, then the saved ones.</summary>
    private static List<string> Candidates() => Known.Concat(Vault.Load()).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The first part when given another part of a split archive.</summary>
    private static string First(string path) => Names.FirstPart(path) is var f && File.Exists(f) ? f : path;

    private static List<string> Archives(IEnumerable<string> paths) =>
        paths.Where(File.Exists).Select(First).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Opens an archive, asking for its password when its names are locked; null when it can't be opened (already said why).</summary>
    public static Archive? Open(Window? owner, string path)
    {
        path = First(path);
        var tries = new Queue<string>(Candidates());
        string? password = null;
        var asked = false;
        var save = false;
        while (true)
        {
            try
            {
                var pw = password;
                var archive = Work.Run(owner, "Opening " + Path.GetFileName(path), (_, _) => Engine.Open(path, pw), canCancel: false);
                if (pw is not null) Remember(pw, save);
                return archive;
            }
            catch (PasswordException e)
            {
                if (tries.Count > 0) { password = tries.Dequeue(); continue; }
                password = Dialog.Password(owner, Path.GetFileName(path), e.Wrong && asked, out save);
                asked = true;
                if (password is null) return null;
            }
            catch (Exception e) when (e is NotArchiveException or IOException or UnauthorizedAccessException)
            {
                Dialog.Tell(owner, "Can't open " + Path.GetFileName(path), e.Message);
                return null;
            }
        }
    }

    /// <summary>Makes sure the password for an archive's locked files is known; false when the user cancels.</summary>
    public static bool Unlock(Window? owner, Archive a)
    {
        if (!a.NeedsPassword) return true;
        var candidates = Candidates();
        if (candidates.Count > 0)
        {
            var found = Work.Run(owner, "Trying saved passwords…", (_, ct) =>
            {
                foreach (var c in candidates)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Engine.PasswordWorks(a, c)) return c;
                }
                return null;
            }, false);
            if (found is not null) { a.Password = found; Remember(found, false); return true; }
        }
        var wrong = false;
        while (true)
        {
            var pw = Dialog.Password(owner, a.Name, wrong, out var save);
            if (pw is null) return false;
            if (Work.Run(owner, "Checking the password…", (_, _) => Engine.PasswordWorks(a, pw), false))
            {
                a.Password = pw;
                Remember(pw, save);
                return true;
            }
            wrong = true;
        }
    }

    // ---------- extracting ----------

    /// <summary>Extracts whole archives (right-click Extract here / to own folder / Extract files…).</summary>
    public static void ExtractArchives(Window? owner, IReadOnlyList<string> paths, Where where)
    {
        var archives = Archives(paths);
        if (archives.Count == 0) return;
        ExtractChoice? choice = null;
        if (where == Where.Choose)
        {
            choice = ExtractWindow.Ask(owner, archives.Count == 1 ? Path.GetFileName(archives[0]) : Names.Count(archives.Count, "archive", "archives"),
                Path.GetDirectoryName(archives[0])!, archives.Count == 1 ? $"In a folder named \"{Names.BaseName(archives[0])}\"" : "Each in a folder named after it",
                ownFolder: true, whole: true);
            if (choice is null) return;
        }
        Existing? rule = choice?.Rule;
        var done = new List<string>();
        var recycled = new List<string>();
        foreach (var path in archives)
        {
            var a = Open(owner, path);
            if (a is null || !Unlock(owner, a)) continue;
            var parent = Path.GetDirectoryName(path)!;
            var dest = where switch
            {
                Where.Here => parent,
                Where.OwnFolder => OwnFolder(a, parent),
                _ => choice!.OwnFolder ? OwnFolder(a, choice.Folder) : choice.Folder
            };
            if (ExtractInto(owner, a, null, "", dest, ref rule) is not { } result) continue;
            done.Add(result.TopLevel.Count == 1 ? result.TopLevel[0] : dest);
            if (choice?.DeleteAfter == true && RecycleAfter(owner, a, result)) recycled.Add(a.Name);
        }
        var openAfter = choice?.OpenAfter ?? (where == Where.OwnFolder && Store.Current.OpenFolderAfterExtract);
        if (openAfter && done.Count == 1) ShowInExplorer(done[0]);
        else if (openAfter && done.Count > 1) OpenFolder(choice?.Folder ?? Path.GetDirectoryName(archives[0])!);
    }

    /// <summary>Moves an extracted archive (all its parts) to the Recycle Bin when every file came out; true when it did.</summary>
    public static bool RecycleAfter(Window? owner, Archive a, ExtractResult result)
    {
        if (result.Unsafe > 0 || result.Skipped > 0)
        {
            Dialog.Tell(owner, "The archive was kept", $"Not every file of {a.Name} was extracted ({(result.Skipped > 0 ? Names.Count(result.Skipped, "file was", "files were") + " skipped" : Names.Count(result.Unsafe, "file was", "files were") + " left out")}), so it wasn't moved to the Recycle Bin.");
            return false;
        }
        if (Native.Recycle(a.Volumes)) return true;
        Dialog.Tell(owner, "The archive was kept", $"Windows didn't move {a.Name} to the Recycle Bin (another program may be using it).");
        return false;
    }

    /// <summary>An archive's own folder: next to it under its name, or right there when everything in it is in one folder already.</summary>
    public static string OwnFolder(Archive a, string parent) =>
        a.TopItems == 1 ? parent : Path.Combine(parent, Names.BaseName(a.Path));

    /// <summary>
    /// Extracts (all, or the chosen items from inside <paramref name="prefix"/>) asking once what to do with files that are
    /// already there; null when cancelled or failed (already said why).
    /// </summary>
    public static ExtractResult? ExtractInto(Window? owner, Archive a, IReadOnlyCollection<Entry>? items, string prefix, string dest, ref Existing? rule)
    {
        if (!Unlock(owner, a)) return null;
        var use = Existing.Replace;
        var conflicts = Directory.Exists(dest) ? Engine.Conflicts(a, items, prefix, dest) : 0;
        if (conflicts > 0)
        {
            rule ??= Settings.RuleFor(Store.Current.Existing);
            if (rule is null)
            {
                var pick = Dialog.Choose(owner, "Some files are already there",
                    $"{Names.Count(conflicts, "file", "files")} from {a.Name} {(conflicts == 1 ? "is" : "are")} already in \"{Path.GetFileName(dest.TrimEnd('\\'))}\". What should PackDeck do?",
                    "Keep both", "Skip them", "Replace them");
                if (pick < 0) return null;
                rule = pick switch { 0 => Existing.KeepBoth, 1 => Existing.Skip, _ => Existing.Replace };
            }
            use = rule.Value;
        }
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var result = Work.Run(owner, "Extracting " + a.Name, (p, ct) => Engine.Extract(a, items, prefix, dest, use, p, ct));
                if (result.Unsafe > 0)
                    Dialog.Tell(owner, "Some files were left out",
                        $"{Names.Count(result.Unsafe, "file in this archive has a name", "files in this archive have names")} that would put {(result.Unsafe == 1 ? "it" : "them")} outside the folder you chose. PackDeck didn't extract {(result.Unsafe == 1 ? "it" : "them")}, to keep your other files safe.");
                return result;
            }
            catch (PasswordException) when (attempt < 3)
            {
                a.Password = null;
                Known.Clear();
                if (!Unlock(owner, a)) return null;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception e)
            {
                Log.Write(e, "Extract " + a.Path);
                if (Damaged(e) && Dialog.Offer(owner, "Couldn't extract " + a.Name,
                        "The archive is damaged: some of its data can't be read. PackDeck can still get out every file that's readable.", "Rescue the readable files"))
                    Rescue(owner, a);
                else if (!Damaged(e)) Dialog.Tell(owner, "Couldn't extract " + a.Name, Friendly(e));
                return null;
            }
        }
    }

    // ---------- testing and rescuing ----------

    public static void TestArchives(Window? owner, IReadOnlyList<string> paths)
    {
        var lines = new List<string>();
        var damaged = new List<Archive>();
        var tested = 0;
        foreach (var path in Archives(paths))
        {
            var a = Open(owner, path);
            if (a is null) continue;
            var r = Test(owner, a);
            if (r is null) continue;
            tested++;
            if (!r.Ok) damaged.Add(a);
            lines.Add(Describe(a, r));
        }
        if (tested == 0) return;
        if (damaged.Count == 0)
        {
            Dialog.Tell(owner, tested == 1 ? "The archive is OK" : "All archives are OK", string.Join("\n\n", lines));
            return;
        }
        if (Dialog.Offer(owner, "Problems found", string.Join("\n\n", lines) + "\n\nPackDeck can get every readable file out into a new folder next to " + (damaged.Count == 1 ? "it." : "each."),
                "Rescue the readable files"))
            foreach (var a in damaged) Rescue(owner, a);
    }

    /// <summary>Tests one archive (asks the password first); null when cancelled or it couldn't run (already said why).</summary>
    public static TestResult? Test(Window? owner, Archive a)
    {
        if (!Unlock(owner, a)) return null;
        try
        {
            return Work.Run(owner, "Testing " + a.Name, (p, ct) => Engine.Test(a, p, ct), canCancel: !a.Solid);
        }
        catch (OperationCanceledException) { return null; }
        catch (PasswordException)
        {
            Dialog.Tell(owner, "Wrong password", "The password doesn't open the files in " + a.Name + ".");
            return null;
        }
        catch (Exception e)
        {
            Log.Write(e, "Test " + a.Path);
            Dialog.Tell(owner, "Couldn't test " + a.Name, Friendly(e));
            return null;
        }
    }

    public static string Describe(Archive a, TestResult r)
    {
        if (r.Ok) return $"{a.Name}: all {Names.Count(r.Files, "file", "files")} read back without errors.";
        if (r.Whole) return $"{a.Name} is damaged: 7-Zip's check found errors. Files packed together in one block can only be checked as a whole, so it can't say which ones.";
        return $"{a.Name}: {Names.Count(r.Damaged.Count, "file is", "files are")} damaged:\n" + Bullets(r.Damaged);
    }

    /// <summary>Gets every readable file of a damaged archive into "Name (rescued)" next to it, then says what was saved and lost.</summary>
    public static void Rescue(Window? owner, Archive a)
    {
        if (!Unlock(owner, a)) return;
        var dest = Names.Unique(Path.Combine(Path.GetDirectoryName(a.Path)!, Names.BaseName(a.Path) + " (rescued)"), folder: true);
        try
        {
            var r = Work.Run(owner, "Rescuing files from " + a.Name, (p, ct) => Engine.Rescue(a, dest, p, ct));
            if (r.Saved == 0)
            {
                try { if (Directory.Exists(dest) && !Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest); } catch { }
                Dialog.Tell(owner, "Nothing could be saved", $"None of the files in {a.Name} could be read.");
                return;
            }
            var lost = r.Lost.Count == 0 ? "Nothing was lost." : $"{Names.Count(r.Lost.Count, "file", "files")} couldn't be read:\n" + Bullets(r.Lost);
            if (Dialog.Offer(owner, "Files rescued", $"{Names.Count(r.Saved, "file was", "files were")} saved into \"{Path.GetFileName(dest)}\".\n\n{lost}", "Show the folder"))
                OpenFolder(dest);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Write(e, "Rescue " + a.Path);
            Dialog.Tell(owner, "Couldn't rescue files from " + a.Name, Friendly(e));
        }
    }

    // ---------- packing and converting ----------

    /// <summary>Makes an archive of files and folders: asks the options, or quick (.zip / .7z next to them, default level). Returns its path.</summary>
    public static string? Pack(Window? owner, IReadOnlyList<string> sources, string? quickFormat, string? askFormat = null)
    {
        sources = sources.Where(s => File.Exists(s) || Directory.Exists(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (sources.Count == 0) return null;
        CreateOptions? o;
        if (quickFormat is not null)
        {
            var folder = Path.GetDirectoryName(sources[0].TrimEnd('\\')) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var target = Names.Unique(Path.Combine(folder, Names.ArchiveNameFor(sources) + "." + quickFormat));
            o = new CreateOptions(target, quickFormat, Store.Current.Level, null, false, 0, sources, Skip: Store.Current.SkipList);
        }
        else o = CreateWindow.Ask(owner, sources, askFormat);
        if (o is null) return null;
        try
        {
            Work.Run(owner, "Packing " + Path.GetFileName(o.Target), (p, ct) => Engine.Create(o, p, ct));
            return Engine.MainFile(o.Target);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception e)
        {
            Log.Write(e, "Create " + o.Target);
            Dialog.Tell(owner, "Couldn't make " + Path.GetFileName(o.Target), Friendly(e));
            return null;
        }
    }

    /// <summary>
    /// Saves archives in another format (asks the options once, for the first). Each new archive is opened once to check
    /// it; only then is the original moved to the Recycle Bin, if chosen. Returns the new archives.
    /// </summary>
    public static List<string> Convert(Window? owner, IReadOnlyList<string> paths, string? format = null, Archive? opened = null, Action<string>? open = null)
    {
        var made = new List<string>();
        var archives = Archives(paths);
        if (archives.Count == 0) return made;
        var first = opened ?? Open(owner, archives[0]);
        if (first is null || !Unlock(owner, first)) return made;
        if (CreateWindow.AskConvert(owner, first, archives.Count - 1, format) is not var (o, recycle)) return made;
        var folder = Path.GetDirectoryName(o.Target)!;
        var sameFolder = string.Equals(folder.TrimEnd('\\'), Path.GetDirectoryName(first.Path)!.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        var notes = new List<string>();
        foreach (var path in archives)
        {
            var a = string.Equals(path, first.Path, StringComparison.OrdinalIgnoreCase) ? first : Open(owner, path);
            if (a is null || !Unlock(owner, a)) continue;
            var target = a == first ? o.Target
                : Names.Unique(Path.Combine(sameFolder ? Path.GetDirectoryName(a.Path)! : folder, Names.BaseName(a.Path) + "." + o.Format));
            var options = o with { Target = target, Sources = [a.Path] };
            try
            {
                Work.Run(owner, $"Saving {a.Name} as .{o.Format}", (p, ct) =>
                {
                    Engine.Convert(a, options, p, ct);
                    p.Report(new Step(null, "Checking the new archive…"));
                    var check = Engine.Open(Engine.MainFile(target), options.Password);
                    if (check.FileCount != a.FileCount - a.Entries.Count(e => !e.IsFolder && Names.SafeRelative(e.Path) is null))
                        throw new IOException($"The new archive holds {check.FileCount} files instead of {a.FileCount}.");
                });
                var result = Engine.MainFile(target);
                made.Add(result);
                var size = Engine.Outputs(target).Sum(f => new FileInfo(f).Length);
                var line = $"{Path.GetFileName(result)}: {Names.Size(size)} (the {a.FormatText.ToLowerInvariant()} was {Names.Size(a.Packed)})";
                if (recycle) line += Native.Recycle(a.Volumes) ? ", original moved to the Recycle Bin" : ", original kept (Windows didn't move it)";
                notes.Add(line);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                Log.Write(e, "Convert " + a.Path);
                Dialog.Tell(owner, "Couldn't save " + a.Name, Friendly(e) + "\n\nThe original wasn't changed.");
            }
        }
        if (made.Count > 0 && Dialog.Offer(owner, made.Count == 1 ? "Saved" : "All saved", string.Join("\n", notes), open is not null && made.Count == 1 ? "Open it" : "Show in Explorer"))
        {
            if (open is not null && made.Count == 1) open(made[0]);
            else ShowInExplorer(made[0]);
        }
        return made;
    }

    /// <summary>
    /// Says why an archive can't be changed (only .rar and disk images/other read-only formats now) and offers to save it
    /// as .7z; returns the new archive's path when that was done.
    /// </summary>
    public static string? CantChange(Window? owner, Archive a, Action<string>? open = null)
    {
        var why = a.Format == "rar"
            ? "Only WinRAR may write .rar files: its makers don't allow other programs to. PackDeck can save a copy as .7z (free and open, usually as small), which can then be changed."
            : a.Sfx ? "A self-extracting archive is a program; PackDeck doesn't change it. It can save a copy as .7z, which can then be changed."
            : $"PackDeck can open .{a.Format} files but not write them. It can save a copy as .7z, which can then be changed.";
        if (!Dialog.Offer(owner, $"Can't change this .{(a.Sfx ? "exe" : a.Format)}", why, "Save as .7z…", "Cancel")) return null;
        return Convert(owner, [a.Path], "7z", a, open).FirstOrDefault();
    }

    /// <summary>Adds files into a folder of an open archive (asks before replacing ones with the same name).</summary>
    public static bool AddTo(Window owner, Archive a, IReadOnlyList<string> sources, string folder, bool ask = true)
    {
        if (!a.CanEdit) return false;
        if (!Unlock(owner, a)) return false;
        var skip = Store.Current.SkipList;
        var files = Engine.Gather(sources, folder, skip);
        var same = a.Entries.Count(e => !e.IsFolder && files.ContainsKey(e.Path));
        if (ask && same > 0 && Dialog.Choose(owner, "Replace files in the archive?",
                $"{Names.Count(same, "file with the same name is", "files with the same names are")} already in {a.Name}. Replace {(same == 1 ? "it" : "them")} with the new {(same == 1 ? "one" : "ones")}?",
                "Replace") < 0)
            return false;
        return Change(owner, a, "Adding to " + a.Name, "add to", (p, ct) => Engine.Add(a, sources, folder, Store.Current.Level, p, ct, skip));
    }

    /// <summary>Deletes items from an open archive, after asking.</summary>
    public static bool DeleteFrom(Window owner, Archive a, IReadOnlyCollection<Entry> items)
    {
        if (!a.CanEdit) return false;
        var what = items.Count == 1 ? $"\"{items.First().Name}\"" : Names.Count(items.Count, "item", "items");
        if (!Dialog.Confirm(owner, "Delete from the archive?", $"{what} will be removed from {a.Name}. This can't be undone.", "Delete")) return false;
        if (Engine.WouldEmpty(a, items)) { Dialog.Tell(owner, "Couldn't delete from " + a.Name, Engine.EmptyMessage); return false; }
        if (!Unlock(owner, a)) return false;
        return Change(owner, a, "Deleting from " + a.Name, "delete from", (p, ct) => Engine.Delete(a, items, p, ct));
    }

    /// <summary>Renames a file or folder inside an archive (asks the new name).</summary>
    /// <returns>The new path inside the archive, or null.</returns>
    public static string? Rename(Window owner, Archive a, Entry item)
    {
        if (!a.CanEdit) return null;
        var name = Dialog.Ask(owner, "Rename", $"A new name for \"{item.Name}\":", item.Name, "Rename");
        if (name is null || name == item.Name) return null;
        if (!Names.ValidName(name)) { Dialog.Tell(owner, "Can't use that name", BadName); return null; }
        if (!Unlock(owner, a)) return null;
        return Change(owner, a, "Renaming in " + a.Name, "rename in", (p, ct) => Engine.Rename(a, item, name, p, ct)) ? Join(item.Parent, name) : null;
    }

    /// <summary>Makes a new empty folder in a folder of the archive (asks its name); returns its path inside the archive.</summary>
    public static string? NewFolder(Window owner, Archive a, string inFolder)
    {
        if (!a.CanEdit) return null;
        var suggested = "New folder";
        for (var i = 2; a.Has(Join(inFolder, suggested)); i++) suggested = $"New folder ({i})";
        var name = Dialog.Ask(owner, "New folder", "The new folder's name:", suggested, "Create");
        if (name is null) return null;
        if (!Names.ValidName(name)) { Dialog.Tell(owner, "Can't use that name", BadName); return null; }
        var path = Join(inFolder, name);
        if (a.Has(path)) { Dialog.Tell(owner, "That name is taken", $"There's already something called \"{name}\" there."); return null; }
        if (!Unlock(owner, a)) return null;
        return Change(owner, a, "Making a folder in " + a.Name, "change", (p, ct) => Engine.NewFolder(a, path, p, ct)) ? path : null;
    }

    private const string BadName = "A name can't be empty, end with a dot or space, or contain \\ / : * ? \" < > |.";

    private static string Join(string folder, string name) => folder.Length > 0 ? folder + "\\" + name : name;

    /// <summary>Puts files changed in another program back into the archive (each into its own folder there).</summary>
    public static bool UpdateBack(Window owner, Archive a, IReadOnlyList<(string File, string Folder)> changed)
    {
        if (!a.CanEdit || !Unlock(owner, a)) return false;
        return Change(owner, a, "Updating " + a.Name, "update", (p, ct) =>
        {
            foreach (var group in changed.GroupBy(c => c.Folder, StringComparer.OrdinalIgnoreCase))
                Engine.Add(a, group.Select(c => c.File).ToList(), group.Key, Store.Current.Level, p, ct);
        });
    }

    /// <summary>Runs a change (a big one shows progress; cancelling leaves the archive as it was) and says when it failed.</summary>
    private static bool Change(Window owner, Archive a, string title, string verb, Action<IProgress<Step>, CancellationToken> job)
    {
        try
        {
            Work.Run(owner, title, (p, ct) => { job(p, ct); return true; });
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception e)
        {
            Log.Write(e, title + " " + a.Path);
            Dialog.Tell(owner, $"Couldn't {verb} {a.Name}", Friendly(e) + "\n\nThe archive wasn't changed.");
            return false;
        }
    }

    // ---------- checksums ----------

    /// <summary>SHA-256 / SHA-1 / MD5 of files on disk, with a box to compare against a published checksum.</summary>
    public static void HashFiles(Window? owner, IReadOnlyList<string> paths)
    {
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return;
        var lines = new List<(string Label, string Sha256, string Sha1, string Md5)>();
        try
        {
            foreach (var f in files)
            {
                var (sha256, sha1, md5) = Work.Run(owner, "Checking " + Path.GetFileName(f), (p, ct) => Engine.HashFile(f, p, ct));
                lines.Add((Path.GetFileName(f), sha256, sha1, md5));
            }
        }
        catch (OperationCanceledException) { if (lines.Count == 0) return; }
        catch (Exception e)
        {
            Log.Write(e, "Hash");
            Dialog.Tell(owner, "Couldn't read the file", Friendly(e));
            if (lines.Count == 0) return;
        }
        var text = string.Join("\n\n", lines.Select(l => $"{l.Label}\nSHA-256  {l.Sha256}\nSHA-1    {l.Sha1}\nMD5      {l.Md5}"));
        var known = lines.SelectMany(l => new[] { (l.Label, "SHA-256", l.Sha256), (l.Label, "SHA-1", l.Sha1), (l.Label, "MD5", l.Md5) }).ToList();
        Dialog.Tell(owner, files.Count == 1 ? "Checksum of " + lines[0].Label : "Checksums", "", HashCard(text, known), 700);
    }

    /// <summary>SHA-256 of files inside an archive.</summary>
    public static void HashInside(Window owner, Archive a, IReadOnlyCollection<Entry> items)
    {
        if (!Unlock(owner, a)) return;
        try
        {
            var list = Work.Run(owner, "Checking files in " + a.Name, (p, ct) => Engine.Checksums(a, items, p, ct));
            if (list.Count == 0) return;
            var text = string.Join("\n", list.Select(l => $"{l.Sha256}  {l.Path.Replace('\\', '/')}"));
            Dialog.Tell(owner, list.Count == 1 ? "Checksum of " + Path.GetFileName(list[0].Path) : $"Checksums of {list.Count} files", "SHA-256, in the same layout as sha256sum.",
                HashCard(text, list.Select(l => (Path.GetFileName(l.Path), "SHA-256", l.Sha256)).ToList()), 700);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Write(e, "Checksums " + a.Path);
            Dialog.Tell(owner, "Couldn't check the files", Friendly(e));
        }
    }

    private static StackPanel HashCard(string text, IReadOnlyList<(string File, string Kind, string Hash)> known)
    {
        var panel = new StackPanel();
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.NoWrap,
            MaxHeight = 300, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8)
        };
        Ui.AutomationName(box, "Checksums");
        panel.Children.Add(box);
        var copy = Ui.Button(G.Copy, "Copy", () => { try { Clipboard.SetText(text); } catch { } });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(copy);
        panel.Children.Add(Ui.Label("Compare with a published checksum", 14));
        var compare = new TextBox();
        Ui.AutomationName(compare, "Checksum to compare");
        panel.Children.Add(Ui.HintBox(compare, "Paste it here"));
        var verdict = new TextBlock { FontSize = 13, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(verdict);
        compare.TextChanged += (_, _) =>
        {
            var want = new string(compare.Text.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
            if (want.Length == 0) { verdict.Text = ""; return; }
            var hit = known.FirstOrDefault(k => k.Hash == want);
            if (hit.Hash is not null) { verdict.Text = $"✓ Matches the {hit.Kind} of {hit.File}. The file is exactly the one published."; verdict.Foreground = Ui.R("Good"); }
            else { verdict.Text = "✗ Doesn't match. The file is different from the published one (or the checksum is of another kind)."; verdict.Foreground = Ui.R("Danger"); }
        };
        return panel;
    }

    // ---------- small helpers ----------

    /// <summary>A bulleted list of names, the first ten and how many more.</summary>
    private static string Bullets(IReadOnlyList<string> names) =>
        string.Join("\n", names.Take(10).Select(n => "  • " + n)) + (names.Count > 10 ? $"\n  … and {names.Count - 10} more" : "");

    private static bool Damaged(Exception e) =>
        e.Message.Contains("Data error", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("corrupt", StringComparison.OrdinalIgnoreCase)
        || e.Message.Contains("CRC", StringComparison.Ordinal) || e.Message.Contains("unexpected end", StringComparison.OrdinalIgnoreCase);

    public static string Friendly(Exception e) => e switch
    {
        PasswordException p => p.Message,
        UnauthorizedAccessException => "Windows didn't allow it (the file or folder is protected or read-only).",
        IOException io when (io.HResult & 0xFFFF) is 0x70 or 0x27 => "The disk is full.",
        IOException io when (io.HResult & 0xFFFF) is 0x20 or 0x21 => "Another program is using the file. Close it and try again.",
        _ when Damaged(e) => "The archive is damaged: some of its data can't be read.",
        _ => e.Message.Split('\n')[0]
    };

    public static void OpenFolder(string folder)
    {
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Open folder " + folder); }
    }

    /// <summary>Opens Explorer on a file or folder's folder with it selected.</summary>
    public static void ShowInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path) && Path.GetDirectoryName(path) is null) { OpenFolder(path); return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception e) { Log.Write(e, "Show " + path); }
    }

    public static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e)
        {
            Log.Write(e, "Open " + path);
            ShowInExplorer(path);
        }
    }
}
