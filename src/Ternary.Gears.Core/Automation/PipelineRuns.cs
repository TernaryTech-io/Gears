using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>A pipeline run in a list.</summary>
public sealed record RunSummary(Guid RunId, string Pipeline, string Status, DateTime Started, string? StartedBy, string? Commit);

/// <summary>A run's counts: its items by node and status, by node and output (the canvas), and its field results.</summary>
public sealed record RunDetail(Guid RunId, string Pipeline, string Status, DateTime Started, string? StartedBy, string? Commit,
    IReadOnlyList<RunNodeCount> Nodes, IReadOnlyList<OutputCount> Outputs, IReadOnlyList<RunFieldCount> Fields);

public sealed record RunNodeCount(string NodeId, string Status, int Count);

public sealed record RunFieldCount(string NodeId, string Field, string Status, int Count);

/// <summary>An item at a node: how it went, and its state as it arrived (<c>input</c>) or left (<c>output</c>).</summary>
public sealed record RunItem(Guid Id, string NodeId, string Status, string? Output, string? Message, int Attempt, SourceRef? Source,
    DateTime Created, DateTime? Started, DateTime? Finished, JsonObject Input, JsonObject? Result);

/// <summary>A page of a node's items, and how many it has.</summary>
public sealed record RunItemPage(IReadOnlyList<RunItem> Items, int Total);

/// <summary>A record's way through a run: its path (first node first), where its source record went, and the run's.</summary>
public sealed record RunItemPath(Guid RunId, string Pipeline, SourceRef? Source, IReadOnlyList<RunItem> Path, IReadOnlyList<LineageEntry> Lineage);

/// <summary>
/// An environment's pipeline runs, read and changed in its database (decision 34): the work tables
/// the Worker uses, through Core's database store with the work classes compiled on the server
/// (<see cref="ModelLibraries"/>). They show whether the Worker is running or not; a change
/// (a cancel) is picked up by its workers.
/// </summary>
public sealed class PipelineRuns(ModelLibraries libraries, EnvironmentService environments, ILoggerFactory loggers)
{
    /// <summary>The most items a page has.</summary>
    public const int MaxPage = 200;

    /// <summary>The most steps an item's path is followed back.</summary>
    public const int MaxPath = 500;

    private sealed record Opened(CompiledModels Models, string Connection, ServiceProvider Services, IWorkStore Store);

    private readonly ConcurrentDictionary<string, Opened> _opened = new();
    private readonly SemaphoreSlim _opening = new(1, 1);

    /// <summary>The runs in an environment, newest first: a pipeline's, or all. None when nothing has run there.</summary>
    public async Task<IReadOnlyList<RunSummary>> ListAsync(GearsProject project, EnvironmentSlug environment, string? pipeline, int take = 50,
        CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        try
        {
            return [.. (await store.ListRunsAsync(string.IsNullOrWhiteSpace(pipeline) ? null : pipeline, Math.Clamp(take, 1, 200), token)).Select(Summary)];
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            return [];
        }
    }

    /// <summary>A run with its counts.</summary>
    /// <exception cref="GearsException">There's no such run there.</exception>
    public async Task<RunDetail> GetAsync(GearsProject project, EnvironmentSlug environment, Guid runId, CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        var run = await RunAsync(store, runId, token);
        return new RunDetail(run.Id, run.Pipeline, run.Status.ToString(), run.Started, run.StartedBy, run.Commit,
            [.. (await store.GetNodeCountsAsync(runId, token)).Select(c => new RunNodeCount(c.NodeId, c.Status.ToString(), c.Count))],
            await store.GetOutputCountsAsync(runId, token),
            [.. (await store.GetFieldCountsAsync(runId, token)).Select(c => new RunFieldCount(c.NodeId, c.Field, c.Status.ToString(), c.Count))]);
    }

    /// <summary>A page of a run's items at a node, in a status or any, with the state each arrived with.</summary>
    /// <exception cref="GearsException">There's no such run, or the status isn't one.</exception>
    public async Task<RunItemPage> ItemsAsync(GearsProject project, EnvironmentSlug environment, Guid runId, string nodeId, string? status, int skip, int take,
        CancellationToken token = default)
    {
        WorkStatus? wanted = null;
        if (!string.IsNullOrWhiteSpace(status))
            wanted = Enum.TryParse<WorkStatus>(status, ignoreCase: true, out var parsed) ? parsed
                : throw new GearsException(GearsError.Validation, $"{status} isn't an item's status: {string.Join(", ", Enum.GetNames<WorkStatus>())}.");
        var store = await StoreAsync(project, environment, token);
        await RunAsync(store, runId, token);
        var (items, total) = await store.GetNodeItemsAsync(runId, nodeId, wanted, Math.Max(skip, 0), Math.Clamp(take, 1, MaxPage), token);
        var inputs = await WorkStates.InputsOfAsync(store, items, token);
        return new RunItemPage([.. items.Select(i => Item(i, inputs[i.Id], null))], total);
    }

    /// <summary>
    /// An item's path through its run: each node it passed, with the state it arrived with and
    /// left with, and the lineage of its source record (where it went, in every run).
    /// </summary>
    /// <exception cref="GearsException">There's no such item there.</exception>
    public async Task<RunItemPath> PathAsync(GearsProject project, EnvironmentSlug environment, Guid itemId, CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        var item = await ItemAsync(store, itemId, token);
        List<WorkItem> chain = [item];
        while (chain[^1].ParentId is { } parent && chain.Count < MaxPath && await store.GetItemAsync(parent, token) is { } before)
            chain.Add(before);
        chain.Reverse();
        List<RunItem> path = [];
        foreach (var step in chain)
        {
            var input = await WorkStates.InputOfAsync(store, step, token);
            var output = step.Status is WorkStatus.Queued or WorkStatus.Running or WorkStatus.Delayed or WorkStatus.Cancelled
                ? null : await WorkStates.OutputOfAsync(store, step, token);
            path.Add(Item(step, input, output));
        }
        var run = await RunAsync(store, item.RunId, token);
        // The record it started as: its source then, and what was made from it.
        var origin = chain.Select(Source).FirstOrDefault(s => s is not null);
        var lineage = origin is null ? [] : await store.GetLineageAsync(origin.Type, origin.Id, token);
        return new RunItemPath(run.Id, run.Pipeline, origin, path, lineage);
    }

    /// <summary>Cancels a run: what's queued or delayed is cancelled, and what's running finishes its node and goes no further.</summary>
    /// <returns>How many items were cancelled.</returns>
    public async Task<int> CancelAsync(GearsProject project, EnvironmentSlug environment, Guid runId, CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        await RunAsync(store, runId, token);
        await store.SetRunStatusAsync(runId, RunStatus.Running, RunStatus.Cancelled, token);
        return await store.CancelAsync(runId, cancellation: token);
    }

    /// <summary>Forgets an environment's open store (its database was replaced, or the project deleted).</summary>
    public void Forget(GearsProject project)
    {
        foreach (var key in _opened.Keys.Where(k => k.StartsWith(project.Slug + "@", StringComparison.Ordinal)).ToList())
            if (_opened.TryRemove(key, out var old))
                _ = old.Services.DisposeAsync();
    }

    private static RunSummary Summary(WorkRun run) => new(run.Id, run.Pipeline, run.Status.ToString(), run.Started, run.StartedBy, run.Commit);

    private static RunItem Item(WorkItem item, WorkState input, WorkState? output)
        => new(item.Id, item.NodeId, item.Status.ToString(), item.Output, item.Message, item.Attempt, Source(item), item.Created, item.Started, item.Finished,
            NodeHost.Json(input), output is null ? null : NodeHost.Json(output));

    private static SourceRef? Source(WorkItem item)
        => item.SourceType is { } type && item.SourceId is { } id ? new SourceRef(type, id) : null;

    private static async Task<WorkRun> RunAsync(IWorkStore store, Guid runId, CancellationToken token)
    {
        try
        {
            return await store.GetRunAsync(runId, token) ?? throw new GearsException(GearsError.NotFound, "There's no such run here.");
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            throw new GearsException(GearsError.NotFound, "There's no such run here: nothing has run in this environment yet.");
        }
    }

    private static async Task<WorkItem> ItemAsync(IWorkStore store, Guid itemId, CancellationToken token)
    {
        try
        {
            return await store.GetItemAsync(itemId, token) ?? throw new GearsException(GearsError.NotFound, "There's no such item here.");
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            throw new GearsException(GearsError.NotFound, "There's no such item here: nothing has run in this environment yet.");
        }
    }

    // The work tables are made when the Worker first runs in the environment.
    private static bool NoWorkTables(Exception e)
        => e is not (OperationCanceledException or GearsException) && e.GetBaseException().Message is var message
           && (message.Contains("no such table", StringComparison.OrdinalIgnoreCase)
               || message.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
               || message.Contains("Invalid object name", StringComparison.OrdinalIgnoreCase)
               || message.Contains("doesn't exist", StringComparison.OrdinalIgnoreCase));

    /// <summary>The environment's work store, on its database, with the work classes as its build has them.</summary>
    private async Task<IWorkStore> StoreAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
    {
        var info = environments.Info(project, environment);
        CompiledModels models;
        if (environment.IsDevelopment)
            models = await libraries.GetAsync(project, token);
        else
            models = await libraries.GetAtAsync(project, environment, info.AppliedCommit
                ?? throw new GearsException(GearsError.Conflict, $"{info.Name} hasn't been built yet."), token);
        var connection = environments.ConnectionString(project, environment)
            ?? throw new GearsException(GearsError.Conflict, $"{info.Name} has no database yet.");
        var key = $"{project.Slug}@{environment.Value}";
        if (_opened.TryGetValue(key, out var known) && known.Models == models && known.Connection == connection)
            return known.Store;
        await _opening.WaitAsync(token);
        try
        {
            if (_opened.TryGetValue(key, out known) && known.Models == models && known.Connection == connection)
                return known.Store;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TernaryData:DataSources:Database:Provider"] = project.Provider.ToString(),
                ["TernaryData:DataSources:Database:ConnectionString"] = connection
            }).Build();
            var services = new ServiceCollection();
            services.AddSingleton(loggers);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            services.AddSingleton<IConfiguration>(configuration);
            models.RegisterWorkStore(services, configuration);
            var provider = services.BuildServiceProvider();
            var opened = new Opened(models, connection, provider, provider.GetService<IWorkStore>()
                ?? throw new GearsException(GearsError.Conflict, "The project's work tables couldn't be opened on the server."));
            if (_opened.TryGetValue(key, out var old))
                _ = old.Services.DisposeAsync();
            _opened[key] = opened;
            return opened.Store;
        }
        finally
        {
            _opening.Release();
        }
    }
}
