using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Files;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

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
public sealed class StepRunner(ModelLibraries libraries, ProjectWorkspace workspace, ProjectVault vault, ProjectFiles files, ILoggerFactory loggers)
{
    /// <summary>The most items it returns; the rest are counted.</summary>
    public const int MaxItems = 200;

    /// <summary>The most input items it runs over.</summary>
    public const int MaxInputs = 200;

    /// <summary>How long a step may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static readonly Lazy<NodeTypeRegistry> Standard = new(() => NodeTypeRegistry.FromAssemblies(typeof(PipelineRuntime).Assembly));

    /// <summary>Runs <paramref name="nodeId"/> of <paramref name="pipeline"/> over <paramref name="inputs"/> (states as JSON).</summary>
    /// <exception cref="GearsException">There's no such node, it isn't a standard node type, or the models don't compile.</exception>
    public async Task<StepResult> RunAsync(GearsProject project, PipelineDefinition pipeline, string nodeId, IReadOnlyList<JsonObject> inputs, CancellationToken token = default)
    {
        var node = pipeline.Node(nodeId) ?? throw new GearsException(GearsError.NotFound, $"The pipeline has no node {nodeId}.");
        var type = Standard.Value.Find(node.Type)
            ?? throw new GearsException(GearsError.Validation, $"{node.Type} isn't one of Gears' own node types: it runs only in the Worker, so it can't be executed here.");
        if (inputs.Count > MaxInputs)
            throw new GearsException(GearsError.Validation, $"Execute step takes at most {MaxInputs} input items.");
        if (typeof(ISetNode).IsAssignableFrom(type.Type))
            throw new GearsException(GearsError.Validation, $"{type.Name} takes items in sets, which Execute step doesn't do yet.");

        var started = Stopwatch.GetTimestamp();
        var models = await libraries.GetAsync(project, token);
        var log = new StepLog();
        await using var services = Services(project, models, log);
        var gearsModels = services.GetRequiredService<GearsModels>();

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
            await using var scope = services.CreateAsyncScope();
            var item = new WorkItem { RunId = runId, Pipeline = pipeline.Name, NodeId = node.Id };
            var state = states[i].Clone();
            var context = new NodeContext(item, state, new InMemoryWorkStore(), scope.ServiceProvider, log, timeout.Token);
            NodeResult result;
            try
            {
                var instance = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type.Type);
                if (instance is INodeWithSettings withSettings)
                    withSettings.Use(NodeTypeRegistry.ReadSettings(type, node.Settings));
                result = await ((INode)instance).RunAsync(context);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
            {
                result = NodeResult.Failure($"It took longer than {Timeout.TotalSeconds:0} seconds, so it was stopped.");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                result = NodeResult.Failure(e.GetBaseException().Message);
            }
            var output = result.Output.Length > 0 ? result.Output : null;
            outcomes.Add(new StepOutcome(i, result.Outcome.ToString(), output, result.Message));
            foreach (var emission in context.Emitted)
                Add(new StepItem(i, emission.Output, Json(emission.State), emission.Source, true));
            // The input goes on too, as a run sends it on, unless the step only emitted (an Extract node's trigger item).
            if (result.Outcome is NodeOutcome.Success or NodeOutcome.Failure && (context.Emitted.Count == 0 || inputs.Count > 0))
                Add(new StepItem(i, output, Json(state), context.HandedOffTo ?? context.Source, false));
        }

        return new StepResult(outcomes, items, total,
            [.. gearsModels.Writes.OrderBy(w => w.Key, StringComparer.OrdinalIgnoreCase).Select(w => new StepWrite(w.Key, w.Value.Inserted, w.Value.Updated))],
            log.Lines, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private static JsonObject Json(WorkState state) => (JsonObject)JsonNode.Parse(state.ToJson())!;

    /// <summary>
    /// What the standard nodes use, as the Worker registers it: the definitions in <c>.gears</c>,
    /// the models (a dry run), Development's File Storage, and the Database Data Sources with
    /// Development's connection strings from the Vault.
    /// </summary>
    private ServiceProvider Services(GearsProject project, CompiledModels models, StepLog log)
    {
        var root = workspace.Root(project);
        var definitions = GearsDefinitions.Load(Path.Combine(root, ".gears"));
        var connections = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in DatabaseCode.Databases(definitions.DataSources))
        {
            if (vault.Reveal(project, EnvironmentSlug.Development, source.Database!.Secret) is { Length: > 0 } value)
                connections[$"TernaryData:DataSources:{DatabaseCode.ConfigurationName(source)}:ConnectionString"] = value;
            else
                log.Add($"{source.Name} has no connection string in Development (the Vault secret {source.Database.Secret} has no value), so it can't be read.");
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(connections).Build();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggers);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IConfiguration>(configuration);
        models.RegisterDatabases(services, configuration);
        services.AddSingleton(definitions);
        services.AddSingleton(sp => GearsModels.Of(sp, [.. models.Categories, .. models.Databases], definitions, dryRun: true));
        services.AddSingleton<IGearsFiles>(new EnvironmentFiles(files, project, EnvironmentSlug.Development));
        return services.BuildServiceProvider();
    }

    /// <summary>What a step logged, for the Studio: warnings and above.</summary>
    private sealed class StepLog : ILogger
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

    /// <summary>An environment's File Storage, as the Data Source node reads it, through <see cref="ProjectFiles"/>.</summary>
    private sealed class EnvironmentFiles(ProjectFiles files, GearsProject project, EnvironmentSlug slug) : IGearsFiles
    {
        public GearsFile? DataSourceFile(string source)
            => List().Where(f => string.Equals(f.DataSource, source, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();

        public GearsFile? Named(string name)
            => List().Where(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();

        public Stream Open(GearsFile file) => files.Download(project, slug, file.Id).Content;

        private IEnumerable<GearsFile> List()
            => files.List(project, slug).Select(f => new GearsFile(f.Id, f.FileName, f.Size, f.UploadedAt, f.DataSource));
    }
}
