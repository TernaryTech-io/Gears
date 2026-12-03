using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;

namespace Ternary.Gears.Automation;

/// <summary>An item a step sent on: out of which output, its state, and the source record it points to.</summary>
/// <param name="Input">The input item it came from (its index), or null for one the step made.</param>
/// <param name="Emitted">Whether the step emitted it (a row read), rather than finishing the input with it.</param>
public sealed record StepItem(int? Input, string? Output, JsonObject State, SourceRef? Source, bool Emitted);

/// <summary>How the step ended for one input item.</summary>
/// <param name="Outcome">Success, Failure, Skipped, Review or Waiting.</param>
public sealed record StepOutcome(int Input, string Outcome, string? Output, string? Message);

/// <summary>What a model would have had written, in a dry run.</summary>
public sealed record StepWrite(string Model, int Inserted, int Updated);

/// <summary>
/// What Execute step did: each input's outcome, the items it sent on (at most
/// <see cref="StepRunner.MaxItems"/>; <c>Total</c> counts them all), and what it would have written.
/// </summary>
public sealed record StepResult(IReadOnlyList<StepOutcome> Outcomes, IReadOnlyList<StepItem> Items, int Total,
    IReadOnlyList<StepWrite> Writes, IReadOnlyList<string> Log, long Milliseconds);

/// <summary>
/// Execute step: runs one of a pipeline's nodes, a standard node type, on the server over the
/// input states shown in the Studio (none for a first step: it runs once, with an empty state).
/// It's a dry run: the node reads the environment's files and databases, and writes nothing.
/// The project's models are its own classes, compiled on the server (<see cref="ModelLibraries"/>).
/// </summary>
public sealed class StepRunner(NodeHost host)
{
    /// <summary>The most items it returns; the rest are counted.</summary>
    public const int MaxItems = 200;

    /// <summary>The most input items it runs over.</summary>
    public const int MaxInputs = 200;

    /// <summary>How long a step may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Runs <paramref name="nodeId"/> of <paramref name="pipeline"/> over <paramref name="inputs"/> (states as JSON).</summary>
    /// <exception cref="GearsException">There's no such node, it isn't a standard node type, or the models don't compile.</exception>
    public async Task<StepResult> RunAsync(GearsProject project, PipelineDefinition pipeline, string nodeId, IReadOnlyList<JsonObject> inputs, CancellationToken token = default)
    {
        var node = pipeline.Node(nodeId) ?? throw new GearsException(GearsError.NotFound, $"The pipeline has no node {nodeId}.");
        var type = NodeHost.Standard.Find(node.Type)
            ?? throw new GearsException(GearsError.Validation, $"{node.Type} isn't one of Gears' own node types: it runs only in the Worker, so it can't be executed here.");
        if (type.WorkerOnly)
            throw new GearsException(GearsError.Validation, $"{type.Name} runs only in the Worker, built with its pipeline, so it can't be executed here. Start a run to try it.");
        if (inputs.Count > MaxInputs)
            throw new GearsException(GearsError.Validation, $"Execute step takes at most {MaxInputs} input items.");
        if (typeof(ISetNode).IsAssignableFrom(type.Type))
            throw new GearsException(GearsError.Validation, $"{type.Name} takes items in sets, which Execute step doesn't do yet.");

        var started = Stopwatch.GetTimestamp();
        var log = new StepLog();
        await using var scope = await host.CreateAsync(project, dryRun: true, log, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);
        var runId = Guid.NewGuid();
        var states = inputs.Count == 0 ? [new WorkState()] : inputs.Select(i => WorkState.Parse(i.ToJsonString())).ToList();
        List<StepOutcome> outcomes = [];
        List<StepItem> items = [];
        var total = 0;
        void Add(StepItem item)
        {
            total++;
            if (items.Count < MaxItems)
                items.Add(item);
        }

        for (var i = 0; i < states.Count; i++)
        {
            NodeRun run;
            try
            {
                run = await NodeHost.RunAsync(scope, pipeline, node, runId, states[i], null, timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
            {
                outcomes.Add(new StepOutcome(i, nameof(NodeOutcome.Failure), null, $"It took longer than {Timeout.TotalSeconds:0} seconds, so it was stopped."));
                break;
            }
            var output = run.Result.Output.Length > 0 ? run.Result.Output : null;
            outcomes.Add(new StepOutcome(i, run.Result.Outcome.ToString(), output, run.Result.Message));
            foreach (var (state, emittedFrom, source) in run.Emitted)
                Add(new StepItem(i, emittedFrom, NodeHost.Json(state), source, true));
            // The input goes on too, as a run sends it on, unless the step only emitted (an Extract node's trigger item).
            if (run.Result.Outcome is NodeOutcome.Success or NodeOutcome.Failure && (run.Emitted.Count == 0 || inputs.Count > 0))
                Add(new StepItem(i, output, NodeHost.Json(run.State), run.Source, false));
        }

        return new StepResult(outcomes, items, total,
            [.. scope.Models.Writes.OrderBy(w => w.Key, StringComparer.OrdinalIgnoreCase).Select(w => new StepWrite(w.Key, w.Value.Inserted, w.Value.Updated))],
            log.Lines, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}

/// <summary>What a step or run logged, for the Studio: warnings and above.</summary>
public sealed class StepLog : ILogger
{
    private readonly List<string> _lines = [];
    public IReadOnlyList<string> Lines { get { lock (_lines) return [.. _lines]; } }
    public void Add(string line) { lock (_lines) _lines.Add(line); }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
            Add(formatter(state, exception));
    }
}
