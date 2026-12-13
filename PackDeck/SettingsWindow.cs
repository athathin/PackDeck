using System.Windows;
using System.Windows.Controls;
using DeckUpdates;
using PackDeck.Services;

namespace PackDeck;

/// <summary>Settings, in the window every Deck app shares: General (right-click menu, preview), Extracting, New archives,
/// Passwords, then Appearance, System and Support.</summary>
internal static class SettingsWindow
{
    /// <summary>Opens the settings; <paramref name="closed"/> runs when they're closed.</summary>
    public static void ShowFor(Window owner, Action closed)
    {
        var fresh = SettingsKit.Open is null;
        var window = SettingsKit.Show(owner, null,
            new SettingsSection("General", "\uE713", General),
            new SettingsSection("Extracting", "\uE8B7", Extracting),
            new SettingsSection("New archives", "\uE7B8", NewArchives),
            new SettingsSection("Passwords", "\uE72E", Passwords));
        if (fresh) window.Closed += (_, _) => closed();
    }

    private static UIElement General()
    {
        var s = Store.Current;
        TextBlock? menuState = null;
        void MenuText() => menuState!.Text = Paths.TestCopy ? "This is a test copy: it doesn't change the menu."
            : Shell.Installed ? "Right-click files and folders in File Explorer for PackDeck's commands (archives also open with \"Open with\")."
            : "Off: PackDeck's commands aren't in File Explorer's menu.";
        var menu = SettingsKit.Switch("PackDeck in the right-click menu", " ", Shell.Installed, on =>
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
                Dialog.Tell(SettingsKit.Open!, "Couldn't change the menu", e.Message);
            }
            MenuText();
        });
        menuState = (TextBlock)((StackPanel)menu.Content).Children[1];
        menu.IsEnabled = !Paths.TestCopy;
        MenuText();
        return SettingsKit.Stack(
            SettingsKit.Heading("File Explorer", first: true),
            menu,
            SettingsKit.Heading("Window"),
            SettingsKit.Switch("Show the preview next to the files", null, s.ShowPreview, on => Store.Update(x => x.ShowPreview = on)),
            SettingsKit.Heading("About PackDeck"),
            SettingsKit.Card("Built on 7-Zip", $"Archives are read and made by 7-Zip's engine (7z.dll and its self-extractor 7z.sfx, GNU LGPL; the license is next to PackDeck.exe in the Native folder). PackDeck works offline. Settings: {Paths.Data}"));
    }

    private static UIElement Extracting()
    {
        var s = Store.Current;
        return SettingsKit.Stack(
            SettingsKit.Heading("Extracting", first: true),
            SettingsKit.Switch("Open the folder after extracting", null, s.OpenFolderAfterExtract, on => Store.Update(x => x.OpenFolderAfterExtract = on)),
            SettingsKit.Card("When a file is already there", null,
                Ui.Choices("existing", Settings.ExistingLabels, Math.Max(0, Array.IndexOf(Settings.ExistingRules, s.Existing)), i => Store.Update(x => x.Existing = Settings.ExistingRules[i]), "When a file is already there")),
            SettingsKit.Switch("\"Extract files…\" starts with \"Move the archive to the Recycle Bin\" on", null, s.DeleteAfterExtract, on => Store.Update(x => x.DeleteAfterExtract = on)));
    }

    private static UIElement NewArchives()
    {
        var s = Store.Current;
        var formats = new[] { "zip", "7z", "tar" };
        var skip = new TextBox { Text = string.Join(", ", s.Skip ?? [.. Names.DefaultSkip]), TextWrapping = TextWrapping.Wrap };
        Ui.AutomationName(skip, "Names left out");
        skip.SetResourceReference(Control.BackgroundProperty, "Bg");
        skip.LostFocus += (_, _) =>
        {
            var list = skip.Text.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Store.Update(x => x.Skip = list.SequenceEqual(Names.DefaultSkip) ? null : list);
        };
        var reset = SettingsKit.CardButton("Reset", () => { skip.Text = string.Join(", ", Names.DefaultSkip); Store.Update(x => x.Skip = null); });
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 8, 0, 0);
        return SettingsKit.Stack(
            SettingsKit.Heading("New archives", first: true),
            SettingsKit.Card("Format", "Used by \"Add to .zip\" / \"Add to .7z\" and as the start of \"Add to archive…\".",
                Ui.Choices("format", ["Zip", "7z", "Tar"], Math.Max(0, Array.IndexOf(formats, s.Format)), i => Store.Update(x => x.Format = formats[i]), "Format")),
            SettingsKit.Card("Compression", "Adding files to an archive uses this compression too.",
                Ui.Choices("level", CreateWindow.LevelNames, Math.Max(0, Array.IndexOf(CreateWindow.LevelValues, s.Level)), i => Store.Update(x => x.Level = CreateWindow.LevelValues[i]), "Compression")),
            SettingsKit.Heading("Left out"),
            SettingsKit.Switch("Leave out junk files and folders when packing folders", null, s.SkipJunk, on => Store.Update(x => x.SkipJunk = on)),
            SettingsKit.Card("Names left out", "Names, separated by commas; * matches anything (*.tmp). Files and folders with these names aren't packed.", SettingsKit.Stack(skip, reset)));
    }

    private static UIElement Passwords()
    {
        var s = Store.Current;
        var list = new StackPanel();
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
        var addRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var newPw = new PasswordBox();
        Ui.AutomationName(newPw, "New saved password");
        newPw.SetResourceReference(Control.BackgroundProperty, "Bg");
        var addPw = SettingsKit.CardButton("Save", () => { if (newPw.Password.Length > 0) { Vault.Add(newPw.Password); newPw.Password = ""; Fill(); } });
        addPw.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(addPw, Dock.Right);
        addRow.Children.Add(addPw);
        addRow.Children.Add(newPw);
        return SettingsKit.Stack(
            SettingsKit.Heading("Saved passwords", first: true),
            SettingsKit.Switch("Offer to save a password when it opens an archive", null, s.OfferSavePassword, on => Store.Update(x => x.OfferSavePassword = on)),
            SettingsKit.Card("Passwords tried on locked archives", "Tried before PackDeck asks. Kept encrypted with your Windows account (only you, on this PC, can read them).",
                SettingsKit.Stack(list, addRow)));
    }
}
