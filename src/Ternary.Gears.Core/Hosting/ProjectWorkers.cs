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

/// <summary>An environment's workers: the pipelines at its commit, the pools they name, and its Workers.</summary>
/// <param name="HasWorker">Whether the project can run a Worker: it has a repository, so it has one.</param>
/// <param name="Commit">The environment's commit, which the pipelines were read at.</param>
/// <param name="Pipelines">The pipelines' names.</param>
/// <param name="Unreadable">Pipeline files that aren't valid JSON, with why.</param>
/// <param name="Workers">The pools the pipelines name, with the main Worker's settings for each.</param>
/// <param name="Configured">
/// The environment's Workers (Project-Build-Plan step 5), from its database; until one is saved,
/// the main Worker it starts with (<see cref="Saved"/> false).
/// </param>
/// <param name="Saved">Whether <paramref name="Configured"/> is what the environment's database has.</param>
/// <param name="Hosts">The heartbeats of the pools that run (or ran), by process.</param>
public sealed record EnvironmentWorkers(bool HasWorker, string? Commit, IReadOnlyList<string> Pipelines,
    IReadOnlyList<string> Unreadable, IReadOnlyList<EnvironmentWorker> Workers, IReadOnlyList<WorkerConfiguration> Configured, bool Saved,
    IReadOnlyList<WorkerHost> Hosts);

/// <summary>
/// A project's Worker: <c>src/{Namespace}.Worker</c> in its repository (Project-Build-Plan step
/// 4a), and each environment's Workers (step 5): processes of it, each with an id, the pools it
/// runs and its settings for each, kept in the environment's database, so one run elsewhere reads
/// them there. <see cref="AppHostManager"/> runs the ones Gears runs.
/// </summary>
public sealed class ProjectWorkers(ProjectWorkspace workspace, EnvironmentService environments, LicenseService licenses, IDataSourceProvider<IGearsRecord, Key> db,
    Automation.PipelineRuns runs)
{
    /// <summary>Whether the project can have a Worker: any project with a repository has one.</summary>
    public bool HasWorker(GearsProject project) => workspace.Exists(project);

    /// <summary>
    /// What the repository's Worker builds with (Project-Build-Plan step 4a): the node projects in
    /// <c>nodes/</c> it references, and the packages kept in <c>.gears/nodes</c>.
    /// </summary>
    public (IReadOnlyList<string> NodeProjects, IReadOnlyList<string> Packages) BuildsWith(GearsProject project)
    {
        if (!workspace.Exists(project))
            return ([], []);
        var root = workspace.Root(project);
        return ([.. WorkerProject.NodeProjects(root).Select(p => p.Path)],
            [.. WorkerProject.KeptPackages(root, project.RootNamespace).Packages.Select(p => $"{p.Id} {p.Version}")]);
    }

    /// <summary>The environment's pools (from the pipelines at its commit) and Workers.</summary>
    public async Task<EnvironmentWorkers> GetAsync(GearsProject project, EnvironmentSlug kind, CancellationToken token = default)
    {
        var commit = environments.Info(project, kind).AppliedCommit;
        var (pipelines, unreadable) = commit is null ? ([], []) : await PipelinesAtAsync(project, commit, token);
        var (configured, hosts) = await runs.WorkersAsync(project, kind, token);
        var saved = configured.Count > 0;
        if (!saved)
            configured = [StartingWorker(project, kind)];
        var main = configured.FirstOrDefault(w => w.Id == WorkerConfiguration.MainId);
        var pools = pipelines
            .SelectMany(p => p.Nodes.Select(n => (Worker: n.Worker, Node: WorkItem.NodeKeyOf(p.Name, n.Id))))
            .GroupBy(n => n.Worker, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var settings = main?.For(g.Key) ?? new PoolSettings();
                return new EnvironmentWorker(g.Key, settings.Enabled, settings.Concurrency, settings.BatchSize, [.. g.Select(n => n.Node)]);
            })
            .ToList();
        return new EnvironmentWorkers(HasWorker(project), commit, [.. pipelines.Select(p => p.Name)], unreadable, pools, configured, saved, hosts);
    }

    /// <summary>
    /// Saves pools' settings on the environment's main Worker (as the Environment page sets them).
    /// They apply when it next starts.
    /// </summary>
    /// <exception cref="GearsException">A setting is out of range, or the environment has no database or build yet.</exception>
    public async Task SaveAsync(GearsProject project, EnvironmentSlug kind, IReadOnlyList<EnvironmentWorkerChange> changes, CancellationToken token = default)
    {
        var main = await WorkerAsync(project, kind, WorkerConfiguration.MainId, token) ?? StartingWorker(project, kind);
        var settings = new Dictionary<string, PoolSettings>(main.Settings, StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            if (string.IsNullOrWhiteSpace(change.Name))
                throw new GearsException(GearsError.Validation, "A worker has no name.");
            settings[change.Name] = new PoolSettings(change.Enabled, change.Concurrency, change.BatchSize);
        }
        await SaveWorkerAsync(project, kind, main with { Settings = settings }, token);
    }

    /// <summary>Adds one of the environment's Workers, or replaces the one with its id. A Worker Gears runs applies when it next starts.</summary>
    /// <exception cref="GearsException">It has problems (<see cref="WorkerConfiguration.Problems"/>), or the environment has no database or build yet.</exception>
    public async Task SaveWorkerAsync(GearsProject project, EnvironmentSlug kind, WorkerConfiguration worker, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (worker.Problems().FirstOrDefault() is { } problem)
            throw new GearsException(GearsError.Validation, problem);
        // The main Worker is saved with the others, so the environment's set is all in its database.
        var (saved, _) = await runs.WorkersAsync(project, kind, token);
        if (saved.Count == 0 && worker.Id != WorkerConfiguration.MainId)
            await runs.SaveWorkerAsync(project, kind, StartingWorker(project, kind), token);
        await runs.SaveWorkerAsync(project, kind, worker, token);
    }

    /// <summary>Removes one of the environment's Workers (stop it first, when Gears runs it); false when there was none.</summary>
    public async Task<bool> DeleteWorkerAsync(GearsProject project, EnvironmentSlug kind, string id, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        return await runs.DeleteWorkerAsync(project, kind, id, token);
    }

    /// <summary>One of the environment's Workers, from its database; the main one until any is saved.</summary>
    public async Task<WorkerConfiguration?> WorkerAsync(GearsProject project, EnvironmentSlug kind, string id, CancellationToken token = default)
    {
        var (saved, _) = await runs.WorkersAsync(project, kind, token);
        return saved.Count == 0 ? id == WorkerConfiguration.MainId ? StartingWorker(project, kind) : null : saved.FirstOrDefault(w => w.Id == id);
    }

    /// <summary>
    /// Makes sure the Worker <paramref name="id"/> is in the environment's database before its
    /// process starts (it reads itself there): the main one is saved the first time, from the
    /// pools' settings the environment had before Workers.
    /// </summary>
    /// <exception cref="GearsException">There's no Worker with that id.</exception>
    public async Task<WorkerConfiguration> EnsureAsync(GearsProject project, EnvironmentSlug kind, string id, CancellationToken token = default)
    {
        var (saved, _) = await runs.WorkersAsync(project, kind, token);
        if (saved.FirstOrDefault(w => w.Id == id) is { } found)
            return found;
        if (saved.Count > 0 || id != WorkerConfiguration.MainId)
            throw new GearsException(GearsError.NotFound, $"There's no Worker '{id}' in {environments.Info(project, kind).Name}.");
        var main = StartingWorker(project, kind);
        await runs.SaveWorkerAsync(project, kind, main, token);
        return main;
    }

    // The main Worker an environment starts with: every pool, with the settings it had before Workers.
    private WorkerConfiguration StartingWorker(GearsProject project, EnvironmentSlug kind)
        => WorkerConfiguration.Main(Saved(project, kind).ToDictionary(s => s.Key, s => new PoolSettings(s.Value.Enabled, s.Value.Concurrency, s.Value.BatchSize),
            StringComparer.OrdinalIgnoreCase));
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
