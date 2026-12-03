using System.Text.Json.Nodes;

namespace Ternary.Gears.Pipelines;

/// <summary>
/// Where runs, work items, states, lineage and counts are kept: the environment's database in an
/// app (the Worker project's <c>GearsWork.cs</c> binds it to the app's provider), or memory in
/// tests.
/// </summary>
/// <remarks>
/// A claim must be atomic: two workers asking at once never get the same item. A completion is
/// applied only while the worker still holds the item's lease, so a worker that lost its lease
/// (it stalled, and the item went to another) can't overwrite the newer result.
/// </remarks>
public interface IWorkStore
{
    Task CreateRunAsync(WorkRun run, CancellationToken cancellation = default);
    Task<WorkRun?> GetRunAsync(Guid runId, CancellationToken cancellation = default);

    /// <summary>Moves a run from one status to another, if it's still in the first; true when it was.</summary>
    Task<bool> SetRunStatusAsync(Guid runId, RunStatus from, RunStatus to, CancellationToken cancellation = default);

    /// <summary>The newest run of <paramref name="pipeline"/> started by <paramref name="startedBy"/> that's still running, if any.</summary>
    Task<WorkRun?> GetOpenRunAsync(string pipeline, string startedBy, CancellationToken cancellation = default);

    /// <summary>
    /// Takes the run's lock until a time, if no one holds it (or theirs ran out): a worker holds
    /// it while it claims a barrier's set, so two workers never split one. True when it took it.
    /// </summary>
    Task<bool> TryLockRunAsync(Guid runId, string owner, DateTime now, DateTime until, CancellationToken cancellation = default);

    /// <summary>Gives the run's lock back, if this owner holds it.</summary>
    Task UnlockRunAsync(Guid runId, string owner, CancellationToken cancellation = default);

    /// <summary>Adds items and their input states, together.</summary>
    Task EnqueueAsync(IReadOnlyCollection<WorkItem> items, IReadOnlyCollection<StateEntry> states, CancellationToken cancellation = default);

    /// <summary>
    /// Up to <see cref="WorkClaim.Max"/> queued items at the claim's nodes (in its run, when it
    /// names one) whose wait is over, oldest first, now Running and held by the claim's owner
    /// until <see cref="WorkClaim.LeaseUntil"/>.
    /// </summary>
    Task<IReadOnlyList<WorkItem>> ClaimAsync(WorkClaim claim, CancellationToken cancellation = default);

    /// <summary>Extends the owner's leases on the items it still holds; how many it extended.</summary>
    Task<int> RenewAsync(string owner, IReadOnlyCollection<Guid> itemIds, DateTime leaseUntil, CancellationToken cancellation = default);

    /// <summary>Queues again the running items whose lease ran out (their worker stopped); how many.</summary>
    Task<int> ReleaseExpiredAsync(DateTime now, CancellationToken cancellation = default);

    /// <summary>Queues again the delayed items at these nodes, now their queues are quiet; how many.</summary>
    Task<int> ReleaseDelayedAsync(IReadOnlySet<string> nodeKeys, CancellationToken cancellation = default);

    /// <summary>
    /// Saves claimed items' outcomes, with the items, states, lineage and field counts each made,
    /// in one transaction. An item the owner no longer holds is left out, with what it made (its
    /// counts too: the worker that holds it now counts it); the ids saved are returned.
    /// </summary>
    Task<IReadOnlySet<Guid>> CompleteAsync(string owner, IReadOnlyCollection<WorkCompletion> completions, CancellationToken cancellation = default);

    /// <summary>Cancels a run's queued and delayed items: all of them, a node's, or one; how many.</summary>
    Task<int> CancelAsync(Guid runId, string? nodeId = null, Guid? itemId = null, CancellationToken cancellation = default);

    /// <summary>The runs with items queued at a node.</summary>
    Task<IReadOnlyList<Guid>> GetWaitingRunsAsync(string nodeKey, CancellationToken cancellation = default);

    /// <summary>A run's items still to do (queued, running or delayed) at these nodes, or anywhere when there are none.</summary>
    Task<int> CountActiveAsync(Guid runId, IReadOnlySet<string> nodeKeys, CancellationToken cancellation = default);

    Task<WorkItem?> GetItemAsync(Guid itemId, CancellationToken cancellation = default);
    Task<IReadOnlyList<StateEntry>> GetStatesAsync(Guid itemId, CancellationToken cancellation = default);

    /// <summary>Several items at once (those that exist).</summary>
    Task<IReadOnlyList<WorkItem>> GetItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default);

    /// <summary>Several items' states at once.</summary>
    Task<IReadOnlyList<StateEntry>> GetStatesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default);

    Task<IReadOnlyList<WorkItem>> GetRunItemsAsync(Guid runId, CancellationToken cancellation = default);

    /// <summary>A run's items by node and status.</summary>
    Task<IReadOnlyList<NodeCount>> GetNodeCountsAsync(Guid runId, CancellationToken cancellation = default);

    /// <summary>A run's finished items by node and the output they left by.</summary>
    Task<IReadOnlyList<OutputCount>> GetOutputCountsAsync(Guid runId, CancellationToken cancellation = default);

    /// <summary>
    /// Takes held items (in Review) for a person's decision, as a worker claims queued ones:
    /// they're Running under <paramref name="owner"/>'s lease until <paramref name="until"/>, and
    /// completed with <see cref="CompleteAsync"/>. Items no longer held are left as they are.
    /// </summary>
    /// <returns>The items taken.</returns>
    Task<IReadOnlyList<WorkItem>> TakeHeldAsync(IReadOnlyCollection<Guid> itemIds, string owner, DateTime until, CancellationToken cancellation = default);

    /// <summary>The held items (in Review), by run and node: a pipeline's, or every one's.</summary>
    Task<IReadOnlyList<HeldCount>> GetHeldCountsAsync(string? pipeline, CancellationToken cancellation = default);

    /// <summary>The runs, newest first: a pipeline's, or all of them.</summary>
    Task<IReadOnlyList<WorkRun>> ListRunsAsync(string? pipeline, int take, CancellationToken cancellation = default);

    /// <summary>A page of a run's items at a node (in a status, or any), oldest first, and how many there are.</summary>
    Task<(IReadOnlyList<WorkItem> Items, int Total)> GetNodeItemsAsync(Guid runId, string nodeId, WorkStatus? status, int skip, int take,
        CancellationToken cancellation = default);

    /// <summary>A run's field results by node, field and status, as the workers counted them.</summary>
    Task<IReadOnlyList<FieldCount>> GetFieldCountsAsync(Guid runId, CancellationToken cancellation = default);

    /// <summary>The links from a source record, in every run.</summary>
    Task<IReadOnlyList<LineageEntry>> GetLineageAsync(string sourceType, string sourceId, CancellationToken cancellation = default);

    Task<IReadOnlyList<LineageEntry>> GetRunLineageAsync(Guid runId, CancellationToken cancellation = default);

    /// <summary>
    /// A run's profile (Analyze's counts, decision 40): a node's, or every Analyze node's. The
    /// workers' counts are added up; for Min and Max and the lengths, the extremes are taken.
    /// </summary>
    Task<IReadOnlyList<ProfileTally>> GetProfileAsync(Guid runId, string? nodeId, CancellationToken cancellation = default);

    /// <summary>Every item of a run at a node, in one read.</summary>
    Task<IReadOnlyList<WorkItem>> GetItemsAtAsync(Guid runId, string nodeId, CancellationToken cancellation = default);

    /// <summary>The items made from these (whose parent is one of them).</summary>
    Task<IReadOnlyList<WorkItem>> GetChildrenAsync(IReadOnlyCollection<Guid> parentIds, CancellationToken cancellation = default);

    /// <summary>
    /// Sets items' status and message whatever they were (a rerun replacing them, a rollback),
    /// dropping any lease, so a worker still running one can't save it; and adds
    /// <paramref name="counts"/> (negative ones take back what they counted) under
    /// <paramref name="owner"/>, together. How many it changed.
    /// </summary>
    Task<int> SetStatusAsync(IReadOnlyCollection<Guid> itemIds, WorkStatus status, string? message, DateTime now, string owner,
        IReadOnlyCollection<FieldTally> counts, CancellationToken cancellation = default);

    /// <summary>The links these items made.</summary>
    Task<IReadOnlyList<LineageEntry>> GetItemLineageAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default);

    /// <summary>The imports into these records of a model, in every run.</summary>
    Task<IReadOnlyList<LineageEntry>> GetImportsIntoAsync(string targetType, IReadOnlyCollection<string> targetIds, CancellationToken cancellation = default);

    /// <summary>Removes the links these items made (they were rolled back); how many.</summary>
    Task<int> RemoveLineageAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default);

    /// <summary>
    /// Deletes the states of a pipeline's runs started before a time that are over (not running,
    /// with nothing to do or held), and marks them so. Their items, counts and lineage stay. The runs.
    /// </summary>
    Task<IReadOnlyList<Guid>> DeleteStatesAsync(string pipeline, DateTime startedBefore, DateTime now, CancellationToken cancellation = default);

    /// <summary>Records that a worker is running, or still is.</summary>
    Task HeartbeatAsync(WorkerHost host, CancellationToken cancellation = default);

    Task<IReadOnlyList<WorkerHost>> GetHostsAsync(CancellationToken cancellation = default);

    /// <summary>The environment's Workers (Project-Build-Plan step 5), by id.</summary>
    Task<IReadOnlyList<WorkerConfiguration>> GetWorkersAsync(CancellationToken cancellation = default);

    /// <summary>Adds a Worker, or replaces the one with its id.</summary>
    Task SaveWorkerAsync(WorkerConfiguration worker, DateTime now, CancellationToken cancellation = default);

    /// <summary>Removes a Worker; false when there was none with that id.</summary>
    Task<bool> DeleteWorkerAsync(string id, CancellationToken cancellation = default);
}

/// <summary>A worker asking for items.</summary>
public sealed record WorkClaim(string Owner, IReadOnlySet<string> NodeKeys, int Max, DateTime Now, DateTime LeaseUntil, Guid? RunId = null);

/// <summary>A claimed item's outcome (its fields as they should be saved), and what it made.</summary>
public sealed record WorkCompletion(string Owner, WorkItem Item, IReadOnlyCollection<WorkItem> NewItems, IReadOnlyCollection<StateEntry> States)
{
    public IReadOnlyCollection<LineageEntry> Lineage { get; init; } = [];

    /// <summary>The item's field results, counted for its run's totals.</summary>
    public IReadOnlyCollection<FieldTally> Counts { get; init; } = [];

    /// <summary>What Analyze counted of the item, for its run's profile.</summary>
    public IReadOnlyCollection<ProfileTally> Profile { get; init; } = [];
}

public static class WorkStoreExtensions
{
    /// <summary>Saves one item's outcome; false when its owner no longer holds it.</summary>
    public static async Task<bool> CompleteAsync(this IWorkStore store, WorkCompletion completion, CancellationToken cancellation = default)
        => (await store.CompleteAsync(completion.Owner, [completion], cancellation)).Contains(completion.Item.Id);
}

/// <summary>Rebuilds an item's state from the whole state and patches along its chain.</summary>
public static class WorkStates
{
    /// <summary>The state an item starts with: its own input, or the state after its parent.</summary>
    public static async Task<WorkState> InputOfAsync(IWorkStore store, WorkItem item, CancellationToken cancellation = default)
        => WorkState.FromNode(await InputNodeAsync(store, item, cancellation));

    /// <summary>The state after an item's node ran.</summary>
    public static async Task<WorkState> OutputOfAsync(IWorkStore store, WorkItem item, CancellationToken cancellation = default)
        => WorkState.FromNode(await OutputNodeAsync(store, item, cancellation));

    private static async Task<JsonObject> InputNodeAsync(IWorkStore store, WorkItem item, CancellationToken cancellation)
    {
        var states = await store.GetStatesAsync(item.Id, cancellation);
        if (states.FirstOrDefault(s => s.Input) is { } input)
            return Parse(input.Json);
        if (item.ParentId is not { } parentId)
            return new JsonObject();
        var parent = await store.GetItemAsync(parentId, cancellation)
            ?? throw new InvalidOperationException($"Work item {item.Id}'s parent {parentId} is missing.");
        return await OutputNodeAsync(store, parent, cancellation);
    }

    private static async Task<JsonObject> OutputNodeAsync(IWorkStore store, WorkItem item, CancellationToken cancellation)
    {
        var states = await store.GetStatesAsync(item.Id, cancellation);
        var output = states.FirstOrDefault(s => !s.Input);
        if (output is { Kind: StateKind.Whole })
            return Parse(output.Json);
        var input = await InputNodeAsync(store, item, cancellation);
        return output is null ? input : (JsonObject)MergePatch.Apply(input, JsonNode.Parse(output.Json))!;
    }

    /// <summary>
    /// The states several items start with, read together: a few queries for the whole batch
    /// (one level of parents at a time), rather than a few per item.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, WorkState>> InputsOfAsync(IWorkStore store, IReadOnlyCollection<WorkItem> items, CancellationToken cancellation = default)
    {
        var states = new Dictionary<Guid, List<StateEntry>>();
        var inputs = await InputNodesAsync(store, items, states, cancellation);
        return inputs.ToDictionary(i => i.Key, i => WorkState.FromNode(i.Value));
    }

    /// <summary>The states several items left their nodes with, read together, as <see cref="InputsOfAsync"/> reads their inputs.</summary>
    public static async Task<IReadOnlyDictionary<Guid, WorkState>> OutputsOfAsync(IWorkStore store, IReadOnlyCollection<WorkItem> items, CancellationToken cancellation = default)
    {
        var states = new Dictionary<Guid, List<StateEntry>>();
        var outputs = await OutputNodesAsync(store, items, states, cancellation);
        return outputs.ToDictionary(i => i.Key, i => WorkState.FromNode(i.Value));
    }

    private static async Task<Dictionary<Guid, JsonObject>> InputNodesAsync(IWorkStore store, IReadOnlyCollection<WorkItem> items,
        Dictionary<Guid, List<StateEntry>> states, CancellationToken cancellation)
    {
        await LoadAsync(store, items.Select(i => i.Id), states, cancellation);
        var result = new Dictionary<Guid, JsonObject>();
        var needParent = new List<WorkItem>();
        foreach (var item in items)
        {
            if (states[item.Id].FirstOrDefault(s => s.Input) is { } input) result[item.Id] = Parse(input.Json);
            else if (item.ParentId is null) result[item.Id] = new JsonObject();
            else needParent.Add(item);
        }
        if (needParent.Count == 0)
            return result;
        var parentIds = needParent.Select(i => i.ParentId!.Value).Distinct().ToList();
        var parents = await store.GetItemsAsync(parentIds, cancellation);
        if (parents.Count != parentIds.Count)
            throw new InvalidOperationException($"{parentIds.Count - parents.Count} work items' parents are missing.");
        var outputs = await OutputNodesAsync(store, parents, states, cancellation);
        foreach (var item in needParent)
            result[item.Id] = (JsonObject)outputs[item.ParentId!.Value].DeepClone();
        return result;
    }

    private static async Task<Dictionary<Guid, JsonObject>> OutputNodesAsync(IWorkStore store, IReadOnlyCollection<WorkItem> items,
        Dictionary<Guid, List<StateEntry>> states, CancellationToken cancellation)
    {
        await LoadAsync(store, items.Select(i => i.Id), states, cancellation);
        var result = new Dictionary<Guid, JsonObject>();
        var needInput = new List<WorkItem>();
        foreach (var item in items)
        {
            if (states[item.Id].FirstOrDefault(s => !s.Input) is { Kind: StateKind.Whole } whole) result[item.Id] = Parse(whole.Json);
            else needInput.Add(item);
        }
        if (needInput.Count == 0)
            return result;
        var inputs = await InputNodesAsync(store, needInput, states, cancellation);
        foreach (var item in needInput)
            result[item.Id] = states[item.Id].FirstOrDefault(s => !s.Input) is { } patch
                ? (JsonObject)MergePatch.Apply(inputs[item.Id], JsonNode.Parse(patch.Json))!
                : inputs[item.Id];
        return result;
    }

    private static async Task LoadAsync(IWorkStore store, IEnumerable<Guid> ids, Dictionary<Guid, List<StateEntry>> states, CancellationToken cancellation)
    {
        var missing = ids.Where(id => !states.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0)
            return;
        foreach (var id in missing)
            states[id] = [];
        foreach (var state in await store.GetStatesAsync(missing, cancellation))
            states[state.ItemId].Add(state);
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json) as JsonObject ?? new JsonObject();
}

/// <summary>A store in memory, for tests and trying pipelines out. Not durable.</summary>
public sealed class InMemoryWorkStore : IWorkStore
{
    private static readonly WorkStatus[] Active = [WorkStatus.Queued, WorkStatus.Running, WorkStatus.Delayed];

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, WorkRun> _runs = [];
    private readonly Dictionary<Guid, WorkItem> _items = [];
    private readonly Dictionary<Guid, List<StateEntry>> _states = [];
    private readonly List<LineageEntry> _lineage = [];
    private readonly Dictionary<(Guid Run, string Node, string Field, FieldStatus Status), int> _fields = [];
    private readonly Dictionary<string, WorkerHost> _hosts = [];
    private readonly List<ProfileTally> _profile = [];
    private readonly Dictionary<Guid, (string Owner, DateTime Until)> _locks = [];

    public Task<bool> TryLockRunAsync(Guid runId, string owner, DateTime now, DateTime until, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            if (_locks.TryGetValue(runId, out var held) && held.Owner != owner && held.Until >= now)
                return Task.FromResult(false);
            _locks[runId] = (owner, until);
            return Task.FromResult(true);
        }
    }

    public Task UnlockRunAsync(Guid runId, string owner, CancellationToken cancellation = default)
    {
        lock (_lock)
            if (_locks.TryGetValue(runId, out var held) && held.Owner == owner)
                _locks.Remove(runId);
        return Task.CompletedTask;
    }

    public Task CreateRunAsync(WorkRun run, CancellationToken cancellation = default)
    {
        lock (_lock) _runs[run.Id] = Copy(run);
        return Task.CompletedTask;
    }

    public Task<WorkRun?> GetRunAsync(Guid runId, CancellationToken cancellation = default)
    {
        lock (_lock) return Task.FromResult(_runs.TryGetValue(runId, out var run) ? Copy(run) : null);
    }

    public Task<bool> SetRunStatusAsync(Guid runId, RunStatus from, RunStatus to, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(runId, out var run) || run.Status != from)
                return Task.FromResult(false);
            run.Status = to;
            return Task.FromResult(true);
        }
    }

    public Task<WorkRun?> GetOpenRunAsync(string pipeline, string startedBy, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult(_runs.Values
                .Where(r => r.Status == RunStatus.Running && string.Equals(r.Pipeline, pipeline, StringComparison.OrdinalIgnoreCase) && r.StartedBy == startedBy)
                .OrderByDescending(r => r.Started).Select(Copy).FirstOrDefault());
    }

    public Task EnqueueAsync(IReadOnlyCollection<WorkItem> items, IReadOnlyCollection<StateEntry> states, CancellationToken cancellation = default)
    {
        lock (_lock) Add(items, states, []);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WorkItem>> ClaimAsync(WorkClaim claim, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var claimed = _items.Values
                .Where(i => i.Status == WorkStatus.Queued && claim.NodeKeys.Contains(i.NodeKey)
                    && (claim.RunId is null || i.RunId == claim.RunId) && (i.NotBefore is null || i.NotBefore <= claim.Now))
                .OrderBy(i => i.Created).ThenBy(i => i.Id)
                .Take(claim.Max)
                .ToList();
            foreach (var item in claimed)
            {
                item.Status = WorkStatus.Running;
                item.LeaseOwner = claim.Owner;
                item.LeaseUntil = claim.LeaseUntil;
            }
            return Task.FromResult<IReadOnlyList<WorkItem>>([.. claimed.Select(Copy)]);
        }
    }

    public Task<int> RenewAsync(string owner, IReadOnlyCollection<Guid> itemIds, DateTime leaseUntil, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var count = 0;
            foreach (var id in itemIds)
                if (_items.TryGetValue(id, out var item) && Holds(item, owner))
                {
                    item.LeaseUntil = leaseUntil;
                    count++;
                }
            return Task.FromResult(count);
        }
    }

    public Task<int> ReleaseExpiredAsync(DateTime now, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var expired = _items.Values.Where(i => i.Status == WorkStatus.Running && i.LeaseUntil < now).ToList();
            foreach (var item in expired)
            {
                item.Status = WorkStatus.Queued;
                item.LeaseOwner = null;
                item.LeaseUntil = null;
            }
            return Task.FromResult(expired.Count);
        }
    }

    public Task<int> ReleaseDelayedAsync(IReadOnlySet<string> nodeKeys, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var delayed = _items.Values.Where(i => i.Status == WorkStatus.Delayed && nodeKeys.Contains(i.NodeKey)).ToList();
            foreach (var item in delayed)
                item.Status = WorkStatus.Queued;
            return Task.FromResult(delayed.Count);
        }
    }

    public Task<IReadOnlySet<Guid>> CompleteAsync(string owner, IReadOnlyCollection<WorkCompletion> completions, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var saved = new HashSet<Guid>();
            foreach (var completion in completions)
            {
                if (!_items.TryGetValue(completion.Item.Id, out var current) || !Holds(current, owner))
                    continue;
                _items[current.Id] = Copy(completion.Item);
                Add(completion.NewItems, completion.States, completion.Lineage);
                _profile.AddRange(completion.Profile);
                saved.Add(current.Id);
                foreach (var count in completion.Counts)
                {
                    var key = (count.RunId, count.NodeId, count.Field, count.Status);
                    _fields[key] = _fields.GetValueOrDefault(key) + count.Count;
                }
            }
            return Task.FromResult<IReadOnlySet<Guid>>(saved);
        }
    }

    public Task<int> CancelAsync(Guid runId, string? nodeId = null, Guid? itemId = null, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var items = _items.Values.Where(i => i.RunId == runId && (i.Status is WorkStatus.Queued or WorkStatus.Delayed)
                && (nodeId is null || i.NodeId == nodeId) && (itemId is null || i.Id == itemId)).ToList();
            foreach (var item in items)
                item.Status = WorkStatus.Cancelled;
            return Task.FromResult(items.Count);
        }
    }

    public Task<IReadOnlyList<Guid>> GetWaitingRunsAsync(string nodeKey, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<Guid>>([.. _items.Values.Where(i => i.Status == WorkStatus.Queued && i.NodeKey == nodeKey).Select(i => i.RunId).Distinct()]);
    }

    public Task<int> CountActiveAsync(Guid runId, IReadOnlySet<string> nodeKeys, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult(_items.Values.Count(i => i.RunId == runId && Active.Contains(i.Status) && (nodeKeys.Count == 0 || nodeKeys.Contains(i.NodeKey))));
    }

    public Task<WorkItem?> GetItemAsync(Guid itemId, CancellationToken cancellation = default)
    {
        lock (_lock) return Task.FromResult(_items.TryGetValue(itemId, out var item) ? Copy(item) : null);
    }

    public Task<IReadOnlyList<StateEntry>> GetStatesAsync(Guid itemId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<StateEntry>>(_states.TryGetValue(itemId, out var list) ? [.. list.Select(Copy)] : []);
    }

    public Task<IReadOnlyList<WorkItem>> GetItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<WorkItem>>([.. itemIds.Distinct().Where(_items.ContainsKey).Select(id => Copy(_items[id]))]);
    }

    public Task<IReadOnlyList<StateEntry>> GetStatesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<StateEntry>>([.. itemIds.Distinct().Where(_states.ContainsKey).SelectMany(id => _states[id]).Select(Copy)]);
    }

    public Task<IReadOnlyList<WorkItem>> GetRunItemsAsync(Guid runId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<WorkItem>>([.. _items.Values.Where(i => i.RunId == runId).OrderBy(i => i.Created).Select(Copy)]);
    }

    public Task<IReadOnlyList<NodeCount>> GetNodeCountsAsync(Guid runId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<NodeCount>>([.. _items.Values.Where(i => i.RunId == runId)
                .GroupBy(i => (i.NodeId, i.Status)).Select(g => new NodeCount(g.Key.NodeId, g.Key.Status, g.Count()))]);
    }

    public Task<IReadOnlyList<OutputCount>> GetOutputCountsAsync(Guid runId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<OutputCount>>([.. _items.Values
                .Where(i => i.RunId == runId && i.Output != null && i.Status is not (WorkStatus.Replaced or WorkStatus.RolledBack))
                .GroupBy(i => (i.NodeId, i.Output!)).Select(g => new OutputCount(g.Key.NodeId, g.Key.Item2, g.Count()))]);
    }

    public Task<IReadOnlyList<WorkItem>> TakeHeldAsync(IReadOnlyCollection<Guid> itemIds, string owner, DateTime until, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var taken = itemIds.Distinct().Where(_items.ContainsKey).Select(id => _items[id]).Where(i => i.Status == WorkStatus.Review).ToList();
            foreach (var item in taken)
            {
                item.Status = WorkStatus.Running;
                item.LeaseOwner = owner;
                item.LeaseUntil = until;
            }
            return Task.FromResult<IReadOnlyList<WorkItem>>([.. taken.Select(Copy)]);
        }
    }

    public Task<IReadOnlyList<HeldCount>> GetHeldCountsAsync(string? pipeline, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<HeldCount>>([.. _items.Values
                .Where(i => i.Status == WorkStatus.Review && (pipeline is null || string.Equals(i.Pipeline, pipeline, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(i => (i.RunId, i.Pipeline, i.NodeId)).Select(g => new HeldCount(g.Key.RunId, g.Key.Pipeline, g.Key.NodeId, g.Count()))]);
    }

    public Task<IReadOnlyList<WorkRun>> ListRunsAsync(string? pipeline, int take, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<WorkRun>>([.. _runs.Values
                .Where(r => pipeline is null || string.Equals(r.Pipeline, pipeline, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Started).Take(take).Select(Copy)]);
    }

    public Task<(IReadOnlyList<WorkItem> Items, int Total)> GetNodeItemsAsync(Guid runId, string nodeId, WorkStatus? status, int skip, int take,
        CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var items = _items.Values.Where(i => i.RunId == runId && i.NodeId == nodeId && (status is null || i.Status == status))
                .OrderBy(i => i.Created).ThenBy(i => i.Id).ToList();
            return Task.FromResult<(IReadOnlyList<WorkItem>, int)>(([.. items.Skip(skip).Take(take).Select(Copy)], items.Count));
        }
    }

    public Task<IReadOnlyList<FieldCount>> GetFieldCountsAsync(Guid runId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<FieldCount>>([.. _fields.Where(f => f.Key.Run == runId)
                .Select(f => new FieldCount(f.Key.Node, f.Key.Field, f.Key.Status, f.Value))]);
    }

    public Task<IReadOnlyList<LineageEntry>> GetLineageAsync(string sourceType, string sourceId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<LineageEntry>>([.. _lineage.Where(l => l.SourceType == sourceType && l.SourceId == sourceId).Select(Copy)]);
    }

    public Task<IReadOnlyList<LineageEntry>> GetRunLineageAsync(Guid runId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<LineageEntry>>([.. _lineage.Where(l => l.RunId == runId).Select(Copy)]);
    }

    public Task<IReadOnlyList<ProfileTally>> GetProfileAsync(Guid runId, string? nodeId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult(ValueProfiler.Merge(_profile.Where(p => p.RunId == runId && (nodeId is null || p.NodeId == nodeId))));
    }

    public Task<IReadOnlyList<WorkItem>> GetItemsAtAsync(Guid runId, string nodeId, CancellationToken cancellation = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<WorkItem>>([.. _items.Values.Where(i => i.RunId == runId && i.NodeId == nodeId)
                .OrderBy(i => i.Created).ThenBy(i => i.Id).Select(Copy)]);
    }

    public Task<IReadOnlyList<WorkItem>> GetChildrenAsync(IReadOnlyCollection<Guid> parentIds, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var parents = parentIds.ToHashSet();
            return Task.FromResult<IReadOnlyList<WorkItem>>([.. _items.Values.Where(i => i.ParentId is { } p && parents.Contains(p)).Select(Copy)]);
        }
    }

    public Task<int> SetStatusAsync(IReadOnlyCollection<Guid> itemIds, WorkStatus status, string? message, DateTime now, string owner,
        IReadOnlyCollection<FieldTally> counts, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var changed = 0;
            foreach (var id in itemIds.Distinct())
                if (_items.TryGetValue(id, out var item))
                {
                    item.Status = status;
                    item.Message = message;
                    item.LeaseOwner = null;
                    item.LeaseUntil = null;
                    item.Finished ??= now;
                    changed++;
                }
            foreach (var count in counts)
            {
                var key = (count.RunId, count.NodeId, count.Field, count.Status);
                _fields[key] = _fields.GetValueOrDefault(key) + count.Count;
            }
            return Task.FromResult(changed);
        }
    }

    public Task<IReadOnlyList<LineageEntry>> GetItemLineageAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var ids = itemIds.ToHashSet();
            return Task.FromResult<IReadOnlyList<LineageEntry>>([.. _lineage.Where(l => ids.Contains(l.ItemId)).Select(Copy)]);
        }
    }

    public Task<IReadOnlyList<LineageEntry>> GetImportsIntoAsync(string targetType, IReadOnlyCollection<string> targetIds, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var ids = targetIds.ToHashSet();
            return Task.FromResult<IReadOnlyList<LineageEntry>>([.. _lineage
                .Where(l => l.Kind == LineageKind.Import && l.TargetType == targetType && l.TargetId is { } t && ids.Contains(t)).Select(Copy)]);
        }
    }

    public Task<int> RemoveLineageAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var ids = itemIds.ToHashSet();
            return Task.FromResult(_lineage.RemoveAll(l => ids.Contains(l.ItemId)));
        }
    }

    public Task<IReadOnlyList<Guid>> DeleteStatesAsync(string pipeline, DateTime startedBefore, DateTime now, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            var open = new[] { WorkStatus.Queued, WorkStatus.Running, WorkStatus.Delayed, WorkStatus.Review };
            var runs = _runs.Values.Where(r => string.Equals(r.Pipeline, pipeline, StringComparison.OrdinalIgnoreCase) && r.Started < startedBefore
                && r.Status != RunStatus.Running && r.StatesDeleted is null && !_items.Values.Any(i => i.RunId == r.Id && open.Contains(i.Status))).ToList();
            foreach (var run in runs)
            {
                foreach (var item in _items.Values.Where(i => i.RunId == run.Id))
                    _states.Remove(item.Id);
                run.StatesDeleted = now;
            }
            return Task.FromResult<IReadOnlyList<Guid>>([.. runs.Select(r => r.Id)]);
        }
    }

    public Task HeartbeatAsync(WorkerHost host, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            if (_hosts.TryGetValue(host.Owner, out var known))
                known.LastSeen = host.LastSeen;
            else
                _hosts[host.Owner] = Copy(host);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WorkerHost>> GetHostsAsync(CancellationToken cancellation = default)
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<WorkerHost>>([.. _hosts.Values.Select(Copy)]);
    }

    private readonly Dictionary<string, WorkerConfiguration> _workers = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<WorkerConfiguration>> GetWorkersAsync(CancellationToken cancellation = default)
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<WorkerConfiguration>>([.. _workers.Values.OrderBy(w => w.Id, StringComparer.Ordinal)]);
    }

    public Task SaveWorkerAsync(WorkerConfiguration worker, DateTime now, CancellationToken cancellation = default)
    {
        lock (_lock) _workers[worker.Id] = worker;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteWorkerAsync(string id, CancellationToken cancellation = default)
    {
        lock (_lock) return Task.FromResult(_workers.Remove(id));
    }

    private static bool Holds(WorkItem item, string owner) => item.Status == WorkStatus.Running && item.LeaseOwner == owner;

    private void Add(IReadOnlyCollection<WorkItem> items, IReadOnlyCollection<StateEntry> states, IReadOnlyCollection<LineageEntry> lineage)
    {
        foreach (var item in items)
            _items[item.Id] = Copy(item);
        foreach (var state in states)
        {
            if (!_states.TryGetValue(state.ItemId, out var list))
                _states[state.ItemId] = list = [];
            list.RemoveAll(s => s.Input == state.Input);
            list.Add(Copy(state));
        }
        _lineage.AddRange(lineage.Select(Copy));
    }

    // Copies, so callers can't change what's stored without saving it, as with a database.
    private static WorkItem Copy(WorkItem i) => new()
    {
        Id = i.Id, RunId = i.RunId, Pipeline = i.Pipeline, NodeId = i.NodeId, Status = i.Status, Attempt = i.Attempt,
        NotBefore = i.NotBefore, LeaseOwner = i.LeaseOwner, LeaseUntil = i.LeaseUntil, ParentId = i.ParentId, Depth = i.Depth,
        SourceType = i.SourceType, SourceId = i.SourceId, Output = i.Output, Message = i.Message,
        Created = i.Created, Started = i.Started, Finished = i.Finished
    };

    private static WorkRun Copy(WorkRun r) => new()
    {
        Id = r.Id, Pipeline = r.Pipeline, Commit = r.Commit, StartedBy = r.StartedBy, Started = r.Started, Status = r.Status,
        StatesDeleted = r.StatesDeleted
    };

    private static StateEntry Copy(StateEntry s) => new() { ItemId = s.ItemId, Input = s.Input, Kind = s.Kind, Json = s.Json };

    private static LineageEntry Copy(LineageEntry l) => new()
    {
        RunId = l.RunId, Pipeline = l.Pipeline, NodeId = l.NodeId, Kind = l.Kind, ItemId = l.ItemId, TargetItemId = l.TargetItemId,
        SourceType = l.SourceType, SourceId = l.SourceId, TargetType = l.TargetType, TargetId = l.TargetId, Created = l.Created,
        TargetCreated = l.TargetCreated, Before = l.Before
    };

    private static WorkerHost Copy(WorkerHost h) => new()
    {
        Owner = h.Owner, Worker = h.Worker, WorkerId = h.WorkerId, Machine = h.Machine, ProcessId = h.ProcessId, Version = h.Version, Started = h.Started, LastSeen = h.LastSeen
    };
}
