using System.Text.Json;

namespace Ternary.Gears.Pipelines;

public enum IssueSeverity { Error, Warning }

/// <summary>A problem with a pipeline, and where it is (<c>nodes[read]</c>, <c>connections[2]</c>).</summary>
public sealed record PipelineIssue(IssueSeverity Severity, string Path, string Message);

/// <summary>
/// The checks a pipeline must pass before it runs (and that the canvas shows as you build): node
/// types that exist, connections between real nodes and outputs, and settings their classes can
/// read.
/// </summary>
public static class PipelineChecks
{
    public static IReadOnlyList<PipelineIssue> Check(PipelineDefinition pipeline, NodeTypeRegistry types)
    {
        var issues = new List<PipelineIssue>();
        void Error(string path, string message) => issues.Add(new(IssueSeverity.Error, path, message));
        void Warn(string path, string message) => issues.Add(new(IssueSeverity.Warning, path, message));

        if (string.IsNullOrWhiteSpace(pipeline.Name))
            Error("name", "The pipeline has no name.");
        if (pipeline.Nodes.Count == 0)
            Error("nodes", "The pipeline has no nodes.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in pipeline.Nodes)
        {
            var path = $"nodes[{node.Id}]";
            if (string.IsNullOrWhiteSpace(node.Id)) { Error("nodes", "A node has no id."); continue; }
            if (!ids.Add(node.Id)) Error(path, $"Two nodes have the id {node.Id}.");
            if (string.IsNullOrWhiteSpace(node.Worker)) Error(path, "The node has no worker.");
            if (node.Retry.Attempts < 1) Error(path, "A node tries an item at least once.");
            if (node.Retry.DelaySeconds < 0) Error(path, "A retry can't wait less than no time.");
            if (node.Stage is { } stage && pipeline.Stages.Count > 0 && !pipeline.Stages.Any(s => s.Id == stage))
                Warn(path, $"The stage {stage} isn't one of the pipeline's.");

            if (types.Find(node.Type) is not { } type)
            {
                Error(path, $"There's no node type {node.Type}. It may have been renamed or removed from the code.");
                continue;
            }
            try { NodeTypeRegistry.ReadSettings(type, node.Settings); }
            catch (JsonException ex) { Error($"{path}.settings", $"The settings don't fit {type.Name}: {ex.Message}"); }
        }

        for (var i = 0; i < pipeline.Connections.Count; i++)
        {
            var connection = pipeline.Connections[i];
            var path = $"connections[{i}]";
            var from = pipeline.Node(connection.From);
            if (from is null) Error(path, $"It leaves {connection.From}, which isn't a node.");
            if (pipeline.Node(connection.To) is null) Error(path, $"It goes to {connection.To}, which isn't a node.");
            if (from is not null && types.Find(from.Type) is { } type && !type.HasOutput(connection.Output))
                Error(path, $"{type.Name} has no output {connection.Output}.");
        }

        if (pipeline.Nodes.Count > 0 && !pipeline.EntryNodes().Any())
            Warn("nodes", "Every node has a connection into it, so a run has nowhere to start; give its first items a node.");
        return issues;
    }
}
