using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Expressions;
using Ternary.Gears.Files;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>
/// What the Organize nodes share (File-Storage-Plan S5 step 3): the file an item is about (the
/// value its File setting names: a File arrived trigger's <c>file.id</c>, or Record files'
/// <c>record.id</c>), and the environment's catalog.
/// </summary>
public static class OrganizeItems
{
    /// <summary>The File setting's default: a File trigger's file; Record files' <c>record.id</c> when there's none.</summary>
    public const string DefaultFile = "file.id";

    /// <summary>The setting's description, shared by the nodes.</summary>
    public const string FileHelp = "The value holding the file's id: file.id from a File trigger by default (or record.id from Record files).";

    /// <summary>The file the item is about, its key, and the catalog; or why there's none.</summary>
    internal static async Task<(FileCatalog? Catalog, Key? Key, FileRecord? File, string? Problem)> OpenAsync(IGearsStorages? storages, string? path,
        NodeContext context)
    {
        var values = context.State.Values;
        var at = string.IsNullOrWhiteSpace(path) ? DefaultFile : path.Trim();
        var id = Text(ValuePaths.Get(values, at));
        if (id is null && string.IsNullOrWhiteSpace(path))
            id = Text(ValuePaths.Get(values, "record.id"));
        if (id is null)
            return (null, null, null, $"The item has no file id in {at}.");
        Key key;
        try
        {
            key = new Key(id);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return (null, null, null, $"{id} isn't a file's id.");
        }
        if (storages is null)
            return (null, null, null, "Files can't be reached from here.");
        var catalog = (await storages.OpenAsync(context.Cancellation)).Catalog;
        var file = await catalog.GetFileAsync(key, context.Cancellation);
        return file is null ? (null, null, null, $"There's no file {id} in this environment.") : (catalog, key, file, null);
    }

    private static string? Text(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    /// <summary>The message an Execute step gives for what it didn't do.</summary>
    internal static string NotDone(string what) => $"Not done: an Execute step changes nothing. A run {what}.";

    /// <summary>Runs a catalog change, its refusals as the node's failure.</summary>
    internal static async Task<string?> TryAsync(Func<Task> change)
    {
        try
        {
            await change();
            return null;
        }
        catch (Exception e) when (e is FileStorageException or FileRuleException or GearsException or ArgumentException or RecordNotFoundException)
        {
            return e.Message;
        }
    }
}

/// <summary>The Set file type node's settings.</summary>
public sealed class SetFileTypeSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Required, Picks(SettingPicks.Model)]
    [Display(Name = "File type", Description = "A model marked as a file type in the Model Builder, or Unclassified to take the type off.")]
    public string? Type { get; set; }

    [Picks(SettingPicks.Assignments)]
    [Display(Name = "Fields", Description = "The type's fields to fill in, each from text or {{ }} on the item's values. Others keep what they have.")]
    public List<ValueAssignment> Values { get; set; } = [];
}

/// <summary>
/// Files: gives the item's file a file type and fills in its fields (its record in the type's
/// table, keyed by the file), or Unclassified. Writes <c>fileType</c> into the item.
/// </summary>
[NodeType("Set file type", Key = "SetFileType", Category = "Files", Kind = NodeKind.Core,
    Description = "Gives the item's file a file type, with its fields from the item's values.")]
public sealed class SetFileTypeNode(IGearsStorages? storages = null, GearsModels? models = null, NodeRunOptions? options = null) : Node<SetFileTypeSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        if (models is null)
            return Failure("The project's models can't be reached from here.");
        var names = Correction.NamesOf(context.State);
        var values = new JsonObject();
        foreach (var field in Settings.Values.Where(v => !string.IsNullOrWhiteSpace(v.Name)))
        {
            try
            {
                values[field.Name.Trim()] = ValuePaths.Evaluate(field.Value, names);
            }
            catch (ExpressionException e)
            {
                return Failure($"{field.Name}'s value doesn't read: {e.Message}");
            }
        }
        var type = Settings.Type?.Trim();
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"gives {file!.FileName} the type {type ?? DbFileTypeAttribute.Unclassified}"));
        try
        {
            var set = await FileTypes.ApplyAsync(models, catalog, key!, file!, type, values, StorageItems.By(context), context.Cancellation);
            context.State.Set("fileType", new JsonObject { ["type"] = set.Type, ["values"] = set.Values?.DeepClone() });
            return Success($"{file!.FileName} is {(set.Type == DbFileTypeAttribute.Unclassified ? "Unclassified" : $"a {set.Type}")}.");
        }
        catch (GearsException e)
        {
            return Failure(e.Message);
        }
    }
}

/// <summary>The Set metadata node's settings.</summary>
public sealed class SetMetadataSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Picks(SettingPicks.Pairs)]
    [Display(Name = "Metadata", Description = "Each key and its value, from text or {{ }} on the item's values. An empty value removes the key.")]
    public List<NamedValue> Values { get; set; } = [];
}

/// <summary>
/// Files: sets the item's file's own metadata (key and value pairs, kept for developers and nodes).
/// Gears' own keys (<c>gears.</c>) and a scan's (<c>source.</c>) can't be set.
/// </summary>
[NodeType("Set metadata", Key = "SetMetadata", Category = "Files", Kind = NodeKind.Core,
    Description = "Sets keys and values on the item's file's metadata.")]
public sealed class SetMetadataNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<SetMetadataSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        var names = Correction.NamesOf(context.State);
        Dictionary<string, string?> changes = [];
        foreach (var pair in Settings.Values.Where(v => !string.IsNullOrWhiteSpace(v.Name)))
        {
            var name = pair.Name.Trim();
            if (name.StartsWith(FileCatalog.SourcePrefix, StringComparison.OrdinalIgnoreCase) || name.StartsWith("gears.", StringComparison.OrdinalIgnoreCase))
                return Failure($"{name} is kept by Gears: a node can't set it.");
            try
            {
                var value = ValuePaths.Text(pair.Value, names);
                changes[name] = value.Length == 0 ? null : value;
            }
            catch (ExpressionException e)
            {
                return Failure($"{name}'s value doesn't read: {e.Message}");
            }
        }
        if (changes.Count == 0)
            return Success("Nothing to set.");
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"sets {changes.Count} keys on {file!.FileName}"));
        var refused = await OrganizeItems.TryAsync(() => catalog.SetMetadataAsync(key!, changes, StorageItems.By(context), context.Cancellation));
        return refused is null ? Success($"{changes.Count} keys set on {file!.FileName}.") : Failure(refused);
    }
}

/// <summary>How Set tags changes a file's tags.</summary>
public enum TagChange
{
    /// <summary>Adds the tags to the ones it has.</summary>
    Add,
    /// <summary>Takes the tags off.</summary>
    Remove,
    /// <summary>The file has these tags and no others.</summary>
    Replace
}

/// <summary>The Set tags node's settings.</summary>
public sealed class SetTagsSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Picks(SettingPicks.Names)]
    [Display(Name = "Tags", Description = "Each tag: text, or {{ }} on the item's values.")]
    public List<string> Tags { get; set; } = [];

    [Display(Name = "Change", Description = "Add them, take them off, or make them the file's only tags.")]
    public TagChange Change { get; set; } = TagChange.Add;
}

/// <summary>Files: adds tags to the item's file, takes them off, or replaces its tags.</summary>
[NodeType("Set tags", Key = "SetTags", Category = "Files", Kind = NodeKind.Core,
    Description = "Adds tags to the item's file, takes them off, or replaces them.")]
public sealed class SetTagsNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<SetTagsSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        var names = Correction.NamesOf(context.State);
        List<string> given = [];
        try
        {
            given = [.. Settings.Tags.Select(t => ValuePaths.Text(t, names).Trim()).Where(t => t.Length > 0)];
        }
        catch (ExpressionException e)
        {
            return Failure($"A tag doesn't read: {e.Message}");
        }
        var tags = Settings.Change switch
        {
            TagChange.Replace => given,
            TagChange.Remove => [.. file!.Tags.Where(t => !given.Contains(t, StringComparer.OrdinalIgnoreCase))],
            _ => [.. file!.Tags.Concat(given).Distinct(StringComparer.OrdinalIgnoreCase)]
        };
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"gives {file!.FileName} the tags {string.Join(", ", tags)}"));
        var refused = await OrganizeItems.TryAsync(() => catalog.SetTagsAsync(key!, tags, StorageItems.By(context), context.Cancellation));
        context.State.Set("tags", new JsonArray([.. tags.Select(t => (JsonNode?)t)]));
        return refused is null ? Success(tags.Count == 0 ? $"{file!.FileName} has no tags." : $"{file!.FileName}'s tags: {string.Join(", ", tags)}.") : Failure(refused);
    }
}

/// <summary>The Link to record and Unlink nodes' settings.</summary>
public sealed class FileLinkSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Required, Picks(SettingPicks.Model)]
    [Display(Name = "Model", Description = "The record's model.")]
    public string? Model { get; set; }

    [Required, Picks(SettingPicks.Template)]
    [Display(Name = "Record", Description = "The record's id: {{ }} on the item's values, as {{ project.id }}.")]
    public string? Record { get; set; }

    [Display(Name = "As", Description = "What the link is for (a File property's name, or a word of your own, such as Drawing); none when empty.")]
    public string? Property { get; set; }
}

/// <summary>
/// Files: links the item's file to a record, without a File property ("this drawing belongs to
/// Project 1042"). The record's Files show it, and the file is Attached.
/// </summary>
[NodeType("Link to record", Key = "LinkToRecord", Category = "Files", Kind = NodeKind.Core,
    Description = "Links the item's file to a record, so the record's Files show it.")]
public sealed class LinkToRecordNode(IGearsStorages? storages = null, GearsModels? models = null, NodeRunOptions? options = null) : Node<FileLinkSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => FileLinkWork.RunAsync(Settings, storages, models, options, context, link: true);
}

/// <summary>Files: takes the item's file's link to a record off. Once its last link goes, the file is Orphaned.</summary>
[NodeType("Unlink", Key = "UnlinkFile", Category = "Files", Kind = NodeKind.Core,
    Description = "Takes the item's file's link to a record off.")]
public sealed class UnlinkFileNode(IGearsStorages? storages = null, GearsModels? models = null, NodeRunOptions? options = null) : Node<FileLinkSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => FileLinkWork.RunAsync(Settings, storages, models, options, context, link: false);
}

internal static class FileLinkWork
{
    public static async Task<NodeResult> RunAsync(FileLinkSettings settings, IGearsStorages? storages, GearsModels? models, NodeRunOptions? options,
        NodeContext context, bool link)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, settings.File, context);
        if (catalog is null)
            return NodeResult.Failure(problem!);
        var model = settings.Model?.Trim();
        if (string.IsNullOrEmpty(model))
            return NodeResult.Failure("Pick the record's model.");
        string record;
        try
        {
            record = ValuePaths.Text(settings.Record, Correction.NamesOf(context.State)).Trim();
        }
        catch (ExpressionException e)
        {
            return NodeResult.Failure($"The record doesn't read: {e.Message}");
        }
        if (record.Length == 0)
            return NodeResult.Failure("The item names no record to link to.");
        // A link names a record that's there (checked when the models can be reached).
        if (link && models?.Find(model) is { } known && !known.IsShape)
        {
            try
            {
                if (models.Fetch(known, new Key(record)) is null)
                    return NodeResult.Failure($"There's no {known.Name} {record}.");
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                return NodeResult.Failure($"{record} isn't a {known.Name}'s id.");
            }
            model = known.Name;
        }
        var property = string.IsNullOrWhiteSpace(settings.Property) ? null : settings.Property.Trim();
        if (options?.DryRun == true)
            return NodeResult.Success(OrganizeItems.NotDone($"{(link ? "links" : "unlinks")} {file!.FileName} {(link ? "to" : "from")} {model} {record}"));
        var refused = await OrganizeItems.TryAsync(async () =>
        {
            if (link)
                await catalog.LinkAsync(key!, model, record, property, StorageItems.By(context), context.Cancellation);
            else
                await catalog.UnlinkAsync(key!, model, record, property, StorageItems.By(context), context.Cancellation);
        });
        return refused is null
            ? NodeResult.Success(link ? $"{file!.FileName} is linked to {model} {record}." : $"{file!.FileName} is no longer linked to {model} {record}.")
            : NodeResult.Failure(refused);
    }
}

/// <summary>The Match files node's settings.</summary>
public sealed class MatchFilesSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Required]
    [Display(Name = "Name", Description = "The file name's pattern, with {Property} for a value of the model's (PRJ-{Number}_*.pdf), * for any run of characters and ? for one.")]
    public string? Pattern { get; set; }

    [Required, Picks(SettingPicks.Model)]
    [Display(Name = "Model", Description = "The model whose records the files belong to.")]
    public string? Model { get; set; }

    [Display(Name = "As", Description = "What the link is for (such as Drawing); none when empty.")]
    public string? Property { get; set; }
}

/// <summary>
/// Files: links the item's file to the records its name matches by a rule: PRJ-{Number}_*.pdf
/// links PRJ-1042_plan.pdf to the Project whose Number is 1042. A file whose name doesn't fit the
/// pattern, or names no record, leaves by No match.
/// </summary>
[NodeType("Match files", Key = "MatchFiles", Category = "Files", Kind = NodeKind.Core,
    Description = "Links the item's file to records by a rule on its name, as PRJ-{Number}_*.pdf.")]
[Outputs(NoMatch)]
public sealed class MatchFilesNode(IGearsStorages? storages = null, GearsModels? models = null, NodeRunOptions? options = null) : Node<MatchFilesSettings>
{
    /// <summary>The output a file that matches nothing leaves by.</summary>
    public const string NoMatch = "No match";

    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        if (models is null)
            return Failure("The project's models can't be reached from here.");
        if (models.Find(Settings.Model?.Trim() ?? "") is not { IsShape: false } model)
            return Failure($"There's no model {Settings.Model} in this build.");
        Regex rule;
        List<string> properties;
        try
        {
            (rule, properties) = Compile(Settings.Pattern ?? "");
        }
        catch (ArgumentException e)
        {
            return Failure(e.Message);
        }
        foreach (var name in properties)
            if (model.Property(name) is null)
                return Failure($"{model.Name} has no property {name}.");
        var match = rule.Match(file!.FileName);
        if (!match.Success)
            return Output(NoMatch, $"{file.FileName} doesn't fit {Settings.Pattern}.");

        // The records whose properties have the values the name gives.
        IEnumerable<IRecord>? found = null;
        foreach (var name in properties)
        {
            var value = match.Groups[name].Value;
            IReadOnlyList<IRecord> these;
            try
            {
                these = models.FindBy(model, model.Property(name)!.Name, value);
            }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException or InvalidOperationException)
            {
                return Output(NoMatch, $"{value} isn't a {model.Name}'s {name}.");
            }
            found = found is null ? these : found.IntersectBy(these.Select(r => r.Id), r => r.Id);
        }
        var records = (found ?? []).ToList();
        if (records.Count == 0)
            return Output(NoMatch, $"{file.FileName} names no {model.Name}.");
        var property = string.IsNullOrWhiteSpace(Settings.Property) ? null : Settings.Property.Trim();
        context.State.Set("matched", new JsonArray([.. records.Select(r => (JsonNode?)JsonValue.Create(r.Id.ToString()))]));
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"links {file.FileName} to {records.Count} {model.Name}"));
        foreach (var record in records)
            if (await OrganizeItems.TryAsync(() => catalog.LinkAsync(key!, model.Name, record.Id.ToString(), property, StorageItems.By(context), context.Cancellation))
                is { } refused)
                return Failure(refused);
        return Success(records.Count == 1 ? $"{file.FileName} is linked to {model.Name} {records[0].Id}." : $"{file.FileName} is linked to {records.Count} {model.Name} records.");
    }

    /// <summary>A pattern as a whole-name match (case aside), and the properties it names in order.</summary>
    /// <exception cref="ArgumentException">It names no property, or a placeholder isn't closed.</exception>
    internal static (Regex Rule, List<string> Properties) Compile(string pattern)
    {
        var text = pattern.Trim();
        if (text.Length == 0)
            throw new ArgumentException("Give the name's pattern, as PRJ-{Number}_*.pdf.");
        List<string> properties = [];
        var regex = new System.Text.StringBuilder("^");
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '{')
            {
                var end = text.IndexOf('}', i);
                if (end < 0)
                    throw new ArgumentException($"{pattern} has a {{ without its }}.");
                var name = text[(i + 1)..end].Trim();
                if (name.Length == 0 || !name.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                    throw new ArgumentException($"{{{name}}} isn't a property's name.");
                if (!properties.Contains(name, StringComparer.OrdinalIgnoreCase))
                    properties.Add(name);
                regex.Append($"(?<{name}>.+?)");
                i = end;
            }
            else
                regex.Append(c switch { '*' => ".*", '?' => ".", _ => Regex.Escape(c.ToString()) });
        }
        if (properties.Count == 0)
            throw new ArgumentException($"{pattern} names no property: put one in braces, as PRJ-{{Number}}_*.pdf.");
        return (new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), properties);
    }
}
