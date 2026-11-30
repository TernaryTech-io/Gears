using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;

namespace Ternary.Gears.Automation;

/// <summary>One step of a workflow run: the node, what came in, how each item went, and what it sent on (the first items of each).</summary>
public sealed record WorkflowStepTrace(string Node, string Type, DateTime Started, long Milliseconds,
    IReadOnlyList<StepItem> Input, int InputTotal, IReadOnlyList<StepOutcome> Outcomes, IReadOnlyList<StepItem> Items, int Total);

/// <summary>A workflow's run: what started it, how it went, and (when asked for one run) its trace.</summary>
public sealed record WorkflowRunInfo(string Id, string Workflow, string Environment, string Trigger, string Status, string? StartedBy,
    DateTime Started, DateTime? Finished, long? Milliseconds, string? Error, IReadOnlyList<WorkflowStepTrace>? Trace);

/// <summary>
/// Runs workflows on the Gears server (decided 2026-11-17): from its trigger, node by node in the
/// order items reach them, each node over every item that came to it, as n8n does. Gears' own node
/// types run here, writing for real to the environment's database (unlike Execute step's dry run).
/// Each run is kept with its trace in the Gears database.
/// </summary>
/// <remarks>
/// Limits, so one workflow can't hold the server: <see cref="Timeout"/>, <see cref="MaxSteps"/>
/// (a node over one item is a step), and per project <see cref="MaxRunning"/> runs at once with
/// <see cref="MaxWaiting"/> more waiting; beyond that a run is refused (429). A workflow can't
/// loop back yet. Runs are on Development, with the workflow as it's drawn; triggers in other
/// environments come next (A7 step 4).
/// </remarks>
public sealed class WorkflowRunner(NodeHost host, IDataSourceProvider<IGearsRecord, Key> db)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a run may wait for its services: the models' compile at a new commit, once.</summary>
    public static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(2);
    public const int MaxSteps = 1000;
    public const int MaxRunning = 2;
    public const int MaxWaiting = 8;
    /// <summary>How many items of each step's input and output the trace keeps.</summary>
    public const int TraceItems = 50;
    /// <summary>How many runs of each workflow are kept.</summary>
    public const int KeptRuns = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class Gate { public readonly SemaphoreSlim Running = new(MaxRunning, MaxRunning); public int Waiting; }
    private readonly ConcurrentDictionary<string, Gate> _gates = new();

    /// <summary>Runs <paramref name="workflow"/> on Development, started with <paramref name="values"/>, and returns the run with its trace.</summary>
    /// <exception cref="GearsException">It can't run (a problem, no trigger, a loop), or too many runs are waiting.</exception>
    public Task<WorkflowRunInfo> RunAsync(GearsProject project, GearsUser? user, PipelineDefinition workflow, JsonObject? values, string trigger,
        CancellationToken token = default)
        => RunAsync(project, EnvironmentSlug.Development, user, workflow, values, trigger, null, null, token);

    /// <summary>
    /// Runs <paramref name="workflow"/> in <paramref name="environment"/> (its database, Vault and
    /// files; another environment's models at its commit), from <paramref name="startAt"/> (a
    /// trigger node; every node nothing comes into when null), with <paramref name="values"/>.
    /// A Respond node answers through <paramref name="reply"/>.
    /// </summary>
    /// <exception cref="GearsException">It can't run (a problem, no trigger, a loop), or too many runs are waiting.</exception>
    public async Task<WorkflowRunInfo> RunAsync(GearsProject project, EnvironmentSlug environment, GearsUser? user, PipelineDefinition workflow,
        JsonObject? values, string trigger, string? startAt, Pipelines.Standard.WorkflowReply? reply, CancellationToken token = default)
    {
        var order = Order(workflow);
        var gate = _gates.GetOrAdd(project.Slug, _ => new Gate());
        if (Interlocked.Increment(ref gate.Waiting) > MaxRunning + MaxWaiting)
        {
            Interlocked.Decrement(ref gate.Waiting);
            throw new GearsException(GearsError.Busy, $"{project.Name} has {MaxRunning + MaxWaiting} workflow runs going already. Try again shortly.");
        }
        try
        {
            await gate.Running.WaitAsync(token);
            try
            {
                return await RunCoreAsync(project, environment, user, workflow, order, values ?? [], trigger, startAt, reply, token);
            }
            finally
            {
                gate.Running.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref gate.Waiting);
        }
    }

    private async Task<WorkflowRunInfo> RunCoreAsync(GearsProject project, EnvironmentSlug environment, GearsUser? user, PipelineDefinition workflow,
        IReadOnlyList<NodeDefinition> order, JsonObject values, string trigger, string? startAt, Pipelines.Standard.WorkflowReply? reply, CancellationToken token)
    {
        var record = new GearsWorkflowRun
        {
            ProjectId = project.Id, Environment = environment.Value, Workflow = workflow.Name, Trigger = trigger,
            Status = "Running", StartedBy = user?.Id.ToString(), Started = DateTime.UtcNow
        };
        db.Insert(record);
        var started = Stopwatch.GetTimestamp();
        List<WorkflowStepTrace> trace = [];
        string? error = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            var log = new StepLog();
            // The run's services first: the first run at a commit may compile its models, which every
            // later run shares, so that isn't the workflow's time (it has its own, longer limit).
            timeout.CancelAfter(PrepareTimeout);
            NodeScope prepared;
            try
            {
                prepared = await host.CreateAsync(project, environment, dryRun: false, log, timeout.Token,
                    services => { if (reply is not null) services.AddSingleton(reply); });
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new GearsException(GearsError.Conflict, $"The project's models took longer than {PrepareTimeout.TotalSeconds:0} seconds to compile, so the workflow didn't run.");
            }
            await using var scope = prepared;
            timeout.CancelAfter(Timeout);
            var runId = Guid.NewGuid();
            var arrived = workflow.Nodes.ToDictionary(n => n.Id, _ => new List<(WorkState State, SourceRef? Source)>());
            foreach (var entry in workflow.EntryNodes().Where(n => startAt is null || n.Id == startAt))
                arrived[entry.Id].Add((WorkState.Of(values), null));
            var steps = 0;
            // A trigger refusing what it's started with (its run check, Trigger-Models-Plan step 9), with nothing on its Failure: the run fails, saying why.
            string? refused = null;
            foreach (var node in order)
            {
                var items = arrived[node.Id];
                if (items.Count == 0)
                    continue; // not reached this time
                var at = DateTime.UtcNow;
                var watch = Stopwatch.GetTimestamp();
                List<StepOutcome> outcomes = [];
                List<StepItem> sent = [];
                var total = 0;
                void Send(int i, WorkState state, string? from, SourceRef? source, bool emitted)
                {
                    total++;
                    if (sent.Count < TraceItems)
                        sent.Add(new StepItem(i, from, NodeHost.Json(state), source, emitted));
                    if (from is not null)
                        foreach (var connection in workflow.From(node.Id, from))
                            arrived[connection.To].Add((state.Clone(), source));
                }
                if (NodeHost.TakesSets(node))
                {
                    // Every item that reaches it, at once: everything before it has run (a Gather).
                    steps += items.Count;
                    if (steps > MaxSteps)
                        throw new GearsException(GearsError.Validation, $"It ran more than {MaxSteps} steps, so it was stopped.");
                    var set = await NodeHost.RunSetAsync(scope, workflow, node, runId, items, timeout.Token);
                    for (var i = 0; i < set.Items.Count; i++)
                    {
                        var result = set.Items[i].Result;
                        var output = result.Output.Length > 0 ? result.Output : null;
                        outcomes.Add(new StepOutcome(i, result.Outcome.ToString(), output, result.Message));
                        if (result.Outcome is NodeOutcome.Success or NodeOutcome.Failure)
                            Send(i, set.Items[i].State, output, set.Items[i].Source, false);
                    }
                    foreach (var (state, from, source) in set.Emitted)
                        Send(0, state, from, source, true);
                }
                for (var i = 0; i < items.Count && !NodeHost.TakesSets(node); i++)
                {
                    if (++steps > MaxSteps)
                        throw new GearsException(GearsError.Validation, $"It ran more than {MaxSteps} steps, so it was stopped.");
                    var run = await NodeHost.RunAsync(scope, workflow, node, runId, items[i].State, items[i].Source, timeout.Token);
                    var output = run.Result.Output.Length > 0 ? run.Result.Output : null;
                    outcomes.Add(new StepOutcome(i, run.Result.Outcome.ToString(), output, run.Result.Message));
                    foreach (var (state, from, source) in run.Emitted)
                        Send(i, state, from, source ?? run.Source, true);
                    if (run.Result.Outcome is NodeOutcome.Success or NodeOutcome.Failure)
                        Send(i, run.State, output, run.Source, false);
                    if (run.Result.Outcome == NodeOutcome.Failure && refused is null && NodeHost.Standard.Find(node.Type)?.Kind == NodeKind.Trigger
                        && !workflow.From(node.Id, nameof(NodeOutcome.Failure)).Any())
                        refused = run.Result.Message ?? $"{node.Name ?? node.Id} refused what the run started with.";
                }
                trace.Add(new WorkflowStepTrace(node.Id, node.Type, at, (long)Stopwatch.GetElapsedTime(watch).TotalMilliseconds,
                    [.. items.Take(TraceItems).Select((item, i) => new StepItem(i, null, NodeHost.Json(item.State), item.Source, false))], items.Count,
                    outcomes, sent, total));
                if (refused is not null)
                    break;
            }
            error = refused;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            error = $"It took longer than {Timeout.TotalSeconds:0} seconds, so it was stopped.";
        }
        catch (GearsException e)
        {
            error = e.Message;
        }

        record.Status = error is null ? "Completed" : "Failed";
        record.Error = error;
        record.Finished = DateTime.UtcNow;
        record.Trace = JsonSerializer.Serialize(trace, Json);
        db.Update(record);
        Prune(project, workflow.Name);
        return Info(record, trace) with { Milliseconds = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds };
    }

    /// <summary>A project's runs, newest first (without their traces): of one workflow, or all.</summary>
    public IReadOnlyList<WorkflowRunInfo> List(GearsProject project, string? workflow = null, int take = 50)
        => [.. db.Find<GearsWorkflowRun>(q => q.Where(r => r.ProjectId == project.Id).ToList())
            .Where(r => workflow is null || string.Equals(r.Workflow, workflow, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Started).Take(take).Select(r => Info(r, null))];

    /// <summary>One run, with its trace.</summary>
    /// <exception cref="GearsException">There's no such run in the project.</exception>
    public WorkflowRunInfo Get(GearsProject project, string id)
    {
        var record = db.Find<GearsWorkflowRun>(q => q.Where(r => r.ProjectId == project.Id).ToList()).FirstOrDefault(r => r.Id.ToString() == id)
            ?? throw new GearsException(GearsError.NotFound, "There's no such run.");
        return Info(record, JsonSerializer.Deserialize<List<WorkflowStepTrace>>(record.Trace, Json) ?? []);
    }

    /// <summary>
    /// The nodes in the order items reach them (each after every node feeding it).
    /// </summary>
    /// <exception cref="GearsException">The workflow has a problem, no trigger, or a loop.</exception>
    public static IReadOnlyList<NodeDefinition> Order(PipelineDefinition workflow)
    {
        var problems = PipelineChecks.Check(workflow, NodeHost.Standard).Where(i => i.Severity == IssueSeverity.Error).ToList();
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join(" ", problems.Take(3).Select(p => p.Message)));
        if (!workflow.EntryNodes().Any())
            throw new GearsException(GearsError.Validation, "A workflow starts at a node nothing comes into: add a trigger.");
        var waiting = workflow.Nodes.ToDictionary(n => n.Id, n => workflow.Connections.Where(c => c.To == n.Id).Select(c => c.From).Distinct().Count());
        var ready = new Queue<NodeDefinition>(workflow.Nodes.Where(n => waiting[n.Id] == 0));
        List<NodeDefinition> order = [];
        while (ready.TryDequeue(out var node))
        {
            order.Add(node);
            foreach (var next in workflow.Connections.Where(c => c.From == node.Id).Select(c => c.To).Distinct())
                if (--waiting[next] == 0)
                    ready.Enqueue(workflow.Node(next)!);
        }
        if (order.Count < workflow.Nodes.Count)
            throw new GearsException(GearsError.Validation,
                $"Workflows can't loop back yet: {string.Join(", ", workflow.Nodes.Where(n => !order.Contains(n)).Select(n => n.Id))} feed each other.");
        return order;
    }

    private void Prune(GearsProject project, string workflow)
    {
        var old = db.Find<GearsWorkflowRun>(q => q.Where(r => r.ProjectId == project.Id).ToList())
            .Where(r => string.Equals(r.Workflow, workflow, StringComparison.OrdinalIgnoreCase) && r.Status != "Running")
            .OrderByDescending(r => r.Started).Skip(KeptRuns).ToList();
        if (old.Count > 0)
            db.Delete(old);
    }

    // The database gives times back without their kind: they're UTC, and say so (with a Z) to the Studio.
    private static DateTime Utc(DateTime time) => time.Kind == DateTimeKind.Utc ? time : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private static WorkflowRunInfo Info(GearsWorkflowRun r, IReadOnlyList<WorkflowStepTrace>? trace)
        => new(r.Id.ToString(), r.Workflow, r.Environment, r.Trigger, r.Status, r.StartedBy, Utc(r.Started), r.Finished is { } f ? Utc(f) : null,
            r.Finished is { } finished ? (long)(finished - r.Started).TotalMilliseconds : null, r.Error, trace);
}
