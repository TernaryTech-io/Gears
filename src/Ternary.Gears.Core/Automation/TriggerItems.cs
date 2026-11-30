using System.Text.Json.Nodes;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Automation;

/// <summary>
/// What a trigger with a model sends (Trigger-Models-Plan step 3): its items, made of test records
/// (<see cref="TestRecords"/>) of the model its settings name, put as the trigger puts real ones.
/// <c>Sends</c> is the first, whose fields the node's window lists. A trigger with no model, or
/// another kind of trigger, has none.
/// </summary>
/// <param name="Model">The model the items are of; null when none is chosen.</param>
/// <param name="Note">Why there are no items, when there are none.</param>
public sealed record TriggerItemsResult(string? Model, JsonObject? Sends, IReadOnlyList<JsonObject> Items, string? Note);

public static class TriggerItems
{
    /// <summary>The triggers whose items follow a model.</summary>
    public static readonly IReadOnlySet<string> Types = new HashSet<string>(StringComparer.Ordinal)
        { "ManualTrigger", "PageActionTrigger", "RecordChangedTrigger", "ExplorerActionTrigger" };

    /// <summary>The model a trigger's settings name; null for none (and for a trigger without one).</summary>
    public static string? ModelOf(string type, JsonObject settings)
    {
        if (type == "ExplorerActionTrigger")
            return Explorer(settings).Type;
        return Types.Contains(type) && settings["model"] is JsonValue value && value.TryGetValue<string>(out var model) && model.Trim().Length > 0
            ? model.Trim()
            : null;
    }

    /// <summary>
    /// <paramref name="count"/> items the trigger could send, from the project's models. A Page
    /// action sends an item per row, or (once for all rows) one holding them all as <c>rows</c>,
    /// for a pipeline (<paramref name="pipeline"/>) and a workflow alike.
    /// </summary>
    /// <exception cref="GearsException">It isn't a trigger with a model, or there's no model by the name its settings give.</exception>
    public static TriggerItemsResult Make(ModelDocument document, string type, JsonObject settings, int count, int seed, bool pipeline)
    {
        if (!Types.Contains(type))
            throw new GearsException(GearsError.Validation, $"{type} doesn't take a model: what it sends is fixed.");
        count = Math.Clamp(count, 1, TestRecords.MaxCount);
        if (type == "ExplorerActionTrigger" && Explorer(settings).Taking == ExplorerActionTakes.Folders)
        {
            List<JsonObject> folders = [.. Enumerable.Range(1, count).Select(n => new JsonObject
            {
                ["folder"] = new JsonObject { ["id"] = $"{n:x32}", ["name"] = $"Folder {n}", ["storage"] = "App files", ["path"] = $"/Folder {n}" }
            })];
            return new(null, folders[0], folders, null);
        }

        var name = ModelOf(type, settings);
        if (name is null && type != "ExplorerActionTrigger")
            return new(null, null, [], "Choose its model to see what it sends and make test data.");
        var model = name is null ? null : document.Models.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, $"There's no model, file type or shape {name}.");
        var records = model is null ? [] : new TestRecords(document, seed).Make(model, count);

        List<JsonObject> items = type switch
        {
            "ManualTrigger" => records,
            // Once per row (the default), each item is a row; once for all rows, one item holds them.
            "PageActionTrigger" => settings["runs"] is JsonValue runs && runs.TryGetValue<string>(out var how) && string.Equals(how, "onceForAllRows", StringComparison.OrdinalIgnoreCase)
                ? [new JsonObject { ["rows"] = new JsonArray([.. records]) }]
                : records,
            "RecordChangedTrigger" => [.. records.Select(r => new JsonObject
            {
                ["model"] = model!.Name,
                ["change"] = settings["change"] is JsonValue c && c.TryGetValue<string>(out var change) && !string.Equals(change, "any", StringComparison.OrdinalIgnoreCase)
                    ? char.ToUpperInvariant(change[0]) + change[1..] : "Created",
                ["ids"] = new JsonArray(r["Id"]?.DeepClone()),
                ["records"] = new JsonArray(r)
            })],
            // A file, as the File Explorer passes it, with its type's fields; any type's file when none is chosen.
            _ => [.. Enumerable.Range(0, model is null ? count : records.Count).Select(i => new JsonObject
            {
                ["file"] = FileItem(i + 1, model, model is null ? null : records[i])
            })]
        };
        return new(model?.Name, items.Count > 0 ? (JsonObject)items[0].DeepClone() : null, items, null);
    }

    private static ExplorerActionSettings Explorer(JsonObject settings)
        => (ExplorerActionSettings)NodeTypeRegistry.ReadSettings(NodeHost.Standard.Find("ExplorerActionTrigger")!, settings);

    /// <summary>A file as <see cref="FileItems.Write"/> writes it, and for a file type, its fields (the record without its key, which is the file's id).</summary>
    private static JsonObject FileItem(int number, RecordModel? type, JsonObject? record)
    {
        var id = record?["Id"]?.GetValue<string>() ?? $"{number:x32}";
        var name = $"{type?.Name ?? "Document"} {number}.pdf";
        var file = new JsonObject
        {
            ["id"] = id, ["name"] = name, ["size"] = 102_400 + number * 2048, ["mimeType"] = "application/pdf", ["storage"] = "App files",
            ["folder"] = "/Inbox", ["path"] = $"/Inbox/{name}", ["fileType"] = type?.Name, ["tags"] = new JsonArray(),
            ["status"] = "Active", ["modifiedAt"] = "2026-11-15T09:00:00.0000000Z", ["uploadedAt"] = "2026-11-15T09:00:00.0000000Z",
            ["uploadedBy"] = "Jordan Lee", ["hash"] = null
        };
        if (record is not null)
        {
            var fields = (JsonObject)record.DeepClone();
            fields.Remove("Id");
            file["fields"] = fields;
        }
        return file;
    }
}
