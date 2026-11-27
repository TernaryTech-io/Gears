using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Records;

namespace Ternary.Gears.Automation;

/// <summary>Which file trigger an event starts.</summary>
public enum FileEventKind
{
    /// <summary>File arrived: uploaded, found by a scan, or back after it was Missing.</summary>
    Arrived,
    /// <summary>File changed: its content replaced, or changed outside Gears.</summary>
    Changed,
    /// <summary>File missing: a scan found it gone.</summary>
    Missing
}

/// <summary>
/// A file event in an environment's catalog (File-Storage-Plan S4 step 3), as the file triggers
/// see it: what happened (the catalog's action), and the file as it is now.
/// </summary>
/// <param name="Kind">Which trigger it starts.</param>
/// <param name="Action">The catalog's event: uploaded, found, returned, replaced, modified or missing.</param>
/// <param name="Id">The file's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Size">Its size, in bytes.</param>
/// <param name="Storage">Its storage; null for App files.</param>
/// <param name="Path">Where it is in its storage (<c>/Invoices/march.pdf</c>); null when its storage keeps no paths.</param>
/// <param name="DataSource">The External Data Source it's the file of, if any.</param>
/// <param name="By">Who did it: a user's email, or a pipeline (<c>pipeline:index-share</c>).</param>
/// <param name="At">When (UTC).</param>
public sealed record FileEventInfo(FileEventKind Kind, string Action, string Id, string Name, long Size, string? Storage, string? Path, string? DataSource,
    string? By, DateTime At)
{
    /// <summary>The trigger node type it starts.</summary>
    public string TriggerType => Kind switch
    {
        FileEventKind.Changed => "FileChangedTrigger",
        FileEventKind.Missing => "FileMissingTrigger",
        _ => "FileArrivedTrigger"
    };

    /// <summary>The catalog's action as the kind it is; null for one that starts nothing.</summary>
    public static FileEventKind? KindOf(string action) => action switch
    {
        Ternary.Data.FileEventActions.Uploaded or Ternary.Data.FileEventActions.Found or Ternary.Data.FileEventActions.Returned => FileEventKind.Arrived,
        Ternary.Data.FileEventActions.Replaced or Ternary.Data.FileEventActions.Modified => FileEventKind.Changed,
        Ternary.Data.FileEventActions.Missing => FileEventKind.Missing,
        _ => null
    };
}

/// <summary>
/// What happens in an environment that starts workflows: files arriving, changing and going
/// missing (from the catalog's outbox, <see cref="FileEventOutbox"/>) and records changing (Record changed). Each event starts, in the background, every workflow of the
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

    /// <summary>A file arrived, changed or went missing: starts the workflows whose trigger of its kind it matches. Returns at once.</summary>
    public Task FileEventAsync(GearsProject project, EnvironmentSlug environment, FileEventInfo file)
        => RaiseAsync(project, environment, file.TriggerType, $"File {file.Kind.ToString().ToLowerInvariant()} {file.Name}",
            settings => settings is FileEventSettings s && Matches(s, file), ItemOf(file));

    /// <summary>
    /// The item a file trigger starts a run with: <c>file</c>, with its id, name, size, storage,
    /// path, data source, what happened and who did it. The triggers' <see cref="NodeTypeAttribute.Sends"/> is an example of it.
    /// </summary>
    public static JsonObject ItemOf(FileEventInfo file) => new()
    {
        ["file"] = new JsonObject
        {
            ["id"] = file.Id, ["name"] = file.Name, ["size"] = file.Size, ["storage"] = file.Storage ?? Files.StorageDefinitions.AppFiles,
            ["path"] = file.Path, ["dataSource"] = file.DataSource, ["event"] = file.Action, ["by"] = file.By,
            ["uploadedBy"] = file.By, ["at"] = file.At.ToString("O")
        }
    };

    /// <summary>
    /// Whether a file trigger's settings take the file: its name (or pattern), data source, storage
    /// (App files for the Project Database's own) and folder (with the folders in it), each when set.
    /// </summary>
    public static bool Matches(FileEventSettings settings, FileEventInfo file)
    {
        if (!string.IsNullOrWhiteSpace(settings.Name) && !Matches(settings.Name.Trim(), file.Name))
            return false;
        if (!string.IsNullOrWhiteSpace(settings.DataSource) && !string.Equals(settings.DataSource.Trim(), file.DataSource, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(settings.Storage))
        {
            var storage = settings.Storage.Trim();
            var appFiles = string.Equals(storage, Files.StorageDefinitions.AppFiles, StringComparison.OrdinalIgnoreCase);
            if (appFiles ? !string.IsNullOrEmpty(file.Storage) : !string.Equals(storage, file.Storage, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (!string.IsNullOrWhiteSpace(settings.Folder) && settings.Folder.Trim().Trim('/') is { Length: > 0 } folder)
            return file.Path is { } path && path.StartsWith("/" + folder + "/", StringComparison.OrdinalIgnoreCase);
        return true;
    }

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
