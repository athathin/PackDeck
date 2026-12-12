using System.IO;
using System.Windows;
using System.Windows.Controls;
using PackDeck.Services;

namespace PackDeck;

internal sealed record ExtractChoice(string Folder, bool OwnFolder, Existing? Rule, bool OpenAfter, bool DeleteAfter = false);

/// <summary>"Extract files…": where to (with quick picks), into a folder named after the archive, what to do with files already there.</summary>
internal sealed class ExtractWindow : Window
{
    private ExtractChoice? _choice;

    private ExtractWindow(Window? owner, string what, string archiveFolder, string ownLabel, bool ownFolder, bool whole)
    {
        var s = Store.Current;
        var panel = new StackPanel { Width = 500 };
        panel.Children.Add(Ui.Heading("Extract " + what));

        panel.Children.Add(Ui.Label("Put the files in", 16));
        var row = new DockPanel();
        var browse = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        var folder = new TextBox { Text = archiveFolder };
        Ui.AutomationName(folder, "Destination folder");
        row.Children.Add(folder);
        panel.Children.Add(row);
        browse.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Extract to", InitialDirectory = Directory.Exists(folder.Text) ? folder.Text : archiveFolder };
            if (pick.ShowDialog(this) == true) folder.Text = pick.FolderName;
        };

        // quick picks
        var picks = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Pick(string label, string path)
        {
            if (!Directory.Exists(path)) return;
            var b = Ui.Button(G.Folder, label, () => folder.Text = path);
            b.Padding = new Thickness(10, 5, 11, 5);
            b.Margin = new Thickness(0, 0, 6, 6);
            b.ToolTip = path;
            picks.Children.Add(b);
        }
        Pick("Next to the archive", archiveFolder);
        Pick("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Pick("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        Pick("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (s.LastExtractFolder is { } last && !string.Equals(last, archiveFolder, StringComparison.OrdinalIgnoreCase)) Pick("Last used", last);
        panel.Children.Add(picks);

        var own = Ui.Switch(ownLabel, ownFolder, _ => { });
        own.Margin = new Thickness(0, 8, 0, 0);
        own.ToolTip = "When everything in an archive is already in one folder, that folder is used instead of making a second one around it.";
        panel.Children.Add(own);

        panel.Children.Add(Ui.Label("When a file is already there", 18));
        var rules = Settings.ExistingRules;
        var rule = Math.Max(0, Array.IndexOf(rules, s.Existing));
        panel.Children.Add(Ui.Choices("existing", Settings.ExistingLabels, rule, i => rule = i, "When a file is already there"));

        var open = Ui.Switch("Open the folder when done", s.OpenFolderAfterExtract, _ => { });
        open.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(open);
        CheckBox? recycle = null;
        if (whole)
        {
            recycle = Ui.Switch(what.EndsWith(" archives") ? "Move the archives to the Recycle Bin when done" : "Move the archive to the Recycle Bin when done", s.DeleteAfterExtract, _ => { });
            recycle.Margin = new Thickness(0, 8, 0, 0);
            recycle.ToolTip = "Only when every file came out without problems. You can restore it from the Recycle Bin.";
            panel.Children.Add(recycle);
        }

        var error = Ui.Muted("", 12.5, new Thickness(0, 10, 0, 0));
        error.Foreground = Ui.R("Danger");
        error.Visibility = Visibility.Collapsed;
        panel.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = "Extract", IsDefault = true, MinWidth = 96, Style = Ui.S("AccentButton") };
        Ui.AutomationName(ok, "Extract");
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        ok.Click += (_, _) =>
        {
            var path = folder.Text.Trim().Trim('"');
            if (path.Length == 0 || !Path.IsPathFullyQualified(path))
            {
                error.Text = "Type a full folder path (like C:\\Users\\you\\Desktop), or pick one with Browse.";
                error.Visibility = Visibility.Visible;
                return;
            }
            Store.Update(x =>
            {
                x.Existing = rules[rule];
                x.OpenFolderAfterExtract = open.IsChecked == true;
                x.LastExtractFolder = path;
                if (recycle is not null) x.DeleteAfterExtract = recycle.IsChecked == true;
            });
            _choice = new ExtractChoice(path, own.IsChecked == true, Settings.RuleFor(rules[rule]), open.IsChecked == true, recycle?.IsChecked == true);
            DialogResult = true;
        };
        Dialog.Card(this, owner, "Extract " + what, panel);
        Loaded += (_, _) => { ok.Focus(); };
    }

    /// <summary>Asks where and how to extract; null when cancelled.</summary>
    /// <param name="whole">Whole archives are extracted: offer to move them to the Recycle Bin afterwards.</param>
    public static ExtractChoice? Ask(Window? owner, string what, string archiveFolder, string ownLabel, bool ownFolder, bool whole = false)
    {
        var w = new ExtractWindow(owner, what, archiveFolder, ownLabel, ownFolder, whole);
        return w.ShowDialog() == true ? w._choice : null;
    }
}
