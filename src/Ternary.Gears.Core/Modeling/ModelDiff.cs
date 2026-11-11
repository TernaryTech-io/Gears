using System.Text.Json.Serialization;

namespace Ternary.Gears.Modeling;

/// <summary>How much a change can affect existing data.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChangeRisk>))]
public enum ChangeRisk
{
    /// <summary>No existing data changes: something is added, renamed or relabeled.</summary>
    Safe,
    /// <summary>Existing data may change or fail to fit: a type change, a new required value, a narrower length.</summary>
    Risky,
    /// <summary>Existing data is deleted: a model, property or relation is removed.</summary>
    Destructive
}

/// <summary>One change between two model documents.</summary>
/// <param name="Risk">How much it can affect existing data.</param>
/// <param name="Target">What changed, e.g. "Product › Price".</param>
/// <param name="Description">What happens, in words.</param>
public sealed record ModelChange(ChangeRisk Risk, string Target, string Description);

/// <summary>Compares a saved document with the one it was read from, matching items by <c>OriginalName</c>.</summary>
public static class ModelDiff
{
    /// <summary>The changes from <paramref name="before"/> to <paramref name="after"/>, most severe first.</summary>
    public static List<ModelChange> Compare(ModelDocument before, ModelDocument after)
    {
        List<ModelChange> changes = [];
        var oldModels = before.Models.ToDictionary(m => m.Name);
        HashSet<string> matchedModels = [];

        // The record interface the base interface takes over (see ModelMapper.Merge): its own name,
        // or the only one there was, which is renamed. Models of any other move data sources.
        var interfaces = before.Models.Select(m => m.Interface).OfType<string>().Distinct().ToList();
        var kept = after.Interface is { } own && interfaces.Contains(own) ? own : interfaces.Count == 1 ? interfaces[0] : null;
        if (kept is not null && after.Interface is { } renamed && kept != renamed)
            changes.Add(new(ChangeRisk.Safe, renamed, $"Base interface renamed from {kept}."));

        foreach (var model in after.Models)
        {
            var target = model.Name;
            if (model.OriginalName is not { } original || !oldModels.TryGetValue(original, out var old))
            {
                changes.Add(new(ChangeRisk.Safe, target, "New model."));
                continue;
            }
            matchedModels.Add(original);
            if (original != model.Name)
                changes.Add(new(ChangeRisk.Safe, target, $"Renamed from {original}. The stored table keeps its name, so data is kept."));
            if (old.Interface is { } from && from != kept)
                changes.Add(new(ChangeRisk.Risky, target, $"Moved from {from} to {after.Interface}. Its data stays in the {from} data source's tables; move the data yourself if needed."));
            CompareProperties(target, old, model, changes);
            CompareRelations(target, old, model, changes);
        }

        foreach (var name in oldModels.Keys.Where(n => !matchedModels.Contains(n)))
            changes.Add(new(ChangeRisk.Destructive, name, "Model removed. Its table and all its rows are dropped."));

        return [.. changes.OrderByDescending(c => c.Risk)];
    }

    private static void CompareProperties(string model, RecordModel before, RecordModel after, List<ModelChange> changes)
    {
        var old = before.Properties.ToDictionary(p => p.Name);
        HashSet<string> matched = [];
        foreach (var property in after.Properties)
        {
            var target = $"{model} › {property.Name}";
            if (property.OriginalName is not { } name || !old.TryGetValue(name, out var previous))
            {
                changes.Add(property.Array
                    ? new(ChangeRisk.Safe, target, $"New {Describe(property)} property. Existing rows start with an empty list.")
                    : property.Nullable || !string.IsNullOrEmpty(property.Default)
                    ? new(ChangeRisk.Safe, target, $"New {Describe(property)} property.")
                    : new(ChangeRisk.Risky, target, $"New required {Describe(property)} property. Existing rows get an empty value ({EmptyValue(property)}); give it a default to choose another."));
                continue;
            }
            matched.Add(name);
            if (name != property.Name)
                changes.Add(new(ChangeRisk.Safe, target, $"Renamed from {name}. The stored column keeps its name, so data is kept."));
            if (previous.Array != property.Array)
                changes.Add(new(ChangeRisk.Risky, target, property.Array
                    ? "Becomes an array. Existing single values aren't carried over."
                    : "No longer an array. Existing lists aren't carried over."));
            else if (previous.Type != property.Type)
                changes.Add(new(ChangeRisk.Risky, target, $"Type changes from {previous.Type} to {property.Type}. Values that don't convert are lost or fail the update."));
            if (previous.TextFormat != TextFormat.Json && property.TextFormat == TextFormat.Json)
                changes.Add(new(ChangeRisk.Risky, target, "Becomes JSON. Where the database has a JSON column type, existing values must be valid JSON."));
            if (previous.Nullable && !property.Nullable)
                changes.Add(new(ChangeRisk.Risky, target, "No longer nullable. Empty values in existing rows fail the update unless it has a default."));
            if (property.MaxLength is { } max && (previous.MaxLength is null || max < previous.MaxLength))
                changes.Add(new(ChangeRisk.Risky, target, $"Max length becomes {max}. Longer existing values fail the update."));
            if (property.Precision is { } precision && (previous.Precision is null || precision < previous.Precision || (property.Scale ?? 0) < (previous.Scale ?? 0)))
                changes.Add(new(ChangeRisk.Risky, target, $"Precision becomes {precision},{property.Scale ?? 0}. Existing values may be rounded or fail to fit."));
            if (property.Unique && !previous.Unique)
                changes.Add(new(ChangeRisk.Risky, target, "Becomes unique. The update fails if existing rows have duplicates."));
            // Changes that don't touch existing data (the risky ones are reported above).
            var safeChange = previous.Required != property.Required
                || property.Nullable && !previous.Nullable
                || previous.Label != property.Label
                || previous.Default != property.Default
                || previous.Format != property.Format
                || previous.TextFormat != property.TextFormat && property.TextFormat != TextFormat.Json
                || previous.Description != property.Description
                || previous.File != property.File
                || previous.MinLength != property.MinLength
                || previous.Check != property.Check
                || previous.Pattern != property.Pattern
                || previous.PatternMessage != property.PatternMessage
                || previous.Minimum != property.Minimum
                || previous.Maximum != property.Maximum
                || previous.Indexed != property.Indexed
                || previous.IndexDescending != property.IndexDescending
                || previous.Unique && !property.Unique;
            if (safeChange)
                changes.Add(new(ChangeRisk.Safe, target, "Settings changed."));
        }
        foreach (var name in old.Keys.Where(n => !matched.Contains(n)))
            changes.Add(new(ChangeRisk.Destructive, $"{model} › {name}", "Property removed. Its column and values are dropped."));
    }

    private static void CompareRelations(string model, RecordModel before, RecordModel after, List<ModelChange> changes)
    {
        var old = before.Relations.ToDictionary(r => r.Name);
        HashSet<string> matched = [];
        foreach (var relation in after.Relations)
        {
            var target = $"{model} › {relation.Name}";
            if (relation.OriginalName is not { } name || !old.TryGetValue(name, out var previous))
            {
                changes.Add(new(ChangeRisk.Safe, target, $"New relation to {relation.Target}."));
                continue;
            }
            matched.Add(name);
            if (previous.Kind != relation.Kind || previous.Target != relation.Target)
                changes.Add(new(ChangeRisk.Risky, target, $"Relation changes to {relation.Kind} {relation.Target}. Existing links may be dropped."));
            else if (previous.StoreAsCollection != relation.StoreAsCollection)
                changes.Add(new(ChangeRisk.Risky, target, relation.StoreAsCollection
                    ? "Now stored inline with the record. Existing linked rows aren't moved."
                    : "Now stored as linked rows. Existing inline values aren't moved."));
            else if (name != relation.Name || previous.InverseProperty != relation.InverseProperty
                || ModelMapper.InverseOf(previous) != ModelMapper.InverseOf(relation))
                changes.Add(new(ChangeRisk.Safe, target, "Relation renamed or its inverse changed."));
        }
        foreach (var name in old.Keys.Where(n => !matched.Contains(n)))
            changes.Add(new(ChangeRisk.Destructive, $"{model} › {name}", "Relation removed. The links it stored are dropped."));
    }

    private static string Describe(PropertyModel property)
        => property.Array ? $"{property.Type.ToString().ToLowerInvariant()} array" : property.Type.ToString().ToLowerInvariant();

    private static string EmptyValue(PropertyModel property) => property.Type switch
    {
        PropertyType.String => "empty text",
        PropertyType.Bool => "false",
        PropertyType.DateTime or PropertyType.Date or PropertyType.Time => "the minimum date",
        PropertyType.Guid => "an all-zero id",
        _ => "0"
    };
}
