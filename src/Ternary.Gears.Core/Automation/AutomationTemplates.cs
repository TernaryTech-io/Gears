using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Gears.Files;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Automation;

/// <summary>What a template's parameter holds, for the form that asks for it.</summary>
public enum TemplateParameterType { Text, Number, Storage, FileType, Model, Email, Time, Boolean, Choice }

/// <summary>One of a <see cref="TemplateParameterType.Choice"/> parameter's values, and what the form calls it.</summary>
public sealed record TemplateChoice(string Value, string Label);

/// <summary>A value a template asks for: its name, what the form calls it, and its kind, default and whether it's needed.</summary>
/// <param name="Name">Its name, as the template reads it.</param>
/// <param name="Label">What the form calls it.</param>
/// <param name="Description">What the form says of it.</param>
/// <param name="Type">What it holds.</param>
/// <param name="Required">Whether it's needed.</param>
/// <param name="Default">Its value when none's given.</param>
/// <param name="Choices">A <see cref="TemplateParameterType.Choice"/>'s values.</param>
public sealed record TemplateParameter(string Name, string Label, string? Description, TemplateParameterType Type, bool Required = false, string? Default = null,
    IReadOnlyList<TemplateChoice>? Choices = null);

/// <summary>
/// A template a pipeline or workflow starts from (File-Storage-Plan S8 step 6): Gears' own, with
/// the values it asks for. Building it gives an ordinary definition, which nothing ties to the
/// template afterwards.
/// </summary>
public sealed record AutomationTemplate(string Id, string Kind, string Title, string Description, IReadOnlyList<TemplateParameter> Parameters)
{
    internal Func<TemplateValues, PipelineDefinition> Build { get; init; } = _ => new();
}

/// <summary>A template's values as given, read by its parameters' names (case aside).</summary>
public sealed class TemplateValues(IReadOnlyDictionary<string, string?> values)
{
    private readonly Dictionary<string, string?> _values = new(values, StringComparer.OrdinalIgnoreCase);

    /// <summary>The value, trimmed; null when it's empty.</summary>
    public string? Text(string name) => _values.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    /// <summary>A whole number; the fallback when it's empty.</summary>
    public int Number(string name, int fallback) => int.TryParse(Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    /// <summary>Yes or no; the fallback when it's empty.</summary>
    public bool Boolean(string name, bool fallback) => bool.TryParse(Text(name), out var b) ? b : fallback;
}

/// <summary>
/// Gears' automation templates (File-Storage-Plan S8 step 6): Index a storage, Hot to cold
/// tiering, Backup and replicate, Intake and classify, Orphan clean-up. New pipeline and New workflow offer them;
/// templates a project makes come later.
/// </summary>
public static class AutomationTemplates
{
    private const double Step = 260;

    /// <summary>Every template.</summary>
    public static IReadOnlyList<AutomationTemplate> All { get; } =
    [
        new("index", "pipeline", "Index a storage",
            "Scans a connected storage for what's new, changed and gone, reads its files' properties, and keeps them in the catalog, so the File Explorer shows "
                + "what was there already. Scan now on the Storages page starts it too.",
            [
                new("storage", "Storage", "The connected storage to scan.", TemplateParameterType.Storage, true),
                new("schedule", "Scan", null, TemplateParameterType.Choice, true, "hourly",
                [new("hourly", "Every hour"), new("daily", "Each day"), new("manual", "Only on Scan now")]),
                new("at", "Each day at", "For a daily scan.", TemplateParameterType.Time, false, "02:00")
            ]) { Build = Index },
        new("tiering", "pipeline", "Hot to cold tiering",
            "Moves files untouched for a number of days from one storage to another, keeping their folders. Links and details stay with them.",
            [
                new("from", "From storage", "Where the files are now (App files for the Project Database's own).", TemplateParameterType.Storage, true, "App files"),
                new("to", "To storage", "The colder storage they move to.", TemplateParameterType.Storage, true),
                new("fileType", "File type", "Only files of this type; any when it's empty.", TemplateParameterType.FileType),
                new("days", "Untouched for (days)", null, TemplateParameterType.Number, true, "90"),
                new("at", "Each day at", null, TemplateParameterType.Time, true, "02:00")
            ]) { Build = Tiering },
        new("backup", "pipeline", "Backup and replicate",
            "Each night, copies the files that changed that day to a second storage, in the same folders, replacing their earlier copies, checks each copy, and emails the count.",
            [
                new("from", "From storage", "The storage to back up (App files for the Project Database's own).", TemplateParameterType.Storage, true, "App files"),
                new("to", "To storage", "Where the copies go.", TemplateParameterType.Storage, true),
                new("email", "Email the report to", "Nobody when it's empty.", TemplateParameterType.Email),
                new("at", "Each day at", null, TemplateParameterType.Time, true, "01:00")
            ]) { Build = Backup },
        new("intake", "workflow", "Intake and classify",
            "When a file arrives, gives it a file type and links it to the record its name names (PRJ-{Number}_*.pdf); emails someone when nothing matches.",
            [
                new("storage", "Storage", "Where files arrive; any when it's empty.", TemplateParameterType.Storage),
                new("folder", "Folder", "Only files in this folder (/Inbox); any when it's empty.", TemplateParameterType.Text),
                new("fileType", "File type", "The type the files get.", TemplateParameterType.FileType, true),
                new("pattern", "Name pattern", "How names name a record: a property in braces, and * and ? (PRJ-{Number}_*.pdf).", TemplateParameterType.Text, true),
                new("model", "Record model", "The model whose records the files are linked to.", TemplateParameterType.Model, true),
                new("email", "Email when nothing matches", "Nobody when it's empty.", TemplateParameterType.Email)
            ]) { Build = Intake },
        new("orphans", "pipeline", "Orphan clean-up",
            "Each week, finds the files no record links to any more, untouched for a number of days, and holds each for someone to approve before it's deleted.",
            [
                new("days", "Orphaned and untouched for (days)", null, TemplateParameterType.Number, true, "90"),
                new("purge", "Purge", "Remove them for good, rather than delete them (they can be restored until they're purged).", TemplateParameterType.Boolean, false, "false"),
                new("at", "Each Monday at", null, TemplateParameterType.Time, true, "03:00")
            ]) { Build = Orphans }
    ];

    /// <summary>The template with the id, or null.</summary>
    public static AutomationTemplate? Find(string id) => All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The definition a template makes, named <paramref name="name"/>, from the values given.
    /// </summary>
    /// <exception cref="GearsException">A value it needs is missing, or a number isn't one.</exception>
    public static PipelineDefinition Create(AutomationTemplate template, string name, IReadOnlyDictionary<string, string?> values)
    {
        var read = new TemplateValues(values);
        foreach (var parameter in template.Parameters)
        {
            var given = read.Text(parameter.Name) ?? parameter.Default;
            if (parameter.Required && string.IsNullOrWhiteSpace(given))
                throw new GearsException(GearsError.Validation, $"{template.Title} needs {parameter.Label}.");
            if (parameter.Type == TemplateParameterType.Number && given is not null && !int.TryParse(given, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                throw new GearsException(GearsError.Validation, $"{parameter.Label} is a whole number.");
            if (parameter is { Type: TemplateParameterType.Choice, Choices: { } choices } && given is not null
                && !choices.Any(c => string.Equals(c.Value, given.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new GearsException(GearsError.Validation, $"{parameter.Label} is one of {string.Join(", ", choices.Select(c => c.Label))}.");
        }
        // Defaults stand in for what isn't given.
        var filled = template.Parameters.ToDictionary(p => p.Name, p => read.Text(p.Name) ?? p.Default, StringComparer.OrdinalIgnoreCase);
        var definition = template.Build(new TemplateValues(filled));
        definition.Name = name.Trim();
        return definition;
    }

    private static NodeDefinition Node(string id, string type, string? name, int column, int row, JsonObject? settings = null)
        => new() { Id = id, Type = type, Name = name, Settings = settings ?? [], Position = new NodePosition(24 + column * Step, 64 + row * 140) };

    private static NodeConnection Link(string from, string to, string output = NodeOutputs.Success) => new() { From = from, Output = output, To = to };

    private static JsonObject Daily(string? at) => new() { ["every"] = "day", ["at"] = at ?? "02:00" };

    private static PipelineDefinition Index(TemplateValues v)
    {
        var storage = v.Text("storage")!;
        if (string.Equals(storage, StorageDefinitions.AppFiles, StringComparison.OrdinalIgnoreCase))
            throw new GearsException(GearsError.Validation, $"{StorageDefinitions.AppFiles} is the app's own: what's in it is recorded as it's written, so it isn't scanned. Pick a connected storage.");
        return IndexPipelines.For(storage, IndexPipelineOptions.Parse(v.Text("schedule"), v.Text("at")) ?? new IndexPipelineOptions(IndexSchedule.Manual));
    }

    private static PipelineDefinition Tiering(TemplateValues v)
    {
        var list = new JsonObject { ["storage"] = v.Text("from"), ["unchangedDays"] = v.Number("days", 90) };
        if (v.Text("fileType") is { } type)
            list["fileType"] = type;
        return new()
        {
            Description = $"Moves files untouched for {v.Number("days", 90)} days from {v.Text("from")} to {v.Text("to")}, keeping their folders.",
            Nodes =
            [
                Node("daily", "ScheduleTrigger", "Each day", 0, 0, Daily(v.Text("at"))),
                Node("now", "ManualTrigger", "Run now", 0, 1),
                Node("list", "ListFiles", "Untouched files", 1, 0, list),
                Node("move", "MoveFile", "Move to cold storage", 2, 0, new JsonObject { ["storage"] = v.Text("to"), ["folder"] = "{{ file.folder }}" })
            ],
            Connections = [Link("daily", "list"), Link("now", "list"), Link("list", "move", ListFilesNode.FilesOutput)]
        };
    }

    private static PipelineDefinition Backup(TemplateValues v)
    {
        List<NodeDefinition> nodes =
        [
            Node("daily", "ScheduleTrigger", "Each night", 0, 0, Daily(v.Text("at"))),
            Node("now", "ManualTrigger", "Run now", 0, 1),
            Node("list", "ListFiles", "Changed today", 1, 0, new JsonObject { ["storage"] = v.Text("from"), ["changedDays"] = 1 }),
            Node("copy", "CopyFile", "Copy to the backup", 2, 0,
                new JsonObject { ["storage"] = v.Text("to"), ["folder"] = "{{ file.folder }}", ["existing"] = nameof(CopyExisting.Replace) }),
            Node("verify", "VerifyFile", "Check the copy", 3, 0, new JsonObject { ["file"] = "copy.id" })
        ];
        List<NodeConnection> links = [Link("daily", "list"), Link("now", "list"), Link("list", "copy", ListFilesNode.FilesOutput), Link("copy", "verify")];
        if (v.Text("email") is { } email)
        {
            nodes.Add(Node("gather", "Gather", "All of them", 4, 0));
            nodes.Add(Node("report", "Email", "Report", 5, 0, new JsonObject
            {
                ["to"] = email,
                ["subject"] = $"Backup of {v.Text("from")}: {{{{ count }}}} files copied",
                ["body"] = $"{{{{ count }}}} files that changed in {v.Text("from")} were copied to {v.Text("to")} and checked."
            }));
            links.Add(Link("verify", "gather"));
            links.Add(Link("gather", "report"));
        }
        return new()
        {
            Description = $"Copies the files that changed in {v.Text("from")} each night to {v.Text("to")}, replacing their earlier copies, and checks them.",
            Nodes = nodes, Connections = links
        };
    }

    private static PipelineDefinition Intake(TemplateValues v)
    {
        var arrived = new JsonObject();
        if (v.Text("storage") is { } storage)
            arrived["storage"] = storage;
        if (v.Text("folder") is { } folder)
            arrived["folder"] = folder;
        List<NodeDefinition> nodes =
        [
            Node("arrived", "FileArrivedTrigger", "A file arrives", 0, 0, arrived),
            Node("type", "SetFileType", $"It's a {v.Text("fileType")}", 1, 0, new JsonObject { ["type"] = v.Text("fileType") }),
            Node("match", "MatchFiles", "Link it to its record", 2, 0, new JsonObject { ["pattern"] = v.Text("pattern"), ["model"] = v.Text("model") })
        ];
        List<NodeConnection> links = [Link("arrived", "type"), Link("type", "match")];
        if (v.Text("email") is { } email)
        {
            nodes.Add(Node("unmatched", "Email", "Nothing matched", 3, 1, new JsonObject
            {
                ["to"] = email,
                ["subject"] = "No record for {{ file.name }}",
                ["body"] = $"{{{{ file.name }}}} arrived, but its name doesn't name a {v.Text("model")} ({v.Text("pattern")}). Link it by hand in the File Explorer."
            }));
            links.Add(Link("match", "unmatched", MatchFilesNode.NoMatch));
        }
        return new()
        {
            Description = $"Gives arriving files the type {v.Text("fileType")} and links each to the {v.Text("model")} its name names.",
            Nodes = nodes, Connections = links
        };
    }

    private static PipelineDefinition Orphans(TemplateValues v)
    {
        var purge = v.Boolean("purge", false);
        return new()
        {
            Description = $"Each week, holds the files orphaned and untouched for {v.Number("days", 90)} days for approval, then {(purge ? "purges" : "deletes")} them.",
            Nodes =
            [
                Node("weekly", "ScheduleTrigger", "Each Monday", 0, 0, new JsonObject { ["every"] = "week", ["day"] = "Monday", ["at"] = v.Text("at") ?? "03:00" }),
                Node("now", "ManualTrigger", "Run now", 0, 1),
                Node("list", "ListFiles", "Orphaned files", 1, 0, new JsonObject { ["status"] = nameof(ListedStatus.Orphaned), ["unchangedDays"] = v.Number("days", 90) }),
                Node("review", "Gate", "Approve", 2, 0, new JsonObject { ["message"] = "{{ file.name }} in {{ file.storage }}{{ file.folder }} is linked to nothing: delete it?" }),
                Node("delete", "DeleteFile", purge ? "Purge" : "Delete", 3, 0, new JsonObject { ["purge"] = purge })
            ],
            Connections = [Link("weekly", "list"), Link("now", "list"), Link("list", "review", ListFilesNode.FilesOutput), Link("review", "delete")]
        };
    }
}
