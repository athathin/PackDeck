using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PackDeck;

/// <summary>
/// PackDeck's own message box: a dark rounded card, a title, the message, optionally a field, and the buttons on the right.
/// Enter = the main button, Esc = Cancel. Without an owner (a right-click job) it's centered on the screen, in the taskbar.
/// </summary>
internal sealed class Dialog : Window
{
    private int _picked = -1;

    private Dialog(Window? owner, string title, string message, IReadOnlyList<string> buttons, string? cancel, string mainStyle, UIElement? field = null, double width = 400)
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        var panel = new StackPanel { Width = width };
        panel.Children.Add(Ui.Heading(title));
        if (message.Length > 0) panel.Children.Add(Ui.Muted(message, margin: new Thickness(0, 8, 0, field is null ? 0 : 12)));
        if (field is not null) panel.Children.Add(field);

        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        Button? cancelButton = null;
        if (cancel is not null)
        {
            cancelButton = new Button { Content = cancel, IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            row.Children.Add(cancelButton);
        }
        Button? main = null;
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var last = i == buttons.Count - 1;
            var b = new Button { Content = buttons[i], MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), IsDefault = last };
            if (last) { b.Style = Ui.S(mainStyle); main = b; }
            b.Click += (_, _) => { _picked = index; DialogResult = true; };
            row.Children.Add(b);
        }
        if (cancelButton is null && main is not null) main.IsCancel = true;
        panel.Children.Add(row);

        Card(this, owner, title, panel);
        Loaded += (_, _) => (field is not null ? FirstInput(field) ?? field : cancelButton ?? (UIElement?)main)?.Focus();
    }

    private static UIElement? FirstInput(UIElement field) => field switch
    {
        TextBox or PasswordBox => field,
        Panel p => p.Children.OfType<UIElement>().Select(FirstInput).FirstOrDefault(x => x is not null),
        Decorator d when d.Child is not null => FirstInput(d.Child),
        _ => null
    };

    /// <summary>Makes <paramref name="w"/> a dark rounded card (over its owner, or alone on the screen), holding <paramref name="child"/>.</summary>
    public static void Card(Window w, Window? owner, string title, UIElement child)
    {
        if (owner is { IsVisible: true }) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; w.ShowInTaskbar = false; }
        else
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.ShowInTaskbar = true;
            w.Topmost = true;
            w.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        }
        w.Title = title;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true;
        w.Background = Brushes.Transparent;
        w.ResizeMode = ResizeMode.NoResize;
        w.FontFamily = new FontFamily("Segoe UI");
        w.Foreground = Ui.R("Text");
        w.UseLayoutRounding = true;
        var card = Ui.CardBorder(child, new Thickness(22, 20, 22, 18));
        card.Margin = new Thickness(16);
        card.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black };
        w.Content = card;
        w.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not (Button or TextBox or PasswordBox)) try { w.DragMove(); } catch (InvalidOperationException) { }
        };
    }

    /// <summary>Tells something, with one OK button.</summary>
    public static void Tell(Window? owner, string title, string message, UIElement? extra = null, double? width = null) =>
        new Dialog(owner, title, message, ["OK"], null, "AccentButton", extra, width ?? (extra is null ? 400 : 480)).ShowDialog();

    /// <summary>Asks before something that can't be undone; true when the user picked <paramref name="yes"/> (a red button).</summary>
    public static bool Confirm(Window? owner, string title, string message, string yes) =>
        new Dialog(owner, title, message, [yes], "Cancel", "DangerFillButton").ShowDialog() == true;

    /// <summary>Asks to pick one of the buttons (the last one is the main one); -1 = Cancel.</summary>
    public static int Choose(Window? owner, string title, string message, params string[] buttons)
    {
        var d = new Dialog(owner, title, message, buttons, "Cancel", "AccentButton", width: 440);
        return d.ShowDialog() == true ? d._picked : -1;
    }

    /// <summary>Asks for a line of text; null when cancelled or empty.</summary>
    public static string? Ask(Window? owner, string title, string message, string initial, string yes)
    {
        var box = new TextBox { Text = initial };
        Ui.AutomationName(box, title);
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        var answer = new Dialog(owner, title, message, [yes], "Cancel", "AccentButton", box).ShowDialog() == true ? box.Text.Trim() : "";
        return answer.Length > 0 ? answer : null;
    }

    /// <summary>Tells something and offers one thing to do next; true when the user picked <paramref name="action"/>.</summary>
    public static bool Offer(Window? owner, string title, string message, string action, string close = "Close", UIElement? extra = null) =>
        new Dialog(owner, title, message, [action], close, "AccentButton", extra, extra is null ? 440 : 500).ShowDialog() == true;

    /// <summary>
    /// Asks for an archive's password (with a Show switch, and "Save this password" when that's offered); null when
    /// cancelled. <paramref name="save"/> = the user wants it saved.
    /// </summary>
    public static string? Password(Window? owner, string archiveName, bool wrong, out bool save)
    {
        var field = new PasswordField();
        CheckBox? remember = null;
        if (Services.Store.Current.OfferSavePassword)
        {
            remember = Ui.Switch("Save this password (tried first on locked archives)", false, _ => { });
            remember.Margin = new Thickness(0, 6, 0, 0);
            remember.FontSize = 12.5;
            remember.ToolTip = "Kept encrypted with your Windows account. Manage saved passwords in Settings.";
            field.Element.Children.Add(remember);
        }
        var message = wrong
            ? "That password didn't work. Check Caps Lock and try again."
            : $"\"{archiveName}\" is locked. Type its password to open the files.";
        var d = new Dialog(owner, wrong ? "Wrong password" : "Password needed", message, ["OK"], "Cancel", "AccentButton", field.Element);
        var ok = d.ShowDialog() == true && field.Value.Length > 0;
        save = ok && remember?.IsChecked == true;
        return ok ? field.Value : null;
    }
}

/// <summary>A password box with a Show switch that turns it into a plain text box.</summary>
internal sealed class PasswordField
{
    private readonly PasswordBox _hidden = new();
    private readonly TextBox _shown = new() { Visibility = Visibility.Collapsed };
    public StackPanel Element { get; } = new();
    public event Action? Changed;
    public event Action? ShownChanged;

    public PasswordField(string name = "Password")
    {
        Ui.AutomationName(_hidden, name);
        Ui.AutomationName(_shown, name + " (shown)");
        var grid = new Grid();
        grid.Children.Add(_hidden);
        grid.Children.Add(_shown);
        Element.Children.Add(grid);
        var show = Ui.Switch("Show password", false, on =>
        {
            if (on) { _shown.Text = _hidden.Password; _hidden.Visibility = Visibility.Collapsed; _shown.Visibility = Visibility.Visible; _shown.Focus(); _shown.CaretIndex = _shown.Text.Length; }
            else { _hidden.Password = _shown.Text; _shown.Visibility = Visibility.Collapsed; _hidden.Visibility = Visibility.Visible; _hidden.Focus(); }
            ShownChanged?.Invoke();
        });
        show.Margin = new Thickness(0, 10, 0, 0);
        show.FontSize = 12.5;
        Element.Children.Add(show);
        _hidden.PasswordChanged += (_, _) => Changed?.Invoke();
        _shown.TextChanged += (_, _) => Changed?.Invoke();
    }

    public string Value
    {
        get => _shown.Visibility == Visibility.Visible ? _shown.Text : _hidden.Password;
        set { _hidden.Password = value; _shown.Text = value; }
    }

    public bool Shown => _shown.Visibility == Visibility.Visible;
}
