using System.Text.Json;
using Microsoft.Extensions.Options;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>The result of one <c>gears-db</c> category line.</summary>
public sealed record DatabaseStep(string Category, string Operation, bool Succeeded, bool Changed);

/// <summary>
/// A project's git repository on the server: the generated solution, <c>.gears/model.json</c>
/// (the spec) and the developer's code. Creates it from the <c>gears-solution</c> template,
/// writes generated code, builds, runs database commands in the generated app, and commits.
/// </summary>
/// <remarks>Not thread-safe per project: <see cref="BuildQueue"/> runs one job per project at a time.</remarks>
public sealed class ProjectWorkspace(IOptions<WorkspaceOptions> options)
{
    /// <summary>The spec's path in the repository.</summary>
    public const string SpecPath = ".gears/model.json";

    /// <summary>The header line in generated model files (D2: developers may edit declarations).</summary>
    public const string HeaderNote = "Edit model declarations here or in the Gears Studio; Gears reads them back. Put behavior in the partial class file.";

    private WorkspaceOptions Options => options.Value;

    /// <summary>The repository folder of <paramref name="project"/>.</summary>
    public string Root(GearsProject project) => Path.GetFullPath(Path.Combine(Options.RepositoriesPath, project.Slug));

    /// <summary>The model library's folder.</summary>
    public string ModelsFolder(GearsProject project) => Path.Combine(Root(project), "src", $"{project.RootNamespace}.Models");

    /// <summary>The spec's assembly name, matching the model library project.</summary>
    public static string AssemblyName(GearsProject project) => $"{project.RootNamespace}.Models";

    /// <summary>Whether the repository exists.</summary>
    public bool Exists(GearsProject project) => Directory.Exists(Path.Combine(Root(project), ".git"));

    /// <summary>
    /// Creates the repository from the template, with an empty spec, and commits it. Does nothing
    /// when it exists.
    /// </summary>
    /// <returns>The head commit.</returns>
    public async Task<string> EnsureCreatedAsync(GearsProject project, GearsUser author, Action<string>? log, CancellationToken token = default)
    {
        if (Exists(project))
            return await HeadAsync(project, token);
        var root = Root(project);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new GearsException(GearsError.Conflict, $"The folder {root} exists but isn't a Gears repository. Move it away first.");

        log?.Invoke($"Creating the repository at {root} from the gears-solution template.");
        TemplateEngine.Instantiate(Path.Combine(Options.TemplatesPath, "gears-solution"), root, project.RootNamespace, new Dictionary<string, string>
        {
            ["provider"] = project.Provider.ToString(),
            ["ternaryDataVersion"] = TernaryDataVersion(),
            ["packageFeed"] = Feed()
        });
        var spec = CodeAssembly.Create(AssemblyName(project)).WithVersion(1, 0, 0).AsRecordLibrary();
        WriteSpec(project, spec);

        await GitAsync(project, ["init", "--initial-branch=main"], log, token);
        await CommitAsync(project, author, "Create project from the gears-solution template", log, token);
        return await HeadAsync(project, token);
    }

    /// <summary>
    /// Moves a deleted project's repository to <c>.deleted/</c> under the repositories folder, so
    /// it can be recovered and its slug reused.
    /// </summary>
    public void Archive(GearsProject project)
    {
        var root = Root(project);
        if (!Directory.Exists(root))
            return;
        var archive = Path.Combine(Path.GetFullPath(Options.RepositoriesPath), ".deleted", $"{project.Slug}-{DateTime.UtcNow:yyyyMMddHHmmss}");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        Directory.Move(root, archive);
    }

    /// <summary>The spec at the working copy (the head, between jobs).</summary>
    public CodeAssembly ReadSpec(GearsProject project)
        => CodeSpecJson.LoadFile(Path.Combine(Root(project), SpecPath)).GetValueOrThrow();

    /// <summary>Writes <paramref name="spec"/> to <see cref="SpecPath"/>.</summary>
    public void WriteSpec(GearsProject project, CodeAssembly spec)
    {
        var path = Path.Combine(Root(project), SpecPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CodeSpecJson.SaveFile(spec, path);
    }

    /// <summary>
    /// Generates the spec's C# into <c>Models/Generated</c> (stale generated files are deleted)
    /// and scaffolds a partial class file in <c>Models/</c> for each new record.
    /// </summary>
    /// <exception cref="GearsException">The spec doesn't generate (diagnostics in the message).</exception>
    public CodeWriteResult WriteCode(GearsProject project, CodeAssembly spec)
    {
        var generated = CSharpGenerator.Generate(spec, new CodeGenerationOptions { IncludeProject = false, HeaderNote = HeaderNote, EndOfLine = "\n" });
        if (!generated.Success)
            throw new GearsException(GearsError.Validation, $"The model doesn't generate: {generated}");
        var written = CodeWriter.WriteTo(Path.Combine(ModelsFolder(project), "Models", "Generated"), generated.Value!, new CodeWriterOptions
        {
            WriteProject = false,
            ScaffoldPartials = true,
            ScaffoldDirectory = ".."
        });
        return written.Success
            ? written.Value!
            : throw new GearsException(GearsError.Conflict, $"The generated code couldn't be written: {written}");
    }

    /// <summary><c>dotnet build</c> of the solution.</summary>
    public Task<ProcessResult> BuildAsync(GearsProject project, Action<string>? log, CancellationToken token = default)
        => DotnetAsync(project, ["build", $"{project.RootNamespace}.slnx", "-nologo", "-v", "quiet", "-clp:NoSummary", "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);

    /// <summary>
    /// Runs <c>gears-db <paramref name="command"/></c> in the generated API host against
    /// <paramref name="connectionString"/>. The solution must be built.
    /// </summary>
    public async Task<(ProcessResult Result, List<DatabaseStep> Steps)> DatabaseAsync(
        GearsProject project, string command, string? connectionString, Action<string>? log, CancellationToken token = default, params string[] arguments)
    {
        var migrations = Path.Combine(ModelsFolder(project), "Migrations").Replace('\\', '/');
        string[] args = ["run", "--project", Path.Combine("src", $"{project.RootNamespace}.Api"), "--no-build", "--", "gears-db", command, .. arguments, "--migrations-root", migrations];
        var environment = new Dictionary<string, string?>
        {
            ["TernaryData__DataSources__Database__Provider"] = project.Provider.ToString(),
            ["TernaryData__DataSources__Database__ConnectionString"] = connectionString ?? string.Empty
        };
        var result = await DotnetAsync(project, args, environment, log, token);
        List<DatabaseStep> steps = [];
        foreach (var line in result.Output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('{')))
        {
            try
            {
                if (JsonSerializer.Deserialize<DatabaseStep>(line, new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { } step)
                    steps.Add(step);
            }
            catch (JsonException)
            {
                // Some other JSON-looking log line.
            }
        }
        return (result, steps);
    }

    /// <summary>Stages everything and commits as <paramref name="author"/>. Returns the new head, or the old one when nothing changed.</summary>
    public async Task<string> CommitAsync(GearsProject project, GearsUser author, string message, Action<string>? log, CancellationToken token = default)
    {
        await GitAsync(project, ["add", "-A"], log, token);
        var status = await GitAsync(project, ["status", "--porcelain"], null, token);
        if (string.IsNullOrWhiteSpace(status.Output))
            return await HeadAsync(project, token);
        await GitAsync(project, ["-c", $"user.name={author.Name}", "-c", $"user.email={author.Email}", "commit", "-q", "-m", message], log, token);
        return await HeadAsync(project, token);
    }

    /// <summary>The head commit's id.</summary>
    public async Task<string> HeadAsync(GearsProject project, CancellationToken token = default)
        => (await GitAsync(project, ["rev-parse", "HEAD"], null, token)).Output.Trim();

    /// <summary>Throws away uncommitted changes, going back to <paramref name="commit"/> (the head by default).</summary>
    public async Task ResetAsync(GearsProject project, Action<string>? log, CancellationToken token = default, string commit = "HEAD")
    {
        await GitAsync(project, ["reset", "-q", "--hard", commit], log, token);
        await GitAsync(project, ["clean", "-q", "-fd"], log, token);
    }

    /// <summary>The spec as committed at <paramref name="commit"/>.</summary>
    public async Task<CodeAssembly> ReadSpecAtAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var json = (await GitAsync(project, ["show", $"{commit}:{SpecPath}"], null, token)).Output;
        return CodeSpecJson.Deserialize(json).GetValueOrThrow();
    }

    /// <summary>
    /// Writes a bundle of <c>main</c> to <paramref name="file"/>: everything, or only the commits
    /// after <paramref name="since"/>. Returns <see langword="false"/> when there's nothing after it.
    /// </summary>
    public async Task<bool> CreateBundleAsync(GearsProject project, string file, string? since, CancellationToken token = default)
    {
        var head = await HeadAsync(project, token);
        if (since == head)
            return false;
        // A base the server doesn't have (or isn't in main's history) gets the full history.
        var range = since is not null && await IsAncestorAsync(project, since, head, token) ? $"{since}..main" : "main";
        await GitAsync(project, ["bundle", "create", "-q", file, range], null, token);
        return true;
    }

    /// <summary>
    /// Fetches the <c>HEAD</c> of a pushed bundle into <c>refs/gears/incoming</c> and returns its
    /// commit. The bundle must build on commits the repository has.
    /// </summary>
    /// <exception cref="GearsException">The bundle is invalid or doesn't apply.</exception>
    public async Task<string> FetchBundleAsync(GearsProject project, string file, CancellationToken token = default)
    {
        var verify = await ProcessRunner.RunAsync(Options.Git, ["bundle", "verify", "-q", file], Root(project), null, Options.CommandTimeout, null, token);
        if (!verify.Succeeded)
            throw new GearsException(GearsError.Validation, $"The pushed bundle doesn't apply to this repository: {verify.Output.Trim()} Pull, then push again.");
        await GitAsync(project, ["fetch", "-q", file, "+HEAD:refs/gears/incoming"], null, token);
        return (await GitAsync(project, ["rev-parse", "refs/gears/incoming"], null, token)).Output.Trim();
    }

    /// <summary>Whether <paramref name="ancestor"/> is in <paramref name="commit"/>'s history.</summary>
    public async Task<bool> IsAncestorAsync(GearsProject project, string ancestor, string commit, CancellationToken token = default)
        => (await ProcessRunner.RunAsync(Options.Git, ["merge-base", "--is-ancestor", ancestor, commit], Root(project), null, Options.CommandTimeout, null, token)).Succeeded;

    /// <summary>Moves <c>main</c> and the working copy forward to <paramref name="commit"/>.</summary>
    public Task FastForwardAsync(GearsProject project, string commit, CancellationToken token = default)
        => GitAsync(project, ["merge", "-q", "--ff-only", commit], null, token);

    /// <summary>The generated model files in the working copy (<c>Models/Generated/**/*.g.cs</c>), with paths relative to it.</summary>
    public IReadOnlyList<CodeSourceFile> GeneratedSources(GearsProject project)
    {
        var folder = Path.Combine(ModelsFolder(project), "Models", "Generated");
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.g.cs", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(f => new CodeSourceFile(Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllText(f)))];
    }

    /// <summary>The recent commits: id, author, date and subject.</summary>
    public async Task<IReadOnlyList<(string Commit, string Author, DateTimeOffset Date, string Subject)>> LogAsync(GearsProject project, int count, CancellationToken token = default)
    {
        var output = (await GitAsync(project, ["log", $"-{count}", "--format=%H%x1f%an%x1f%aI%x1f%s"], null, token)).Output;
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\x1f'))
            .Where(parts => parts.Length == 4)
            .Select(parts => (parts[0], parts[1], DateTimeOffset.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture), parts[3]))];
    }

    private async Task<ProcessResult> GitAsync(GearsProject project, string[] args, Action<string>? log, CancellationToken token)
    {
        var result = await ProcessRunner.RunAsync(Options.Git, args, Root(project), null, Options.CommandTimeout, log, token);
        if (!result.Succeeded)
            throw new GearsException(GearsError.Conflict, $"git {args[0]} failed: {result.Output.Trim()}");
        return result;
    }

    private Task<ProcessResult> DotnetAsync(GearsProject project, string[] args, IReadOnlyDictionary<string, string?>? environment, Action<string>? log, CancellationToken token)
        => ProcessRunner.RunAsync(Options.Dotnet, args, Root(project), environment, Options.CommandTimeout, log, token);

    /// <summary>The feed for generated <c>nuget.config</c> files: a folder as an absolute path with forward slashes.</summary>
    private string Feed()
        => Uri.TryCreate(Options.PackageFeed, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? Options.PackageFeed
            : Path.GetFullPath(Options.PackageFeed).Replace('\\', '/');

    /// <summary>The configured version, or the newest Ternary.Data.Core package in a folder feed.</summary>
    private string TernaryDataVersion()
    {
        if (!string.IsNullOrWhiteSpace(Options.TernaryDataVersion))
            return Options.TernaryDataVersion;
        var folder = Path.GetFullPath(Options.PackageFeed);
        if (!Directory.Exists(folder))
            throw new GearsException(GearsError.Conflict, $"Set Gears:Workspaces:TernaryDataVersion, or point Gears:Workspaces:PackageFeed at a folder with the Ternary.Data packages (build/pack-local.ps1).");
        const string prefix = "Ternary.Data.Core.";
        var newest = new DirectoryInfo(folder).GetFiles(prefix + "*.nupkg")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new GearsException(GearsError.Conflict, $"There's no Ternary.Data.Core package in {folder}. Run build/pack-local.ps1.");
        return newest.Name[prefix.Length..^".nupkg".Length];
    }
}
