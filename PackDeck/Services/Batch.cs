using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace PackDeck.Services;

/// <summary>
/// Explorer starts PackDeck once per selected file when a right-click command is used on many files. The first start for
/// a command collects the others' files through a pipe (until none arrive for a moment) and does the job for all of
/// them; the others hand over their file and exit before any window is made.
/// </summary>
internal static class Batch
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(700);

    /// <summary>All files for this command, or null when another PackDeck took them.</summary>
    public static List<string>? Gather(string command, IReadOnlyList<string> files)
    {
        var key = command + "-" + Environment.UserName + (Paths.TestCopy ? "-" + Hash(Paths.Data) : "");
        var pipe = "PackDeck-" + Hash(key);
        using var mutex = new Mutex(false, @"Local\PackDeck-batch-" + Hash(key));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            bool mine;
            try { mine = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { mine = true; }
            if (mine)
            {
                try { return Collect(pipe, files); }
                finally { mutex.ReleaseMutex(); }
            }
            if (Send(pipe, files)) return null;
            Thread.Sleep(150);   // the collector was just closing: try to become it
        }
        return [.. files];
    }

    private static List<string> Collect(string pipe, IReadOnlyList<string> first)
    {
        var all = new List<string>(first);
        var gate = new object();
        var last = DateTime.UtcNow;
        using var stop = new CancellationTokenSource();
        var listener = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(pipe, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(stop.Token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    while (await reader.ReadLineAsync(stop.Token) is { } line)
                        if (line.Length > 0) lock (gate) { all.Add(line); last = DateTime.UtcNow; }
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) { }
            }
        });
        // wait while files keep coming (Explorer starts one PackDeck per file, a few per second on a slow disk)
        while (true)
        {
            Thread.Sleep(100);
            lock (gate) if (DateTime.UtcNow - last > Quiet) break;
        }
        stop.Cancel();
        try { listener.Wait(1000); } catch { }
        lock (gate) return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Send(string pipe, IReadOnlyList<string> files)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            foreach (var f in files) writer.WriteLine(f);
            writer.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            return false;
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..12];
}
