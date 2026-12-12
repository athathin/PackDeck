using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using PackDeck.Services;

namespace PackDeck;

/// <summary>The "More" menu (other formats, self-extracting .exe, rescue, checksums), rename / new folder, and putting files edited in other programs back.</summary>
internal sealed partial class MainWindow
{
    // ---------- More ----------

    private void MoreMenu()
    {
        if (_a is null) return;
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item("Save in another format…", () => SaveAs(null), G.SaveAs, "Ctrl+Shift+S"));
        menu.Items.Add(Ui.Item("Make a self-extracting .exe…", () => SaveAs("exe"), G.Program));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Rescue the readable files…", () => Jobs.Rescue(this, _a), G.Rescue));
        menu.Items.Add(new Separator());
        var chosen = Selected();
        menu.Items.Add(Ui.Item(chosen.Count > 0 ? "Checksums of the selected files" : "Checksums of every file", HashSelected, G.Hash));
        menu.Items.Add(Ui.Item("Checksum of the archive file", () => Jobs.HashFiles(this, _a.Volumes), G.Hash));
        OpenUnder(menu, "More");
    }

    /// <summary>Opens a menu under the toolbar button of that name.</summary>
    private void OpenUnder(ContextMenu menu, string button)
    {
        menu.Placement = PlacementMode.Bottom;
        menu.PlacementTarget = _tools.Children.OfType<Button>().FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetName(b) == button) ?? (UIElement)_tools;
        menu.IsOpen = true;
    }

    /// <summary>Saves the open archive in another format (or as a self-extracting .exe) and offers to open the new one.</summary>
    private void SaveAs(string? format)
    {
        if (_a is null) return;
        Jobs.Convert(this, [_a.Path], format, _a, format == "exe" ? null : p => Load(p));
    }

    private void HashSelected()
    {
        if (_a is null) return;
        var chosen = Selected();
        Jobs.HashInside(this, _a, chosen.Count > 0 ? chosen : _a.Children("").ToList());
    }

    private void RenameSelected()
    {
        var chosen = Selected();
        if (_a is null || chosen.Count != 1 || !EnsureEditable()) return;
        if (Jobs.Rename(this, _a, chosen[0]) is not { } renamed) return;
        Reload();
        // show it, selected, in its folder (also when it was found by searching)
        Go(Entry.ParentOf(renamed), remember: false, select: renamed);
    }

    private void MakeFolder()
    {
        if (_a is null || !EnsureEditable()) return;
        var inFolder = Prefix;
        if (Jobs.NewFolder(this, _a, inFolder) is not { } made) return;
        Reload();
        Go(inFolder, remember: false, select: made);
    }

    // ---------- files opened from the archive and changed in another program ----------

    /// <summary>A file opened from the archive: where it is on disk, its folder in the archive, and how it was last seen.</summary>
    private sealed class Watched(string file, string folder)
    {
        public string File { get; } = file;
        public string Folder { get; } = folder;
        public DateTime Seen { get; set; } = System.IO.File.GetLastWriteTimeUtc(file);
        public long Length { get; set; } = new FileInfo(file).Length;
        /// <summary>Changed, and the user said "Not now".</summary>
        public bool Pending { get; set; }
    }

    private readonly List<Watched> _watched = [];
    private DispatcherTimer? _watchTimer;
    private bool _asking;

    /// <summary>Starts watching a file opened from the archive, so an edited one can be put back.</summary>
    private void Watch(string file, string folder)
    {
        _watched.RemoveAll(w => string.Equals(w.File, file, StringComparison.OrdinalIgnoreCase));
        try { _watched.Add(new Watched(file, folder)); }
        catch (IOException) { return; }
        if (_watchTimer is null)
        {
            _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _watchTimer.Tick += (_, _) => CheckWatched();
        }
        _watchTimer.Start();
    }

    private void StopWatching()
    {
        _watched.Clear();
        _watchTimer?.Stop();
    }

    /// <summary>Changed files that were saved and are no longer being written (readable, same size twice).</summary>
    private List<Watched> Changed()
    {
        var list = new List<Watched>();
        foreach (var w in _watched)
        {
            try
            {
                if (!File.Exists(w.File)) continue;
                var info = new FileInfo(w.File);
                if (info.LastWriteTimeUtc == w.Seen && info.Length == w.Length) continue;
                using (new FileStream(w.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
                list.Add(w);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private void CheckWatched()
    {
        if (_asking || _a is null || !IsEnabled || OwnedWindows.Count > 0 || _watched.Count == 0) return;
        var changed = Changed().Where(w => !w.Pending).ToList();
        if (changed.Count == 0) return;
        _asking = true;
        try
        {
            foreach (var w in changed) Mark(w);
            var names = WhatChanged(changed);
            if (!IsActive) Activate();
            if (Dialog.Offer(this, "Update the archive?", $"{names} changed in another program. Put the new version{(changed.Count == 1 ? "" : "s")} into {_a.Name}?", "Update", "Not now"))
                PutBack(changed);
            else foreach (var w in changed) w.Pending = true;
        }
        finally { _asking = false; }
    }

    /// <summary>"\"notes.txt\" was" or "3 files were".</summary>
    private static string WhatChanged(List<Watched> files) =>
        files.Count == 1 ? $"\"{Path.GetFileName(files[0].File)}\" was" : Names.Count(files.Count, "file was", "files were");

    private static void Mark(Watched w)
    {
        try
        {
            var info = new FileInfo(w.File);
            w.Seen = info.LastWriteTimeUtc;
            w.Length = info.Length;
        }
        catch (IOException) { }
    }

    private void PutBack(List<Watched> changed)
    {
        if (_a is null) return;
        if (!_a.CanEdit)
        {
            // a .rar etc.: offer the .7z copy; the edited files stay in the temporary folder until PackDeck closes
            foreach (var w in changed) w.Pending = true;
            EnsureEditable();
            return;
        }
        if (Jobs.UpdateBack(this, _a, changed.Select(w => (w.File, w.Folder)).ToList()))
        {
            foreach (var w in changed) { w.Pending = false; Mark(w); }
            Reload();
        }
        else foreach (var w in changed) w.Pending = true;
    }

    /// <summary>Before the window closes: offers to put back files that were changed but not put back yet.</summary>
    private bool LetClose()
    {
        if (_a is null || _watched.Count == 0) return true;
        var waiting = _watched.Where(w => w.Pending).Concat(Changed()).Distinct().ToList();
        if (waiting.Count == 0) return true;
        var names = WhatChanged(waiting);
        var pick = Dialog.Choose(this, "Update the archive first?",
            $"{names} changed but not put back into {_a.Name}. The changes are lost if PackDeck closes without updating.", "Close without updating", "Update");
        if (pick < 0) return false;
        if (pick == 0) { StopWatching(); return true; }
        foreach (var w in waiting) Mark(w);
        if (_a.CanEdit && Jobs.UpdateBack(this, _a, waiting.Select(w => (w.File, w.Folder)).ToList())) { StopWatching(); return true; }
        if (!_a.CanEdit) EnsureEditable();
        return false;
    }
}
