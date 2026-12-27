using System.IO;
using System.Reflection;
using System.Windows;
using PackDeck.Services;

using DeckUpdates;

namespace PackDeck;

internal static class Program
{
    /// <summary>Right-click commands: Explorer starts one PackDeck per selected file, and the first one gathers them.</summary>
    private static readonly string[] JobCommands = ["--extract-here", "--extract-folder", "--extract", "--test", "--add", "--add-zip", "--add-7z", "--add-exe", "--convert", "--hash"];

    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        Updater.Init("PackDeck", Paths.Data, args, enabled: Environment.GetEnvironmentVariable("PACKDECK_DATA") is not { Length: > 0 });

        // (the update kit's own "--after-update=" argument, given by a restart, is not a command: a restarted PackDeck opens
        // its window as usual and loads its colors)
        var command = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal) && !a.StartsWith(Updater.WaitArgument, StringComparison.Ordinal))?.ToLowerInvariant();
        var files = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).Select(Full).Where(p => p.Length > 0).ToList();
        switch (command)
        {
            case "--register":
                Shell.Install();
                Store.Update(s => { s.ShellMenu = true; s.ShellAsked = true; });
                return 0;
            case "--unregister":
                Shell.Remove();
                Store.Update(s => { s.ShellMenu = false; s.ShellAsked = true; });
                return 0;
        }
        if (command is not null && JobCommands.Contains(command))
        {
            var all = Batch.Gather(command, files);
            if (all is null) return 0;   // another PackDeck does the job for all the files
            files = all;
        }
        new App(command, files).Run();
        return 0;
    }

    private static string Full(string path)
    {
        try { return Path.GetFullPath(path.Trim('"')); }
        catch { return ""; }
    }
}

/// <summary>PackDeck: opens, makes, tests and extracts archives (zip, 7z, rar, tar and more) with 7-Zip's engine, offline.</summary>
internal sealed class App(string? command, List<string> files) : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/PackDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        // (only when PackDeck is opened as a window: a right-click job starts at once)
        if (command is null) Updater.Start(this, e.Args, quiet: false, then: Begin);
        else
        {
            Theme.Apply(this);   // (a right-click job's windows in the chosen look too)
            Begin();
        }
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };
        CleanTemp(older: true);
        if (!File.Exists(Paths.SevenZipDll))
        {
            Dialog.Tell(null, "PackDeck is missing a part", "7-Zip's engine (Native\\7z.dll) should be next to PackDeck.exe, but it isn't. Publish PackDeck again.");
            Shutdown();
            return;
        }
        SetUpMenu();

        try
        {
            Dispatch();
            if (command is null) Updater.AfterStart(() => Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible));
        }
        catch (Exception ex)
        {
            Log.Write(ex, "Start " + command);
            Dialog.Tell(null, "Something went wrong", Jobs.Friendly(ex));
            Shutdown();
        }
    }

    /// <summary>The first start puts PackDeck in the right-click menu; a moved PackDeck.exe fixes the menu's paths.</summary>
    private static void SetUpMenu()
    {
        if (Paths.TestCopy) return;
        try
        {
            var s = Store.Current;
            if (!s.ShellAsked)
            {
                Shell.Install();
                Store.Update(x => { x.ShellAsked = true; x.ShellMenu = true; x.ShellVersion = Shell.MenuVersion; });
            }
            else if (s.ShellMenu && (!Shell.Installed || s.ShellVersion != Shell.MenuVersion))
            {
                Shell.Install();
                Store.Update(x => x.ShellVersion = Shell.MenuVersion);
            }
        }
        catch (Exception e) { Log.Write(e, "Right-click menu"); }
    }

    private void Dispatch()
    {
        switch (command)
        {
            case "--extract-here": Jobs.ExtractArchives(null, files, Where.Here); Shutdown(); return;
            case "--extract-folder": Jobs.ExtractArchives(null, files, Where.OwnFolder); Shutdown(); return;
            case "--extract": Jobs.ExtractArchives(null, files, Where.Choose); Shutdown(); return;
            case "--test": Jobs.TestArchives(null, files); Shutdown(); return;
            case "--add": Jobs.Pack(null, files, null); Shutdown(); return;
            case "--add-zip": Jobs.Pack(null, files, "zip"); Shutdown(); return;
            case "--add-7z": Jobs.Pack(null, files, "7z"); Shutdown(); return;
            case "--add-exe": Jobs.Pack(null, files, null, "exe"); Shutdown(); return;
            case "--convert": Jobs.Convert(null, files); Shutdown(); return;
            case "--hash": Jobs.HashFiles(null, files); Shutdown(); return;
        }
        // PackDeck.exe [files]: archives open in a window each; other files (dropped on the program) are packed
        var existing = files.Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
        var archives = existing.Where(f => File.Exists(f) && Names.IsArchive(f)).ToList();
        var others = existing.Except(archives).ToList();
        if (archives.Count == 0 && others.Count == 1 && File.Exists(others[0]))
        {
            // an archive with an unusual name: try it
            archives.Add(others[0]);
            others.Clear();
        }
        if (others.Count > 0 && archives.Count == 0)
        {
            Jobs.Pack(null, others, null);
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        if (archives.Count == 0) { new MainWindow(null).Show(); return; }
        foreach (var a in archives.Take(8)) new MainWindow(a).Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanTemp(older: false);
        base.OnExit(e);
    }

    /// <summary>Removes this run's files under %Temp%\PackDeck (older: also other runs' from more than a day ago).</summary>
    private static void CleanTemp(bool older)
    {
        try
        {
            if (!Directory.Exists(Paths.Temp)) return;
            foreach (var dir in new DirectoryInfo(Paths.Temp).EnumerateDirectories())
            {
                var mine = dir.Name.StartsWith(Environment.ProcessId + "-", StringComparison.Ordinal);
                if (older ? dir.LastWriteTime < DateTime.Now.AddDays(-1) || Gone(dir.Name) : mine)
                    try { dir.Delete(true); } catch { }
            }
        }
        catch (Exception e) { Log.Write(e, "Temp cleanup"); }
    }

    /// <summary>True when the folder's PackDeck run ("&lt;pid&gt;-…") isn't running any more (it was ended without cleaning up).</summary>
    private static bool Gone(string folder)
    {
        if (!int.TryParse(folder.Split('-')[0], out var pid) || pid == Environment.ProcessId) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.ProcessName.Equals("PackDeck", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return true; }   // no such process
        catch { return false; }
    }

    /// <summary>Gives a window Windows' dark title bar.</summary>
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) => Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(window).Handle);
}
