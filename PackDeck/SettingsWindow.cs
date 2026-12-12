using System.Windows;
using System.Windows.Controls;
using PackDeck.Services;

namespace PackDeck;

/// <summary>Settings: the right-click menu, extracting, new archives, the preview, and what PackDeck is built on.</summary>
internal sealed class SettingsWindow : Window
{
    private SettingsWindow(Window owner)
    {
        var s = Store.Current;
        var panel = new StackPanel { Width = 520 };
        panel.Children.Add(Ui.Heading("Settings", 18));
        panel.Children.Add(new Border { Height = 14 });

        // right-click menu
        var menuState = Ui.Muted("", 12.5, new Thickness(0, 8, 0, 0));
        void MenuText() => menuState.Text = Paths.TestCopy ? "This is a test copy: it doesn't change the menu."
            : Shell.Installed ? "On: right-click files and folders in File Explorer for PackDeck's commands (archives also open with \"Open with\")."
            : "Off.";
        var menu = Ui.Switch("PackDeck in the right-click menu", Shell.Installed, on =>
        {
            if (Paths.TestCopy) return;
            try
            {
                if (on) Shell.Install(); else Shell.Remove();
                Store.Update(x => { x.ShellMenu = on; x.ShellAsked = true; });
            }
            catch (Exception e)
            {
                Log.Write(e, "Menu switch");
                Dialog.Tell(this, "Couldn't change the menu", e.Message);
            }
            MenuText();
        });
        menu.IsEnabled = !Paths.TestCopy;
        var menuPanel = new StackPanel();
        menuPanel.Children.Add(menu);
        menuPanel.Children.Add(menuState);
        MenuText();
        panel.Children.Add(Ui.Card("File Explorer", "", menuPanel));

        // extracting
        var extract = new StackPanel();
        extract.Children.Add(Ui.Switch("Open the folder after extracting", s.OpenFolderAfterExtract, on => Store.Update(x => x.OpenFolderAfterExtract = on)));
        extract.Children.Add(Ui.Label("When a file is already there", 14));
        extract.Children.Add(Ui.Choices("existing", Settings.ExistingLabels, Math.Max(0, Array.IndexOf(Settings.ExistingRules, s.Existing)), i => Store.Update(x => x.Existing = Settings.ExistingRules[i]), "When a file is already there"));
        var recycle = Ui.Switch("\"Extract files…\" starts with \"Move the archive to the Recycle Bin\" on", s.DeleteAfterExtract, on => Store.Update(x => x.DeleteAfterExtract = on));
        recycle.Margin = new Thickness(0, 12, 0, 0);
        extract.Children.Add(recycle);
        panel.Children.Add(Ui.Card("Extracting", "", extract));

        // new archives
        var make = new StackPanel();
        make.Children.Add(Ui.Label("Format", 0));
        var formats = new[] { "zip", "7z", "tar" };
        make.Children.Add(Ui.Choices("format", ["Zip", "7z", "Tar"], Math.Max(0, Array.IndexOf(formats, s.Format)), i => Store.Update(x => x.Format = formats[i]), "Format"));
        make.Children.Add(Ui.Label("Compression", 8));
        make.Children.Add(Ui.Choices("level", CreateWindow.LevelNames, Math.Max(0, Array.IndexOf(CreateWindow.LevelValues, s.Level)), i => Store.Update(x => x.Level = CreateWindow.LevelValues[i]), "Compression"));
        make.Children.Add(Ui.Muted("Used by \"Add to .zip\" / \"Add to .7z\" and as the start of \"Add to archive…\". Adding files to an archive uses this compression too.", 12.5, new Thickness(0, 4, 0, 0)));
        var junk = Ui.Switch("Leave out junk files and folders when packing folders", s.SkipJunk, on => Store.Update(x => x.SkipJunk = on));
        junk.Margin = new Thickness(0, 14, 0, 0);
        make.Children.Add(junk);
        var skip = new TextBox { Text = string.Join(", ", s.Skip ?? [.. Names.DefaultSkip]), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        Ui.AutomationName(skip, "Names left out");
        skip.LostFocus += (_, _) =>
        {
            var list = skip.Text.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Store.Update(x => x.Skip = list.SequenceEqual(Names.DefaultSkip) ? null : list);
        };
        make.Children.Add(skip);
        var skipRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var reset = new Button { Content = "Reset", Padding = new Thickness(10, 3, 10, 3) };
        reset.Click += (_, _) => { skip.Text = string.Join(", ", Names.DefaultSkip); Store.Update(x => x.Skip = null); };
        DockPanel.SetDock(reset, Dock.Right);
        skipRow.Children.Add(reset);
        skipRow.Children.Add(Ui.Muted("Names, separated by commas; * matches anything (*.tmp). Files and folders with these names aren't packed.", 12, new Thickness(0, 0, 8, 0)));
        make.Children.Add(skipRow);
        panel.Children.Add(Ui.Card("New archives", "", make));

        // saved passwords
        var pw = new StackPanel();
        pw.Children.Add(Ui.Switch("Offer to save a password when it opens an archive", s.OfferSavePassword, on => Store.Update(x => x.OfferSavePassword = on)));
        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        void Fill()
        {
            list.Children.Clear();
            var saved = Vault.Load();
            if (saved.Count == 0) list.Children.Add(Ui.Muted("No saved passwords.", 12.5));
            foreach (var p in saved)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var remove = Ui.IconButton(G.Delete, "Remove saved password", () => { var l = Vault.Load(); l.Remove(p); Vault.Save(l); Fill(); }, 12, "Forget this password");
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var shown = false;
                var text = new TextBlock { Text = new string('•', Math.Min(16, p.Length)), FontFamily = Ui.Mono, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                var show = Ui.IconButton(G.Eye, "Show password", () => { shown = !shown; text.Text = shown ? p : new string('•', Math.Min(16, p.Length)); }, 12, "Show / hide");
                DockPanel.SetDock(show, Dock.Right);
                row.Children.Add(show);
                row.Children.Add(text);
                list.Children.Add(row);
            }
        }
        Fill();
        pw.Children.Add(list);
        var addRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var newPw = new PasswordBox();
        Ui.AutomationName(newPw, "New saved password");
        var addPw = new Button { Content = "Save", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
        addPw.Click += (_, _) => { if (newPw.Password.Length > 0) { Vault.Add(newPw.Password); newPw.Password = ""; Fill(); } };
        DockPanel.SetDock(addPw, Dock.Right);
        addRow.Children.Add(addPw);
        addRow.Children.Add(newPw);
        pw.Children.Add(addRow);
        pw.Children.Add(Ui.Muted("Tried on locked archives before PackDeck asks. Kept encrypted with your Windows account (only you, on this PC, can read them).", 12, new Thickness(0, 6, 0, 0)));
        panel.Children.Add(Ui.Card("Saved passwords", "", pw));

        var view = Ui.Switch("Show the preview next to the files", s.ShowPreview, on => Store.Update(x => x.ShowPreview = on));
        panel.Children.Add(Ui.Card("Window", "", view));

        panel.Children.Add(Ui.Card("Updates", "New versions of PackDeck, from its GitHub page (the only time it goes online).", DeckUpdates.UpdatesPanel.Create(this)));

        panel.Children.Add(Ui.Muted($"PackDeck {App.VersionText}  ·  works offline. Archives are read and made by 7-Zip's engine (7z.dll and its self-extractor 7z.sfx, GNU LGPL; the license is next to PackDeck.exe in the Native folder). Settings: {Paths.Data}", 12, new Thickness(2, 4, 0, 0)));

        var close = new Button { Content = "Done", IsDefault = true, IsCancel = true, MinWidth = 90, Style = Ui.S("AccentButton"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        close.Click += (_, _) => DialogResult = true;
        panel.Children.Add(close);
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(400, owner.ActualHeight - 60) };
        Dialog.Card(this, owner, "Settings", scroll);
    }

    public static void ShowFor(Window owner) => new SettingsWindow(owner).ShowDialog();
}
