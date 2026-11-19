using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Records;

namespace Ternary.Gears.Automation;

/// <summary>A file that arrived in an environment's File Storage.</summary>
public sealed record ArrivedFile(string Id, string Name, long Size, string? DataSource, string? UploadedBy);

/// <summary>
/// What happens in an environment that starts workflows: a file arriving (File arrived) and records
/// changing (Record changed). Each event starts, in the background, every workflow of the
/// environment whose trigger it matches; the runs are kept as any run is.
/// </summary>
/// <remarks>
/// A workflow that writes the records its own trigger listens for would start itself again: events
/// raised inside a run carry its depth, and beyond <see cref="MaxDepth"/> they start nothing.
/// </remarks>
public sealed class AutomationEvents(WorkflowService workflows, WorkflowRunner runner, ILogger<AutomationEvents> log)
{
    /// <summary>How many runs deep an event may start another.</summary>
    public const int MaxDepth = 3;

    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>A file arrived: starts the workflows whose File arrived trigger it matches. Returns at once.</summary>
    public Task FileArrivedAsync(GearsProject project, EnvironmentSlug environment, ArrivedFile file)
        => RaiseAsync(project, environment, "FileArrivedTrigger", $"File arrived {file.Name}",
            settings => settings is FileArrivedSettings s
                && (string.IsNullOrWhiteSpace(s.DataSource) || string.Equals(s.DataSource.Trim(), file.DataSource, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrWhiteSpace(s.Name) || Matches(s.Name.Trim(), file.Name)),
            new JsonObject
            {
                ["file"] = new JsonObject
                {
                    ["id"] = file.Id, ["name"] = file.Name, ["size"] = file.Size, ["dataSource"] = file.DataSource, ["uploadedBy"] = file.UploadedBy
                }
            });

    /// <summary>
    /// Records of <paramref name="model"/> changed (by its class name, or its API route's name):
    /// starts the workflows whose Record changed trigger it matches. Returns at once.
    /// </summary>
    public Task RecordChangedAsync(GearsProject project, EnvironmentSlug environment, string model, RecordChange change, IReadOnlyList<string> ids,
        IReadOnlyList<JsonObject>? records = null)
        => RaiseAsync(project, environment, "RecordChangedTrigger", $"Record changed {model} ({change})",
            settings => settings is RecordChangedSettings s && Same(s.Model, model) && (s.Change == RecordChange.Any || s.Change == change),
            new JsonObject
            {
                ["model"] = model,
                ["change"] = change.ToString(),
                ["ids"] = new JsonArray([.. ids.Select(id => (JsonNode?)JsonValue.Create(id))]),
                ["records"] = new JsonArray([.. (records ?? []).Select(r => (JsonNode?)r.DeepClone())])
            });

    private Task RaiseAsync(GearsProject project, EnvironmentSlug environment, string triggerType, string trigger, Func<object, bool> matches, JsonObject values)
    {
        var depth = Depth.Value;
        if (depth >= MaxDepth)
        {
            log.LogWarning("{Trigger} in {Project} ({Environment}) started nothing: it came from {Depth} runs, each started by the one before.",
                trigger, project.Slug, environment.Value, depth);
            return Task.CompletedTask;
        }
        return Task.Run(async () =>
        {
            Depth.Value = depth + 1;
            try
            {
                var (_, definitions) = await workflows.DefinitionsAsync(project, environment);
                var type = NodeHost.Standard.Find(triggerType)!;
                var started = definitions
                    .SelectMany(w => w.Nodes.Where(n => string.Equals(n.Type, triggerType, StringComparison.OrdinalIgnoreCase)).Select(n => (Workflow: w, Node: n)))
                    .Where(x => matches(NodeTypeRegistry.ReadSettings(type, x.Node.Settings)))
                    .ToList();
                foreach (var (workflow, node) in started)
                {
                    try
                    {
                        await runner.RunAsync(project, environment, null, workflow, (JsonObject)values.DeepClone(), trigger, node.Id, null, CancellationToken.None);
                    }
                    catch (GearsException e)
                    {
                        log.LogWarning("{Trigger} couldn't start {Workflow} in {Project} ({Environment}): {Reason}", trigger, workflow.Name, project.Slug, environment.Value, e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                log.LogError(e, "{Trigger} in {Project} ({Environment}) couldn't start its workflows.", trigger, project.Slug, environment.Value);
            }
        });
    }

    /// <summary>A name, or a pattern with * and ?, against a file name, ignoring case.</summary>
    public static bool Matches(string pattern, string name)
        => Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase);

    // OrderLine, order-line and order_line are one model.
    private static bool Same(string? a, string b)
        => a is not null && string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);

    private static string Normal(string name) => new([.. name.Where(char.IsLetterOrDigit)]);
}
