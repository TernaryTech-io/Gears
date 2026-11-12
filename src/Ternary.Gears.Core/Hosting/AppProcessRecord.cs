using System.Diagnostics;
using System.Text.Json;

namespace Ternary.Gears.Hosting;

/// <summary>
/// Which process runs an environment's app, kept next to its copies (<c>process.json</c>) while it
/// runs: its id and when it started, which together name one process even after the id is reused.
/// When Gears starts, <see cref="EndLeftovers"/> ends any app a Gears that didn't stop cleanly left
/// running (one outside a job object, <see cref="ChildProcessJob"/>, or from before them).
/// </summary>
internal static class AppProcessRecord
{
    /// <summary>The file's name, in an environment's hosts folder.</summary>
    public const string FileName = "process.json";

    private static readonly TimeSpan SameStart = TimeSpan.FromSeconds(2);

    private sealed record Entry(int ProcessId, DateTime StartedUtc);

    /// <summary>Notes that <paramref name="process"/> (started) runs the app whose hosts folder is <paramref name="folder"/>.</summary>
    public static void Write(string folder, Process process)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(new Entry(process.Id, process.StartTime.ToUniversalTime())));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Without it, only the job object ends the app with Gears.
        }
    }

    /// <summary>Forgets the folder's process, if it's <paramref name="processId"/> (a newer app may have replaced it).</summary>
    public static void Clear(string folder, int processId)
    {
        try
        {
            var file = Path.Combine(folder, FileName);
            if (File.Exists(file) && JsonSerializer.Deserialize<Entry>(File.ReadAllText(file))?.ProcessId == processId)
                File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // EndLeftovers checks the start time, so a stale file ends nothing else.
        }
    }

    /// <summary>
    /// Ends the processes the records under <paramref name="hostsPath"/> name that are still
    /// running, and removes the records. Returns what it ended, for the log.
    /// </summary>
    public static List<string> EndLeftovers(string hostsPath)
    {
        List<string> ended = [];
        if (!Directory.Exists(hostsPath))
            return ended;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(hostsPath, FileName, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ended;
        }
        foreach (var file in files)
        {
            try
            {
                if (JsonSerializer.Deserialize<Entry>(File.ReadAllText(file)) is { } entry && End(entry))
                    ended.Add($"{Path.GetRelativePath(hostsPath, Path.GetDirectoryName(file)!)} (process {entry.ProcessId})");
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                // Left for the next start.
            }
        }
        return ended;
    }

    private static bool End(Entry entry)
    {
        try
        {
            using var process = Process.GetProcessById(entry.ProcessId);
            // A reused id names a process that started at another time: not ours.
            if ((process.StartTime.ToUniversalTime() - entry.StartedUtc).Duration() > SameStart)
                return false;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10_000);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Gone already, or not ours to end.
            return false;
        }
    }
}
