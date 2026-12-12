using System.IO;
using System.Windows;
using System.Windows.Controls;
using PackDeck.Services;

namespace PackDeck;

/// <summary>
/// "Add to archive…" and "Save as another format…": the new archive's name and place, format (zip / 7z / tar /
/// self-extracting .exe), compression, password (AES-256; 7z can hide the names too; zip can use the weaker lock Windows
/// opens), splitting into parts, leaving junk out, and (converting) whether the original goes to the Recycle Bin.
/// </summary>
internal sealed class CreateWindow : Window
{
    private static readonly string[] Formats = ["zip", "7z", "tar", "exe"];
    internal static readonly string[] LevelNames = ["Store", "Fastest", "Fast", "Normal", "Maximum", "Ultra"];
    internal static readonly int[] LevelValues = [0, 1, 3, 5, 7, 9];
    private static readonly string[] SplitNames = ["Don't split", "100 MB", "700 MB", "1 GB", "4 GB", "Other size"];
    private static readonly long[] SplitValues = [0, 100L << 20, 700L << 20, 1L << 30, 4L << 30, -1];

    private CreateOptions? _result;
    private bool _recycle;

    /// <param name="convert">The archive being saved in another format (null = packing <paramref name="sources"/>).</param>
    /// <param name="more">Converting several archives: how many besides this one (same settings for all).</param>
    private CreateWindow(Window? owner, IReadOnlyList<string> sources, Archive? convert, int more, string? startFormat)
    {
        var s = Store.Current;
        var format = Math.Max(0, Array.IndexOf(Formats, startFormat ?? (convert is not null ? "7z" : s.Format)));
        var level = Math.Max(0, Array.IndexOf(LevelValues, s.Level));
        if (level == 0 && s.Level != 0) level = 3;
        var split = 0;
        var title = convert is null ? "Make an archive" : "Save in another format";

        var panel = new StackPanel { Width = 560 };
        panel.Children.Add(Ui.Heading(title));
        if (convert is null)
        {
            var what = Ui.Muted(Summary(sources, null), 13, new Thickness(0, 6, 0, 0));
            panel.Children.Add(what);
            // counting a big folder takes a moment: the line fills in when done
            Task.Run(() => Count(sources)).ContinueWith(t => { if (t.IsCompletedSuccessfully) what.Text = Summary(sources, t.Result); }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        else
        {
            var line = $"{convert.Name}  ·  {convert.FormatText}, {Names.Count(convert.FileCount, "file", "files")}, {Names.Size(convert.Size)}";
            if (more > 0) line += $"\nand {Names.Count(more, "more archive", "more archives")}, saved with the same settings next to {(more == 1 ? "it" : "them")} (or in the folder you pick below).";
            panel.Children.Add(Ui.Muted(line, 13, new Thickness(0, 6, 0, 0)));
            panel.Children.Add(Ui.Muted("The files are unpacked into a hidden folder and packed again. The original stays as it is unless you choose to remove it below.", 12.5, new Thickness(0, 4, 0, 0)));
        }

        panel.Children.Add(Ui.Label("Name and place", 16));
        var row = new DockPanel();
        var browse = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        var folder = Path.GetDirectoryName(sources[0].TrimEnd('\\')) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var stem = convert is null ? Names.ArchiveNameFor(sources) : Names.BaseName(convert.Path);
        var name = new TextBox { Text = Names.Unique(Path.Combine(folder, stem + "." + Formats[format])) };
        Ui.AutomationName(name, "Archive name");
        row.Children.Add(name);
        panel.Children.Add(row);
        browse.Click += (_, _) =>
        {
            var save = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the archive as",
                FileName = Path.GetFileName(name.Text),
                InitialDirectory = Path.GetDirectoryName(name.Text) is { } d && Directory.Exists(d) ? d : folder,
                Filter = Formats[format] switch { "7z" => "7z archive|*.7z", "tar" => "Tar archive|*.tar", "exe" => "Self-extracting archive|*.exe", _ => "Zip archive|*.zip" },
                OverwritePrompt = false
            };
            if (save.ShowDialog(this) == true) name.Text = save.FileName;
        };

        // format, which also changes the name's extension
        panel.Children.Add(Ui.Label("Format", 16));
        var levelRow = Ui.Choices("level", LevelNames, level, i => level = i, "Compression");
        var hide = Ui.Switch("Hide the file names too", convert?.NamesHidden == true, _ => { });
        var zipCrypto = Ui.Switch("Let Windows open it too (weaker lock)", convert?.ZipCrypto == true, _ => { });
        var formatNote = Ui.Muted("", 12.5, new Thickness(0, 2, 0, 0));
        var passwordPanel = new StackPanel();
        var splitPanel = new StackPanel();
        var splitOff = Ui.Muted("A self-extracting archive is one program, so it can't be split.", 12.5, new Thickness(0, 4, 0, 0));
        var password = new PasswordField();
        void FormatChanged()
        {
            var f = Formats[format];
            var ext = "." + f;
            var current = name.Text.Trim();
            var old = Formats.Select(x => "." + x).FirstOrDefault(e => current.EndsWith(e, StringComparison.OrdinalIgnoreCase));
            name.Text = old is not null ? current[..^old.Length] + ext : current + ext;
            levelRow.IsEnabled = f != "tar";
            passwordPanel.IsEnabled = f != "tar";
            hide.Visibility = f is "7z" or "exe" ? Visibility.Visible : Visibility.Collapsed;
            zipCrypto.Visibility = f == "zip" && password.Value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            splitPanel.IsEnabled = f != "exe";
            splitOff.Visibility = f == "exe" ? Visibility.Visible : Visibility.Collapsed;
            formatNote.Text = f switch
            {
                "zip" => "Opens anywhere. Locked zips use AES-256, which Windows' own zip view can't open (PackDeck, 7-Zip and WinRAR can) — unless you choose the weaker lock below.",
                "7z" => "Smaller than zip, free and open. Needs PackDeck, 7-Zip or WinRAR to open.",
                "exe" => "A 7z archive that unpacks itself: double-click it on any Windows PC, no archive tool needed. (Some email services block .exe attachments.)",
                _ => "Puts files together without compressing them (common on Linux and Mac)."
            };
        }
        panel.Children.Add(Ui.Choices("format", ["Zip", "7z", "Tar", "Self-extracting .exe"], format, i => { format = i; FormatChanged(); }, "Format"));
        panel.Children.Add(formatNote);

        panel.Children.Add(Ui.Label("Compression", 14));
        panel.Children.Add(levelRow);

        // password
        passwordPanel.Children.Add(Ui.Label("Password (leave empty for none)", 14));
        passwordPanel.Children.Add(password.Element);
        var again = new PasswordBox { Margin = new Thickness(0, 8, 0, 0) };
        Ui.AutomationName(again, "Type the password again");
        var againPanel = new StackPanel();
        againPanel.Children.Add(Ui.Label("Type it again", 10));
        againPanel.Children.Add(again);
        againPanel.Visibility = Visibility.Collapsed;
        passwordPanel.Children.Insert(2, againPanel);
        hide.Margin = new Thickness(0, 8, 0, 0);
        hide.ToolTip = "Without the password, nobody can even see which files are inside.";
        passwordPanel.Children.Add(hide);
        zipCrypto.Margin = new Thickness(0, 8, 0, 0);
        zipCrypto.ToolTip = "The old zip lock (ZipCrypto) that Windows' own zip view understands. It can be broken with free tools in minutes: use it only to keep casual eyes out.";
        passwordPanel.Children.Add(zipCrypto);
        var keepNote = Ui.Muted("Keep the password somewhere safe: without it, nobody (PackDeck included) can open the files.", 12.5, new Thickness(0, 6, 0, 0));
        keepNote.Visibility = Visibility.Collapsed;
        passwordPanel.Children.Add(keepNote);
        var prefilled = convert?.Password;
        void PasswordChanged()
        {
            var has = password.Value.Length > 0;
            againPanel.Visibility = has && !password.Shown && password.Value != prefilled ? Visibility.Visible : Visibility.Collapsed;
            keepNote.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            hide.IsEnabled = has;
            zipCrypto.Visibility = Formats[format] == "zip" && has ? Visibility.Visible : Visibility.Collapsed;
        }
        password.Changed += PasswordChanged;
        password.ShownChanged += PasswordChanged;
        if (prefilled is not null)
        {
            password.Value = prefilled;
            passwordPanel.Children.Insert(1, Ui.Muted("The original's password is filled in. Clear it to save the new archive without one.", 12.5, new Thickness(0, 0, 0, 6)));
        }
        panel.Children.Add(passwordPanel);
        PasswordChanged();

        // splitting
        splitPanel.Children.Add(Ui.Label("Split into parts", 14));
        var custom = new TextBox { Width = 120, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
        var customBox = Ui.HintBox(custom, "e.g. 250 MB");
        customBox.Visibility = Visibility.Collapsed;
        Ui.AutomationName(custom, "Part size");
        var splitNote = Ui.Muted("Parts are named .001, .002…; open the first one to get everything back.", 12.5);
        splitNote.Visibility = Visibility.Collapsed;
        splitPanel.Children.Add(Ui.Choices("split", SplitNames, 0, i =>
        {
            split = i;
            customBox.Visibility = SplitValues[i] < 0 ? Visibility.Visible : Visibility.Collapsed;
            splitNote.Visibility = i > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (SplitValues[i] < 0) custom.Focus();
        }, "Split into parts"));
        var customRow = new StackPanel { Orientation = Orientation.Horizontal };
        customRow.Children.Add(customBox);
        splitPanel.Children.Add(customRow);
        splitPanel.Children.Add(splitNote);
        panel.Children.Add(splitPanel);
        panel.Children.Add(splitOff);

        // leaving junk out (packing folders) / removing the original (converting)
        CheckBox? junk = null, recycle = null;
        if (convert is null && sources.Any(Directory.Exists))
        {
            panel.Children.Add(Ui.Label("Extras", 14));
            var list = s.Skip ?? [.. Names.DefaultSkip];
            junk = Ui.Switch("Leave out junk files and folders", s.SkipJunk && list.Count > 0, _ => { });
            junk.ToolTip = "Left out: " + string.Join(", ", list) + "\n(Change the list in Settings.)";
            panel.Children.Add(junk);
            panel.Children.Add(Ui.Muted(string.Join(", ", list.Take(6)) + (list.Count > 6 ? "…" : ""), 12, new Thickness(46, 0, 0, 0)));
        }
        if (convert is not null)
        {
            panel.Children.Add(Ui.Label("Afterwards", 14));
            recycle = Ui.Switch(more > 0 ? "Move the originals to the Recycle Bin" : "Move the original to the Recycle Bin", false, _ => { });
            recycle.ToolTip = "Only after the new archive was made and opened without errors.";
            panel.Children.Add(recycle);
        }

        var error = Ui.Muted("", 12.5, new Thickness(0, 10, 0, 0));
        error.Foreground = Ui.R("Danger");
        error.Visibility = Visibility.Collapsed;
        panel.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = convert is null ? "Create" : "Save", IsDefault = true, MinWidth = 96, Style = Ui.S("AccentButton") };
        Ui.AutomationName(ok, convert is null ? "Create" : "Save");
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        void Fail(string text) { error.Text = text; error.Visibility = Visibility.Visible; }
        ok.Click += (_, _) =>
        {
            var f = Formats[format];
            var target = name.Text.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(target) || Path.GetFileName(target).Length == 0) { Fail("Type the archive's full path (like C:\\Users\\you\\Desktop\\Photos.zip), or pick a place with Browse."); return; }
            if (!target.EndsWith("." + f, StringComparison.OrdinalIgnoreCase)) target += "." + f;
            var dir = Path.GetDirectoryName(target)!;
            if (!Directory.Exists(dir)) { Fail("The folder \"" + dir + "\" doesn't exist."); return; }
            if (convert is not null && convert.Volumes.Any(v => string.Equals(v, target, StringComparison.OrdinalIgnoreCase)))
            { Fail("Pick another name: the new archive can't replace the one it's made from."); return; }
            var pw = f == "tar" ? "" : password.Value;
            if (pw.Length > 0 && !password.Shown && pw != prefilled && again.Password != pw) { Fail("The two passwords aren't the same."); return; }
            long volume = f == "exe" ? 0 : SplitValues[split];
            if (volume < 0)
            {
                if (Names.ParseSize(custom.Text) is not { } size) { Fail("Type the part size, like 250 MB or 2 GB."); return; }
                volume = size;
            }
            if (Engine.Outputs(target).Any())
            {
                if (!Dialog.Confirm(this, "Replace the archive?", $"\"{Path.GetFileName(target)}\" is already there. Replace it with the new one?", "Replace")) return;
            }
            var skip = junk?.IsChecked == true ? (IReadOnlyList<string>)(s.Skip ?? [.. Names.DefaultSkip]) : null;
            Store.Update(x =>
            {
                if (convert is null) { x.Format = f; if (junk is not null) x.SkipJunk = junk.IsChecked == true; }
                x.Level = LevelValues[level];
            });
            _result = new CreateOptions(target, f, LevelValues[level], pw.Length > 0 ? pw : null, pw.Length > 0 && f is "7z" or "exe" && hide.IsChecked == true,
                volume, sources, ZipCrypto: pw.Length > 0 && f == "zip" && zipCrypto.IsChecked == true, Skip: skip);
            _recycle = recycle?.IsChecked == true;
            DialogResult = true;
        };
        FormatChanged();
        Dialog.Card(this, owner, title, panel);
        Loaded += (_, _) => { name.Focus(); name.Select(name.Text.Length - Path.GetFileName(name.Text).Length, Path.GetFileNameWithoutExtension(name.Text).Length); };
    }

    private static string Summary(IReadOnlyList<string> sources, (int Files, long Bytes)? count)
    {
        var names = sources.Take(3).Select(p => Path.GetFileName(p.TrimEnd('\\'))).Where(n => n.Length > 0);
        var list = string.Join(", ", names) + (sources.Count > 3 ? $" and {sources.Count - 3} more" : "");
        return list + (count is { } c ? $"  ·  {Names.Count(c.Files, "file", "files")}, {Names.Size(c.Bytes)}" : "  ·  counting…");
    }

    private static (int, long) Count(IReadOnlyList<string> sources)
    {
        var files = 0;
        long bytes = 0;
        foreach (var s in sources)
        {
            if (File.Exists(s)) { files++; bytes += new FileInfo(s).Length; }
            else if (Directory.Exists(s))
                foreach (var f in new DirectoryInfo(s).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                { files++; bytes += f.Length; }
        }
        return (files, bytes);
    }

    /// <summary>Asks how to pack the files; null when cancelled.</summary>
    public static CreateOptions? Ask(Window? owner, IReadOnlyList<string> sources, string? format = null)
    {
        var w = new CreateWindow(owner, sources, null, 0, format);
        return w.ShowDialog() == true ? w._result : null;
    }

    /// <summary>Asks how to save an archive in another format (Sources = the archive's path); null when cancelled.</summary>
    public static (CreateOptions Options, bool Recycle)? AskConvert(Window? owner, Archive a, int more, string? format = null)
    {
        var w = new CreateWindow(owner, [a.Path], a, more, format);
        return w.ShowDialog() == true && w._result is { } r ? (r, w._recycle) : null;
    }
}
