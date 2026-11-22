using System.Text.Json;
using Ternary.Data;

namespace Ternary.Gears.Modeling.Import;

/// <summary>What Check again found: the models as the live schema has them now, and how they changed.</summary>
/// <param name="Models">The models, updated: the schema's parts from the database, the Builder's own (names, labels, descriptions, forms, Converters) kept.</param>
/// <param name="Changes">The differences, the way a model save shows them: added, changed, removed.</param>
/// <param name="Warnings">What the read left out, as when the tables were first read.</param>
public sealed record SchemaCheckResult(IReadOnlyList<RecordModel> Models, IReadOnlyList<ModelChange> Changes, IReadOnlyList<string> Warnings);

public static partial class DatabaseSchemaReader
{
    /// <summary>
    /// Check again (Database Data Sources, step 4): reads the live schema and compares a data
    /// source's models with it, by their tables' and columns' names. The external schema is the
    /// truth, so each property's type, nullability, length, precision, key and indexes follow the
    /// database; what the Builder set (its name, label, description, form and Converters) is kept.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>A new column is a new property; a new single-column foreign key, a new relation.</item>
    /// <item>A table, column or foreign key no longer there keeps its model, property or relation,
    /// marked <c>Missing</c>: nothing that uses it is lost unseen, and it isn't read until it's back
    /// (which clears the mark) or the Builder removes it.</item>
    /// <item>Something already marked missing and still gone is a warning, not a change.</item>
    /// </list>
    /// The changes are what accepting does. Nothing is saved: the Builder accepts the result into
    /// the Models draft.
    /// </remarks>
    /// <exception cref="GearsException">The database couldn't be reached or read.</exception>
    public static SchemaCheckResult Check(DataSourceProvider provider, string connectionString, IReadOnlyList<RecordModel> models)
    {
        if (ExternalDataSources.IsDocumentDatabase(provider))
            return DocumentSchemaReader.Check(provider, connectionString, models);
        var (database, mappings) = Read(provider, connectionString, null);
        List<ModelChange> changes = [];
        List<string> warnings = [];
        var result = models.Select(Copy).ToList();
        var existing = result.Where(m => m.StoredName is not null).Select(m => new SchemaModel(m.Schema, m.StoredName!, m.Name)).ToList();

        foreach (var model in result)
        {
            var what = model.View ? "view" : "table";
            if (model.StoredName is not { } stored || database.Tables.FirstOrDefault(t => Same(t, model.Schema, stored)) is not { } table)
            {
                var shown = Display(model.Schema, model.StoredName ?? model.Name);
                if (model.Missing)
                    warnings.Add($"{model.Name}: its {what} {shown} is still missing. Remove the model once nothing uses it.");
                else
                    changes.Add(new(ChangeRisk.Risky, model.Name,
                        $"Its {what} {shown} isn't in the database any more. The model is kept, marked missing, and isn't read; pages and the API that use it need a look, then remove it."));
                model.Missing = true;
                continue;
            }
            if (model.Missing)
            {
                model.Missing = false;
                changes.Add(new(ChangeRisk.Safe, model.Name, $"Its {what} {table.Name} is back."));
            }
            var read = Build(provider, database, mappings, [new(model.Schema, stored)], [], existing);
            var fresh = read.Models[0];
            // Its own foreign keys to itself point to it by its own name.
            foreach (var relation in fresh.Relations.Where(r => r.Target == fresh.Name))
                relation.Target = model.Name;
            warnings.AddRange(read.Warnings.Where(w => !w.Contains("hasn't been read")).Select(w => w.Replace(fresh.Name + ":", model.Name + ":")));
            Merge(model, fresh, table.Name, changes, warnings);
        }
        return new SchemaCheckResult(result, changes, warnings);
    }

    /// <summary>
    /// Merges <paramref name="fresh"/> (the schema as it is now) into <paramref name="model"/> by
    /// stored names, recording the changes; <paramref name="word"/> is what the store calls a
    /// column (a document's "field").
    /// </summary>
    internal static void Merge(RecordModel model, RecordModel fresh, string table, List<ModelChange> changes, List<string> warnings, string word = "column")
    {
        // Fresh property names are the reader's; the model's own name each column.
        Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var column in fresh.Properties)
        {
            var mine = model.Properties.FirstOrDefault(p => string.Equals(p.StoredName, column.StoredName, StringComparison.OrdinalIgnoreCase));
            if (mine is null)
            {
                column.Name = Unique(column.Name, model);
                column.Position = model.Properties.Count + model.Relations.Count;
                model.Properties.Add(column);
                changes.Add(new(ChangeRisk.Safe, $"{model.Name}.{column.Name}", $"New {word} {column.StoredName} ({column.StoreType})."));
                names[column.StoredName!] = column.Name;
                continue;
            }
            names[column.StoredName!] = mine.Name;
            if (mine.Missing)
            {
                mine.Missing = false;
                changes.Add(new(ChangeRisk.Safe, $"{model.Name}.{mine.Name}", $"The {word} {column.StoredName} is back."));
            }
            var differences = Differences(mine, column).ToList();
            if (differences.Count == 0)
                continue;
            var risky = mine.Type != column.Type || mine.Array != column.Array || (mine.Nullable && !column.Nullable) || (column.MaxLength ?? int.MaxValue) < (mine.MaxLength ?? int.MaxValue);
            (mine.Type, mine.Array, mine.Nullable, mine.MaxLength, mine.Precision, mine.Scale) = (column.Type, column.Array, column.Nullable, column.MaxLength, column.Precision, column.Scale);
            (mine.Key, mine.Generated, mine.StoreType) = (column.Key, column.Generated, column.StoreType);
            (mine.Indexed, mine.Unique, mine.IndexDescending) = (column.Indexed, column.Unique, column.IndexDescending);
            mine.Required |= column.Required;
            changes.Add(new(risky ? ChangeRisk.Risky : ChangeRisk.Safe, $"{model.Name}.{mine.Name}", $"The {word} {column.StoredName} changed: {string.Join("; ", differences)}."));
        }
        foreach (var gone in model.Properties.Where(p => !fresh.Properties.Any(c => string.Equals(c.StoredName, p.StoredName, StringComparison.OrdinalIgnoreCase))))
        {
            if (gone.Missing)
                warnings.Add($"{model.Name}.{gone.Name}: the {word} {gone.StoredName ?? gone.Name} is still missing. Remove the property once nothing uses it.");
            else
                changes.Add(new(ChangeRisk.Risky, $"{model.Name}.{gone.Name}",
                    $"The {word} {gone.StoredName ?? gone.Name} isn't in {table} any more. The property is kept, marked missing, and isn't read or written; pages and forms that use it need a look, then remove it."));
            gone.Missing = true;
        }

        // Relations, by the column their foreign key holds.
        var freshByColumn = fresh.Relations.Where(r => r.ForeignKey is not null)
            .Select(r => (Relation: r, Column: fresh.Properties.FirstOrDefault(p => p.Name == r.ForeignKey)?.StoredName))
            .Where(r => r.Column is not null).ToList();
        foreach (var relation in model.Relations.Where(r => r.ForeignKey is not null).ToList())
        {
            var column = model.Properties.FirstOrDefault(p => p.Name == relation.ForeignKey)?.StoredName;
            var holder = model.Properties.FirstOrDefault(p => p.Name == relation.ForeignKey);
            if (holder is { Missing: false } && freshByColumn.Any(f => string.Equals(f.Column, column, StringComparison.OrdinalIgnoreCase)))
            {
                if (relation.Missing)
                {
                    relation.Missing = false;
                    changes.Add(new(ChangeRisk.Safe, $"{model.Name}.{relation.Name}", $"The foreign key on {column} is back."));
                }
                continue;
            }
            if (relation.Missing)
                warnings.Add($"{model.Name}.{relation.Name}: its foreign key is still missing. Remove the relation once nothing uses it.");
            else
                changes.Add(new(ChangeRisk.Risky, $"{model.Name}.{relation.Name}",
                    (holder is null or { Missing: true } ? $"Its key's column isn't in {table} any more." : $"The foreign key on {column} isn't there any more.")
                    + " The relation is kept, marked missing, and isn't read; pages that use it need a look, then remove it."));
            relation.Missing = true;
        }
        foreach (var (relation, column) in freshByColumn)
        {
            var key = names[column!];
            if (model.Relations.Any(r => r.ForeignKey == key))
                continue;
            relation.ForeignKey = key;
            relation.Name = Unique(relation.Name, model);
            relation.Position = model.Properties.Count + model.Relations.Count;
            model.Relations.Add(relation);
            changes.Add(new(ChangeRisk.Safe, $"{model.Name}.{relation.Name}", $"New foreign key on {column}, to {relation.Target}."));
        }
    }

    /// <summary>How a property differs from its column as the database has it now, in words.</summary>
    private static IEnumerable<string> Differences(PropertyModel mine, PropertyModel column)
    {
        if (mine.Type != column.Type)
            yield return $"{mine.Type} → {column.Type}";
        if (mine.Array != column.Array)
            yield return column.Array ? "now a list of values" : "no longer a list";
        if (!string.Equals(mine.StoreType, column.StoreType, StringComparison.OrdinalIgnoreCase) && mine.StoreType is not null)
            yield return $"{mine.StoreType} → {column.StoreType}";
        if (mine.Nullable != column.Nullable)
            yield return column.Nullable ? "now optional" : "now required (NOT NULL)";
        if (mine.MaxLength != column.MaxLength)
            yield return $"length {Shown(mine.MaxLength)} → {Shown(column.MaxLength)}";
        if (mine.Precision != column.Precision || mine.Scale != column.Scale)
            yield return $"precision {mine.Precision},{mine.Scale} → {column.Precision},{column.Scale}";
        if (mine.Key != column.Key)
            yield return column.Key is null ? "no longer in the key" : mine.Key is null ? "now in the key" : "its place in the key moved";
        if (mine.Key is not null && column.Key is not null && mine.Generated != column.Generated)
            yield return column.Generated == KeyGenerated.Database ? "its key is now made by the database" : "its key is no longer made by the database";
        if (mine.Unique != column.Unique)
            yield return column.Unique ? "now unique" : "no longer unique";
        else if (mine.Indexed != column.Indexed)
            yield return column.Indexed ? "now indexed" : "no longer indexed";
    }

    private static string Shown(int? length) => length?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";

    internal static string Unique(string name, RecordModel model)
    {
        var unique = name;
        for (var n = 2; model.Properties.Any(p => p.Name == unique) || model.Relations.Any(r => r.Name == unique); n++)
            unique = $"{name}{n}";
        return unique;
    }

    private static readonly JsonSerializerOptions CopyJson = new(JsonSerializerDefaults.Web);

    private static RecordModel Copy(RecordModel model) => JsonSerializer.Deserialize<RecordModel>(JsonSerializer.Serialize(model, CopyJson), CopyJson)!;
}
