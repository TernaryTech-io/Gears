using System.Diagnostics;
using System.Text.Json;
using Ternary.Gears.Hosting;

namespace Ternary.Gears.Core.Tests;

/// <summary>Apps end with Gears: the job object they run in, and the records that end leftovers when Gears starts.</summary>
public class AppProcessTests
{
    /// <summary>A process that waits about a minute, standing in for an app.</summary>
    private static Process Waiting()
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1")
            : new ProcessStartInfo("sleep", "60");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        return Process.Start(start)!;
    }

    private static string Folder() => Path.Combine(Path.GetTempPath(), "ternary-gears-app-process-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Closing_the_job_ends_its_processes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Job objects are Windows'.");
        using var process = Waiting();
        try
        {
            var job = new ChildProcessJob();
            Assert.True(job.Active, job.Problem);
            Assert.Null(job.Add(process));
            Assert.False(process.HasExited);

            job.Dispose();

            Assert.True(process.WaitForExit(10_000), "The process outlived its job.");
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    [Fact]
    public void Leftover_apps_are_ended_when_Gears_starts()
    {
        var hosts = Folder();
        var development = Path.Combine(hosts, "shop", "development");
        var production = Path.Combine(hosts, "shop", "production");
        using var left = Waiting();
        using var other = Waiting();
        try
        {
            AppProcessRecord.Write(development, left);
            // A record whose process id was reused by a process that started at another time.
            AppProcessRecord.Write(production, other);
            var file = Path.Combine(production, AppProcessRecord.FileName);
            File.WriteAllText(file, JsonSerializer.Serialize(new { ProcessId = other.Id, StartedUtc = other.StartTime.ToUniversalTime().AddHours(-1) }));

            var ended = AppProcessRecord.EndLeftovers(hosts);

            Assert.Equal([$"{Path.Combine("shop", "development")} (process {left.Id})"], ended);
            Assert.True(left.WaitForExit(10_000));
            Assert.False(other.HasExited);
            Assert.False(File.Exists(Path.Combine(development, AppProcessRecord.FileName)));
            Assert.False(File.Exists(file));
            Assert.Empty(AppProcessRecord.EndLeftovers(hosts));
        }
        finally
        {
            foreach (var p in new[] { left, other })
                if (!p.HasExited)
                    p.Kill();
            Directory.Delete(hosts, recursive: true);
        }
    }

    [Fact]
    public void A_record_is_cleared_only_by_its_own_process()
    {
        var folder = Folder();
        using var process = Waiting();
        try
        {
            AppProcessRecord.Write(folder, process);
            AppProcessRecord.Clear(folder, process.Id + 1);
            Assert.True(File.Exists(Path.Combine(folder, AppProcessRecord.FileName)));
            AppProcessRecord.Clear(folder, process.Id);
            Assert.False(File.Exists(Path.Combine(folder, AppProcessRecord.FileName)));
        }
        finally
        {
            process.Kill();
            Directory.Delete(folder, recursive: true);
        }
    }
}
