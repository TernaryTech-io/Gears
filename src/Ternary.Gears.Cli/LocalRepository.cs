using System.Text;
using CliWrap;

namespace Ternary.Gears.Cli;

/// <summary>A command's exit code and combined output.</summary>
public sealed record Output(int ExitCode, string Text)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs git and dotnet.</summary>
public static class Processes
{
    public static async Task<Output> RunAsync(string executable, IEnumerable<string> args, string directory, Action<string>? live = null,
        IReadOnlyDictionary<string, string?>? environment = null, CancellationToken token = default)
    {
        var text = new StringBuilder();
        var sync = new Lock();
        void Line(string line)
        {
            lock (sync)
                text.AppendLine(line);
            live?.Invoke(line);
        }
        var command = CliWrap.Cli.Wrap(executable).WithArguments(args).WithWorkingDirectory(directory)
            .WithValidation(CommandResultValidation.None)
            .WithStandardOutputPipe(PipeTarget.ToDelegate(Line))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(Line));
        if (environment is not null)
            command = command.WithEnvironmentVariables(environment);
        var result = await command.ExecuteAsync(token);
        return new Output(result.ExitCode, text.ToString());
    }
}

/// <summary>
/// A local clone of a Gears project. Which server and project it belongs to, and the last server
/// commit it synced with, live in the clone's own git config (<c>gears.server</c>,
/// <c>gears.project</c>, <c>gears.base</c>), so they're never committed.
/// </summary>
public sealed class LocalRepository(string root)
{
    public string Root { get; } = root;

    public static async Task<LocalRepository?> FindAsync(string directory, CancellationToken token = default)
    {
        var top = await Processes.RunAsync("git", ["rev-parse", "--show-toplevel"], directory, token: token);
        return top.Succeeded ? new LocalRepository(Path.GetFullPath(top.Text.Trim())) : null;
    }

    public Task<string?> ServerAsync(CancellationToken token = default) => ConfigAsync("gears.server", token);
    public Task<string?> ProjectAsync(CancellationToken token = default) => ConfigAsync("gears.project", token);
    public Task<string?> BaseAsync(CancellationToken token = default) => ConfigAsync("gears.base", token);

    public async Task<string?> ConfigAsync(string key, CancellationToken token = default)
    {
        var value = await Processes.RunAsync("git", ["config", "--local", "--get", key], Root, token: token);
        return value.Succeeded ? value.Text.Trim() : null;
    }

    public Task SetConfigAsync(string key, string value, CancellationToken token = default)
        => GitAsync(["config", "--local", key, value], token);

    public async Task<string> HeadAsync(CancellationToken token = default) => (await GitAsync(["rev-parse", "HEAD"], token)).Text.Trim();

    /// <summary>Uncommitted changes, one per line; empty when clean.</summary>
    public async Task<string[]> ChangesAsync(CancellationToken token = default)
        => (await GitAsync(["status", "--porcelain"], token)).Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task<int> CountAsync(string range, CancellationToken token = default)
        => int.TryParse((await GitAsync(["rev-list", "--count", range], token)).Text.Trim(), out var n) ? n : 0;

    /// <summary>The solution's root namespace, from <c>*.slnx</c> at the root.</summary>
    public string RootNamespace
        => Path.GetFileNameWithoutExtension(Directory.GetFiles(Root, "*.slnx").FirstOrDefault()
            ?? throw new CliException("This doesn't look like a Gears project: there's no .slnx at its root."));

    /// <summary>The generated model files, relative to <c>Models/Generated</c>.</summary>
    public List<SourceFile> GeneratedSources()
    {
        var folder = Path.Combine(Root, "src", $"{RootNamespace}.Models", "Models", "Generated");
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.g.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => new SourceFile(Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllText(f)))];
    }

    public async Task<Output> GitAsync(string[] args, CancellationToken token = default)
    {
        var result = await Processes.RunAsync("git", args, Root, token: token);
        return result.Succeeded ? result : throw new CliException($"git {args[0]} failed: {result.Text.Trim()}");
    }
}

/// <summary>An expected failure, shown to the user without a stack trace.</summary>
public sealed class CliException(string message) : Exception(message);
