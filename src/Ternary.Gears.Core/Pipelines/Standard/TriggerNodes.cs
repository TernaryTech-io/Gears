using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Expressions;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>
/// Timers &amp; Triggers: a run started by hand, from the Studio (Run, or Execute step) or the API.
/// The item it sends on holds the values the run was started with.
/// </summary>
[NodeType("Manual", Key = "ManualTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run by hand: from the Studio, or the API. The values it's started with go on.")]
public sealed class ManualTriggerNode(GearsModels? models = null) : Node<ManualTriggerSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
        => Task.FromResult(TriggerFit.Problem(models, Settings.Model, context.State.Values, rows: false) is { } problem ? Failure(problem) : Success());
}

/// <summary>
/// The run check of a trigger with a model (Trigger-Models-Plan step 9): the values a Manual or Page
/// action run starts with must fit its model (<see cref="GearsModels.Misfits"/>), or the run fails
/// at the trigger, saying why. No model, no check.
/// </summary>
internal static class TriggerFit
{
    /// <summary>The most rows a failure names.</summary>
    private const int Named = 3;

    /// <summary>Why the values don't fit; null when they do. With <paramref name="rows"/>, each of their <c>rows</c> is checked instead.</summary>
    public static string? Problem(GearsModels? models, string? model, JsonObject values, bool rows)
    {
        if (models is null || string.IsNullOrWhiteSpace(model))
            return null;
        if (models.Find(model.Trim()) is not { } found)
            return $"There's no model, file type or shape {model.Trim()} any more: choose its model again.";
        if (!rows)
            return GearsModels.Misfits(found, values) is { Count: > 0 } misfits ? $"The values don't fit {found.Name}: {string.Join("; ", misfits)}." : null;
        var problems = (values["rows"] as JsonArray ?? []).Select((row, i) => (Row: i + 1, Misfits: row is JsonObject fields
                ? GearsModels.Misfits(found, fields) : [$"it isn't an object of values"]))
            .Where(r => r.Misfits.Count > 0).ToList();
        return problems.Count == 0 ? null
            : $"{problems.Count} {(problems.Count == 1 ? "row doesn't" : "rows don't")} fit {found.Name}: "
              + string.Join(" ", problems.Take(Named).Select(p => $"Row {p.Row}: {string.Join("; ", p.Misfits)}."))
              + (problems.Count > Named ? $" And {problems.Count - Named} more." : "");
    }
}

/// <summary>The Manual trigger's settings (Trigger-Models-Plan step 2).</summary>
public sealed class ManualTriggerSettings
{
    [Picks(SettingPicks.AnyModel)]
    [Display(Name = "Model", Description = "What the values it's started with are: a model, a file type or a shape. Shapes the steps after it and its test data, and a run whose values don't fit fails here.")]
    public string? Model { get; set; }
}

/// <summary>The method a web hook takes.</summary>
public enum HookMethod { Post, Get, Put, Patch, Delete, Any }

/// <summary>How a web hook's caller proves it may call.</summary>
public enum HookCheck
{
    /// <summary>Anyone who has the address.</summary>
    None,
    /// <summary>A secret in a header, the same as a Vault secret's value.</summary>
    Secret,
    /// <summary>A signature in a header: the HMAC of the body with a Vault secret (as GitHub and Stripe send them).</summary>
    Signature,
    /// <summary>An API Builder Api Key of the project, as <c>Authorization: Bearer</c>.</summary>
    ApiKey
}

/// <summary>The HMAC a signature is made with.</summary>
public enum HookAlgorithm { Sha256, Sha1 }

/// <summary>When and how a web hook's caller is answered.</summary>
public enum HookReply
{
    /// <summary>When the run is done: the last step's first item.</summary>
    WhenDone,
    /// <summary>At once, with 202: the run goes on.</summary>
    AtOnce,
    /// <summary>From the first Respond node the run reaches.</summary>
    RespondNode
}

/// <summary>The Web hook trigger's settings.</summary>
public sealed class WebHookSettings
{
    [Required]
    [Display(Name = "Path", Description = "Its address is /hooks/{environment}/{app}/{path}: orders, or github/push.")]
    public string? Path { get; set; }

    [Display(Name = "Method")]
    public HookMethod Method { get; set; } = HookMethod.Post;

    [Display(Name = "Check", Description = "How the caller proves it may call. A call that fails it gets 401.")]
    public HookCheck Check { get; set; } = HookCheck.None;

    [Display(Name = "Secret", Description = "The Vault secret the header's value or the signature is checked with (each environment has its own value).")]
    public string? Secret { get; set; }

    [Display(Name = "Header", Description = "The header holding the secret (X-Gears-Secret) or the signature (X-Signature-256, X-Hub-Signature-256).")]
    public string? Header { get; set; }

    [Display(Name = "Algorithm", Description = "The signature's HMAC.")]
    public HookAlgorithm Algorithm { get; set; } = HookAlgorithm.Sha256;

    [Display(Name = "Reply", Description = "When the caller is answered, and with what.")]
    public HookReply Reply { get; set; } = HookReply.WhenDone;
}

/// <summary>
/// Timers &amp; Triggers: a call to the workflow's address, from another system. The item it sends
/// on holds the call: <c>body</c> (its JSON, or its text), <c>query</c>, <c>headers</c> and
/// <c>method</c>. The Gears server checks the call before the run starts.
/// </summary>
[NodeType("Web hook", Key = "WebHookTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run when another system calls its address, checked by a secret, a signature or an Api Key.")]
public sealed class WebHookTriggerNode : Node<WebHookSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>A workflow's reply to the call that started it, set by its first Respond node.</summary>
public sealed class WorkflowReply
{
    private readonly Lock _lock = new();

    public int? Status { get; private set; }
    public JsonNode? Body { get; private set; }
    public string ContentType { get; private set; } = "application/json";

    /// <summary>Sets the reply, unless one was set already; returns whether this one was.</summary>
    public bool TrySet(int status, JsonNode? body, string? contentType)
    {
        lock (_lock)
        {
            if (Status is not null)
                return false;
            Status = status;
            Body = body;
            if (!string.IsNullOrWhiteSpace(contentType))
                ContentType = contentType;
            return true;
        }
    }
}

/// <summary>The Respond node's settings.</summary>
public sealed class RespondSettings
{
    [Range(100, 599)]
    [Display(Name = "Status", Description = "The HTTP status: 200, 201, 400…")]
    public int Status { get; set; } = 200;

    [Picks(SettingPicks.Expression)]
    [Display(Name = "Body", Description = "What to answer with: {{ }} expressions on the item's values. The item's values when it's empty.")]
    public string? Body { get; set; }

    [Display(Name = "Content type")]
    public string ContentType { get; set; } = "application/json";
}

/// <summary>
/// Core: answers the call that started the workflow (a web hook set to reply from a Respond node),
/// with a status and a body worked out from the item. Only the first one reached answers; the
/// item goes on either way. In a run nothing called, it does nothing.
/// </summary>
[NodeType("Respond", Key = "Respond", Category = "Core", Kind = NodeKind.Core,
    Description = "Answers the web hook call that started the workflow: a status, and a body from the item.")]
public sealed class RespondNode(WorkflowReply? reply = null) : Node<RespondSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (reply is null)
            return Task.FromResult(Success("Nothing called this run, so there's nothing to answer."));
        JsonNode? body;
        try
        {
            body = string.IsNullOrWhiteSpace(Settings.Body)
                ? context.State.Values.DeepClone()
                : JsonSerializer.SerializeToNode(Expressions.Expressions.Evaluate(Settings.Body, Correction.NamesOf(context.State)));
        }
        catch (ExpressionException e)
        {
            return Task.FromResult(Failure($"The body doesn't read: {e.Message}"));
        }
        return Task.FromResult(reply.TrySet(Settings.Status, body, Settings.ContentType)
            ? Success()
            : Success("The call was answered already, by a Respond node before this one."));
    }
}

/// <summary>The File arrived, File changed and File missing triggers' settings: which files they're for.</summary>
public sealed class FileEventSettings
{
    [Display(Name = "File name", Description = "Which files: a name, or a pattern with * and ? (*.csv). Any file when it's empty.")]
    public string? Name { get; set; }

    [Picks(SettingPicks.DataSource)]
    [Display(Name = "Data source", Description = "Only the files uploaded for this External Data Source.")]
    public string? DataSource { get; set; }

    [Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "Only the files in this storage (App files for the Project Database's own); any storage when it's empty.")]
    public string? Storage { get; set; }

    [Display(Name = "Folder", Description = "Only the files in this folder or the folders in it, from the storage's root (/Invoices).")]
    public string? Folder { get; set; }
}

/// <summary>Examples of the items the file triggers send (<see cref="Automation.AutomationEvents.ItemOf"/>), for their node's window.</summary>
internal static class FileTriggerItems
{
    private const string Head = """{ "file": { "id": "0f8e2c4a6b1d4e3f9a7b5c8d2e1f0a9b", "name": "Contract.pdf", "size": 184320, "storage": "App files", "path": "/Contracts/Contract.pdf", "dataSource": null, "event": """;
    private const string Tail = """, "by": "Jordan Lee", "uploadedBy": "Jordan Lee", "at": "2026-01-15T09:30:00.0000000Z" } }""";

    /// <summary>File arrived's: uploaded (or found by a scan, or returned).</summary>
    public const string Arrived = Head + "\"uploaded\"" + Tail;

    /// <summary>File changed's: replaced (or modified outside Gears).</summary>
    public const string Changed = Head + "\"replaced\"" + Tail;

    /// <summary>File missing's.</summary>
    public const string Missing = Head + "\"missing\"" + Tail;
}

/// <summary>
/// Timers &amp; Triggers: a file arrived in the environment's File Storage: uploaded (in the
/// Studio, as an External Data Source's file, through the app's API), or found by a scan, or back
/// after it was Missing. The item it sends on holds <c>file</c>: its id, name, size, storage,
/// path, data source, what happened (<c>event</c>), and who did it.
/// </summary>
[NodeType("File arrived", Key = "FileArrivedTrigger", Category = "Triggers", Kind = NodeKind.Trigger, Sends = FileTriggerItems.Arrived,
    Description = "Starts a run when a file is uploaded, or a scan finds one, by its name, data source, storage or folder.")]
public sealed class FileArrivedTriggerNode : Node<FileEventSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>
/// Timers &amp; Triggers: a file's content changed: replaced through Gears, or changed outside it
/// (a scan found it). Renames, moves, tags and metadata don't start it. The item holds <c>file</c>, as File arrived's does.
/// </summary>
[NodeType("File changed", Key = "FileChangedTrigger", Category = "Triggers", Kind = NodeKind.Trigger, Sends = FileTriggerItems.Changed,
    Description = "Starts a run when a file's content changes, through Gears or outside it, by its name, storage or folder.")]
public sealed class FileChangedTriggerNode : Node<FileEventSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>
/// Timers &amp; Triggers: a scan found that a file is gone from its storage: it's Missing in the
/// catalog. The item holds <c>file</c>, as File arrived's does.
/// </summary>
[NodeType("File missing", Key = "FileMissingTrigger", Category = "Triggers", Kind = NodeKind.Trigger, Sends = FileTriggerItems.Missing,
    Description = "Starts a run when a scan finds a file gone from its storage, by its name, storage or folder.")]
public sealed class FileMissingTriggerNode : Node<FileEventSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>A change to a record.</summary>
public enum RecordChange { Any, Created, Updated, Deleted }

/// <summary>The Record changed trigger's settings.</summary>
public sealed class RecordChangedSettings
{
    [Required, Picks(SettingPicks.Model)]
    [Display(Name = "Model", Description = "Whose records: a model, or a file type (its records change as files are classified and their fields filled in).")]
    public string? Model { get; set; }

    [Display(Name = "Change", Description = "Which changes start a run.")]
    public RecordChange Change { get; set; } = RecordChange.Any;
}

/// <summary>
/// Timers &amp; Triggers: records of a model created, updated or deleted, by a call to the app's
/// API through Gears (an Api Key, the App Builder's pages), or by a workflow's nodes. The item it
/// sends on holds <c>model</c>, <c>change</c>, <c>ids</c> and, for Gears' own writes, <c>records</c>.
/// </summary>
/// <remarks>Writes made inside the app's own code come later, with a save hook in Ternary.Data.</remarks>
[NodeType("Record changed", Key = "RecordChangedTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run when a model's records are created, updated or deleted through the app's API or by a workflow.")]
public sealed class RecordChangedTriggerNode : Node<RecordChangedSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}
