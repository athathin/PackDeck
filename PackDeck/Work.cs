using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Threading;
using PackDeck.Services;

namespace PackDeck;

/// <summary>
/// Runs a long job off the UI thread and waits for it, keeping the window alive. A progress card (file name, bar, time
/// left, Cancel) appears only when the job takes longer than a moment. Returns the job's result or throws its exception
/// (<see cref="OperationCanceledException"/> after Cancel).
/// </summary>
internal static class Work
{
    public static T Run<T>(Window? owner, string title, Func<IProgress<Step>, CancellationToken, T> job, bool canCancel = true)
    {
        var latest = new Latest();
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => job(latest, cts.Token));
        var wasEnabled = owner?.IsEnabled ?? true;
        if (owner is not null) owner.IsEnabled = false;
        try
        {
            // a short wait first: quick jobs never show a card
            var frame = new DispatcherFrame();
            var shortWait = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            var dispatcher = Dispatcher.CurrentDispatcher;
            task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
            shortWait.Start();
            Dispatcher.PushFrame(frame);
            shortWait.Stop();
            if (!task.IsCompleted)
            {
                var card = new ProgressCard(owner, title, latest, task, canCancel ? cts : null);
                card.ShowDialog();
            }
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            if (owner is not null)
            {
                owner.IsEnabled = wasEnabled;
                if (owner.TaskbarItemInfo is { } info) info.ProgressState = TaskbarItemProgressState.None;
                owner.Activate();
            }
        }
    }

    public static void Run(Window? owner, string title, Action<IProgress<Step>, CancellationToken> job, bool canCancel = true) =>
        Run<bool>(owner, title, (p, ct) => { job(p, ct); return true; }, canCancel);

    /// <summary>Keeps only the newest progress report (read by the card's timer, not pushed to the UI per report).</summary>
    internal sealed class Latest : IProgress<Step>
    {
        private Step _step = new(null, null);
        private readonly object _gate = new();
        public void Report(Step value) { lock (_gate) _step = value; }
        public Step Value { get { lock (_gate) return _step; } }
    }

    private sealed class ProgressCard : Window
    {
        public ProgressCard(Window? owner, string title, Latest latest, Task task, CancellationTokenSource? cts)
        {
            SizeToContent = SizeToContent.WidthAndHeight;
            var panel = new StackPanel { Width = 440 };
            panel.Children.Add(Ui.Heading(title));
            var name = new TextBlock { FontSize = 12.5, Foreground = Ui.R("Muted"), Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Text = " " };
            panel.Children.Add(name);
            var bar = new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(0, 12, 0, 0), IsIndeterminate = true };
            Ui.AutomationName(bar, "Progress");
            panel.Children.Add(bar);
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var stop = new Button { Content = "Cancel", MinWidth = 84, IsCancel = true, IsEnabled = cts is not null, ToolTip = cts is null ? "This step can't be stopped part-way" : null };
            stop.Click += (_, _) =>
            {
                cts?.Cancel();
                stop.Content = "Stopping…";
                stop.IsEnabled = false;
            };
            DockPanel.SetDock(stop, Dock.Right);
            row.Children.Add(stop);
            var figures = new TextBlock { FontSize = 12.5, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(figures);
            panel.Children.Add(row);
            Dialog.Card(this, owner, title, panel);
            TaskbarItemInfo = new TaskbarItemInfo { ProgressState = TaskbarItemProgressState.Indeterminate };
            if (owner is not null) owner.TaskbarItemInfo ??= new TaskbarItemInfo();

            var clock = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (_, _) =>
            {
                if (task.IsCompleted) { timer.Stop(); DialogResult = true; return; }
                var step = latest.Value;
                if (step.Name is { Length: > 0 } n) name.Text = n;
                var known = step.Fraction is > 0 and <= 1;
                bar.IsIndeterminate = !known;
                var state = known ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
                TaskbarItemInfo.ProgressState = state;
                if (owner?.TaskbarItemInfo is { } o) o.ProgressState = state;
                if (known)
                {
                    var f = step.Fraction!.Value;
                    bar.Value = f;
                    TaskbarItemInfo.ProgressValue = f;
                    if (owner?.TaskbarItemInfo is { } o2) o2.ProgressValue = f;
                    var left = f > 0.03 && clock.Elapsed.TotalSeconds > 2 ? TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds * (1 - f) / f) : (TimeSpan?)null;
                    figures.Text = $"{f:P0}" + (left is { } l ? "  ·  " + TimeLeft(l) : "");
                }
                else figures.Text = Elapsed(clock.Elapsed);
            };
            timer.Start();
            Closing += (_, e) =>
            {
                // closing the card (Alt+F4) is Cancel; the card goes away when the job has really stopped
                if (!task.IsCompleted) { e.Cancel = true; if (stop.IsEnabled) stop.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            };
        }

        private static string TimeLeft(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(1, (int)t.TotalSeconds)} s left" : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min {t.Seconds} s left" : $"{(int)t.TotalHours} h {t.Minutes} min left";

        private static string Elapsed(TimeSpan t) => t.TotalSeconds < 60 ? $"{(int)t.TotalSeconds} s" : $"{(int)t.TotalMinutes} min {t.Seconds} s";
    }
}
