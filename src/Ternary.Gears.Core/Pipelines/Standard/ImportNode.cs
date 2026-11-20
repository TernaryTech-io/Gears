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

/// <summary>The Import node's settings.</summary>
public sealed class ImportSettings
{
    [Required, Picks(SettingPicks.Model)]
    [Display(Name = "Model", Description = "The Project Database model the record is saved in.")]
    public string? Model { get; set; }

    [Display(Name = "Action")]
    public ImportMode Mode { get; set; } = ImportMode.Create;

    [Picks(SettingPicks.Property, Of = nameof(Model)), ShownWhen(nameof(Mode), ImportMode.Update, ImportMode.Upsert)]
    [Display(Name = "Key", Description = "The property that finds the record, such as Number: the record whose Number is the item's.")]
    public string? Key { get; set; }

    [Display(Name = "From", Description = "The value holding the record's values, such as body for a web hook's; empty for the item's own values. Names match the model's properties, ignoring case.")]
    public string? From { get; set; }

    [Display(Name = "Into", Description = "The value the saved record goes in, with its Id.")]
    public string Into { get; set; } = "record";
}

/// <summary>
/// Load: saves the item's values as a record of a Project Database model, creating it, or
/// changing the one its key finds. The saved record (with its Id) goes in a value, and the item
/// points to it from then on. The write starts the environment's Record changed workflows. An
/// Execute step writes nothing: a created record gets a made-up Id.
/// </summary>
[NodeType("Import", Key = "Import", Category = "Load", Kind = NodeKind.Core,
    Description = "Saves the item as a record: creates it, or updates the one its key finds.")]
public sealed class ImportNode(GearsModels models) : Node<ImportSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Run(context));

    private NodeResult Run(NodeContext context)
    {
        if (models.Find(Settings.Model ?? string.Empty) is not { } model)
            return Failure($"There's no model {Settings.Model} in this build.");
        if (model.IsShape)
            return Failure($"{model.Name} is a shape: it isn't stored. Pick a Project Database model.");

        JsonObject values;
        if (string.IsNullOrWhiteSpace(Settings.From))
            values = context.State.Values;
        else if (Find(context.State.Values, Settings.From) is JsonObject found)
            values = found;
        else
            return Failure($"The item has no values in {Settings.From.Trim()} to save.");

        try
        {
            IRecord? existing = null;
            if (Settings.Mode != ImportMode.Create)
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
            context.HandOff(new SourceRef(model.Name, saved.Id.ToString()));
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

    /// <summary>A value by name (<c>body</c>, <c>order.customer</c>), ignoring case.</summary>
    private static JsonNode? Find(JsonObject values, string path)
    {
        JsonNode? at = values;
        foreach (var name in path.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            at = at is JsonObject o ? o.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;
        return at;
    }

    private static string Shown(JsonNode value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
}
