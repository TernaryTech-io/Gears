using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ternary.Gears.Pipelines;

/// <summary>An item to start a run with: its state, the source record it's from, and the node it starts at.</summary>
/// <param name="State">The state it starts with.</param>
/// <param name="Source">The source record it's from.</param>
/// <param name="Node">The entry node; the pipeline's only entry node when left out.</param>
public sealed record WorkSeed(WorkState State, SourceRef? Source = null, string? Node = null);

/// <summary>A worker: a pool that runs some of the pipelines' nodes.</summary>
public sealed class WorkerSettings
{
    public const string DefaultName = "default";

    public string Name { get; set; } = DefaultName;

    /// <summary>The Worker process it runs in (<see cref="WorkerConfiguration.Id"/>), when it was started with one; its heartbeat says so.</summary>
    public string? WorkerId { get; set; }

    /// <summary>Items run at once.</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>Items claimed at once.</summary>
    public int BatchSize { get; set; } = 2000;

    /// <summary>How long a claim lasts unless renewed; it's renewed every third of it while the items run.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long it waits before asking again when there was nothing to do: a new run waits at most this long.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>An item's state is stored whole at least every this many hops, so rebuilding it stays short.</summary>
    public int WholeStateEvery { get; set; } = 10;

    /// <summary>Finished items are saved together, this many at a time (and at the end of each batch).</summary>
    public int SaveEvery { get; set; } = 100;
}

/// <summary>
/// The pipelines a host runs, their node types and their store: starts and cancels runs, and
/// makes the workers that process them.
/// </summary>
public sealed class PipelineRuntime
{
    private readonly Dictionary<string, PipelineDefinition> _pipelines = new(StringComparer.OrdinalIgnoreCase);

    public PipelineRuntime(IWorkStore store, NodeTypeRegistry types, IEnumerable<PipelineDefinition> pipelines,
        IServiceProvider services, ILoggerFactory? logs = null, TimeProvider? time = null)
    {
        Store = store;
        Types = types;
        Services = services;
        Logs = logs ?? NullLoggerFactory.Instance;
        Time = time ?? TimeProvider.System;
        foreach (var pipeline in pipelines)
        {
            var errors = PipelineChecks.Check(pipeline, types).Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (errors.Count > 0)
                throw new InvalidOperationException($"The pipeline {pipeline.Name} can't run: {string.Join(" ", errors.Select(e => $"{e.Path}: {e.Message}"))}");
            _pipelines[pipeline.Name] = pipeline;
        }
    }

    public IWorkStore Store { get; }
    public NodeTypeRegistry Types { get; }
    public IServiceProvider Services { get; }
    public ILoggerFactory Logs { get; }
    public TimeProvider Time { get; }
    public IReadOnlyCollection<PipelineDefinition> Pipelines => _pipelines.Values;

    public PipelineDefinition Pipeline(string name)
        => _pipelines.GetValueOrDefault(name) ?? throw new KeyNotFoundException($"This host has no pipeline {name}.");

    internal DateTime Now => Time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Deletes the states of runs older than their pipeline keeps them (<see cref="PipelineDefinition.KeepStatesDays"/>),
    /// once they're over. How many runs' states it deleted.
    /// </summary>
    public async Task<int> DeleteOldStatesAsync(CancellationToken cancellation = default)
    {
        var deleted = 0;
        var now = Now;
        foreach (var pipeline in Pipelines.Where(p => p.KeepStatesDays is > 0))
            deleted += (await Store.DeleteStatesAsync(pipeline.Name, now.AddDays(-pipeline.KeepStatesDays!.Value), now, cancellation)).Count;
        return deleted;
    }

    /// <summary>Starts a run: its first items are queued at their entry nodes.</summary>
    public async Task<WorkRun> StartAsync(string pipelineName, IEnumerable<WorkSeed> seeds, string? startedBy = null,
        string? commit = null, CancellationToken cancellation = default)
    {
        var pipeline = Pipeline(pipelineName);
        var run = new WorkRun { Pipeline = pipeline.Name, Commit = commit, StartedBy = startedBy, Started = Now };
        var (items, states) = Seed(pipeline, run, seeds);
        await Store.CreateRunAsync(run, cancellation);
        await Store.EnqueueAsync(items, states, cancellation);
        return run;
    }

    /// <summary>What <see cref="AddAsync"/> starts its runs as: they collect the items added to a pipeline.</summary>
    public const string AddedBy = "gears:added";

    /// <summary>
    /// Adds items to a pipeline's queue (the Add to pipeline node): they join its open run of
    /// added items, and its workers take them with their next batch. Once that run has finished
    /// everything it had, the next items start a new one. Returns the run they joined.
    /// </summary>
    public async Task<WorkRun> AddAsync(string pipelineName, IEnumerable<WorkSeed> seeds, CancellationToken cancellation = default)
    {
        var pipeline = Pipeline(pipelineName);
        var list = seeds.ToList();
        // One at a time per pipeline, so items added at once (a worker runs several) find the same run.
        // (Two Worker processes adding at the same moment can still start a run each.)
        var gate = _adding.GetOrAdd(pipeline.Name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation);
        try
        {
            if (await Store.GetOpenRunAsync(pipeline.Name, AddedBy, cancellation) is not { } run)
                return await StartAsync(pipeline.Name, list, AddedBy, cancellation: cancellation);
            var (items, states) = Seed(pipeline, run, list);
            await Store.EnqueueAsync(items, states, cancellation);
            // It may have finished its last items meanwhile: it's running again, for these.
            await Store.SetRunStatusAsync(run.Id, RunStatus.Completed, RunStatus.Running, cancellation);
            return run;
        }
        finally
        {
            gate.Release();
        }
    }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _adding = new(StringComparer.OrdinalIgnoreCase);

    private (List<WorkItem> Items, List<StateEntry> States) Seed(PipelineDefinition pipeline, WorkRun run, IEnumerable<WorkSeed> seeds)
    {
        var now = Now;
        var items = new List<WorkItem>();
        var states = new List<StateEntry>();
        string? onlyEntry = null;
        foreach (var seed in seeds)
        {
            var node = seed.Node ?? (onlyEntry ??= OnlyEntry(pipeline));
            if (pipeline.Node(node) is null)
                throw new ArgumentException($"The pipeline {pipeline.Name} has no node {node}.", nameof(seeds));
            var item = new WorkItem
            {
                RunId = run.Id, Pipeline = pipeline.Name, NodeId = node, Created = now,
                SourceType = seed.Source?.Type, SourceId = seed.Source?.Id
            };
            items.Add(item);
            states.Add(new StateEntry { ItemId = item.Id, Input = true, Kind = StateKind.Whole, Json = seed.State.ToJson() });
        }
        return (items, states);
    }

    /// <summary>
    /// Cancels a run, a node of it, or one item: what's queued or delayed is cancelled, and what's
    /// running finishes its node, then goes no further. How many items were cancelled.
    /// </summary>
    public async Task<int> CancelAsync(Guid runId, string? nodeId = null, Guid? itemId = null, CancellationToken cancellation = default)
    {
        if (nodeId is null && itemId is null)
            await Store.SetRunStatusAsync(runId, RunStatus.Running, RunStatus.Cancelled, cancellation);
        return await Store.CancelAsync(runId, nodeId, itemId, cancellation);
    }

    /// <summary>A worker of this host. Its owner name identifies its claims; make it unique per process.</summary>
    public PipelineWorker Worker(WorkerSettings settings, string? owner = null)
        => new(this, settings, owner ?? $"{Environment.MachineName}:{Environment.ProcessId}:{settings.Name}:{Guid.NewGuid():N}");

    /// <summary>
    /// Where an item that names no node starts: the pipeline's one entry node; or, with several
    /// (a schedule and a Manual trigger, as an index pipeline has), its one Manual trigger, as
    /// starting it by hand is what that trigger is for.
    /// </summary>
    private static string OnlyEntry(PipelineDefinition pipeline)
    {
        var entries = pipeline.EntryNodes().ToList();
        if (entries.Count == 1)
            return entries[0].Id;
        var manual = entries.Where(n => string.Equals(n.Type, "ManualTrigger", StringComparison.OrdinalIgnoreCase)).ToList();
        return manual.Count == 1
            ? manual[0].Id
            : throw new ArgumentException($"The pipeline {pipeline.Name} has {entries.Count} entry nodes; say which node each first item starts at"
                + (manual.Count == 0 ? ", or add a Manual trigger to start it by hand." : "."));
    }
}

/// <summary>What an item gets at a node, one at a time or in a set: its state, and ways to say where it goes.</summary>
public abstract class ItemScope
{
    private readonly List<ImportRecord> _imports = [];

    private protected ItemScope(WorkItem item, WorkState state)
    {
        Item = item;
        State = state;
        Source = item.SourceType is { } type && item.SourceId is { } id ? new SourceRef(type, id) : null;
    }

    internal WorkItem Item { get; }

    public Guid ItemId => Item.Id;

    /// <summary>The try it's on, from 1.</summary>
    public int Attempt => Item.Attempt;

    /// <summary>The source record the item came from.</summary>
    public SourceRef? Source { get; }

    /// <summary>The item's state: change it, and the change is stored after the node.</summary>
    public WorkState State { get; }

    /// <summary>
    /// The item carries on as another record (the Migrator's <c>Success(nextEntity)</c>): the
    /// items after this node come from it, and the link is kept.
    /// </summary>
    public void HandOff(SourceRef target) => HandedOffTo = target;

    /// <summary>
    /// Records that the item's record was written to a target, for reruns and rollback: whether
    /// the write created it, and if it changed one, its values before (so a rollback restores them).
    /// </summary>
    public void RecordImport(SourceRef target, bool created = false, JsonObject? before = null)
        => _imports.Add(new(target, created, before?.ToJsonString()));

    internal SourceRef? HandedOffTo { get; private set; }
    internal IReadOnlyList<ImportRecord> Imports => _imports;

    private readonly List<(string Property, ProfileKind Kind, string Key)> _profile = [];

    /// <summary>Adds a measure of the item to its run's profile at this node (Analyze's, decision 38).</summary>
    public void AddToProfile(string property, ProfileKind kind, string key = "") => _profile.Add((property, kind, key));

    internal IReadOnlyList<(string Property, ProfileKind Kind, string Key)> Profiled => _profile;

    internal sealed record ImportRecord(SourceRef Target, bool Created, string? Before);
}

/// <summary>What a node type's code gets for one item: the item, its state, and ways to emit new items.</summary>
public sealed class NodeContext : ItemScope
{
    private readonly List<Emission> _emitted = [];
    private readonly IWorkStore _store;

    internal NodeContext(WorkItem item, WorkState state, IWorkStore store, IServiceProvider services, ILogger log, CancellationToken cancellation)
        : base(item, state)
    {
        _store = store;
        Services = services;
        Log = log;
        Cancellation = cancellation;
    }

    public Guid RunId => Item.RunId;
    public string Pipeline => Item.Pipeline;
    public string NodeId => Item.NodeId;

    /// <summary>The item's DI scope.</summary>
    public IServiceProvider Services { get; }

    public ILogger Log { get; }
    public CancellationToken Cancellation { get; }

    /// <summary>
    /// Sends a new item out of one of the node's outputs, with its own state: a page of a
    /// document, a row of a file. It goes wherever that output is connected.
    /// </summary>
    public void Emit(WorkState state, string output = NodeOutputs.Success, SourceRef? source = null)
        => _emitted.Add(new(state.Clone(), output, source, []));

    /// <summary>Where this item's source record was written before, in any run: so a rerun updates rather than makes it again.</summary>
    public async Task<IReadOnlyList<SourceRef>> PreviousImportsAsync()
        => Source is null ? [] : [.. (await _store.GetLineageAsync(Source.Type, Source.Id, Cancellation))
            .Where(l => l.Kind == LineageKind.Import && l.TargetType is not null && l.TargetId is not null)
            .Select(l => new SourceRef(l.TargetType!, l.TargetId!)).Distinct()];

    /// <summary>
    /// The imports of this item's source record at this node earlier in this run, by items a rerun
    /// replaced (oldest first): so a rerun updates what it wrote rather than writing it again, and
    /// keeps what the run first did to it (made it, or its values before) for a rollback.
    /// </summary>
    public async Task<IReadOnlyList<LineageEntry>> EarlierImportsInRunAsync()
        => Source is null ? [] : [.. (await _store.GetLineageAsync(Source.Type, Source.Id, Cancellation))
            .Where(l => l.Kind == LineageKind.Import && l.RunId == RunId && l.NodeId == NodeId && l.ItemId != ItemId && l.TargetType is not null && l.TargetId is not null)
            .OrderBy(l => l.Created)];

    internal IReadOnlyList<Emission> Emitted => _emitted;
}

/// <summary>An item in a <see cref="SetContext"/>, with the result the node gives it.</summary>
public sealed class SetItem : ItemScope
{
    internal SetItem(WorkItem item, WorkState state) : base(item, state) { }

    /// <summary>What happens to this item: Success unless the node says otherwise.</summary>
    public NodeResult Result { get; set; } = NodeResult.Success();
}

/// <summary>What a <see cref="SetNode{TSettings}"/>'s code gets: several items of one run at one node.</summary>
public sealed class SetContext
{
    private readonly List<Emission> _emitted = [];

    internal SetContext(Guid runId, string pipeline, string nodeId, IReadOnlyList<SetItem> items, IServiceProvider services, ILogger log, CancellationToken cancellation)
    {
        RunId = runId;
        Pipeline = pipeline;
        NodeId = nodeId;
        Items = items;
        Services = services;
        Log = log;
        Cancellation = cancellation;
    }

    public Guid RunId { get; }
    public string Pipeline { get; }
    public string NodeId { get; }
    public IReadOnlyList<SetItem> Items { get; }
    public IServiceProvider Services { get; }
    public ILogger Log { get; }
    public CancellationToken Cancellation { get; }

    /// <summary>
    /// Sends a new item made from several (a combined set) out of one of the node's outputs. It
    /// follows on from the first of them, and each is linked to it (lineage).
    /// </summary>
    public void Emit(WorkState state, IReadOnlyCollection<SetItem> from, string output = NodeOutputs.Success, SourceRef? source = null)
    {
        if (from.Count == 0)
            throw new ArgumentException("A combined item comes from at least one item.", nameof(from));
        _emitted.Add(new(state.Clone(), output, source, [.. from.Select(f => f.ItemId)]));
    }

    internal IReadOnlyList<Emission> Emitted => _emitted;
}

internal sealed record Emission(WorkState State, string Output, SourceRef? Source, IReadOnlyList<Guid> From);

/// <summary>
/// Claims items at its nodes, runs them through their node types, and saves where each went.
/// Several can share a store: a claim is atomic, and a lease that runs out (its worker stopped)
/// sends the items back to the queue.
/// </summary>
public sealed class PipelineWorker
{
    private readonly PipelineRuntime _runtime;
    private readonly ILogger _log;
    private readonly HashSet<string> _nodeKeys;
    private readonly HashSet<string> _claimKeys;
    private readonly Dictionary<string, HashSet<string>> _barriers = [];
    private readonly ConcurrentQueue<Finished> _finished = new();
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly DateTime _started;
    private DateTime _statesChecked;

    /// <summary>How often an idle worker deletes the states its pipelines no longer keep.</summary>
    public static readonly TimeSpan DeleteStatesEvery = TimeSpan.FromHours(1);

    internal PipelineWorker(PipelineRuntime runtime, WorkerSettings settings, string owner)
    {
        _runtime = runtime;
        Settings = settings;
        Owner = owner;
        _started = runtime.Now;
        _log = runtime.Logs.CreateLogger($"Ternary.Gears.Pipelines.Worker.{settings.Name}");
        _nodeKeys = [];
        _claimKeys = [];
        foreach (var pipeline in runtime.Pipelines)
            foreach (var node in pipeline.Nodes.Where(n => string.Equals(n.Worker, settings.Name, StringComparison.OrdinalIgnoreCase)))
            {
                var key = WorkItem.NodeKeyOf(pipeline.Name, node.Id);
                _nodeKeys.Add(key);
                if (runtime.Types.Find(node.Type)!.Gather == NodeGather.Run)
                    _barriers[key] = [.. Before(pipeline, node.Id).Select(n => WorkItem.NodeKeyOf(pipeline.Name, n))];
                else
                    _claimKeys.Add(key);
            }
    }

    public WorkerSettings Settings { get; }

    /// <summary>Who its claims belong to.</summary>
    public string Owner { get; }

    /// <summary>Runs until stopped, waiting <see cref="WorkerSettings.PollInterval"/> whenever there was nothing to do.</summary>
    public async Task RunAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            int done;
            try { done = await RunOnceAsync(cancellation); }
            // Stopping: a driver may report a cancelled command as its own error (SqlClient's "severe error").
            catch (Exception) when (cancellation.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _log.LogError(ex, "A work cycle failed; trying again after the poll interval.");
                done = 0;
            }
            if (done == 0 && _runtime.Now - _statesChecked >= DeleteStatesEvery)
            {
                _statesChecked = _runtime.Now;
                try
                {
                    if (await _runtime.DeleteOldStatesAsync(cancellation) is > 0 and var runs)
                        _log.LogInformation("Deleted the states of {Runs} runs older than their pipelines keep them.", runs);
                }
                catch (Exception ex) when (!cancellation.IsCancellationRequested)
                {
                    _log.LogWarning(ex, "Old states couldn't be deleted; trying again in {Every}.", DeleteStatesEvery);
                }
            }
            if (done == 0)
                try { await Task.Delay(Settings.PollInterval, _runtime.Time, cancellation); }
                catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// One cycle: claims a batch and runs it; with nothing to claim, runs any barrier whose run is
    /// ready; with nothing there either, queues again the items that waited for quiet. How many
    /// items it ran or queued again (0 when there was nothing to do).
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellation = default)
    {
        if (_nodeKeys.Count == 0)
            return 0;
        var store = _runtime.Store;
        var now = _runtime.Now;
        await store.HeartbeatAsync(new WorkerHost
        {
            Owner = Owner, Worker = Settings.Name, WorkerId = Settings.WorkerId, Machine = Environment.MachineName, ProcessId = Environment.ProcessId,
            Version = typeof(PipelineRuntime).Assembly.GetName().Version?.ToString(), Started = _started, LastSeen = now
        }, cancellation);
        await store.ReleaseExpiredAsync(now, cancellation);

        if (_claimKeys.Count > 0)
        {
            var batch = await store.ClaimAsync(new WorkClaim(Owner, _claimKeys, Settings.BatchSize, now, now + Settings.Lease), cancellation);
            if (batch.Count > 0)
            {
                await RunClaimedAsync(batch, cancellation);
                return batch.Count;
            }
        }

        foreach (var (key, before) in _barriers)
            foreach (var runId in await store.GetWaitingRunsAsync(key, cancellation))
            {
                if (await store.CountActiveAsync(runId, before, cancellation) > 0)
                    continue;
                // One worker gathers a run's set: with two claiming at once, each would get part.
                now = _runtime.Now;
                if (!await store.TryLockRunAsync(runId, Owner, now, now + Settings.Lease, cancellation))
                    continue;
                IReadOnlyList<WorkItem> set;
                try
                {
                    set = await store.ClaimAsync(new WorkClaim(Owner, new HashSet<string> { key }, int.MaxValue, now, now + Settings.Lease, runId), cancellation);
                }
                finally
                {
                    await store.UnlockRunAsync(runId, Owner, CancellationToken.None);
                }
                if (set.Count == 0)
                    continue;
                await RunClaimedAsync(set, cancellation);
                return set.Count;
            }

        return await store.ReleaseDelayedAsync(_nodeKeys, cancellation);
    }

    private async Task RunClaimedAsync(IReadOnlyList<WorkItem> batch, CancellationToken cancellation)
    {
        var running = new HashSet<Guid>(batch.Select(i => i.Id));
        using var renewing = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var renewal = RenewWhileRunningAsync(running, renewing.Token);
        try
        {
            // Every item's state, read together for the batch.
            var inputs = await WorkStates.InputsOfAsync(_runtime.Store, batch, cancellation);
            var singles = new List<WorkItem>();
            var sets = new List<List<WorkItem>>();
            foreach (var group in batch.GroupBy(i => (i.NodeKey, i.RunId)))
            {
                var node = _runtime.Pipeline(group.First().Pipeline).Node(group.First().NodeId)!;
                if (_runtime.Types.Find(node.Type)!.Gather == NodeGather.Item) singles.AddRange(group);
                else sets.Add([.. group]);
            }
            await Parallel.ForEachAsync(singles, new ParallelOptions { MaxDegreeOfParallelism = Settings.Concurrency, CancellationToken = cancellation },
                async (item, token) =>
                {
                    _finished.Enqueue(await RunItemAsync(item, inputs[item.Id], token));
                    lock (running) running.Remove(item.Id);
                    if (_finished.Count >= Settings.SaveEvery)
                        await SaveAsync();
                });
            foreach (var set in sets)
            {
                foreach (var finished in await RunSetAsync(set, inputs, cancellation))
                    _finished.Enqueue(finished);
                lock (running) running.ExceptWith(set.Select(i => i.Id));
                await SaveAsync();
            }
        }
        finally
        {
            await SaveAsync();
            await renewing.CancelAsync();
            try { await renewal; } catch (OperationCanceledException) { }
        }
    }

    private async Task RenewWhileRunningAsync(HashSet<Guid> running, CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(Settings.Lease / 3, _runtime.Time);
        while (await timer.WaitForNextTickAsync(cancellation))
        {
            Guid[] ids;
            lock (running) ids = [.. running];
            if (ids.Length > 0)
                await _runtime.Store.RenewAsync(Owner, ids, _runtime.Now + Settings.Lease, cancellation);
        }
    }

    private async Task<Finished> RunItemAsync(WorkItem item, WorkState input, CancellationToken cancellation)
    {
        var (pipeline, node, type) = Resolve(item);
        item.Started = _runtime.Now;
        var state = input.Clone();
        await using var scope = _runtime.Services.CreateAsyncScope();
        var context = new NodeContext(item, state, _runtime.Store, scope.ServiceProvider, _log, cancellation);
        // record() in its {{ }} fields reads the run's models (Related-Records-Plan step 6).
        using var records = Expressions.Expressions.UseRecords(Data.GearsRecords.ReaderFor(scope.ServiceProvider));
        try
        {
            var instance = Create<INode>(scope.ServiceProvider, type, node);
            var result = await instance.RunAsync(context);
            return Finish(pipeline, node, type, context, input, result, context.Emitted, _runtime.Now);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return Requeue(item, null, item.Message, delayed: false);
        }
        catch (Exception ex)
        {
            return Retry(node, item, ex) ?? Finish(pipeline, node, type, context, input, NodeResult.Failure(ex.Message), context.Emitted, _runtime.Now);
        }
    }

    private async Task<List<Finished>> RunSetAsync(List<WorkItem> items, IReadOnlyDictionary<Guid, WorkState> inputs, CancellationToken cancellation)
    {
        var first = items[0];
        var (pipeline, node, type) = Resolve(first);
        var now = _runtime.Now;
        var scoped = new List<SetItem>();
        foreach (var item in items)
        {
            item.Started = now;
            scoped.Add(new SetItem(item, inputs[item.Id].Clone()));
        }
        await using var scope = _runtime.Services.CreateAsyncScope();
        var context = new SetContext(first.RunId, first.Pipeline, first.NodeId, scoped, scope.ServiceProvider, _log, cancellation);
        // record() in its {{ }} fields reads the run's models (Related-Records-Plan step 6).
        using var records = Expressions.Expressions.UseRecords(Data.GearsRecords.ReaderFor(scope.ServiceProvider));
        try
        {
            var instance = Create<ISetNode>(scope.ServiceProvider, type, node);
            await instance.RunAsync(context);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return [.. items.Select(i => Requeue(i, null, i.Message, delayed: false))];
        }
        catch (Exception ex)
        {
            var retries = items.Select(i => Retry(node, i, ex)).ToList();
            if (retries.All(r => r is not null))
                return [.. retries.Select(r => r!)];
            foreach (var item in scoped)
                item.Result = NodeResult.Failure(ex.Message);
        }

        // One finish time for the set, so its items save as one group.
        var finishedAt = _runtime.Now;
        var finished = new List<Finished>();
        // A combined item goes with the first of the items it was made from, so it's saved only
        // if that one is.
        var emittedBy = context.Emitted.ToLookup(e => e.From[0]);
        foreach (var item in scoped)
        {
            finished.Add(Finish(pipeline, node, type, item, inputs[item.ItemId], item.Result, [.. emittedBy[item.ItemId]], finishedAt));
        }
        return finished;
    }

    private (PipelineDefinition Pipeline, NodeDefinition Node, NodeTypeDescriptor Type) Resolve(WorkItem item)
    {
        var pipeline = _runtime.Pipeline(item.Pipeline);
        var node = pipeline.Node(item.NodeId)!;
        return (pipeline, node, _runtime.Types.Find(node.Type)!);
    }

    private static T Create<T>(IServiceProvider services, NodeTypeDescriptor type, NodeDefinition node)
    {
        var instance = ActivatorUtilities.CreateInstance(services, type.Type);
        if (instance is INodeWithSettings withSettings)
            withSettings.Use(NodeTypeRegistry.ReadSettings(type, node.Settings));
        return (T)instance;
    }

    /// <summary>The retry for an exception, or null when the node has had its tries.</summary>
    private Finished? Retry(NodeDefinition node, WorkItem item, Exception ex)
    {
        if (item.Attempt >= node.Retry.Attempts)
        {
            _log.LogError(ex, "{Node} failed on its last try ({Attempts}).", node.Id, node.Retry.Attempts);
            return null;
        }
        var wait = node.Retry.DelayAfter(item.Attempt);
        _log.LogWarning(ex, "{Node} failed on try {Attempt} of {Attempts}; trying again {When}.", node.Id, item.Attempt, node.Retry.Attempts,
            node.Retry.WhenQuiet ? "when its queue is quiet" : $"in {wait}");
        var retry = Requeue(item, node.Retry.WhenQuiet ? null : _runtime.Now + wait, ex.Message, node.Retry.WhenQuiet);
        retry.Completion.Item.Attempt++;
        return retry;
    }

    private Finished Requeue(WorkItem item, DateTime? notBefore, string? message, bool delayed)
    {
        item.Status = delayed ? WorkStatus.Delayed : WorkStatus.Queued;
        item.NotBefore = notBefore;
        item.Message = message;
        item.Started = null;
        item.LeaseOwner = null;
        item.LeaseUntil = null;
        return new Finished(new WorkCompletion(Owner, item, [], []));
    }

    private Finished Finish(PipelineDefinition pipeline, NodeDefinition node, NodeTypeDescriptor type, ItemScope scope,
        WorkState input, NodeResult result, IReadOnlyList<Emission> emissions, DateTime now)
    {
        var item = scope.Item;
        var state = scope.State;
        if (result.Outcome == NodeOutcome.Waiting)
            return Requeue(item, result.After is { } after ? now + after : null, result.Message, delayed: result.After is null);

        item.Status = result.Outcome switch
        {
            NodeOutcome.Success => WorkStatus.Done,
            NodeOutcome.Failure => WorkStatus.Failed,
            NodeOutcome.Skipped => WorkStatus.Skipped,
            _ => WorkStatus.Review
        };
        item.Output = result.Output.Length > 0 ? result.Output : null;
        item.Message = result.Message;
        item.Finished = now;
        item.LeaseOwner = null;
        item.LeaseUntil = null;

        var states = new List<StateEntry>();
        var whole = type.ChangesShape || item.Depth + 1 >= Settings.WholeStateEvery;
        if (whole)
            states.Add(new StateEntry { ItemId = item.Id, Kind = StateKind.Whole, Json = state.ToJson() });
        else if (MergePatch.Diff(input.Node, state.Node) is { } patch && !MergePatch.IsEmpty(patch))
            states.Add(new StateEntry { ItemId = item.Id, Kind = StateKind.Patch, Json = patch.ToJsonString() });
        var childDepth = whole ? 0 : item.Depth + 1;

        var lineage = new List<LineageEntry>();
        LineageEntry Link(LineageKind kind, SourceRef? source, SourceRef? target, Guid? targetItem = null) => new()
        {
            RunId = item.RunId, Pipeline = item.Pipeline, NodeId = item.NodeId, Kind = kind, ItemId = item.Id, TargetItemId = targetItem,
            SourceType = source?.Type, SourceId = source?.Id, TargetType = target?.Type, TargetId = target?.Id, Created = now
        };
        foreach (var import in scope.Imports)
        {
            var link = Link(LineageKind.Import, scope.Source, import.Target);
            link.TargetCreated = import.Created;
            link.Before = import.Before;
            lineage.Add(link);
        }
        var carriesOn = scope.Source;
        if (scope.HandedOffTo is { } handOff)
        {
            lineage.Add(Link(LineageKind.HandOff, scope.Source, handOff));
            carriesOn = handOff;
        }

        var next = new List<WorkItem>();
        if (result.Outcome is NodeOutcome.Success or NodeOutcome.Failure)
            foreach (var connection in pipeline.From(node.Id, result.Output))
                next.Add(Child(item, connection.To, childDepth, carriesOn, now));
        foreach (var emission in emissions)
        {
            var targets = pipeline.From(node.Id, emission.Output).ToList();
            if (targets.Count == 0)
                _log.LogWarning("{Node} emitted an item from {Output}, which isn't connected; it was dropped.", node.Id, emission.Output);
            foreach (var connection in targets)
            {
                var child = Child(item, connection.To, 0, emission.Source ?? carriesOn, now);
                next.Add(child);
                states.Add(new StateEntry { ItemId = child.Id, Input = true, Kind = StateKind.Whole, Json = emission.State.ToJson() });
                foreach (var from in emission.From)
                    lineage.Add(new LineageEntry
                    {
                        RunId = item.RunId, Pipeline = item.Pipeline, NodeId = item.NodeId, Kind = LineageKind.Combine, ItemId = from,
                        TargetItemId = child.Id, TargetType = child.SourceType, TargetId = child.SourceId, Created = now
                    });
            }
        }

        var counts = state.Fields.Select(f => new FieldTally(item.RunId, item.NodeId, f.Key, f.Value.Status, 1)).ToList();
        var profile = scope.Profiled.Select(p => new ProfileTally(item.RunId, item.NodeId, p.Property, p.Kind, p.Key, 1)).ToList();
        return new Finished(new WorkCompletion(Owner, item, next, states) { Lineage = lineage, Counts = counts, Profile = profile });
    }

    private static WorkItem Child(WorkItem parent, string nodeId, int depth, SourceRef? source, DateTime now) => new()
    {
        RunId = parent.RunId, Pipeline = parent.Pipeline, NodeId = nodeId, ParentId = parent.Id, Depth = depth,
        SourceType = source?.Type, SourceId = source?.Id, Created = now
    };

    /// <summary>Saves what's finished: together, once at a time, then marks the runs it finished.</summary>
    private async Task SaveAsync()
    {
        await _saving.WaitAsync();
        try
        {
            var batch = new List<Finished>();
            while (_finished.TryDequeue(out var finished))
                batch.Add(finished);
            if (batch.Count == 0)
                return;
            var store = _runtime.Store;

            // A cancelled run's running items finish their node and go no further.
            var cancelled = new HashSet<Guid>();
            foreach (var runId in batch.Select(f => f.Completion.Item.RunId).Distinct())
                if ((await store.GetRunAsync(runId))?.Status == RunStatus.Cancelled)
                    cancelled.Add(runId);
            foreach (var finished in batch.Where(f => cancelled.Contains(f.Completion.Item.RunId)))
                foreach (var next in finished.Completion.NewItems)
                    next.Status = WorkStatus.Cancelled;

            // Saved even while stopping, so a finished item isn't run again.
            var saved = await CompleteWithRetriesAsync([.. batch.Select(f => f.Completion)]);
            foreach (var lost in batch.Where(f => !saved.Contains(f.Completion.Item.Id)))
                _log.LogWarning("Lost the lease on {Item} at {Node} before saving it; another worker has it now, so this result was dropped.",
                    lost.Completion.Item.Id, lost.Completion.Item.NodeId);

            foreach (var runId in batch.Where(f => saved.Contains(f.Completion.Item.Id)).Select(f => f.Completion.Item.RunId).Distinct())
                if (await store.CountActiveAsync(runId, new HashSet<string>()) == 0)
                    await store.SetRunStatusAsync(runId, RunStatus.Running, RunStatus.Completed);
        }
        finally
        {
            _saving.Release();
        }
    }

    /// <summary>
    /// Saves, trying again after a failure the database may get past (a deadlock, a timeout).
    /// When it can't, the items stay Running until their lease runs out, and are run again.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> CompleteWithRetriesAsync(IReadOnlyCollection<WorkCompletion> completions)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _runtime.Store.CompleteAsync(Owner, completions, CancellationToken.None);
            }
            catch (Exception ex) when (attempt < 4)
            {
                var wait = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
                _log.LogWarning(ex, "Saving {Count} items failed on try {Attempt}; trying again in {Wait}.", completions.Count, attempt, wait);
                await Task.Delay(wait);
            }
        }
    }

    /// <summary>The nodes from which a node can be reached.</summary>
    private static HashSet<string> Before(PipelineDefinition pipeline, string nodeId)
    {
        var before = new HashSet<string>();
        var queue = new Queue<string>([nodeId]);
        while (queue.TryDequeue(out var current))
            foreach (var connection in pipeline.Connections.Where(c => c.To == current))
                if (connection.From != nodeId && before.Add(connection.From))
                    queue.Enqueue(connection.From);
        return before;
    }

    private sealed record Finished(WorkCompletion Completion);
}
