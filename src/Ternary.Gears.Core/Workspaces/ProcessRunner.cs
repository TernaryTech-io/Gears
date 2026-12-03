using System.Text;
using CliWrap;

namespace Ternary.Gears.Workspaces;

/// <summary>The result of a command: its exit code and combined output.</summary>
public sealed record ProcessResult(int ExitCode, string Output)
{
    /// <summary>Whether it exited with 0.</summary>
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs <c>dotnet</c> and <c>git</c> for project workspaces, streaming output to a log.</summary>
public static class ProcessRunner
{
    /// <summary>
    /// Runs <paramref name="executable"/> in <paramref name="workingDirectory"/>. Output lines go to
    /// <paramref name="log"/> as they arrive. A non-zero exit doesn't throw; check the result.
    /// </summary>
    /// <exception cref="OperationCanceledException">It ran longer than <paramref name="timeout"/> (the process is killed).</exception>
    public static async Task<ProcessResult> RunAsync(
        string executable, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string?>? environment, TimeSpan timeout, Action<string>? log, CancellationToken token = default)
    {
        var output = new StringBuilder();
        var sync = new Lock();
        void Line(string line)
        {
            lock (sync)
                output.AppendLine(line);
            log?.Invoke(line);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutSource.CancelAfter(timeout);
        var env = new Dictionary<string, string?>
        {
            ["DOTNET_NOLOGO"] = "1",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
            // Gears' own environment must not leak into the generated app.
            ["ASPNETCORE_ENVIRONMENT"] = null,
            ["DOTNET_ENVIRONMENT"] = null
        };
        // Nor its settings given as environment variables (a container's Gears database connection
        // string, for one): builds and gears-db commands run the project's own code.
        foreach (var name in System.Environment.GetEnvironmentVariables().Keys.OfType<string>())
            if (name.StartsWith("Gears__", StringComparison.OrdinalIgnoreCase) || name.StartsWith("TernaryData__", StringComparison.OrdinalIgnoreCase))
                env[name] = null;
        if (environment is not null)
            foreach (var (key, value) in environment)
                env[key] = value;

        var result = await Cli.Wrap(executable)
            .WithArguments(arguments)
            .WithWorkingDirectory(workingDirectory)
            .WithEnvironmentVariables(env)
            .WithValidation(CommandResultValidation.None)
            .WithStandardOutputPipe(PipeTarget.ToDelegate(Line))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(Line))
            .ExecuteAsync(timeoutSource.Token);
        return new ProcessResult(result.ExitCode, output.ToString());
    }
}
