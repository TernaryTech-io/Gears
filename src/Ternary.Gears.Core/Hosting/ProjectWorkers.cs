using System.Text.Json;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Hosting;

/// <summary>One of an environment's workers: how it runs there.</summary>
/// <param name="Name">The worker's name, as the pipelines' nodes give it.</param>
/// <param name="Enabled">Whether it runs in the environment.</param>
/// <param name="Concurrency">Items it runs at once.</param>
/// <param name="BatchSize">Items it claims at once.</param>
/// <param name="Nodes">The nodes it runs, as <c>pipeline/node</c>.</param>
public sealed record EnvironmentWorker(string Name, bool Enabled, int Concurrency, int BatchSize, IReadOnlyList<string> Nodes);

/// <summary>A change to a worker's settings.</summary>
public sealed record EnvironmentWorkerChange(string Name, bool Enabled, int Concurrency, int BatchSize);

/// <summary>An environment's workers: the pipelines at its commit, and the workers they name.</summary>
/// <param name="HasWorker">Whether the project can run a Worker: it has a repository, so Gears generates one.</param>
/// <param name="Commit">The environment's commit, which the pipelines were read at.</param>
/// <param name="Pipelines">The pipelines' names.</param>
/// <param name="Unreadable">Pipeline files that aren't valid JSON, with why.</param>
/// <param name="Workers">The workers, with their settings in this environment.</param>
public sealed record EnvironmentWorkers(bool HasWorker, string? Commit, IReadOnlyList<string> Pipelines,
    IReadOnlyList<string> Unreadable, IReadOnlyList<EnvironmentWorker> Workers);

/// <summary>
/// A project's Worker: the one Gears generates outside the repository (decision 30), its
/// workers' settings per environment (<see cref="GearsWorkerSetting"/>), and moving the node
/// types of a Worker still in the repository into a node project (decision 31).
/// <see cref="AppHostManager"/> runs it.
/// </summary>
public sealed class ProjectWorkers(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses,
    NodeCatalogs catalogs, IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>Whether the project can have a Worker: Gears generates one for any project with a repository.</summary>
    public bool HasWorker(GearsProject project) => workspace.Exists(project);

    /// <summary>Whether the project still has a Worker in its repository (<c>src/{Namespace}.Worker</c>), from before decision 30.</summary>
    public bool InRepository(GearsProject project) => workspace.Exists(project) && WorkerProject.Exists(workspace.Root(project), project.RootNamespace);

    /// <summary>The node project a moved Worker's node types go to, from the repository's root.</summary>
    public static string MovedFolder(string rootNamespace) => $"nodes/{rootNamespace}.Nodes";

    /// <summary>
    /// Starts a run that moves the node types of the Worker in the repository into a node
    /// project at <see cref="MovedFolder"/>, packs it into <c>.gears/nodes</c>, and removes the
    /// Worker from the repository. It's committed to Development only once the generated Worker
    /// lists every node type it listed before; otherwise nothing changes.
    /// </summary>
    /// <exception cref="GearsException">There's no Worker in the repository, the node project's folder is taken, or a build is running.</exception>
    public async Task<BuildRun> MoveAsync(GearsProject project, GearsUser user)
    {
        licenses.EnsureWritable();
        if (!InRepository(project))
            throw new GearsException(GearsError.Conflict, "The project has no Worker in its repository to move.");
        var root = workspace.Root(project);
        var ns = project.RootNamespace;
        var target = Path.Combine(root, MovedFolder(ns).Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(target))
            throw new GearsException(GearsError.Conflict, $"{MovedFolder(ns)} is there already. Move or rename it first.");
        var projectLock = await queue.LockAsync(project);
        try
        {
            return queue.Start(project, user, "Move the Worker's node types into a node project", projectLock, context => MoveAsync(project, user, root, target, context));
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    private async Task<BuildOutcome> MoveAsync(GearsProject project, GearsUser user, string root, string target, BuildContext context)
    {
        var ns = project.RootNamespace;
        var head = await workspace.HeadAsync(project, context.Token);
        async Task<BuildOutcome> Undo(string why)
        {
            context.Log(why);
            context.Log("Nothing was changed.");
            await workspace.ResetAsync(project, null, context.Token);
            // Its build output is ignored by git, so the reset leaves it.
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            return new BuildOutcome(BuildStatus.Failed);
        }
        async Task<(NodeCatalog? Catalog, string? Json, string? Problem)> DescribeAsync()
        {
            var (build, folder, packages) = await workspace.BuildGeneratedWorkerAsync(project, EnvironmentSlug.Development, root, context.Log, context.Token);
            foreach (var problem in packages.Problems)
                context.Log($"  {problem}");
            if (!build.Succeeded)
                return (null, null, "The Worker didn't build.");
            try
            {
                var (catalog, json) = await catalogs.TryDescribeGeneratedAsync(project, folder, context.Token);
                return (catalog, json, null);
            }
            catch (GearsException ex)
            {
                return (null, null, ex.Message);
            }
        }
        static List<string> Own(NodeCatalog catalog) => [.. NodeCatalogs.WithStandard(catalog).Where(t => !t.Standard).Select(t => t.Key)];

        // What the Worker has now, with the repository's Worker compiled in.
        context.Log("Listing the Worker's node types as they are.");
        var (before, _, beforeProblem) = await DescribeAsync();
        if (before is null)
            return await Undo(beforeProblem!);
        var had = Own(before);
        context.Log($"  {(had.Count == 0 ? "It has none of its own." : $"Its own: {string.Join(", ", had)}.")}");

        // The node project: the template (without its example), the models by reference, and the Worker's own code.
        var legacy = WorkerProject.Folder(root, ns);
        var name = $"{ns}.Nodes";
        foreach (var (path, text) in workspace.NodeProjectFiles(project, name).Where(f => f.Path != "Nodes/GreetingNode.cs"))
        {
            var file = Path.Combine(target, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, path == $"{name}.csproj"
                ? text.Replace("</Project>", $"  <ItemGroup>\n    <!-- The project's models, by type: the Worker has their project. -->\n    <ProjectReference Include=\"..\\..\\src\\{ns}.Models\\{ns}.Models.csproj\" />\n  </ItemGroup>\n\n</Project>", StringComparison.Ordinal)
                : text);
        }
        string[] owned = ["GearsWorker.cs", "GearsWork.cs", WorkerProject.DataFile, WorkerProject.DatabasesFile, "Directory.Build.targets", $"{ns}.Worker.csproj", "Program.cs"];
        List<string> moved = [], leftOut = [];
        foreach (var file in Directory.EnumerateFiles(legacy, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(legacy, file);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            if (parts[0] is "bin" or "obj" || owned.Contains(relative))
                continue;
            if (!relative.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                leftOut.Add(relative.Replace('\\', '/'));
                continue;
            }
            var copy = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
            moved.Add(relative.Replace('\\', '/'));
        }
        context.Log(moved.Count == 0 ? "  No code of its own to move." : $"  Moved {string.Join(", ", moved)} to {MovedFolder(ns)}.");
        if (leftOut.Count > 0)
            context.Log($"  Left out (a node package carries code only): {string.Join(", ", leftOut)}.");

        // Program.cs registered the node types' services: they belong in an IGearsNodeServices class now.
        var program = Path.Combine(legacy, "Program.cs");
        if (File.Exists(program) && ProgramRegistersServices(File.ReadAllText(program)))
        {
            File.WriteAllText(Path.Combine(target, "NodeServices.cs"), $$"""
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;
                using Ternary.Gears.Pipelines;

                namespace {{name}};

                /// <summary>
                /// The services the node types take. Gears moved this project out of the Worker, whose
                /// Program.cs is below: put its registrations in Register.
                /// </summary>
                public sealed class NodeServices : IGearsNodeServices
                {
                    public void Register(IServiceCollection services, IConfiguration configuration)
                    {
                    }
                }

                /*
                {{File.ReadAllText(program).Replace("*/", "* /")}}
                */

                """);
            context.Log($"  Program.cs registered services: its code is in {MovedFolder(ns)}/NodeServices.cs, to move into Register. Until then, a node type that needs them fails.");
        }

        // Packed into .gears/nodes, and the Worker out of the repository.
        context.Log($"Packing {name}.");
        var (pack, bytes) = await workspace.PackNodeProjectAsync(target, context.Log, context.Token);
        if (!pack.Succeeded || bytes is null)
            return await Undo("The node project didn't pack.");
        NodePackage package;
        try { package = NodePackageFile.Read(bytes, ns); }
        catch (GearsException ex) { return await Undo(ex.Message); }
        var packages = Path.Combine(root, NodePackageFile.Folder.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(packages);
        await File.WriteAllBytesAsync(Path.Combine(packages, NodePackageFile.FileName(package.Id)), bytes, context.Token);
        WorkerProject.Remove(root, ns);

        context.Log("Building the Worker with the package.");
        var (after, json, afterProblem) = await DescribeAsync();
        if (after is null)
            return await Undo(afterProblem!);
        var missing = had.Except(Own(after), StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
            return await Undo($"The package doesn't have {string.Join(", ", missing)}, which the Worker had.");

        var commit = await workspace.CommitAsync(project, user, $"Move the Worker's node types into the node project {MovedFolder(ns)}", null, context.Token);
        if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
            environments.MarkApplied(project, EnvironmentSlug.Development, commit);
        var kept = await catalogs.KeepAsync(project, commit, json!, context.Token);
        context.Log($"  The Worker is generated by Gears now, with {package.Id} {package.Version}. After a change in {MovedFolder(ns)}, run gears nodes push there.");
        return NodeCatalogs.Report(kept, context.Log) ? new BuildOutcome(BuildStatus.Warning, commit) : new BuildOutcome(BuildStatus.Succeeded, commit);
    }

    /// <summary>Whether a Worker's Program.cs does more than the template's: a call in its <c>configure</c> body.</summary>
    private static bool ProgramRegistersServices(string program)
    {
        var start = program.IndexOf("services =>", StringComparison.Ordinal);
        if (start < 0)
            return false;
        var open = program.IndexOf('{', start);
        var close = program.LastIndexOf('}');
        if (open < 0 || close <= open)
            return false;
        return program[(open + 1)..close].Split('\n').Select(l => l.Trim())
            .Any(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal));
    }

    /// <summary>The environment's workers, from the pipelines at its commit, with their settings there.</summary>
    public async Task<EnvironmentWorkers> GetAsync(GearsProject project, EnvironmentSlug kind, CancellationToken token = default)
    {
        var commit = environments.Info(project, kind).AppliedCommit;
        var (pipelines, unreadable) = commit is null ? ([], []) : await PipelinesAtAsync(project, commit, token);
        var saved = Saved(project, kind);
        var workers = pipelines
            .SelectMany(p => p.Nodes.Select(n => (Worker: n.Worker, Node: WorkItem.NodeKeyOf(p.Name, n.Id))))
            .GroupBy(n => n.Worker, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var setting = saved.GetValueOrDefault(g.Key);
                return new EnvironmentWorker(g.Key, setting?.Enabled ?? true, setting?.Concurrency ?? 4, setting?.BatchSize ?? 2000, [.. g.Select(n => n.Node)]);
            })
            .ToList();
        return new EnvironmentWorkers(HasWorker(project), commit, [.. pipelines.Select(p => p.Name)], unreadable, workers);
    }

    /// <summary>Saves workers' settings in the environment. They apply when its Worker next starts.</summary>
    /// <exception cref="GearsException">A setting is out of range.</exception>
    public void Save(GearsProject project, EnvironmentSlug kind, IReadOnlyList<EnvironmentWorkerChange> changes)
    {
        licenses.EnsureWritable();
        foreach (var change in changes)
        {
            if (string.IsNullOrWhiteSpace(change.Name))
                throw new GearsException(GearsError.Validation, "A worker has no name.");
            if (change.Concurrency is < 1 or > 256)
                throw new GearsException(GearsError.Validation, $"{change.Name} runs 1 to 256 items at once.");
            if (change.BatchSize is < 1 or > 100_000)
                throw new GearsException(GearsError.Validation, $"{change.Name} claims 1 to 100,000 items at once.");
        }
        var saved = Saved(project, kind);
        foreach (var change in changes)
        {
            var existing = saved.GetValueOrDefault(change.Name);
            var setting = existing ?? new GearsWorkerSetting { ProjectId = project.Id, Environment = kind.Value, Worker = change.Name };
            setting.Enabled = change.Enabled;
            setting.Concurrency = change.Concurrency;
            setting.BatchSize = change.BatchSize;
            if (existing is null) db.Insert(setting);
            else db.Update(setting);
        }
    }

    /// <summary>
    /// The Worker's configuration in the environment, as the process's environment variables:
    /// the workers that run (<c>Gears:Workers</c>) and each one's settings. With none enabled, a
    /// worker that doesn't exist, so the host runs nothing.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Configuration(EnvironmentWorkers workers)
    {
        var enabled = workers.Workers.Where(w => w.Enabled).ToList();
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Gears__Workers"] = enabled.Count == 0 ? "(none)" : string.Join(',', enabled.Select(w => w.Name))
        };
        foreach (var worker in enabled)
        {
            result[$"Gears__WorkerSettings__{worker.Name}__Concurrency"] = worker.Concurrency.ToString(System.Globalization.CultureInfo.InvariantCulture);
            result[$"Gears__WorkerSettings__{worker.Name}__BatchSize"] = worker.BatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return result;
    }

    /// <summary>The pipelines in <c>.gears/pipelines</c> at a commit, and the files that couldn't be read.</summary>
    public async Task<(IReadOnlyList<PipelineDefinition> Pipelines, IReadOnlyList<string> Unreadable)> PipelinesAtAsync(GearsProject project, string commit,
        CancellationToken token = default)
    {
        List<PipelineDefinition> pipelines = [];
        List<string> unreadable = [];
        foreach (var (path, text) in await workspace.ReadFilesAtAsync(project, commit, WorkerProject.PipelinesFolder, token))
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            try { pipelines.Add(PipelineDefinition.Parse(text)); }
            catch (JsonException ex) { unreadable.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
        }
        return (pipelines, unreadable);
    }

    private Dictionary<string, GearsWorkerSetting> Saved(GearsProject project, EnvironmentSlug kind)
        => db.Find<GearsWorkerSetting>(q => q.ToList()).Where(s => s.ProjectId == project.Id && s.Environment == kind.Value)
            .ToDictionary(s => s.Worker, StringComparer.OrdinalIgnoreCase);
}
