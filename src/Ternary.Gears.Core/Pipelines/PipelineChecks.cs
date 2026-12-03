using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ternary.Gears.Pipelines;

public enum IssueSeverity { Error, Warning }

/// <summary>A problem with a pipeline, and where it is (<c>nodes[read]</c>, <c>connections[2]</c>).</summary>
public sealed record PipelineIssue(IssueSeverity Severity, string Path, string Message)
{
    /// <summary>
    /// For an issue that depends on the code's node types rather than the file: <c>node-type</c>
    /// (no such type) or <c>output</c> (no such output). Null otherwise.
    /// </summary>
    public string? Code { get; init; }
}

/// <summary>What the checks need of a node type: its key, its name and its outputs.</summary>
public sealed record NodeTypeShape(string Key, string Name, IReadOnlyList<string> Outputs)
{
    public bool HasOutput(string output) => Outputs.Contains(output, StringComparer.OrdinalIgnoreCase);

    /// <summary>The setting whose values are outputs too (<see cref="OutputsFromAttribute"/>), by its JSON name.</summary>
    public string? OutputsFrom { get; init; }

    /// <summary>Whether <paramref name="node"/> of this type has <paramref name="output"/>: declared, or one of its <see cref="OutputsFrom"/> setting's values.</summary>
    public bool HasOutput(NodeDefinition node, string output)
        => HasOutput(output) || PipelineChecks.SettingOutputs(node, OutputsFrom).Contains(output, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The checks a pipeline must pass before it runs (and that the canvas shows as you build): names
/// a file can have, node types that exist, connections between real nodes and outputs, and
/// settings their classes can read.
/// </summary>
public static partial class PipelineChecks
{
    /// <summary>Against the node types a worker was built with, settings included.</summary>
    public static IReadOnlyList<PipelineIssue> Check(PipelineDefinition pipeline, NodeTypeRegistry types)
        => Check(pipeline, key => types.Find(key) is { } t ? new NodeTypeShape(t.Key, t.Name, t.Outputs) { OutputsFrom = t.OutputsFrom } : null, (node, path, issues) =>
        {
            if (types.Find(node.Type) is not { } type)
                return;
            try { NodeTypeRegistry.ReadSettings(type, node.Settings); }
            catch (JsonException ex) { issues.Add(new(IssueSeverity.Error, $"{path}.settings", $"The settings don't fit {type.Name}: {ex.Message}")); }
        });

    /// <summary>
    /// Against a catalog of node types (the server's, without the code): everything but the
    /// settings' types. With no catalog (<paramref name="find"/> null), the node types aren't checked.
    /// </summary>
    public static IReadOnlyList<PipelineIssue> Check(PipelineDefinition pipeline, Func<string, NodeTypeShape?>? find)
        => Check(pipeline, find, null);

    /// <summary>
    /// The outputs a node's setting gives (<see cref="OutputsFromAttribute"/>): its text, or the
    /// texts in its list, or the <c>name</c> of each object in it (a Branch node's cases).
    /// </summary>
    public static IReadOnlyList<string> SettingOutputs(NodeDefinition node, string? setting)
    {
        if (setting is null)
            return [];
        var value = node.Settings.FirstOrDefault(s => string.Equals(s.Key, setting, StringComparison.OrdinalIgnoreCase)).Value;
        static string? NameOf(JsonNode? v) => v switch
        {
            JsonValue text when text.TryGetValue<string>(out var s) => s,
            JsonObject o => o.FirstOrDefault(p => string.Equals(p.Key, "name", StringComparison.OrdinalIgnoreCase)).Value is JsonValue n && n.TryGetValue<string>(out var s) ? s : null,
            _ => null
        };
        return value switch
        {
            JsonArray list => [.. list.Select(NameOf).OfType<string>().Select(s => s.Trim()).Where(s => s.Length > 0)],
            JsonValue one when one.TryGetValue<string>(out var s) && s.Length > 0 => [s],
            _ => []
        };
    }

    /// <summary>Whether a pipeline's (or a node's) name can be a file name and part of a node key: letters, digits, <c>-</c> and <c>_</c>.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>An expression reading <c>rows</c>.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\{\{[^}]*\brows\b")]
    private static partial System.Text.RegularExpressions.Regex RowsExpression();

    /// <summary>The most items a node's test data holds.</summary>
    public const int MaxTestItems = 50;

    /// <summary>What's wrong with a node's test data (an object, or a list of up to 50); null when it's fine or there's none.</summary>
    public static string? TestDataProblem(System.Text.Json.Nodes.JsonNode? data) => data switch
    {
        null or System.Text.Json.Nodes.JsonObject => null,
        System.Text.Json.Nodes.JsonArray list when list.Count > MaxTestItems => $"Its test data has {list.Count} items: keep it to {MaxTestItems}.",
        System.Text.Json.Nodes.JsonArray list when list.Any(i => i is not System.Text.Json.Nodes.JsonObject) => "Its test data is a list of objects, one per item.",
        System.Text.Json.Nodes.JsonArray => null,
        _ => "Its test data is an object of values, or a list of them."
    };

    private static IReadOnlyList<PipelineIssue> Check(PipelineDefinition pipeline, Func<string, NodeTypeShape?>? find,
        Action<NodeDefinition, string, List<PipelineIssue>>? checkSettings)
    {
        var issues = new List<PipelineIssue>();
        void Error(string path, string message) => issues.Add(new(IssueSeverity.Error, path, message));
        void Warn(string path, string message) => issues.Add(new(IssueSeverity.Warning, path, message));

        if (string.IsNullOrWhiteSpace(pipeline.Name))
            Error("name", "The pipeline has no name.");
        else if (!IsName(pipeline.Name))
            Error("name", $"{pipeline.Name} can't be a pipeline's name: use letters, digits, - and _ (up to 64).");
        if (pipeline.Nodes.Count == 0)
            Error("nodes", "The pipeline has no nodes.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in pipeline.Nodes)
        {
            var path = $"nodes[{node.Id}]";
            if (string.IsNullOrWhiteSpace(node.Id)) { Error("nodes", "A node has no id."); continue; }
            if (!IsName(node.Id)) Error(path, $"{node.Id} can't be a node's id: use letters, digits, - and _ (up to 64).");
            if (!ids.Add(node.Id)) Error(path, $"Two nodes have the id {node.Id}.");
            if (string.IsNullOrWhiteSpace(node.Worker)) Error(path, "The node has no worker.");
            if (node.Retry.Attempts < 1) Error(path, "A node tries an item at least once.");
            if (node.Retry.DelaySeconds < 0) Error(path, "A retry can't wait less than no time.");
            if (node.Stage is { } stage && pipeline.Stages.Count > 0 && !pipeline.Stages.Any(s => s.Id == stage))
                Warn(path, $"The stage {stage} isn't one of the pipeline's.");
            if (string.IsNullOrWhiteSpace(node.Type)) { Error(path, "The node has no type."); continue; }
            if (TestDataProblem(node.TestData) is { } testData)
                Error(path, testData);
            if (node.Type == "ExplorerActionTrigger" && Standard.ExplorerActionSettings.Legacy(node.Settings) is { } legacy)
                Warn(path, legacy);
            // Once per row (the default since Trigger-Models-Plan step 7), there's no rows: a step reading it reads nothing.
            if (node.Type == "PageActionTrigger" && !(node.Settings["runs"] is System.Text.Json.Nodes.JsonValue runs && runs.TryGetValue<string>(out var how)
                    && string.Equals(how, "onceForAllRows", StringComparison.OrdinalIgnoreCase))
                && pipeline.Nodes.FirstOrDefault(n => n != node && RowsExpression().IsMatch(n.Settings.ToJsonString())) is { } reader)
                Warn(path, $"It runs once per row, so {reader.Name ?? reader.Id} reads the row's values ({{{{ Name }}}}), not rows: choose Once for all rows to keep rows.");
            if (find is null)
                continue;
            if (find(node.Type) is null)
            {
                issues.Add(new(IssueSeverity.Error, path, $"There's no node type {node.Type}. It may have been renamed or removed from the code.") { Code = "node-type" });
                continue;
            }
            checkSettings?.Invoke(node, path, issues);
        }

        for (var i = 0; i < pipeline.Connections.Count; i++)
        {
            var connection = pipeline.Connections[i];
            var path = $"connections[{i}]";
            var from = pipeline.Node(connection.From);
            if (from is null) Error(path, $"It leaves {connection.From}, which isn't a node.");
            if (pipeline.Node(connection.To) is null) Error(path, $"It goes to {connection.To}, which isn't a node.");
            if (from is not null && find?.Invoke(from.Type) is { } type && !type.HasOutput(from, connection.Output))
                issues.Add(new(IssueSeverity.Error, path, $"{type.Name} has no output {connection.Output}.") { Code = "output" });
        }

        if (pipeline.Nodes.Count > 0 && !pipeline.EntryNodes().Any())
            Warn("nodes", "Every node has a connection into it, so a run has nowhere to start; give its first items a node.");
        return issues;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex NamePattern();
}
