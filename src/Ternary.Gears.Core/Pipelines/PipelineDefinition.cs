using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Pipelines;

/// <summary>
/// A pipeline as it's saved in <c>.gears/pipelines/{name}.json</c>: its stages (the canvas's
/// lanes), its nodes and the connections between their outputs. The Studio writes it; the
/// worker host reads the one it was built with.
/// </summary>
public sealed class PipelineDefinition
{
    /// <summary>Its name, unique in the project. Work items and runs refer to it.</summary>
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>The lanes, in order. A node names the one it sits in.</summary>
    public List<PipelineStage> Stages { get; set; } = [];

    public List<NodeDefinition> Nodes { get; set; } = [];

    public List<NodeConnection> Connections { get; set; } = [];

    /// <summary>
    /// How many days its runs' states are kept, once a run is over; kept for good when empty. The
    /// run, its items' outcomes, counts and lineage, and its history stay: only the values each
    /// item had at each node go, and with them rerun and rollback.
    /// </summary>
    public int? KeepStatesDays { get; set; }

    /// <summary>Groups drawn on the canvas around nodes, as labelled dividers. Only for looks: they don't change how it runs.</summary>
    public List<CanvasGroup>? Groups { get; set; }

    /// <summary>A node by its id.</summary>
    public NodeDefinition? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>The connections leaving a node's output.</summary>
    public IEnumerable<NodeConnection> From(string nodeId, string output)
        => Connections.Where(c => c.From == nodeId && string.Equals(c.Output, output, StringComparison.OrdinalIgnoreCase));

    /// <summary>The nodes nothing connects to: where a run's first items go.</summary>
    public IEnumerable<NodeDefinition> EntryNodes() => Nodes.Where(n => !Connections.Any(c => c.To == n.Id));

    public static PipelineDefinition Parse(string json)
        => JsonSerializer.Deserialize<PipelineDefinition>(json, PipelineJson.Options)
            ?? throw new JsonException("The pipeline is empty.");

    public string ToJson() => JsonSerializer.Serialize(this, PipelineJson.Options);
}

/// <summary>A lane of a pipeline, such as Extract &amp; Analyze.</summary>
public sealed class PipelineStage
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>The five a new pipeline starts with.</summary>
    public static List<PipelineStage> Defaults() =>
    [
        new() { Id = "extract", Name = "Extract & Analyze" },
        new() { Id = "organize", Name = "Organize" },
        new() { Id = "transform", Name = "Transform & Map" },
        new() { Id = "validate", Name = "Correction & Validation" },
        new() { Id = "import", Name = "Import to Target" }
    ];
}

/// <summary>A node type placed on the canvas, with its settings.</summary>
public sealed class NodeDefinition
{
    /// <summary>Unique in the pipeline; work items refer to it.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The node type's key (<see cref="NodeTypeAttribute.Key"/>).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>What the canvas shows; the node type's name otherwise.</summary>
    public string? Name { get; set; }

    /// <summary>The stage (lane) it sits in.</summary>
    public string? Stage { get; set; }

    /// <summary>The worker that runs it.</summary>
    public string Worker { get; set; } = WorkerSettings.DefaultName;

    /// <summary>The node type's settings, read into its settings class.</summary>
    public JsonObject Settings { get; set; } = [];

    public RetryPolicy Retry { get; set; } = new();

    /// <summary>Where the canvas draws it. The engine ignores it.</summary>
    public NodePosition? Position { get; set; }

    /// <summary>
    /// For a first step: the values it's tested with (Trigger-Models-Plan step 4), an object or a list
    /// of them, saved with the flow. Execute step and the Studio's Run start from them; real runs
    /// never read them. Null for none.
    /// </summary>
    public JsonNode? TestData { get; set; }
}

/// <summary>A node's place on the canvas.</summary>
public sealed record NodePosition(double X, double Y);

/// <summary>A group on the canvas: a labelled rectangle, with an optional color (a Tabler color name).</summary>
public sealed class CanvasGroup
{
    public string Id { get; set; } = string.Empty;
    public string? Label { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 320;
    public double Height { get; set; } = 200;
    public string? Color { get; set; }
}

/// <summary>A node's output connected to another node.</summary>
public sealed class NodeConnection
{
    public string From { get; set; } = string.Empty;

    /// <summary>The output it leaves by: Success, Failure, or one the node type declares.</summary>
    public string Output { get; set; } = NodeOutputs.Success;

    public string To { get; set; } = string.Empty;
}

/// <summary>
/// How often a node tries an item again when it throws, and how long it waits in between. An
/// explicit Failure result isn't retried: it's a decision, not an accident.
/// </summary>
public sealed class RetryPolicy
{
    /// <summary>Tries in all, counting the first.</summary>
    public int Attempts { get; set; } = 3;

    /// <summary>The wait before the second try; it doubles after each one.</summary>
    public int DelaySeconds { get; set; } = 30;

    /// <summary>
    /// Instead of waiting a time, a retry waits until the node has nothing else queued, as the
    /// Migrator's delayed items did: the rest of the batch goes first.
    /// </summary>
    public bool WhenQuiet { get; set; }

    /// <summary>The wait before a try, for the attempt that just failed (1 for the first).</summary>
    public TimeSpan DelayAfter(int attempt) => TimeSpan.FromSeconds(DelaySeconds * Math.Pow(2, Math.Max(0, attempt - 1)));
}

/// <summary>The JSON the runtime reads and writes: camelCase, enums as camelCase strings.</summary>
public static class PipelineJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}
