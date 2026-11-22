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
/// <param name="HasWorker">Whether the project has a Worker (at the head of Development).</param>
/// <param name="Commit">The environment's commit, which the pipelines were read at.</param>
/// <param name="Pipelines">The pipelines' names.</param>
/// <param name="Unreadable">Pipeline files that aren't valid JSON, with why.</param>
/// <param name="Workers">The workers, with their settings in this environment.</param>
public sealed record EnvironmentWorkers(bool HasWorker, string? Commit, IReadOnlyList<string> Pipelines,
    IReadOnlyList<string> Unreadable, IReadOnlyList<EnvironmentWorker> Workers);

/// <summary>
/// A project's Worker: adding it, and its workers' settings per environment
/// (<see cref="GearsWorkerSetting"/>). <see cref="AppHostManager"/> runs it.
/// </summary>
public sealed class ProjectWorkers(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses,
    IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>Whether the project has a Worker.</summary>
    public bool HasWorker(GearsProject project) => workspace.Exists(project) && WorkerProject.Exists(workspace.Root(project), project.RootNamespace);

    /// <summary>
    /// Adds the project's Worker and commits it to Development, which has it at once (like the
    /// API Builder's settings, it needs no database change). Returns the commit.
    /// </summary>
    /// <exception cref="GearsException">The project has no repository yet, or already has a Worker.</exception>
    public async Task<string> AddAsync(GearsProject project, GearsUser user, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var head = await workspace.HeadAsync(project, token);
            if (!workspace.AddWorker(project))
                throw new GearsException(GearsError.Conflict, "The project already has a Worker.");
            var commit = await workspace.CommitAsync(project, user, "Add the Worker, which runs the project's pipelines", null, token);
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return commit;
        }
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
