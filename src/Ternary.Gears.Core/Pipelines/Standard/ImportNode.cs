using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>What Import does with a record.</summary>
public enum ImportMode
{
    /// <summary>Creates a new record.</summary>
    Create,
    /// <summary>Changes the record its key finds; none is a Failure.</summary>
    Update,
    /// <summary>Changes the record its key finds, or creates one.</summary>
    Upsert
}

/// <summary>How Update and Upsert find the record.</summary>
public enum ImportMatch
{
    /// <summary>By a property, such as Number: the record whose Number is the item's.</summary>
    Key,
    /// <summary>By lineage: the record this item's source record was saved as before, in any run.</summary>
    Lineage
}

/// <summary>The Import node's settings.</summary>
public sealed class ImportSettings
{
    [Required, Picks(SettingPicks.Model)]
    [Display(Name = "Model", Description = "The Project Database model the record is saved in.")]
    public string? Model { get; set; }

    [Display(Name = "Action")]
    public ImportMode Mode { get; set; } = ImportMode.Create;

    [ShownWhen(nameof(Mode), ImportMode.Update, ImportMode.Upsert)]
    [Display(Name = "Find by", Description = "Key: the record whose key property is the item's. Lineage: the record this item's source record was saved as before, so a rerun updates rather than makes another.")]
    public ImportMatch Match { get; set; } = ImportMatch.Key;

    [Picks(SettingPicks.Property, Of = nameof(Model)), ShownWhen(nameof(Match), ImportMatch.Key)]
    [Display(Name = "Key", Description = "The property that finds the record, such as Number: the record whose Number is the item's.")]
    public string? Key { get; set; }

    [Display(Name = "From", Description = "The value holding the record's values, such as body for a web hook's; empty for the item's own values. Names match the model's properties, ignoring case.")]
    public string? From { get; set; }

    [Display(Name = "Into", Description = "The value the saved record goes in, with its Id.")]
    public string Into { get; set; } = "record";
}

/// <summary>
/// Load: saves the item's values as a record of a Project Database model, creating it, or
/// changing the one its key or its lineage finds. Every save is recorded in lineage: where the
/// item's source record went, so a later run (Find by Lineage) updates that record. The saved record (with its Id) goes in a value, and the item
/// points to it from then on. The write starts the environment's Record changed workflows. An
/// Execute step writes nothing: a created record gets a made-up Id.
/// </summary>
[NodeType("Import", Key = "Import", Category = "Load", Kind = NodeKind.Core,
    Description = "Saves the item as a record: creates it, or updates the one its key or lineage finds.")]
public sealed class ImportNode(GearsModels models) : Node<ImportSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        // Where this item's source record was saved before, for Find by Lineage.
        IReadOnlyList<SourceRef> previous = Settings.Mode != ImportMode.Create && Settings.Match == ImportMatch.Lineage
            ? await context.PreviousImportsAsync() : [];
        return Run(context, previous);
    }

    private NodeResult Run(NodeContext context, IReadOnlyList<SourceRef> previous)
    {
        if (models.Find(Settings.Model ?? string.Empty) is not { } model)
            return Failure($"There's no model {Settings.Model} in this build.");
        if (model.IsShape)
            return Failure($"{model.Name} is a shape: it isn't stored. Pick a Project Database model.");

        JsonObject values;
        if (string.IsNullOrWhiteSpace(Settings.From))
            values = context.State.Values;
        else if (ValuePaths.Get(context.State.Values, Settings.From) is JsonObject found)
            values = found;
        else
            return Failure($"The item has no values in {Settings.From.Trim()} to save.");

        try
        {
            IRecord? existing = null;
            if (Settings.Mode != ImportMode.Create && Settings.Match == ImportMatch.Lineage)
            {
                if (context.Source is null)
                {
                    if (Settings.Mode == ImportMode.Update)
                        return Failure($"The item has no source record, so lineage can't find the {model.Name} it was saved as.");
                }
                else
                {
                    var saves = previous.Where(p => string.Equals(p.Type, model.Name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Id)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (saves.Count > 1)
                        return Failure($"{context.Source.Type} {context.Source.Id} was saved as {saves.Count} {model.Name} records before: lineage should find one.");
                    if (saves.Count == 1)
                    {
                        try
                        {
                            existing = models.Fetch(model, new Key(saves[0]));
                        }
                        catch (InvalidOperationException) when (models.DryRun)
                        {
                            ValuePaths.Set(context.State.Values, IntoName, values.DeepClone());
                            return Success($"Not saved: an Execute step doesn't read the Project Database. A run updates the {model.Name} {saves[0]}.");
                        }
                    }
                    if (existing is null && Settings.Mode == ImportMode.Update)
                        return Failure(saves.Count == 1
                            ? $"{context.Source.Type} {context.Source.Id} was saved as {model.Name} {saves[0]}, which is gone."
                            : $"{context.Source.Type} {context.Source.Id} hasn't been saved as a {model.Name} before.");
                }
            }
            else if (Settings.Mode != ImportMode.Create)
            {
                if (string.IsNullOrWhiteSpace(Settings.Key) || model.Property(Settings.Key) is not { } key)
                    return Failure(string.IsNullOrWhiteSpace(Settings.Key) ? $"{Settings.Mode} needs a key: the property that finds the record."
                        : $"{model.Name} has no property {Settings.Key}.");
                var value = values.FirstOrDefault(p => string.Equals(p.Key, key.Name, StringComparison.OrdinalIgnoreCase)).Value;
                if (value is null)
                    return Failure($"The item has no {key.Name} to find the {model.Name} by.");
                IReadOnlyList<IRecord> matches;
                try
                {
                    matches = models.FindBy(model, key.Name, value);
                }
                catch (InvalidOperationException) when (models.DryRun)
                {
                    // An Execute step has no Project Database to look in.
                    ValuePaths.Set(context.State.Values, IntoName, values.DeepClone());
                    return Success($"Not saved: an Execute step doesn't read the Project Database. A run {(Settings.Mode == ImportMode.Update ? "updates" : "updates or creates")} the {model.Name} whose {key.Name} is {Shown(value)}.");
                }
                if (matches.Count > 1)
                    return Failure($"{matches.Count} {model.Name} records have {key.Name} {Shown(value)}: the key should find one.");
                existing = matches.FirstOrDefault();
                if (existing is null && Settings.Mode == ImportMode.Update)
                    return Failure($"No {model.Name} has {key.Name} {Shown(value)}.");
            }

            IRecord saved;
            bool created;
            if (existing is null)
            {
                saved = models.Insert(model, [(IRecord)models.New(model, values)])[0];
                created = true;
            }
            else
            {
                GearsModels.Set(model, existing, values);
                saved = models.Update(model, [existing])[0];
                created = false;
            }

            ValuePaths.Set(context.State.Values, IntoName, GearsModels.ToJson(model, saved));
            var target = new SourceRef(model.Name, saved.Id.ToString());
            // Lineage: where the item's source record went (none for a dry run's made-up record).
            if (!models.DryRun)
                context.RecordImport(target);
            context.HandOff(target);
            return Success(models.DryRun
                ? $"Not saved: an Execute step writes nothing. A run {(created ? "creates" : "updates")} this {model.Name}."
                : $"{(created ? "Created" : "Updated")} {model.Name} {saved.Id}.");
        }
        catch (JsonException e)
        {
            return Failure(e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Failure($"The {model.Name} couldn't be saved: {e.GetBaseException().Message}");
        }
    }

    private string IntoName => string.IsNullOrWhiteSpace(Settings.Into) ? "record" : Settings.Into.Trim();

    private static string Shown(JsonNode value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
}
