using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PackDeck.Services;

namespace PackDeck;

/// <summary>
/// The preview on the right: pictures and text files are read straight from the archive (nothing is written to disk);
/// other files, folders and several selected items show their details.
/// </summary>
internal sealed partial class MainWindow
{
    private const long MaxImage = 40L << 20, MaxText = 4L << 20;
    private const int ShownText = 200_000;
    private readonly Border _previewHost = new() { Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly System.Windows.Threading.DispatcherTimer _previewSoon = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private int _previewGeneration;

    private void BuildPreview()
    {
        _previewHost.BorderBrush = Ui.R("Line");
        _previewHost.Background = Ui.R("Panel");
        _previewSoon.Tick += (_, _) => { _previewSoon.Stop(); ShowPreview(); };
    }

    private void PreviewSoon()
    {
        _previewSoon.Stop();
        _previewSoon.Start();
    }

    private void ShowPreview()
    {
        if (_a is null || !Store.Current.ShowPreview) return;
        var generation = ++_previewGeneration;
        var chosen = Selected();
        var a = _a;
        if (chosen.Count == 0) { SetPreview(Details(G.Archive, a.Name, ArchiveLines(a))); return; }
        if (chosen.Count > 1)
        {
            var files = a.Expand(chosen).Where(e => !e.IsFolder).ToList();
            SetPreview(Details(G.Copy, $"{chosen.Count} items selected", [($"{Names.Count(files.Count, "file", "files")}", Names.Size(files.Sum(f => f.Size)))]));
            return;
        }
        var e = chosen[0];
        if (e.IsFolder)
        {
            var inside = a.Expand([e]).Where(x => !x.IsFolder).ToList();
            SetPreview(Details(G.Folder, e.Name, [("Contains", Names.Count(inside.Count, "file", "files")), ("Size", Names.Size(inside.Sum(f => f.Size))), ("In", e.Parent.Length > 0 ? e.Parent : a.Name)]));
            return;
        }
        var lines = FileLines(e);
        var image = Names.IsImage(e.Name) && e.Size <= MaxImage;
        var text = !image && e.Size <= MaxText && (Names.IsText(e.Name) || !Names.IsArchive(e.Name) && Path.GetExtension(e.Name).Length == 0 || IsUnknownSmall(e));
        if (!image && !text || e.Size == 0) { SetPreview(Details(Ui.FileGlyph(e.Name, false), e.Name, lines, open: true)); return; }
        if (e.Encrypted && a.Password is null)
        {
            var unlock = Ui.Button(G.Lock, "Unlock to preview", () => { if (Jobs.Unlock(this, a)) ShowPreview(); });
            SetPreview(Details(G.Lock, e.Name, lines, extra: unlock));
            return;
        }
        SetPreview(Details(Ui.FileGlyph(e.Name, false), e.Name, lines, loading: true));
        Task.Run(() => Engine.Read(a, e)).ContinueWith(t =>
        {
            if (generation != _previewGeneration || _a != a) return;
            if (!t.IsCompletedSuccessfully) { SetPreview(Details(Ui.FileGlyph(e.Name, false), e.Name, lines, open: true, note: "This file couldn't be read for the preview.")); return; }
            var bytes = t.Result;
            UIElement? shown = image ? Picture(bytes) : Names.LooksLikeText(bytes) ? TextView(bytes) : null;
            SetPreview(shown is null ? Details(Ui.FileGlyph(e.Name, false), e.Name, lines, open: true) : WithHeader(e, lines, shown));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Small files with an extension PackDeck doesn't know are tried as text too (logs, configs).</summary>
    private static bool IsUnknownSmall(Entry e) =>
        e.Size <= 512 * 1024 && Names.Kind(e.Name, false).EndsWith(" file", StringComparison.Ordinal) && !Names.IsArchive(e.Name)
        && Path.GetExtension(e.Name).ToLowerInvariant() is not (".exe" or ".dll" or ".bin" or ".dat" or ".db" or ".iso" or ".msi" or ".pdf" or ".jar" or ".class" or ".so" or ".o" or ".obj" or ".pak");

    private void SetPreview(UIElement content) => _previewHost.Child = content;

    private static List<(string, string)> ArchiveLines(Archive a) =>
    [
        ("Format", a.FormatText + (a.Solid ? ", solid" : "")),
        ("Contents", $"{Names.Count(a.FileCount, "file", "files")}, {Names.Count(a.Folders.Count, "folder", "folders")}"),
        ("Size", Names.Size(a.Size)),
        ("Packed", Names.Size(a.Packed)),
        ("Password", a.AnyEncrypted ? a.NamesHidden ? "Locked, names hidden" : "Locked" : "None")
    ];

    private static List<(string, string)> FileLines(Entry e)
    {
        var lines = new List<(string, string)> { ("Size", Names.Size(e.Size)), ("Type", Names.Kind(e.Name, false)) };
        if (e.Modified != default) lines.Add(("Modified", e.Modified.ToString("ddd d MMM yyyy, HH:mm", System.Globalization.CultureInfo.CurrentCulture)));
        if (e.Method.Length > 0) lines.Add(("Packed with", e.Method));
        if (e.Parent.Length > 0) lines.Add(("In", e.Parent));
        return lines;
    }

    /// <summary>A big icon, the name and label/value lines (and Open for files).</summary>
    private UIElement Details(string glyph, string title, IEnumerable<(string Label, string Value)> lines, bool open = false, bool loading = false, UIElement? extra = null, string? note = null)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 26, 22, 22) };
        panel.Children.Add(new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 44, Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 14, 0, 14) });
        foreach (var (label, value) in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var l = Ui.Muted(label, 12.5);
            l.Width = 90;
            row.Children.Add(l);
            row.Children.Add(new TextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(row);
        }
        if (loading) panel.Children.Add(Ui.Muted("Loading the preview…", 12.5, new Thickness(0, 14, 0, 0)));
        if (note is not null) panel.Children.Add(Ui.Muted(note, 12.5, new Thickness(0, 14, 0, 0)));
        if (open)
        {
            var b = Ui.Button(G.NewWindow, "Open", OpenSelected, null, "Open it with its program (Enter)");
            b.Margin = new Thickness(0, 18, 0, 0);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(b);
        }
        if (extra is FrameworkElement fe)
        {
            fe.Margin = new Thickness(0, 18, 0, 0);
            fe.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(fe);
        }
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
    }

    /// <summary>The picture or text with the file's name and a few facts above it.</summary>
    private static UIElement WithHeader(Entry e, List<(string, string)> lines, UIElement shown)
    {
        var dock = new DockPanel();
        var head = new StackPanel { Margin = new Thickness(16, 14, 16, 10) };
        head.Children.Add(new TextBlock { Text = e.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = e.Path });
        head.Children.Add(Ui.Muted(string.Join("  ·  ", lines.Take(3).Select(l => l.Item2)), 12, new Thickness(0, 3, 0, 0)));
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        dock.Children.Add(shown);
        return dock;
    }

    private static UIElement Picture(byte[] bytes)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 900;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            var info = Ui.Muted($"{bmp.PixelWidth} × {bmp.PixelHeight}", 12, new Thickness(16, 0, 16, 12));
            try
            {
                // the real size (DecodePixelWidth made a smaller copy)
                var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                info.Text = $"{frame.PixelWidth} × {frame.PixelHeight} pixels";
            }
            catch { }
            var stack = new StackPanel();
            stack.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(16, 0, 16, 8), MaxHeight = 900 });
            stack.Children.Add(info);
            return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        }
        catch (Exception e)
        {
            Log.Write("Preview picture: " + e.Message);
            return Ui.Muted("This picture can't be shown here.", 13, new Thickness(16));
        }
    }

    private static UIElement TextView(byte[] bytes)
    {
        string text;
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch { text = Encoding.Latin1.GetString(bytes); }
        var cut = text.Length > ShownText;
        if (cut) text = text[..ShownText];
        var box = new TextBox
        {
            Text = text + (cut ? "\n\n… (the rest isn't shown here: open the file to see it all)" : ""),
            Style = Ui.S("SelectableText"),
            FontFamily = Ui.Mono,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12, 8, 12, 8),
            Background = Ui.R("Bg")
        };
        Ui.AutomationName(box, "Text preview");
        return box;
    }
}
