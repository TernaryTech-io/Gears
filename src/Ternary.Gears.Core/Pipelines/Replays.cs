namespace Ternary.Gears.Pipelines;

/// <summary>
/// What a rerun or a rollback covers: the items chosen at a node, and every item that came after
/// them (made from them, at the nodes after), with the imports any of them made.
/// </summary>
/// <param name="Items">The items at the node.</param>
/// <param name="After">The items after them, still standing (not replaced or rolled back already).</param>
/// <param name="Imports">The records those items wrote (lineage of kind Import), newest first.</param>
/// <param name="Skipped">Items chosen that can't be: still to run, running, or already replaced.</param>
public sealed record ReplayPlan(Guid RunId, string NodeId, IReadOnlyList<WorkItem> Items, IReadOnlyList<WorkItem> After,
    IReadOnlyList<LineageEntry> Imports, int Skipped)
{
    /// <summary>The items and those after them.</summary>
    public IEnumerable<WorkItem> All => Items.Concat(After);
}

/// <summary>
/// Rerun and rollback (A5 step 3). A rerun sends a node's items to it again with the state they
/// had there: they and everything after them are <see cref="WorkStatus.Replaced"/>, and new items
/// take their place, so the nodes after run again. A rollback returns the items to their state
/// before the node: they and everything after are <see cref="WorkStatus.RolledBack"/>, their
/// links are removed, and what their imports wrote is undone by the caller
/// (<see cref="ReplayPlan.Imports"/>; the server deletes created records and restores changed
/// ones, decision 37). A rolled-back item can be rerun.
/// </summary>
public static class Replays
{
    /// <summary>The statuses an item at the node can be rerun or rolled back from: it has finished there.</summary>
    public static readonly IReadOnlySet<WorkStatus> Finished = new HashSet<WorkStatus>
    {
        WorkStatus.Done, WorkStatus.Failed, WorkStatus.Skipped, WorkStatus.Cancelled, WorkStatus.Review, WorkStatus.RolledBack
    };

    // The statuses whose field results the workers counted (the node finished it).
    private static readonly HashSet<WorkStatus> Counted = [WorkStatus.Done, WorkStatus.Failed, WorkStatus.Skipped, WorkStatus.Review];

    /// <summary>The most items a rerun or a rollback covers, after them included.</summary>
    public const int MaxItems = 1_000_000;

    // Past this many items at the node, the run's items and links are read whole rather than by slices.
    private const int ManyItems = 2000;

    /// <summary>
    /// What a rerun or a rollback at <paramref name="nodeId"/> covers: the chosen items there, or
    /// every finished one; and every item after them.
    /// </summary>
    /// <param name="rollBack">For a rollback: a rolled-back item can't be rolled back again.</param>
    /// <exception cref="InvalidOperationException">An item after them is running, or there are too many.</exception>
    /// <exception cref="ArgumentException">A chosen item isn't at the node in the run.</exception>
    public static async Task<ReplayPlan> PlanAsync(IWorkStore store, Guid runId, string nodeId, IReadOnlyCollection<Guid>? itemIds, bool rollBack,
        CancellationToken cancellation = default)
    {
        // An item a person corrected was sent to the node again: the newer one stands for it.
        bool Can(WorkItem i) => Finished.Contains(i.Status) && !(rollBack && i.Status == WorkStatus.RolledBack) && i.Output != HeldItems.Corrected;
        List<WorkItem> items = [];
        var skipped = 0;
        if (itemIds is { Count: > 0 })
        {
            var found = await store.GetItemsAsync(itemIds, cancellation);
            if (found.FirstOrDefault(i => i.RunId != runId || i.NodeId != nodeId) is { } stray)
                throw new ArgumentException($"Item {stray.Id} isn't at {nodeId} in this run.", nameof(itemIds));
            if (found.Count != itemIds.Distinct().Count())
                throw new ArgumentException("Some of the items aren't in this run.", nameof(itemIds));
            items.AddRange(found.Where(Can));
            skipped = found.Count - items.Count;
        }
        else
        {
            // Every one at the node, in one read (paging by offset grows with the square of the items).
            items.AddRange((await store.GetItemsAtAsync(runId, nodeId, cancellation)).Where(Can));
            if (items.Count > MaxItems)
                throw new InvalidOperationException($"A rerun or a rollback covers at most {MaxItems:N0} items.");
        }

        // Everything after them, a level at a time. What a rerun replaced or a rollback undid already stays as it is.
        // Many: the run's items are read once and followed here, rather than asked for a level and a slice at a time.
        var many = items.Count > ManyItems;
        ILookup<Guid?, WorkItem>? byParent = many ? (await store.GetRunItemsAsync(runId, cancellation)).ToLookup(i => i.ParentId) : null;
        List<WorkItem> after = [];
        var seen = items.Select(i => i.Id).ToHashSet();
        IReadOnlyCollection<Guid> level = seen;
        while (level.Count > 0)
        {
            var found = byParent is null ? await store.GetChildrenAsync(level, cancellation) : [.. level.SelectMany(id => byParent[id])];
            var children = found.Where(c => c.Status is not (WorkStatus.Replaced or WorkStatus.RolledBack) && seen.Add(c.Id)).ToList();
            after.AddRange(children);
            if (items.Count + after.Count > MaxItems)
                throw new InvalidOperationException($"A rerun or a rollback covers at most {MaxItems:N0} items, with those after them.");
            level = [.. children.Select(c => c.Id)];
        }

        var running = items.Concat(after).Count(i => i.Status == WorkStatus.Running);
        if (running > 0)
            throw new InvalidOperationException(running == 1
                ? "An item after them is running: wait for it, or cancel the run."
                : $"{running} items after them are running: wait for them, or cancel the run.");

        var lineage = many ? (await store.GetRunLineageAsync(runId, cancellation)).Where(l => seen.Contains(l.ItemId)).ToList()
            : await store.GetItemLineageAsync([.. seen], cancellation);
        var imports = lineage
            .Where(l => l.Kind == LineageKind.Import && l.TargetType is not null && l.TargetId is not null)
            .OrderByDescending(l => l.Created).ToList();
        return new ReplayPlan(runId, nodeId, items, after, imports, skipped);
    }

    /// <summary>
    /// Runs the plan's items again at their node, with the state they arrived with: they and the
    /// items after them are replaced (their field results no longer counted), and new items take
    /// their place. The run is running again. How many were sent.
    /// </summary>
    public static async Task<int> RerunAsync(IWorkStore store, ReplayPlan plan, string owner, string by, DateTime now, CancellationToken cancellation = default)
    {
        if (plan.Items.Count == 0)
            return 0;
        var inputs = await WorkStates.InputsOfAsync(store, plan.Items, cancellation);
        await store.SetStatusAsync([.. plan.All.Select(i => i.Id)], WorkStatus.Replaced, $"Run again by {by}.", now, owner,
            await UncountAsync(store, plan, cancellation), cancellation);
        List<WorkItem> again = [];
        List<StateEntry> states = [];
        foreach (var item in plan.Items)
        {
            var next = new WorkItem
            {
                RunId = item.RunId, Pipeline = item.Pipeline, NodeId = item.NodeId, ParentId = item.ParentId, Depth = 0,
                SourceType = item.SourceType, SourceId = item.SourceId, Created = now
            };
            again.Add(next);
            states.Add(new StateEntry { ItemId = next.Id, Input = true, Kind = StateKind.Whole, Json = inputs[item.Id].ToJson() });
        }
        await store.EnqueueAsync(again, states, cancellation);
        await store.SetRunStatusAsync(plan.RunId, RunStatus.Completed, RunStatus.Running, cancellation);
        await store.SetRunStatusAsync(plan.RunId, RunStatus.Cancelled, RunStatus.Running, cancellation);
        return again.Count;
    }

    /// <summary>
    /// Marks the plan's items and those after them rolled back (their field results no longer
    /// counted) and removes the links they made. Call it once their imports are undone. How many
    /// items it rolled back at the node.
    /// </summary>
    public static async Task<int> RollBackAsync(IWorkStore store, ReplayPlan plan, string owner, string by, DateTime now, CancellationToken cancellation = default)
    {
        if (plan.Items.Count == 0)
            return 0;
        List<Guid> ids = [.. plan.All.Select(i => i.Id)];
        await store.SetStatusAsync(ids, WorkStatus.RolledBack, $"Rolled back by {by}.", now, owner, await UncountAsync(store, plan, cancellation), cancellation);
        await store.RemoveLineageAsync(ids, cancellation);
        if (await store.CountActiveAsync(plan.RunId, new HashSet<string>(), cancellation) == 0)
            await store.SetRunStatusAsync(plan.RunId, RunStatus.Running, RunStatus.Completed, cancellation);
        return plan.Items.Count;
    }

    // Takes back the field results the workers counted for these items, so the run's totals count only what stands.
    private static async Task<IReadOnlyCollection<FieldTally>> UncountAsync(IWorkStore store, ReplayPlan plan, CancellationToken cancellation)
    {
        var counted = plan.All.Where(i => Counted.Contains(i.Status)).ToList();
        if (counted.Count == 0)
            return [];
        var outputs = await WorkStates.OutputsOfAsync(store, counted, cancellation);
        return [.. counted
            .SelectMany(i => outputs[i.Id].Fields.Select(f => (i.RunId, i.NodeId, Field: f.Key, f.Value.Status)))
            .GroupBy(t => t)
            .Select(g => new FieldTally(g.Key.RunId, g.Key.NodeId, g.Key.Field, g.Key.Status, -g.Count()))];
    }
}
