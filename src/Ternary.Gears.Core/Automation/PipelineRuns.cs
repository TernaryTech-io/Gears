using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>A pipeline run in a list.</summary>
public sealed record RunSummary(Guid RunId, string Pipeline, string Status, DateTime Started, string? StartedBy, string? Commit);

/// <summary>A run's counts: its items by node and status, by node and output (the canvas), and its field results.</summary>
public sealed record RunDetail(Guid RunId, string Pipeline, string Status, DateTime Started, string? StartedBy, string? Commit,
    IReadOnlyList<RunNodeCount> Nodes, IReadOnlyList<OutputCount> Outputs, IReadOnlyList<RunFieldCount> Fields, DateTime? StatesDeleted = null);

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
/// A decision on held items (decision 35): the items chosen, or every one held at a node; values
/// to correct; why; and for an approval, the output they leave by (Success when none).
/// </summary>
public sealed record HeldRequest(HeldDecision Decision, IReadOnlyList<Guid>? Items, string? Node, JsonObject? Corrections, string? Reason, string? Output);

/// <summary>What a decision did: how many items it decided, and how many were no longer held (another person decided them).</summary>
public sealed record HeldResult(int Decided, int Skipped);

/// <summary>A run's history: who did what, and when.</summary>
public sealed record RunEvent(string Action, string? NodeId, int Count, string? Details, string By, DateTime At);

/// <summary>An environment's history of what people did to its runs, newest first: the History section's Automation list.</summary>
public sealed record EnvironmentRunEvent(Guid RunId, string Pipeline, string Action, string? NodeId, int Count, string? Details, string By, DateTime At);

/// <summary>An Analyze node's profile in a run (decision 38): how many items it profiled, against which target.</summary>
public sealed record RunNodeProfile(string NodeId, string? Target, int Items, IReadOnlyList<PropertyProfile> Properties);

/// <summary>A model's profile, read from its table on demand (decision 38): its first rows, up to a limit.</summary>
public sealed record ModelProfile(string Model, string? Target, int Rows, bool Partial, IReadOnlyList<PropertyProfile> Properties);

/// <summary>A rerun or a rollback at a node: the items chosen there, or every finished one.</summary>
public sealed record ReplayRequest(string Node, IReadOnlyList<Guid>? Items);

/// <summary>
/// What a rerun or a rollback did: the items at the node it covered, those after them, and the
/// chosen ones it couldn't (still to run, or already replaced). A rollback also says what it
/// undid in the Project Database, and what it left (records in a Database Data Source, or
/// written before Gears kept their earlier values).
/// </summary>
public sealed record ReplayResult(int Items, int After, int Skipped, int Deleted = 0, int Restored = 0, IReadOnlyList<string>? Left = null);

/// <summary>
/// An environment's pipeline runs, read and changed in its database (decision 34): the work tables
/// the Worker uses, through Core's database store with the work classes compiled on the server
/// (<see cref="ModelLibraries"/>). They show whether the Worker is running or not; a change
/// (a cancel) is picked up by its workers.
/// </summary>
public sealed class PipelineRuns(ModelLibraries libraries, EnvironmentService environments, PipelineService pipelines,
    IDataSourceProvider<IGearsRecord, Key> db, ILoggerFactory loggers)
{
    /// <summary>The most items one decision covers.</summary>
    public const int MaxDecided = 100_000;

    /// <summary>How long the server holds items it took for a decision: if it stops meanwhile, their node runs them again.</summary>
    public static readonly TimeSpan DecisionLease = TimeSpan.FromMinutes(5);

    /// <summary>The most items a page has.</summary>
    public const int MaxPage = 200;

    /// <summary>The most steps an item's path is followed back.</summary>
    public const int MaxPath = 500;

    private sealed record Opened(CompiledModels Models, string Connection, ServiceProvider Services, IWorkStore Store, GearsModels Records);

    private readonly ConcurrentDictionary<string, Opened> _opened = new();
    private readonly SemaphoreSlim _opening = new(1, 1);

    /// <summary>The runs in an environment, newest first: a pipeline's, or all. None when nothing has run there.</summary>
    public async Task<IReadOnlyList<RunSummary>> ListAsync(GearsProject project, EnvironmentSlug environment, string? pipeline, int take = 50,
        CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        try
        {
            var runs = await store.ListRunsAsync(string.IsNullOrWhiteSpace(pipeline) ? null : pipeline, Math.Clamp(take, 1, 200), token);
            // Started by a person: their name, rather than their id.
            var people = db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => u.Id.ToString(), u => string.IsNullOrWhiteSpace(u.Name) ? u.Email : u.Name, StringComparer.OrdinalIgnoreCase);
            return [.. runs.Select(r => Summary(r) with { StartedBy = r.StartedBy is { } by && people.TryGetValue(by, out var name) ? name : r.StartedBy })];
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
            [.. (await store.GetFieldCountsAsync(runId, token)).Select(c => new RunFieldCount(c.NodeId, c.Field, c.Status.ToString(), c.Count))
                .Where(c => c.Count != 0)],
            run.StatesDeleted);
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
    public async Task<int> CancelAsync(GearsProject project, EnvironmentSlug environment, Guid runId, GearsUser user, CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        var run = await RunAsync(store, runId, token);
        await store.SetRunStatusAsync(runId, RunStatus.Running, RunStatus.Cancelled, token);
        var cancelled = await store.CancelAsync(runId, cancellation: token);
        Record(project, environment, run.Id, run.Pipeline, "Cancelled", null, cancelled, null, user);
        return cancelled;
    }

    /// <summary>The items held for a person (in Review) in an environment, by run and node: a pipeline's, or every one's.</summary>
    public async Task<IReadOnlyList<HeldCount>> HeldAsync(GearsProject project, EnvironmentSlug environment, string? pipeline, CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        try
        {
            return [.. (await store.GetHeldCountsAsync(string.IsNullOrWhiteSpace(pipeline) ? null : pipeline, token))
                .OrderBy(h => h.Pipeline, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.RunId).ThenBy(h => h.NodeId, StringComparer.Ordinal)];
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            return [];
        }
    }

    /// <summary>
    /// Decides held items (decision 35): approves them (with any corrections) so they go on,
    /// rejects them so they fail, or corrects them so their node runs them again. Each is taken
    /// first, so an item someone else decided meanwhile is skipped. The run goes on (it's running
    /// again) when the items have somewhere to go, and the decision is kept in its history.
    /// </summary>
    /// <exception cref="GearsException">There's no such run, nothing was chosen, or its pipeline isn't in the environment any more.</exception>
    public async Task<HeldResult> DecideAsync(GearsProject project, EnvironmentSlug environment, Guid runId, HeldRequest request, GearsUser user,
        CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        var run = await RunAsync(store, runId, token);
        var (_, definitions) = await pipelines.DefinitionsAsync(project, environment, token);
        var pipeline = definitions.FirstOrDefault(p => string.Equals(p.Name, run.Pipeline, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Conflict, $"The pipeline {run.Pipeline} isn't in {environments.Info(project, environment).Name} any more.");

        // The items: those chosen, or every one held at the node.
        List<Guid> ids;
        if (request.Items is { Count: > 0 } chosen)
            ids = [.. chosen.Distinct()];
        else if (!string.IsNullOrWhiteSpace(request.Node))
        {
            ids = [];
            for (var skip = 0; ids.Count < MaxDecided; skip += MaxPage)
            {
                var (page, _) = await store.GetNodeItemsAsync(runId, request.Node, WorkStatus.Review, skip, MaxPage, token);
                ids.AddRange(page.Select(i => i.Id));
                if (page.Count < MaxPage)
                    break;
            }
        }
        else
            throw new GearsException(GearsError.Validation, "Choose the items to decide, or the node whose held items they are.");
        if (ids.Count > MaxDecided)
            throw new GearsException(GearsError.Validation, $"A decision covers at most {MaxDecided:N0} items.");
        if (request.Decision == HeldDecision.Approve && request.Output is { Length: > 0 } output
            && !pipeline.Connections.Any(c => c.Output.Equals(output, StringComparison.OrdinalIgnoreCase)) && !output.Equals(NodeOutputs.Success, StringComparison.OrdinalIgnoreCase))
            throw new GearsException(GearsError.Validation, $"Nothing is connected to {output}: approve them by Success, or by an output that's connected.");

        var owner = Owner(user);
        var by = NameOf(user);
        int decided = 0, sentOn = 0;
        string? node = request.Node;
        foreach (var slice in ids.Chunk(MaxPage))
        {
            var now = DateTime.UtcNow;
            var taken = await store.TakeHeldAsync(slice, owner, now + DecisionLease, token);
            if (taken.Count == 0)
                continue;
            node ??= taken.Select(i => i.NodeId).Distinct().Count() == 1 ? taken[0].NodeId : null;
            var inputs = await WorkStates.InputsOfAsync(store, taken, token);
            var outputs = await WorkStates.OutputsOfAsync(store, taken, token);
            List<WorkCompletion> completions;
            try
            {
                completions = [.. taken.Select(i => HeldItems.Decide(pipeline, i, inputs[i.Id], outputs[i.Id], request.Decision, owner, by, now,
                    request.Corrections, request.Reason, request.Output))];
            }
            catch (ArgumentException e)
            {
                throw new GearsException(GearsError.Validation, e.Message);
            }
            var saved = await store.CompleteAsync(owner, completions, token);
            decided += saved.Count;
            sentOn += completions.Where(c => saved.Contains(c.Item.Id)).Sum(c => c.NewItems.Count);
        }
        if (sentOn > 0)
            await store.SetRunStatusAsync(runId, RunStatus.Completed, RunStatus.Running, token);
        else if (decided > 0 && await store.CountActiveAsync(runId, new HashSet<string>(), token) == 0)
            await store.SetRunStatusAsync(runId, RunStatus.Running, RunStatus.Completed, token);
        if (decided > 0)
        {
            var details = new List<string>();
            if (request.Corrections is { Count: > 0 } corrections)
                details.Add($"Corrected {string.Join(", ", corrections.Select(c => $"{c.Key} to {c.Value?.ToJsonString() ?? "null"}"))}");
            if (!string.IsNullOrWhiteSpace(request.Reason))
                details.Add(request.Reason.Trim());
            Record(project, environment, run.Id, run.Pipeline, request.Decision switch
            {
                HeldDecision.Approve => "Approved",
                HeldDecision.Reject => "Rejected",
                _ => "Corrected"
            }, node, decided, details.Count == 0 ? null : string.Join(". ", details), user);
        }
        return new HeldResult(decided, ids.Count - decided);
    }

    /// <summary>
    /// Runs a node's items again (all its finished ones, or those chosen) with the state they
    /// arrived with: they and everything after them are replaced, and the nodes after run again.
    /// The environment's Worker picks them up.
    /// </summary>
    /// <exception cref="GearsException">There's no such run or node, its states are deleted, or items after them are running.</exception>
    public async Task<ReplayResult> RerunAsync(GearsProject project, EnvironmentSlug environment, Guid runId, ReplayRequest request, GearsUser user,
        CancellationToken token = default)
    {
        var (store, run, plan) = await PlanAsync(project, environment, runId, request, rollBack: false, token);
        var by = NameOf(user);
        var sent = await Replays.RerunAsync(store, plan, Owner(user), by, DateTime.UtcNow, token);
        if (sent > 0)
            Record(project, environment, run.Id, run.Pipeline, "Reran", plan.NodeId, sent,
                plan.After.Count > 0 ? $"{plan.After.Count:N0} {(plan.After.Count == 1 ? "item" : "items")} after it replaced" : null, user);
        return new ReplayResult(sent, plan.After.Count, plan.Skipped);
    }

    /// <summary>
    /// Rolls a node's items back to their state before it (all its finished ones, or those
    /// chosen), with everything after them (decision 37): the records their imports created in
    /// the Project Database are deleted, and those they changed get their earlier values back.
    /// Records in a Database Data Source are left as they are. The items can be rerun after.
    /// </summary>
    /// <exception cref="GearsException">
    /// There's no such run or node, its states are deleted, items after them are running, or a
    /// record was changed since by another run (roll that back first).
    /// </exception>
    public async Task<ReplayResult> RollBackAsync(GearsProject project, EnvironmentSlug environment, Guid runId, ReplayRequest request, GearsUser user,
        CancellationToken token = default)
    {
        var (store, run, plan) = await PlanAsync(project, environment, runId, request, rollBack: true, token);
        var models = (await OpenAsync(project, environment, token)).Records;
        var mine = plan.All.Select(i => i.Id).ToHashSet();
        List<string> left = [];
        var undo = new List<(LineageEntry Import, GearsModel Model)>();
        foreach (var import in plan.Imports)
        {
            if (models.Find(import.TargetType!) is { IsShape: false } model)
                undo.Add((import, model));
            else
                left.Add($"{import.TargetType} {import.TargetId} isn't in the Project Database: Gears can't roll it back.");
        }
        // A record another run's import wrote since can't go back without losing that: it's rolled back first.
        // What tries a rerun replaced wrote to the same records in this run goes with them (the standing import carries it).
        HashSet<Guid> earlierTries = [];
        foreach (var group in undo.GroupBy(p => p.Model.Name, StringComparer.OrdinalIgnoreCase))
        {
            var ours = group.ToList();
            var others = (await store.GetImportsIntoAsync(ours[0].Import.TargetType!, [.. ours.Select(o => o.Import.TargetId!)], token))
                .Where(l => !mine.Contains(l.ItemId)).ToList();
            foreach (var (import, model) in ours)
            {
                var same = others.Where(o => string.Equals(o.TargetId, import.TargetId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (same.FirstOrDefault(o => o.Created > import.Created) is { } later)
                    throw new GearsException(GearsError.Conflict,
                        $"{model.Name} {import.TargetId} was written since by {(later.RunId == run.Id ? "another item of this run" : $"run {later.RunId.ToString()[..8]}")}: roll that back first.");
                earlierTries.UnionWith(same.Where(o => o.RunId == run.Id).Select(o => o.ItemId));
            }
        }
        if (earlierTries.Count > 0)
            earlierTries = [.. (await store.GetItemsAsync(earlierTries, token)).Where(i => i.Status == WorkStatus.Replaced).Select(i => i.Id)];

        // Newest first, so a record written twice ends with its values from before the first.
        int deleted = 0, restored = 0;
        foreach (var (import, model) in undo)
        {
            var key = new Key(import.TargetId!);
            try
            {
                if (import.TargetCreated)
                {
                    if (models.Delete(model, key))
                        deleted++;
                }
                else if (import.Before is { } before && System.Text.Json.Nodes.JsonNode.Parse(before) is System.Text.Json.Nodes.JsonObject values)
                {
                    if (models.Fetch(model, key) is { } record)
                    {
                        GearsModels.Set(model, record, values);
                        models.Update(model, [record]);
                        restored++;
                    }
                    else
                        left.Add($"{model.Name} {import.TargetId} is gone, so its earlier values weren't restored.");
                }
                else
                    left.Add($"{model.Name} {import.TargetId} was changed before Gears kept a record's earlier values: it's left as it is.");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new GearsException(GearsError.Conflict,
                    $"{model.Name} {import.TargetId} couldn't be rolled back ({e.GetBaseException().Message}). {deleted} deleted and {restored} restored before it; the items aren't rolled back yet.");
            }
        }

        var rolledBack = await Replays.RollBackAsync(store, plan, Owner(user), NameOf(user), DateTime.UtcNow, token);
        if (earlierTries.Count > 0)
            await store.RemoveLineageAsync(earlierTries, token);
        if (rolledBack > 0)
        {
            List<string> details = [];
            if (plan.After.Count > 0) details.Add($"{plan.After.Count:N0} {(plan.After.Count == 1 ? "item" : "items")} after it");
            if (deleted > 0) details.Add($"{deleted:N0} {(deleted == 1 ? "record" : "records")} deleted");
            if (restored > 0) details.Add($"{restored:N0} restored");
            if (left.Count > 0) details.Add($"{left.Count:N0} left as they were");
            Record(project, environment, run.Id, run.Pipeline, "Rolled back", plan.NodeId, rolledBack, details.Count == 0 ? null : string.Join(", ", details), user);
        }
        return new ReplayResult(rolledBack, plan.After.Count, plan.Skipped, deleted, restored, left);
    }

    private async Task<(IWorkStore Store, WorkRun Run, ReplayPlan Plan)> PlanAsync(GearsProject project, EnvironmentSlug environment, Guid runId,
        ReplayRequest request, bool rollBack, CancellationToken token)
    {
        var store = await StoreAsync(project, environment, token);
        var run = await RunAsync(store, runId, token);
        if (run.StatesDeleted is { } deleted)
            throw new GearsException(GearsError.Conflict, $"This run's states were deleted on {deleted:yyyy-MM-dd}, after the time its pipeline keeps them: it can't be rerun or rolled back.");
        if (string.IsNullOrWhiteSpace(request.Node))
            throw new GearsException(GearsError.Validation, "Name the node to rerun or roll back from.");
        var (_, definitions) = await pipelines.DefinitionsAsync(project, environment, token);
        var pipeline = definitions.FirstOrDefault(p => string.Equals(p.Name, run.Pipeline, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Conflict, $"The pipeline {run.Pipeline} isn't in {environments.Info(project, environment).Name} any more.");
        if (pipeline.Node(request.Node) is null)
            throw new GearsException(GearsError.Conflict, $"{run.Pipeline} has no node {request.Node} any more.");
        try
        {
            return (store, run, await Replays.PlanAsync(store, runId, request.Node, request.Items, rollBack, token));
        }
        catch (ArgumentException e)
        {
            throw new GearsException(GearsError.Validation, e.Message);
        }
        catch (InvalidOperationException e)
        {
            throw new GearsException(GearsError.Conflict, e.Message);
        }
    }

    /// <summary>The most rows a model's profile reads.</summary>
    public const int MaxProfiled = 50_000;

    /// <summary>A run's profiles: each Analyze node's (or one node's), per property, against its target.</summary>
    /// <exception cref="GearsException">There's no such run.</exception>
    public async Task<IReadOnlyList<RunNodeProfile>> ProfileAsync(GearsProject project, EnvironmentSlug environment, Guid runId, string? nodeId,
        CancellationToken token = default)
    {
        var store = await StoreAsync(project, environment, token);
        var run = await RunAsync(store, runId, token);
        IReadOnlyList<ProfileTally> tallies;
        try
        {
            tallies = await store.GetProfileAsync(runId, string.IsNullOrWhiteSpace(nodeId) ? null : nodeId, token);
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            // Work tables an older Worker made, before profiles had a table.
            tallies = [];
        }
        PipelineDefinition? pipeline = null;
        try
        {
            pipeline = (await pipelines.DefinitionsAsync(project, environment, token)).Item2
                .FirstOrDefault(p => string.Equals(p.Name, run.Pipeline, StringComparison.OrdinalIgnoreCase));
        }
        catch (GearsException) { }
        return [.. tallies.GroupBy(t => t.NodeId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var properties = ProfileReport.Properties(g);
            var target = pipeline?.Node(g.Key)?.Settings?["target"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : null;
            return new RunNodeProfile(g.Key, target, properties.Count == 0 ? 0 : properties.Max(p => p.Seen), properties);
        })];
    }

    /// <summary>
    /// Profiles a Project Database model's table (decision 38): its first <see cref="MaxProfiled"/>
    /// rows, per property, against a target model or shape when one is named (decision 39).
    /// </summary>
    /// <exception cref="GearsException">There's no such model, or target, in the environment's build.</exception>
    public async Task<ModelProfile> ProfileModelAsync(GearsProject project, EnvironmentSlug environment, string modelName, string? targetName,
        CancellationToken token = default)
    {
        var opened = await OpenAsync(project, environment, token);
        var model = opened.Records.Find(modelName) is { IsShape: false } found ? found
            : throw new GearsException(GearsError.NotFound, $"There's no Project Database model {modelName} in {environments.Info(project, environment).Name}'s build.");
        ProfileTarget? target = null;
        if (!string.IsNullOrWhiteSpace(targetName))
        {
            // A model, or a shape: a class of the Models library that isn't stored.
            var type = opened.Records.Find(targetName)?.Type ?? opened.Models.Assembly.GetTypes().FirstOrDefault(t =>
                t is { IsClass: true, IsAbstract: false, IsPublic: true } && t.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase)
                && !typeof(IRecord).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
                ?? throw new GearsException(GearsError.NotFound, $"There's no model or shape {targetName} in {environments.Info(project, environment).Name}'s build.");
            target = new GearsModels(opened.Services, [], [type]).Find(type.Name)!.ProfileTarget();
        }
        var limits = new ProfileLimits();
        var tallies = new Dictionary<(string, ProfileKind, string), int>();
        var extremes = new List<ProfileTally>();
        var rows = 0;
        var partial = false;
        await Task.Run(() =>
        {
            foreach (var record in opened.Records.Query(model))
            {
                token.ThrowIfCancellationRequested();
                if (rows == MaxProfiled)
                {
                    partial = true;
                    break;
                }
                rows++;
                var values = GearsModels.ToJson(model, record);
                values.Remove(nameof(IRecord.Id));
                foreach (var (property, kind, key) in ValueProfiler.Profile(values, target, limits))
                {
                    if (ValueProfiler.IsExtreme(kind))
                        extremes.Add(new ProfileTally(Guid.Empty, model.Name, property, kind, key, 1));
                    else
                        tallies[(property, kind, key)] = tallies.GetValueOrDefault((property, kind, key)) + 1;
                }
                // Extremes kept as they go, so they don't pile up.
                if (extremes.Count > 10_000)
                {
                    var merged = ValueProfiler.Merge(extremes);
                    extremes.Clear();
                    extremes.AddRange(merged);
                }
            }
        }, token);
        var all = tallies.Select(t => new ProfileTally(Guid.Empty, model.Name, t.Key.Item1, t.Key.Item2, t.Key.Item3, t.Value)).Concat(extremes);
        return new ModelProfile(model.Name, target?.Name, rows, partial, ProfileReport.Properties(all));
    }

    private static string NameOf(GearsUser user) => string.IsNullOrWhiteSpace(user.Name) ? user.Email : user.Name;

    private static string Owner(GearsUser user) => $"gears-server:{user.Id}:{Guid.NewGuid():N}";

    /// <summary>What people did to an environment's runs, newest first: the History section's Automation list.</summary>
    public IReadOnlyList<EnvironmentRunEvent> EnvironmentHistory(GearsProject project, EnvironmentSlug environment, int take = 200)
        => [.. db.Find<GearsRunEvent>(q => q.Where(e => e.ProjectId == project.Id && e.Environment == environment.Value)
                .OrderByDescending(e => e.At).Take(Math.Clamp(take, 1, 1000)).ToList())
            .Select(e => new EnvironmentRunEvent(e.RunId, e.Pipeline, e.Action, e.NodeId, e.Count, e.Details, e.UserName, DateTime.SpecifyKind(e.At, DateTimeKind.Utc)))];

    /// <summary>A run's history (who started, cancelled or decided what), oldest first.</summary>
    public IReadOnlyList<RunEvent> History(GearsProject project, EnvironmentSlug environment, Guid runId)
        => [.. db.Find<GearsRunEvent>(q => q.Where(e => e.RunId == runId).ToList())
            .Where(e => e.ProjectId == project.Id && e.Environment == environment.Value)
            // Stored as UTC, read back without saying so.
            .OrderBy(e => e.At).Select(e => new RunEvent(e.Action, e.NodeId, e.Count, e.Details, e.UserName, DateTime.SpecifyKind(e.At, DateTimeKind.Utc)))];

    /// <summary>Keeps what a person did to a run in its history.</summary>
    public void Record(GearsProject project, EnvironmentSlug environment, Guid runId, string pipeline, string action, string? nodeId, int count,
        string? details, GearsUser user)
        => Record(project, environment, runId, pipeline, action, nodeId, count, details, NameOf(user), user.Id);

    /// <summary>Keeps what happened to a run in its history, by a name: a person's, or a trigger's (Schedule).</summary>
    public void Record(GearsProject project, EnvironmentSlug environment, Guid runId, string pipeline, string action, string? nodeId, int count,
        string? details, string by, Key? userId = null)
        => db.Insert(new GearsRunEvent
        {
            ProjectId = project.Id, Environment = environment.Value, RunId = runId, Pipeline = pipeline, NodeId = nodeId, Action = action,
            Count = count, Details = details, UserId = userId ?? Key.NewKey(), UserName = by, At = DateTime.UtcNow
        });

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

    /// <summary>
    /// Adds the columns a newer Gears has to work tables an older Worker made (their earlier
    /// values, for a rollback). Tables that aren't there yet are left for the Worker to make.
    /// </summary>
    private async Task AddColumnsAsync(IServiceProvider provider, IWorkStore store, CancellationToken token)
    {
        try
        {
            await store.ListRunsAsync(null, 1, token);
        }
        catch (Exception e) when (NoWorkTables(e) && !e.GetBaseException().Message.Contains("column", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A missing column: the tables are there, from an older Worker.
        }
        try
        {
            provider.GetService<WorkTables>()?.EnsureCreated();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            loggers.CreateLogger<PipelineRuns>().LogWarning(e, "The work tables' new columns couldn't be added.");
        }
    }

    // The work tables are made when the Worker first runs in the environment.
    private static bool NoWorkTables(Exception e)
        => e is not (OperationCanceledException or GearsException) && e.GetBaseException().Message is var message
           && (message.Contains("no such table", StringComparison.OrdinalIgnoreCase)
               || message.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
               || message.Contains("Invalid object name", StringComparison.OrdinalIgnoreCase)
               || message.Contains("doesn't exist", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The environment's Workers (Project-Build-Plan step 5) and the heartbeats of what runs, from
    /// its database; nothing while it has no database or work tables yet.
    /// </summary>
    public async Task<(IReadOnlyList<WorkerConfiguration> Workers, IReadOnlyList<WorkerHost> Hosts)> WorkersAsync(GearsProject project, EnvironmentSlug environment,
        CancellationToken token = default)
    {
        if (environments.ConnectionString(project, environment) is null || (!environment.IsDevelopment && environments.Info(project, environment).AppliedCommit is null))
            return ([], []);
        try
        {
            var store = await StoreAsync(project, environment, token);
            return (await store.GetWorkersAsync(token), await store.GetHostsAsync(token));
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            return ([], []);
        }
    }

    /// <summary>Adds or replaces one of the environment's Workers in its database, making the work tables when they're missing.</summary>
    /// <exception cref="GearsException">The environment has no database or build yet.</exception>
    public async Task SaveWorkerAsync(GearsProject project, EnvironmentSlug environment, WorkerConfiguration worker, CancellationToken token = default)
    {
        var opened = await OpenAsync(project, environment, token);
        opened.Services.GetService<WorkTables>()?.EnsureCreated();
        await opened.Store.SaveWorkerAsync(worker, DateTime.UtcNow, token);
    }

    /// <summary>Removes one of the environment's Workers from its database; false when there was none.</summary>
    public async Task<bool> DeleteWorkerAsync(GearsProject project, EnvironmentSlug environment, string id, CancellationToken token = default)
    {
        try
        {
            return await (await StoreAsync(project, environment, token)).DeleteWorkerAsync(id, token);
        }
        catch (Exception e) when (NoWorkTables(e))
        {
            return false;
        }
    }

    /// <summary>
    /// The server's loggers, for an environment's work store, without EF's failed commands and
    /// queries: an environment whose Worker hasn't run yet has no work tables, and every read of
    /// its Workers, hosts or runs (the Environment page asks often) would log an error the caller
    /// expects and handles (<see cref="NoWorkTables"/>). Other failures still reach the caller.
    /// </summary>
    private static ILoggerFactory WorkStoreLoggers(ILoggerFactory server)
        => LoggerFactory.Create(logging => logging
            .SetMinimumLevel(LogLevel.Trace) // the server's own filters decide the rest
            .AddProvider(new ForwardedLoggers(server))
            .AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Critical)
            .AddFilter("Microsoft.EntityFrameworkCore.Query", LogLevel.Critical));

    // Hands each category to the server's loggers, which stay the server's (not disposed with the work store).
    private sealed class ForwardedLoggers(ILoggerFactory server) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => server.CreateLogger(categoryName);
        public void Dispose() { }
    }

    /// <summary>The environment's work store, on its database, with the work classes as its build has them.</summary>
    private async Task<IWorkStore> StoreAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
        => (await OpenAsync(project, environment, token)).Store;

    /// <summary>The environment's work store, and its Project Database's records (for a rollback), as its build has them.</summary>
    private async Task<Opened> OpenAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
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
            return known;
        await _opening.WaitAsync(token);
        try
        {
            if (_opened.TryGetValue(key, out known) && known.Models == models && known.Connection == connection)
                return known;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TernaryData:DataSources:Database:Provider"] = project.Provider.ToString(),
                ["TernaryData:DataSources:Database:ConnectionString"] = connection
            }).Build();
            var services = new ServiceCollection();
            services.AddSingleton(_ => WorkStoreLoggers(loggers));
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            services.AddSingleton<IConfiguration>(configuration);
            models.RegisterWorkStore(services, configuration);
            models.RegisterProjectDatabase(services, configuration);
            var provider = services.BuildServiceProvider();
            var store = provider.GetService<IWorkStore>()
                ?? throw new GearsException(GearsError.Conflict, "The project's work tables couldn't be opened on the server.");
            await AddColumnsAsync(provider, store, token);
            // The Project Database's models only: a rollback never writes to a Database Data Source.
            var opened = new Opened(models, connection, provider, store, new GearsModels(provider, models.Categories, []));
            if (_opened.TryGetValue(key, out var old))
                _ = old.Services.DisposeAsync();
            _opened[key] = opened;
            return opened;
        }
        finally
        {
            _opening.Release();
        }
    }
}
