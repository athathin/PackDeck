using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PackDeck.Services;

namespace PackDeck;

/// <summary>One line of the file list.</summary>
internal sealed class Row(Entry e, long folderSize)
{
    public Entry E { get; } = e;
    public string Name => E.Name;
    public string Glyph => Ui.FileGlyph(E.Name, E.IsFolder);
    private static readonly Brush FolderBrush = Ui.Hex("#FFC94D"), ArchiveBrush = Ui.Hex("#FFB547"), ImageBrush = Ui.Hex("#6FB7FF"), FileBrush = Ui.Hex("#9A9DB0");
    /// <summary>"3 Dec 2026  14:05" (or "2:05 PM" where the clock is 12-hour).</summary>
    private static readonly string DateFormat = "d MMM yyyy  " + (CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h:mm tt");

    public Brush GlyphBrush => E.IsFolder ? FolderBrush : Names.IsArchive(E.Name) ? ArchiveBrush : Names.IsImage(E.Name) ? ImageBrush : FileBrush;
    public long SortSize => E.IsFolder ? folderSize : E.Size;
    public string SizeText => E.IsFolder ? (folderSize > 0 ? Names.Size(folderSize) : "") : Names.Size(E.Size);
    public string ModifiedText => E.Modified == default ? "" : E.Modified.ToString(DateFormat, CultureInfo.CurrentCulture);
    public string Type => Names.Kind(E.Name, E.IsFolder);
    public string InFolder => E.Parent;
    public Visibility LockVisibility => E.Encrypted ? Visibility.Visible : Visibility.Collapsed;
    public override string ToString() => E.Name;
}

internal sealed partial class MainWindow
{
    private readonly ListView _list = new();
    private readonly GridView _grid = new();
    private GridViewColumn _folderColumn = null!;
    private readonly StackPanel _crumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { FontSize = 12, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _selection = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Stack<string> _history = new();
    private string _folder = "";
    private Point _dragStart;
    private bool _dragArmed;
    private bool _draggingOut;
    private Dictionary<string, long>? _folderSizes;

    private void BuildList()
    {
        _list.View = _grid;
        _list.Margin = new Thickness(0, 4, 0, 4);
        Ui.AutomationName(_list, "Files");
        _grid.Columns.Add(Column("Name", null, 380, NameCell()));
        _grid.Columns.Add(Column("Size", "SizeText", 100));
        _grid.Columns.Add(Column("Modified", "ModifiedText", 160));
        _grid.Columns.Add(Column("Type", "Type", 150));
        _folderColumn = Column("Folder", "InFolder", 220);
        _list.SizeChanged += (_, _) => FitName();
        _list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(HeaderClicked));
        _list.MouseDoubleClick += (_, e) => { if (RowUnder(e.OriginalSource) is not null) OpenSelected(); };
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
            else if (e.Key == Key.Back) { GoUp(); e.Handled = true; }
            else if (e.Key == Key.Delete && _a is not null) { DeleteSelected(); e.Handled = true; }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopySelected(); e.Handled = true; }
        };
        _list.SelectionChanged += (_, _) => { UpdateSelection(); PreviewSoon(); };
        _list.ContextMenuOpening += (_, e) =>
        {
            if (_a is null) { e.Handled = true; return; }
            _list.ContextMenu = RowMenu();
        };
        _list.ContextMenu = new ContextMenu();
        _list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragStart = e.GetPosition(_list);
            _dragArmed = RowUnder(e.OriginalSource) is not null;
        };
        _list.PreviewMouseLeftButtonUp += (_, _) => _dragArmed = false;
        _list.PreviewMouseMove += (_, e) =>
        {
            if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(_list) - _dragStart;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance * 2 && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
            _dragArmed = false;
            DragOut();
        };
        BuildPreview();
    }

    private static GridViewColumn Column(string header, string? binding, double width, DataTemplate? cell = null)
    {
        var c = new GridViewColumn { Header = new GridViewColumnHeader { Content = header, Tag = header }, Width = width };
        if (cell is not null) c.CellTemplate = cell;
        else c.DisplayMemberBinding = new Binding(binding);
        return c;
    }

    private static DataTemplate NameCell()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetBinding(TextBlock.TextProperty, new Binding("Glyph"));
        glyph.SetBinding(TextBlock.ForegroundProperty, new Binding("GlyphBrush"));
        glyph.SetValue(TextBlock.FontFamilyProperty, Ui.Icons);
        glyph.SetValue(TextBlock.FontSizeProperty, 15.0);
        glyph.SetValue(FrameworkElement.WidthProperty, 20.0);
        glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(glyph);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        name.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        name.SetValue(TextBlock.FontSizeProperty, 13.5);
        name.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        panel.AppendChild(name);
        var locked = new FrameworkElementFactory(typeof(TextBlock));
        locked.SetValue(TextBlock.TextProperty, G.Lock);
        locked.SetValue(TextBlock.FontFamilyProperty, Ui.Icons);
        locked.SetValue(TextBlock.FontSizeProperty, 11.0);
        locked.SetValue(TextBlock.ForegroundProperty, Ui.Hex("#9A9DB0"));
        locked.SetValue(FrameworkElement.MarginProperty, new Thickness(7, 1, 0, 0));
        locked.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        locked.SetValue(FrameworkElement.ToolTipProperty, "Locked with a password");
        locked.SetBinding(UIElement.VisibilityProperty, new Binding("LockVisibility"));
        panel.AppendChild(locked);
        return new DataTemplate { VisualTree = panel };
    }

    private UIElement? _archiveView;

    /// <summary>The open archive's view: path bar, list + preview, status line (made once, filled for each archive).</summary>
    private UIElement ArchiveView()
    {
        _folderSizes = null;
        UpdateStatus();
        return _archiveView ??= MakeArchiveView();
    }

    private UIElement MakeArchiveView()
    {
        var dock = new DockPanel();
        var path = new DockPanel { Margin = new Thickness(12, 8, 16, 4) };
        _count.Foreground = Ui.R("Muted");
        DockPanel.SetDock(_count, Dock.Right);
        path.Children.Add(_count);
        var back = Ui.IconButton(G.Back, "Back", GoBack, 13, "Back (Alt+Left)");
        var up = Ui.IconButton(G.Up, "Up", GoUp, 13, "Up one folder (Backspace)");
        path.Children.Add(back);
        path.Children.Add(up);
        path.Children.Add(new ScrollViewer { Content = _crumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(6, 0, 12, 0) });
        DockPanel.SetDock(path, Dock.Top);
        dock.Children.Add(path);

        var status = new DockPanel { Margin = new Thickness(16, 7, 16, 8) };
        _selection.Foreground = Ui.R("Muted");
        DockPanel.SetDock(_selection, Dock.Right);
        status.Children.Add(_selection);
        _status.Foreground = Ui.R("Muted");
        status.Children.Add(_status);
        var statusBorder = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = status };
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        dock.Children.Add(statusBorder);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Store.Current.ShowPreview ? 330 : 0), MinWidth = 0 });
        Detach(_list);
        body.Children.Add(_list);
        var splitter = new GridSplitter { Width = 5, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);
        Detach(_previewHost);
        Grid.SetColumn(_previewHost, 2);
        body.Children.Add(_previewHost);
        _previewColumn = body.ColumnDefinitions[2];
        splitter.Visibility = Store.Current.ShowPreview ? Visibility.Visible : Visibility.Collapsed;
        _splitter = splitter;
        dock.Children.Add(body);
        return dock;
    }

    private ColumnDefinition? _previewColumn;
    private GridSplitter? _splitter;

    private static void Detach(FrameworkElement e)
    {
        if (e.Parent is Panel p) p.Children.Remove(e);
    }

    // ---------- moving around ----------

    private void Go(string folder, bool remember = true, string? select = null)
    {
        if (_a is null) return;
        if (remember && !string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) _history.Push(_folder);
        _folder = folder;
        if (_search.Text.Length > 0) ClearSearch();
        FillList();
        FillCrumbs();
        if (select is not null && _list.ItemsSource is IEnumerable<Row> rows && rows.FirstOrDefault(r => string.Equals(r.E.Path, select, StringComparison.OrdinalIgnoreCase)) is { } row)
        {
            _list.SelectedItem = row;
            _list.ScrollIntoView(row);
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_list.SelectedItem is null && _list.Items.Count > 0) _list.SelectedIndex = 0;
            if (_list.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, _list.SelectedIndex)) is ListViewItem item) item.Focus();
            else _list.Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void GoUp()
    {
        if (_a is null) return;
        if (_search.Text.Length > 0)
        {
            // while searching, Up (Backspace) first goes back to the folder
            ClearSearch();
            FillList();
            return;
        }
        if (_folder.Length == 0) return;
        var from = _folder;
        Go(Entry.ParentOf(from), select: from);
    }

    private void ClearSearch()
    {
        _search.Text = "";
        _searchSoon.Stop();
    }

    private void GoBack()
    {
        if (_a is null || _history.Count == 0) return;
        var from = _folder;
        Go(_history.Pop(), remember: false, select: from);
    }

    private void FillCrumbs()
    {
        _crumbs.Children.Clear();
        if (_a is null) return;
        void Crumb(string label, string folder, bool archive)
        {
            var content = archive ? Ui.IconText(G.Archive, label, null, 13) : (UIElement)new TextBlock { Text = label, FontSize = 13 };
            var b = new Button { Content = content, Padding = new Thickness(8, 4, 8, 4), Background = Brushes.Transparent, FontWeight = folder == _folder ? FontWeights.SemiBold : FontWeights.Normal };
            Ui.AutomationName(b, "Go to " + label);
            b.Click += (_, _) => Go(folder);
            _crumbs.Children.Add(b);
        }
        Crumb(_a.Name, "", true);
        if (_folder.Length == 0) return;
        var parts = _folder.Split('\\');
        for (var i = 0; i < parts.Length; i++)
        {
            _crumbs.Children.Add(Ui.Glyph(G.Chevron, 9));
            Crumb(parts[i], string.Join('\\', parts[..(i + 1)]), false);
        }
    }

    // ---------- the list ----------

    private string _sort = Store.Current.Sort;
    private bool _sortDown = Store.Current.SortDown;

    private Dictionary<string, long> FolderSizes()
    {
        if (_folderSizes is not null) return _folderSizes;
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _a!.Entries)
        {
            if (e.IsFolder) continue;
            for (var i = e.Path.LastIndexOf('\\'); i > 0; i = e.Path.LastIndexOf('\\', i - 1))
            {
                var f = e.Path[..i];
                sizes[f] = sizes.GetValueOrDefault(f) + e.Size;
            }
        }
        return _folderSizes = sizes;
    }

    private void FillList()
    {
        if (_a is null) return;
        var q = _search.Text.Trim();
        var searching = q.Length > 0;
        var items = searching ? _a.Items().Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) : _a.Children(_folder);
        var sizes = FolderSizes();
        var rows = items.Select(e => new Row(e, e.IsFolder ? sizes.GetValueOrDefault(e.Path) : 0)).ToList();
        IOrderedEnumerable<Row> sorted = rows.OrderBy(r => r.E.IsFolder ? 0 : 1);
        sorted = _sort switch
        {
            "Size" => _sortDown ? sorted.ThenByDescending(r => r.SortSize) : sorted.ThenBy(r => r.SortSize),
            "Modified" => _sortDown ? sorted.ThenByDescending(r => r.E.Modified) : sorted.ThenBy(r => r.E.Modified),
            "Type" => _sortDown ? sorted.ThenByDescending(r => r.Type, StringComparer.CurrentCultureIgnoreCase) : sorted.ThenBy(r => r.Type, StringComparer.CurrentCultureIgnoreCase),
            "Folder" => _sortDown ? sorted.ThenByDescending(r => r.InFolder, StringComparer.CurrentCultureIgnoreCase) : sorted.ThenBy(r => r.InFolder, StringComparer.CurrentCultureIgnoreCase),
            _ => sorted
        };
        sorted = _sortDown && _sort == "Name" ? sorted.ThenByDescending(r => r.Name, NaturalOrder.Instance) : sorted.ThenBy(r => r.Name, NaturalOrder.Instance);
        _list.ItemsSource = sorted.ToList();
        if (searching && !_grid.Columns.Contains(_folderColumn)) _grid.Columns.Insert(1, _folderColumn);
        if (!searching && _grid.Columns.Contains(_folderColumn)) _grid.Columns.Remove(_folderColumn);
        FitName();
        foreach (var c in _grid.Columns)
            if (c.Header is GridViewColumnHeader { Tag: string tag } h)
                h.Content = tag == _sort ? tag + (_sortDown ? "  ↓" : "  ↑") : tag;
        _count.Text = searching ? $"{Names.Count(rows.Count, "match", "matches")} for \"{q}\"" : Names.Count(rows.Count, "item", "items");
        UpdateSelection();
    }

    /// <summary>The Name column takes the width the other columns leave (so the list doesn't scroll sideways).</summary>
    private void FitName()
    {
        if (_list.ActualWidth <= 0 || _grid.Columns.Count == 0) return;
        var others = _grid.Columns.Skip(1).Sum(c => double.IsNaN(c.Width) ? c.ActualWidth : c.Width);
        _grid.Columns[0].Width = Math.Max(200, _list.ActualWidth - others - 36);
    }

    private void HeaderClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string tag }) return;
        if (_sort == tag) _sortDown = !_sortDown;
        else { _sort = tag; _sortDown = tag is "Size" or "Modified"; }
        Store.Update(s => { s.Sort = _sort; s.SortDown = _sortDown; });
        FillList();
    }

    private static Row? RowUnder(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is GridViewColumnHeader) return null;
            if (d is ListViewItem item) return item.DataContext as Row;
        }
        return null;
    }

    private List<Entry> Selected() => _list.SelectedItems.OfType<Row>().Select(r => r.E).ToList();

    private bool Searching => _search.Text.Trim().Length > 0;

    /// <summary>The folder the selection's paths are relative to: the current folder, or the top while searching.</summary>
    private string Prefix => Searching ? "" : _folder;

    private void UpdateStatus()
    {
        if (_a is null) return;
        var parts = new List<string> { _a.FormatText + (_a.Solid ? " (solid)" : "") };
        parts.Add($"{Names.Count(_a.FileCount, "file", "files")} in {Names.Count(_a.Folders.Count, "folder", "folders")}");
        var ratio = _a.Size > 0 ? $" ({(double)_a.Packed / _a.Size:P0})" : "";
        parts.Add($"{Names.Size(_a.Size)} packed into {Names.Size(_a.Packed)}{ratio}");
        if (_a.AnyEncrypted) parts.Add(_a.NamesHidden ? "locked, names hidden" : "locked");
        if (_a.Volumes.Count > 1) parts.Add(Names.Count(_a.Volumes.Count, "part", "parts"));
        if (!_a.CanEdit) parts.Add("read-only");
        _status.Text = string.Join("   ·   ", parts);
    }

    private void UpdateSelection()
    {
        var chosen = _list.SelectedItems.OfType<Row>().ToList();
        if (chosen.Count <= 1) { _selection.Text = ""; return; }
        var bytes = chosen.Sum(r => r.SortSize);
        _selection.Text = $"{chosen.Count} selected  ·  {Names.Size(bytes)}";
    }

    // ---------- opening, dragging, copying ----------

    private void OpenSelected()
    {
        var chosen = Selected();
        if (chosen.Count != 1) return;
        var e = chosen[0];
        if (e.IsFolder) { Go(e.Path); return; }
        var files = ToTemp([e], e.Parent, "Opening " + e.Name);
        if (files is not { Count: > 0 }) return;
        if (Names.IsArchive(files[0])) { new MainWindow(files[0]).Show(); return; }
        // watched: when it's saved in the other program, PackDeck offers to put it back into the archive
        Watch(files[0], e.Parent);
        Jobs.OpenFile(files[0]);
    }

    /// <summary>Extracts items to a temporary folder (for opening, dragging, copying); null when it didn't work (already said why).</summary>
    private IReadOnlyList<string>? ToTemp(IReadOnlyCollection<Entry> items, string prefix, string title)
    {
        if (_a is null || !Jobs.Unlock(this, _a)) return null;
        var a = _a;
        try
        {
            return Work.Run(this, title, (p, ct) => Engine.ExtractToTemp(a, items, prefix, p, ct));
        }
        catch (OperationCanceledException) { return null; }
        catch (PasswordException)
        {
            a.Password = null;
            Dialog.Tell(this, "Wrong password", "The password doesn't open these files.");
            return null;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "To temp");
            Dialog.Tell(this, "Couldn't get the files out", Jobs.Friendly(ex));
            return null;
        }
    }

    private void DragOut()
    {
        var chosen = Selected();
        if (chosen.Count == 0) return;
        var files = ToTemp(chosen, Prefix, "Getting the files ready…");
        if (files is not { Count: > 0 } || Mouse.LeftButton != MouseButtonState.Pressed) return;
        var data = new DataObject(DataFormats.FileDrop, files.ToArray());
        _draggingOut = true;
        try { DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move); }
        catch (Exception e) { Log.Write(e, "Drag out"); }
        finally { _draggingOut = false; }
    }

    /// <summary>Ctrl+C: the files go on the clipboard (paste them in Explorer while PackDeck is open).</summary>
    private void CopySelected()
    {
        var chosen = Selected();
        if (chosen.Count == 0) return;
        var files = ToTemp(chosen, Prefix, "Copying…");
        if (files is not { Count: > 0 }) return;
        var list = new StringCollection();
        list.AddRange(files.ToArray());
        try { Clipboard.SetFileDropList(list); }
        catch (Exception e) { Log.Write(e, "Clipboard"); }
    }

    private ContextMenu RowMenu()
    {
        var menu = new ContextMenu();
        var chosen = Selected();
        var one = chosen.Count == 1 ? chosen[0] : null;
        if (chosen.Count == 0)
        {
            menu.Items.Add(Ui.Item("Extract everything to…", ExtractDialog, G.Extract, "Ctrl+E"));
            menu.Items.Add(Ui.Item("Add files here…", AddFiles, G.Add));
            menu.Items.Add(Ui.Item("New folder", MakeFolder, G.NewFolder, "Ctrl+Shift+N"));
            menu.Items.Add(Ui.Item("Checksums of every file", HashSelected, G.Hash));
            return menu;
        }
        if (one is not null) menu.Items.Add(Ui.Item(one.IsFolder ? "Open folder" : "Open", OpenSelected, one.IsFolder ? G.Folder : G.NewWindow, "Enter"));
        menu.Items.Add(Ui.Item("Extract to…", ExtractDialog, G.Extract, "Ctrl+E"));
        menu.Items.Add(Ui.Item("Extract next to the archive", ExtractSelectedHere, G.Folder));
        menu.Items.Add(Ui.Item("Copy", CopySelected, G.Copy, "Ctrl+C"));
        if (Searching && one is not null)
            menu.Items.Add(Ui.Item("Show in its folder", () => Go(one.Parent, select: one.Path), G.Open));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Copy name", () => { try { Clipboard.SetText(string.Join(Environment.NewLine, chosen.Select(c => c.Name))); } catch { } }, null));
        menu.Items.Add(Ui.Item("Checksum (SHA-256)", HashSelected, G.Hash));
        menu.Items.Add(new Separator());
        if (one is not null) menu.Items.Add(Ui.Item("Rename", RenameSelected, G.Rename, "F2"));
        menu.Items.Add(Ui.Item("New folder", MakeFolder, G.NewFolder, "Ctrl+Shift+N"));
        menu.Items.Add(Ui.Item("Delete from the archive", DeleteSelected, G.Delete, "Del"));
        return menu;
    }

    // ---------- toolbar actions ----------

    private void AddDialog()
    {
        if (_a is null || !EnsureEditable()) return;
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item("Add files…", AddFiles, G.File));
        menu.Items.Add(Ui.Item("Add a folder…", AddFolder, G.Folder));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("New folder", MakeFolder, G.NewFolder, "Ctrl+Shift+N"));
        OpenUnder(menu, "Add");
    }

    private void AddFiles()
    {
        if (_a is null || !EnsureEditable()) return;
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Add files to " + _a.Name, Multiselect = true };
        if (pick.ShowDialog(this) == true && Jobs.AddTo(this, _a, pick.FileNames, _folder)) Reload();
    }

    private void AddFolder()
    {
        if (_a is null || !EnsureEditable()) return;
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Add folders to " + _a.Name, Multiselect = true };
        if (pick.ShowDialog(this) == true && Jobs.AddTo(this, _a, pick.FolderNames, _folder)) Reload();
    }

    private void ExtractDialog()
    {
        if (_a is null) return;
        var chosen = Selected();
        var all = chosen.Count == 0 || chosen.Count == _list.Items.Count && _folder.Length == 0 && !Searching;
        var what = all ? _a.Name : chosen.Count == 1 ? "\"" + chosen[0].Name + "\"" : Names.Count(chosen.Count, "item", "items");
        // everything already in one folder: that folder is the "own folder"
        var top = _a.Entries.Count > 0 ? _a.Entries[0].Path.Split('\\')[0] : "";
        var label = all && _a.TopItems == 1 && _a.Folders.Contains(top) ? $"In its folder \"{top}\"" : $"In a folder named \"{Names.BaseName(_a.Path)}\"";
        var choice = ExtractWindow.Ask(this, what, Path.GetDirectoryName(_a.Path)!, label, ownFolder: all, whole: all);
        if (choice is null) return;
        var dest = !choice.OwnFolder ? choice.Folder : all ? Jobs.OwnFolder(_a, choice.Folder) : Path.Combine(choice.Folder, Names.BaseName(_a.Path));
        Existing? rule = choice.Rule;
        var result = Jobs.ExtractInto(this, _a, all ? null : chosen, all ? "" : Prefix, dest, ref rule);
        if (result is null) return;
        if (choice.OpenAfter) Jobs.ShowInExplorer(result.TopLevel.Count == 1 ? result.TopLevel[0] : dest);
        // the archive went to the Recycle Bin: back to the start screen
        if (all && choice.DeleteAfter && Jobs.RecycleAfter(this, _a, result)) { StopWatching(); ShowHome(); }
    }

    private void ExtractAllHere()
    {
        if (_a is null) return;
        var dest = Jobs.OwnFolder(_a, Path.GetDirectoryName(_a.Path)!);
        Existing? rule = null;
        var result = Jobs.ExtractInto(this, _a, null, "", dest, ref rule);
        if (result is not null && Store.Current.OpenFolderAfterExtract) Jobs.ShowInExplorer(result.TopLevel.Count == 1 ? result.TopLevel[0] : dest);
    }

    private void ExtractSelectedHere()
    {
        if (_a is null) return;
        var chosen = Selected();
        if (chosen.Count == 0) return;
        var dest = Path.GetDirectoryName(_a.Path)!;
        Existing? rule = null;
        var result = Jobs.ExtractInto(this, _a, chosen, Prefix, dest, ref rule);
        if (result is not null && Store.Current.OpenFolderAfterExtract && result.TopLevel.Count > 0) Jobs.ShowInExplorer(result.TopLevel[0]);
    }

    private void TestArchive()
    {
        if (_a is null) return;
        if (Jobs.Test(this, _a) is not { } r) return;
        if (r.Ok) Dialog.Tell(this, "The archive is OK", Jobs.Describe(_a, r));
        else if (Dialog.Offer(this, "The archive is damaged", Jobs.Describe(_a, r) + "\n\nPackDeck can get every readable file out into a new folder next to it.", "Rescue the readable files"))
            Jobs.Rescue(this, _a);
    }

    private void DeleteSelected()
    {
        if (_a is null) return;
        var chosen = Selected();
        if (chosen.Count == 0 || !EnsureEditable()) return;
        if (Jobs.DeleteFrom(this, _a, chosen)) Reload();
    }

    private void ShowInfo()
    {
        if (_a is null) return;
        var a = _a;
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Line(string label, string value)
        {
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Ui.Muted(label, 13, new Thickness(0, 4, 8, 4));
            Grid.SetRow(l, r);
            grid.Children.Add(l);
            var v = new TextBox { Text = value, Style = Ui.S("SelectableText"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            Ui.AutomationName(v, label);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);
        }
        var methods = a.Entries.Where(e => !e.IsFolder && e.Method.Length > 0).Select(e => e.Method).Distinct().Take(3).ToList();
        Line("Format", a.FormatText + (a.Solid ? ", solid (packed as one block)" : ""));
        Line("Contents", $"{Names.Count(a.FileCount, "file", "files")} in {Names.Count(a.Folders.Count, "folder", "folders")}");
        Line("Size", $"{Names.Size(a.Size)} of files packed into {Names.Size(a.Packed)}" + (a.Size > 0 ? $" ({(double)a.Packed / a.Size:P0} of their size)" : ""));
        if (methods.Count > 0) Line("Compression", string.Join(", ", methods));
        Line("Password", !a.AnyEncrypted ? "None" : (a.ZipCrypto ? "Locked with ZipCrypto (weak; Windows can open it)" : a.Entries.Any(e => e.Method.Contains("AES", StringComparison.OrdinalIgnoreCase)) || a.Format == "7z" ? "Locked with AES-256" : "Locked") + (a.NamesHidden ? ", file names hidden too" : ""));
        if (a.Volumes.Count > 1) Line("Parts", $"{a.Volumes.Count}: " + string.Join(", ", a.Volumes.Take(4).Select(Path.GetFileName)) + (a.Volumes.Count > 4 ? ", …" : ""));
        Line("Place", a.Path);
        try { Line("Changed", File.GetLastWriteTime(a.Path).ToString("ddd d MMM yyyy, HH:mm", CultureInfo.CurrentCulture)); } catch { }
        Line("Changes", a.CanEdit
            ? (a.Format is "zip" or "7z" && a.Volumes.Count == 1 && a.Wrap is null ? "PackDeck can add, rename and delete files" : "PackDeck can add, rename and delete files (it packs the archive again for each change, which takes longer on big archives)")
            : "Read-only in PackDeck: More → Save in another format makes a .7z copy that can be changed");
        Dialog.Tell(this, a.Name, "", grid);
    }

    private void TogglePreview()
    {
        var on = !Store.Current.ShowPreview;
        Store.Update(s => s.ShowPreview = on);
        ApplyPreview(on);
    }

    private void ApplyPreview(bool on)
    {
        if (_previewColumn is not null) _previewColumn.Width = new GridLength(on ? 330 : 0);
        if (_splitter is not null) _splitter.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) PreviewSoon();
    }
}

/// <summary>"file2" before "file10".</summary>
internal sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
}
