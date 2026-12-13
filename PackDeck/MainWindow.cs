using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PackDeck.Services;

namespace PackDeck;

/// <summary>
/// PackDeck's window: the toolbar on top, then either the home view (open / make, drop zone, recent archives) or the open
/// archive: a path bar, the file list, the preview on the right and a status line.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private Archive? _a;
    private readonly DockPanel _root = new();
    private readonly ContentControl _body = new();
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _search = new() { Width = 220, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _searchBox;

    public MainWindow(string? archive)
    {
        var s = Store.Current;
        Title = "PackDeck";
        Width = s.Width;
        Height = s.Height;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized) WindowState = WindowState.Maximized;
        Background = Ui.R("Bg");
        Foreground = Ui.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);
        AllowDrop = true;

        _searchBox = Ui.HintBox(_search, "Search in the archive");
        var bar = new DockPanel { Margin = new Thickness(10, 8, 12, 8) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_searchBox);
        right.Children.Add(Ui.IconButton(G.Settings, "Settings", OpenSettings, 16, "Settings"));
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(_tools);
        var top = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        DockPanel.SetDock(top, Dock.Top);
        _root.Children.Add(top);
        _root.Children.Add(_body);
        Content = _root;

        BuildList();
        Keys();
        Drop += OnDrop;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !_draggingOut ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        _search.TextChanged += (_, _) => { _searchSoon.Stop(); _searchSoon.Start(); };
        _searchSoon.Tick += (_, _) => { _searchSoon.Stop(); FillList(); };
        Closing += (_, e) => { if (!LetClose()) e.Cancel = true; };
        Closing += (_, e) => { if (!e.Cancel) Store.Update(x =>
        {
            x.Maximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { x.Width = Width; x.Height = Height; }
        }); };

        // an archive given at start opens once the window is up (its password card needs the window)
        ShowHome();
        if (archive is not null) Loaded += (_, _) => Load(archive);
    }

    private readonly System.Windows.Threading.DispatcherTimer _searchSoon = new() { Interval = TimeSpan.FromMilliseconds(200) };

    // ---------- toolbar ----------

    private void FillTools()
    {
        _tools.Children.Clear();
        _tools.Children.Add(Ui.ToolButton(G.Open, "Open", OpenDialog, "Open an archive (Ctrl+O)"));
        _tools.Children.Add(Ui.ToolButton(G.Archive, "New", PackDialog, "Make a new archive from files (Ctrl+N)"));
        _searchBox.Visibility = _a is null ? Visibility.Collapsed : Visibility.Visible;
        if (_a is null) return;
        _tools.Children.Add(new Border { Width = 1, Background = Ui.R("Line"), Margin = new Thickness(8, 6, 8, 6) });
        _tools.Children.Add(Ui.ToolButton(G.Add, "Add", AddDialog, _a.CanEdit
            ? "Add files or a new folder into this folder of the archive (or drop files on the window)"
            : $"A .{_a.Format} can't be changed: PackDeck offers to save it as .7z first"));
        _tools.Children.Add(Ui.ToolButton(G.Extract, "Extract to", ExtractDialog, "Extract the selected files, or everything (Ctrl+E)"));
        _tools.Children.Add(Ui.ToolButton(G.Folder, "Extract", ExtractAllHere, $"Extract everything next to the archive, in a folder named \"{Names.BaseName(_a.Path)}\""));
        _tools.Children.Add(Ui.ToolButton(G.Test, "Test", TestArchive, "Check that every file can be read back (Ctrl+T)"));
        _tools.Children.Add(Ui.ToolButton(G.Delete, "Delete", DeleteSelected, "Delete the selected files from the archive (Del)"));
        _tools.Children.Add(Ui.ToolButton(G.Info, "Info", ShowInfo, "About this archive (Ctrl+I)"));
        _tools.Children.Add(Ui.ToolButton(G.Preview, "Preview", TogglePreview, "Show or hide the preview (F3)"));
        _tools.Children.Add(Ui.ToolButton(G.More, "More", MoreMenu, "Save in another format, self-extracting .exe, rescue files, checksums"));
    }

    private void Keys()
    {
        void Key(Key key, ModifierKeys mods, Action run) => InputBindings.Add(new KeyBinding(new Command(run), key, mods));
        Key(System.Windows.Input.Key.O, ModifierKeys.Control, OpenDialog);
        Key(System.Windows.Input.Key.N, ModifierKeys.Control, PackDialog);
        Key(System.Windows.Input.Key.E, ModifierKeys.Control, () => { if (_a is not null) ExtractDialog(); });
        Key(System.Windows.Input.Key.T, ModifierKeys.Control, () => { if (_a is not null) TestArchive(); });
        Key(System.Windows.Input.Key.I, ModifierKeys.Control, () => { if (_a is not null) ShowInfo(); });
        Key(System.Windows.Input.Key.F, ModifierKeys.Control, () => { if (_a is null) return; _search.Focus(); _search.SelectAll(); });
        Key(System.Windows.Input.Key.F3, ModifierKeys.None, () => { if (_a is not null) TogglePreview(); });
        Key(System.Windows.Input.Key.F5, ModifierKeys.None, () => { if (_a is not null) Reload(); });
        Key(System.Windows.Input.Key.Left, ModifierKeys.Alt, GoBack);
        Key(System.Windows.Input.Key.Up, ModifierKeys.Alt, GoUp);
        Key(System.Windows.Input.Key.F2, ModifierKeys.None, () => { if (_a is not null) RenameSelected(); });
        Key(System.Windows.Input.Key.N, ModifierKeys.Control | ModifierKeys.Shift, () => { if (_a is not null) MakeFolder(); });
        Key(System.Windows.Input.Key.S, ModifierKeys.Control | ModifierKeys.Shift, () => { if (_a is not null) SaveAs(null); });
    }

    // ---------- home ----------

    private void ShowHome()
    {
        _a = null;
        Title = "PackDeck";
        FillTools();
        var column = new StackPanel { MaxWidth = 620, Margin = new Thickness(32, 40, 32, 32) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 52, Height = 52 });
        var words = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = "PackDeck", FontSize = 28, FontWeight = FontWeights.SemiBold });
        words.Children.Add(Ui.Muted("Open, make and extract archives: zip, 7z, rar, tar and more. Everything stays on this PC.", 13.5, new Thickness(0, 2, 0, 0)));
        head.Children.Add(words);
        column.Children.Add(head);

        var buttons = new WrapPanel { Margin = new Thickness(0, 26, 0, 0) };
        var open = Ui.Button(G.Open, "Open an archive", OpenDialog, "AccentButton", "Ctrl+O");
        open.Margin = new Thickness(0, 0, 10, 10);
        buttons.Children.Add(open);
        var packFiles = Ui.Button(G.Archive, "Pack files…", PackDialog, null, "Pick files to put in a new archive (Ctrl+N)");
        packFiles.Margin = new Thickness(0, 0, 10, 10);
        buttons.Children.Add(packFiles);
        var packFolder = Ui.Button(G.Folder, "Pack a folder…", PackFolderDialog, null, "Pick a folder to put in a new archive");
        packFolder.Margin = new Thickness(0, 0, 10, 10);
        buttons.Children.Add(packFolder);
        column.Children.Add(buttons);

        var drop = new Border
        {
            BorderBrush = Ui.R("Line"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 26, 20, 26),
            Margin = new Thickness(0, 10, 0, 0),
            Background = Ui.R("Panel")
        };
        var dropText = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        dropText.Children.Add(new TextBlock { Text = G.Extract, FontFamily = Ui.Icons, FontSize = 26, Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
        dropText.Children.Add(new TextBlock { Text = "Drop an archive here to open it", FontSize = 14, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        dropText.Children.Add(Ui.Muted("or files and folders to pack them into a new one", 12.5, new Thickness(0, 3, 0, 0)));
        ((TextBlock)dropText.Children[2]).HorizontalAlignment = HorizontalAlignment.Center;
        drop.Child = dropText;
        column.Children.Add(drop);

        var recent = Store.Current.Recent.Where(File.Exists).ToList();
        if (recent.Count > 0)
        {
            column.Children.Add(new TextBlock { Text = "Recent", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Muted"), Margin = new Thickness(2, 26, 0, 8) });
            foreach (var path in recent) column.Children.Add(RecentRow(path));
        }

        column.Children.Add(Ui.Muted(Shell.Installed || Paths.TestCopy
            ? "Tip: right-click any file or folder in Explorer for PackDeck's Extract and Add commands."
            : "Tip: turn on the right-click menu in Settings to extract and pack from File Explorer.", 12.5, new Thickness(2, 22, 0, 0)));
        _body.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = column };
    }

    private UIElement RecentRow(string path)
    {
        var row = new DockPanel();
        var remove = Ui.IconButton(G.Close, "Remove from recent: " + Path.GetFileName(path), () =>
        {
            Store.Update(s => s.Recent.RemoveAll(r => string.Equals(r, path, StringComparison.OrdinalIgnoreCase)));
            ShowHome();
        }, 11, "Remove from this list");
        remove.Width = 28;
        remove.Height = 28;
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);
        var icon = Ui.Glyph(G.Archive, 17, Ui.Hex("#FFB547"));
        icon.Width = 26;
        row.Children.Add(icon);
        var text = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path), FontSize = 11.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 6, 7), Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent };
        Ui.AutomationName(b, "Recent: " + Path.GetFileName(path));
        b.Click += (_, e) => { if (e.OriginalSource is not Button { } inner || inner == b) Load(path); };
        return b;
    }

    // ---------- opening ----------

    /// <summary>Opens an archive in this window; false when it couldn't be opened (already said why).</summary>
    public bool Load(string path, string folder = "")
    {
        var a = Jobs.Open(this, path);
        if (a is null) return false;
        Show(a, folder);
        Store.AddRecent(a.Path);
        return true;
    }

    private void Show(Archive a, string folder)
    {
        if (_a is null || !string.Equals(_a.Path, a.Path, StringComparison.OrdinalIgnoreCase)) StopWatching();
        _a = a;
        Title = a.Name + " - PackDeck";
        _search.Text = "";
        _history.Clear();
        FillTools();
        _body.Content = ArchiveView();
        Go(a.Folders.Contains(folder) ? folder : "", remember: false);
    }

    /// <summary>Reads the archive again (after adding or deleting), staying in the same folder.</summary>
    private void Reload()
    {
        if (_a is null) return;
        var path = _a.Path;
        var pw = _a.Password;
        var folder = _folder;
        try
        {
            var a = Work.Run(this, "Reading " + _a.Name, (_, _) => Engine.Open(path, pw), false);
            a.Password ??= pw;
            Show(a, folder);
        }
        catch (Exception e)
        {
            Log.Write(e, "Reload");
            if (!Load(path, folder)) ShowHome();
        }
    }

    private void OpenDialog()
    {
        var pick = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open an archive",
            Filter = "Archives|" + string.Join(";", Names.ArchiveExtensions.Select(e => "*" + e)) + ";*.part1.rar|All files|*.*",
            InitialDirectory = _a is not null ? Path.GetDirectoryName(_a.Path) : null
        };
        if (pick.ShowDialog(this) == true) Load(pick.FileName);
    }

    private void PackDialog()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Pick files to pack", Multiselect = true };
        if (pick.ShowDialog(this) != true) return;
        Pack(pick.FileNames);
    }

    private void PackFolderDialog()
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Pick folders to pack", Multiselect = true };
        if (pick.ShowDialog(this) != true) return;
        Pack(pick.FolderNames);
    }

    private void Pack(IReadOnlyList<string> sources)
    {
        if (Jobs.Pack(this, sources, null) is { } made && Dialog.Choose(this, "Archive made",
                $"\"{Path.GetFileName(made)}\" is ready in {Path.GetDirectoryName(made)}.", "Show in Explorer", "Open it") is var pick and >= 0)
        {
            if (pick == 0) Jobs.ShowInExplorer(made);
            else Load(made);
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } dropped) return;
        e.Handled = true;
        // let the drop finish before any card opens (Explorer waits for it)
        Dispatcher.BeginInvoke(() =>
        {
            Activate();
            if (_a is not null)
            {
                if (dropped.Length == 1 && File.Exists(dropped[0]) && Names.IsArchive(dropped[0])
                    && Dialog.Choose(this, "Open or add?", $"\"{Path.GetFileName(dropped[0])}\" is an archive. Open it, or add it into {_a.Name}?", "Add it", "Open it") is var how)
                {
                    if (how < 0) return;
                    if (how == 1) { Load(dropped[0]); return; }
                    if (EnsureEditable() && Jobs.AddTo(this, _a, dropped, _folder)) Reload();
                    return;
                }
                if (EnsureEditable())
                {
                    var into = _folder.Length > 0 ? $"the folder \"{_folder}\" of {_a.Name}" : _a.Name;
                    if (Dialog.Choose(this, "Add to the archive?", $"{(dropped.Length == 1 ? "\"" + Path.GetFileName(dropped[0].TrimEnd('\\')) + "\"" : Names.Count(dropped.Length, "item", "items"))} will be packed into {into}.", "Add") == 0
                        && Jobs.AddTo(this, _a, dropped, _folder))
                        Reload();
                    return;
                }
                return;
            }
            if (dropped.Length == 1 && File.Exists(dropped[0]) && Names.IsArchive(dropped[0])) Load(dropped[0]);
            else Pack(dropped);
        });
    }

    /// <summary>True when the open archive can be changed; otherwise says why and offers to save it as .7z (then opens that).</summary>
    private bool EnsureEditable()
    {
        if (_a is null) return false;
        if (_a.CanEdit) return true;
        Jobs.CantChange(this, _a, p => Load(p));
        return false;
    }

    private void OpenSettings()
    {
        SettingsWindow.ShowFor(this, () =>
        {
            if (_a is null) ShowHome();
            else ApplyPreview(Store.Current.ShowPreview);
        });
    }
}
