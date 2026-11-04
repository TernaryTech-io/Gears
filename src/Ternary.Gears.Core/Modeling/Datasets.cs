using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ternary.Data;

namespace Ternary.Gears.Modeling;

/// <summary>A dataset's options as <c>.gears/datasets.json</c> keeps them (the class is in the spec).</summary>
/// <param name="Name">The dataset's class.</param>
/// <param name="Multiple">Multi-select.</param>
/// <param name="AllowNew">App users can add values.</param>
/// <param name="PromoteValues">Promoting copies its values.</param>
/// <param name="Values">Its values, in order.</param>
/// <param name="Sort">How its values are kept in order.</param>
public sealed record DatasetOptions(string Name, bool Multiple, bool AllowNew, bool PromoteValues, IReadOnlyList<DatasetEntry>? Values = null,
    DatasetSort Sort = DatasetSort.None);

/// <summary>A dataset's value as the options file keeps it: the data value as text, and the display value.</summary>
/// <remarks>Files from before display values hold plain text values; each reads as its own display value.</remarks>
[JsonConverter(typeof(DatasetEntryConverter))]
public sealed record DatasetEntry(string Value, string Display);

/// <summary>Reads a <see cref="DatasetEntry"/> from an object, or from plain text (older files).</summary>
public sealed class DatasetEntryConverter : JsonConverter<DatasetEntry>
{
    public override DatasetEntry Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString() ?? string.Empty;
            return new DatasetEntry(text, text);
        }
        using var document = JsonDocument.ParseValue(ref reader);
        string Text(string name) => document.RootElement.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value is
            { ValueKind: JsonValueKind.String } value ? value.GetString() ?? string.Empty : string.Empty;
        var data = Text("value");
        var display = Text("display");
        return new DatasetEntry(data, display.Length == 0 ? data : display);
    }

    public override void Write(Utf8JsonWriter writer, DatasetEntry value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("value", value.Value);
        writer.WriteString("display", value.Display);
        writer.WriteEndObject();
    }
}

/// <summary>
/// What to write to a dataset's table, as <c>gears-db datasets</c> applies it: the values in order
/// (added, or updated to their place and display value), renamed values (the records using them
/// follow), and removed values (deleted, or retired while records use them). Other values, such as
/// ones app users added, stay.
/// </summary>
/// <param name="Name">The dataset's class.</param>
/// <param name="Values">The values in order.</param>
/// <param name="Renames">Data values to rename first, from the old text to the new.</param>
/// <param name="Removed">Data values to delete (or retire).</param>
public sealed record DatasetSync(string Name, IReadOnlyList<DatasetEntry> Values, IReadOnlyList<DatasetRename> Renames, IReadOnlyList<string> Removed);

/// <summary>A value renamed: <paramref name="From"/> becomes <paramref name="To"/>.</summary>
public sealed record DatasetRename(string From, string To);

/// <summary>
/// Datasets in a model document. In the spec a dataset is an ordinary record class (<c>Order</c>,
/// <c>Value</c>, <c>DisplayValue</c>, <c>Retired</c>); what makes it one is its entry in
/// <c>.gears/datasets.json</c>. Reading moves those records out of the models (<see cref="Split"/>);
/// saving puts them back (<see cref="Expand"/>), so the diff, the merge and migrations treat them
/// like any model.
/// </summary>
public static class Datasets
{
    /// <summary>The options file, beside the spec.</summary>
    public const string Path = ".gears/datasets.json";

    /// <summary>The dataset class's properties: the data value, the display value, the order, and whether a value was removed while in use.</summary>
    public const string ValueProperty = "Value", DisplayProperty = "DisplayValue", OrderProperty = "Order", RetiredProperty = "Retired";

    /// <summary>The types a dataset's value can have.</summary>
    public static readonly IReadOnlySet<PropertyType> ValueTypes = new HashSet<PropertyType>
    {
        PropertyType.String, PropertyType.Int, PropertyType.Long, PropertyType.Double, PropertyType.Decimal
    };

    /// <summary>A text value's (and a display value's) longest length.</summary>
    public const int TextLength = 255;

    /// <summary>Moves the models <paramref name="options"/> names out of <paramref name="document"/>'s models, into its datasets.</summary>
    public static ModelDocument Split(ModelDocument document, IReadOnlyList<DatasetOptions> options)
    {
        foreach (var option in options)
        {
            var record = document.Models.FirstOrDefault(m => m.Name == option.Name);
            if (record is null)
                continue;
            document.Models.Remove(record);
            document.Datasets.Add(new DatasetModel
            {
                Name = record.Name,
                OriginalName = record.Name,
                Description = record.Description,
                ValueType = record.Properties.FirstOrDefault(p => p.Name == ValueProperty)?.Type ?? PropertyType.String,
                Multiple = option.Multiple,
                AllowNew = option.AllowNew,
                PromoteValues = option.PromoteValues,
                Sort = option.Sort,
                Values = [.. (option.Values ?? []).Select(v => new DatasetValue { Value = v.Value, Display = v.Display, OriginalValue = v.Value })]
            });
        }
        document.Datasets.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return document;
    }

    /// <summary>
    /// The document as the spec has it: the models, with their relations to datasets shaped by
    /// each dataset (a has one, or a one-sided many-to-many), then each dataset as a record.
    /// </summary>
    public static ModelDocument Expand(ModelDocument document)
    {
        var datasets = document.Datasets.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var expanded = new ModelDocument { BaseCommit = document.BaseCommit, Interface = document.Interface };
        foreach (var model in document.Models)
        {
            foreach (var relation in model.Relations)
                if (datasets.TryGetValue(relation.Target, out var dataset))
                    Shape(relation, dataset);
            expanded.Models.Add(model);
        }
        foreach (var dataset in document.Datasets)
            expanded.Models.Add(Record(dataset));
        return expanded;
    }

    /// <summary>The options file's entries for <paramref name="document"/>'s datasets, their values in order.</summary>
    public static List<DatasetOptions> Options(ModelDocument document)
        => [.. document.Datasets.OrderBy(d => d.Name, StringComparer.Ordinal)
            .Select(d => new DatasetOptions(d.Name, d.Multiple, d.AllowNew, d.PromoteValues, Entries(d), d.Sort))];

    /// <summary>A dataset's values as entries: normalized, display values filled in, and in order (sorted, when the dataset sorts).</summary>
    public static List<DatasetEntry> Entries(DatasetModel dataset)
        => Sorted(dataset.ValueType, dataset.Sort, dataset.Values.Select(v => Entry(dataset.ValueType, v)));

    /// <summary>Entries in a sort's order (the given order for <see cref="DatasetSort.None"/>).</summary>
    public static List<DatasetEntry> Sorted(PropertyType type, DatasetSort sort, IEnumerable<DatasetEntry> entries) => sort switch
    {
        DatasetSort.ValueAscending => [.. entries.OrderBy(e => e.Value, ValueComparer(type))],
        DatasetSort.ValueDescending => [.. entries.OrderByDescending(e => e.Value, ValueComparer(type))],
        DatasetSort.DisplayAscending => [.. entries.OrderBy(e => e.Display, StringComparer.InvariantCultureIgnoreCase)],
        DatasetSort.DisplayDescending => [.. entries.OrderByDescending(e => e.Display, StringComparer.InvariantCultureIgnoreCase)],
        _ => [.. entries]
    };

    private static IComparer<string> ValueComparer(PropertyType type) => type == PropertyType.String
        ? StringComparer.InvariantCultureIgnoreCase
        : Comparer<string>.Create((a, b) => Number(a).CompareTo(Number(b)));

    private static decimal Number(string text) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static DatasetEntry Entry(PropertyType type, DatasetValue value)
    {
        var data = Normalize(type, value.Value);
        var display = value.Display?.Trim();
        return new DatasetEntry(data, string.IsNullOrEmpty(display) ? data : display);
    }

    /// <summary>Whether two sets of options say the same (their values compared by content).</summary>
    public static bool Same(IReadOnlyList<DatasetOptions> a, IReadOnlyList<DatasetOptions> b)
        => JsonSerializer.Serialize(a.Select(o => o with { Values = o.Values ?? [] })) == JsonSerializer.Serialize(b.Select(o => o with { Values = o.Values ?? [] }));

    /// <summary>
    /// What a save writes to the datasets' tables: each dataset's values in order, the data values
    /// it renamed (by <see cref="DatasetValue.OriginalValue"/>), and the ones it removed since
    /// <paramref name="before"/>. Datasets whose values (order and display values included) didn't
    /// change are left out.
    /// </summary>
    public static List<DatasetSync> Sync(IReadOnlyList<DatasetOptions> before, ModelDocument after)
    {
        List<DatasetSync> syncs = [];
        foreach (var dataset in after.Datasets)
        {
            var old = before.FirstOrDefault(o => o.Name == (dataset.OriginalName ?? dataset.Name))?.Values ?? [];
            var values = Entries(dataset);
            var renames = dataset.Values
                .Where(v => v.OriginalValue is not null && Normalize(dataset.ValueType, v.OriginalValue) != Normalize(dataset.ValueType, v.Value))
                .Select(v => new DatasetRename(Normalize(dataset.ValueType, v.OriginalValue!), Normalize(dataset.ValueType, v.Value))).ToList();
            var kept = dataset.Values.Select(v => v.OriginalValue).OfType<string>().Select(v => Normalize(dataset.ValueType, v)).ToHashSet();
            var removed = old.Select(e => e.Value).Where(v => !kept.Contains(v) && !values.Any(e => e.Value == v)).ToList();
            if (renames.Count > 0 || removed.Count > 0 || !old.SequenceEqual(values))
                syncs.Add(new DatasetSync(dataset.Name, values, renames, removed));
        }
        return syncs;
    }

    /// <summary>
    /// What promoting writes to the target's datasets: for each dataset with Promote values, its
    /// values at the promoted commit, and the ones removed since the target's commit.
    /// </summary>
    public static List<DatasetSync> Promote(IReadOnlyList<DatasetOptions> target, IReadOnlyList<DatasetOptions> promoted)
        => [.. from dataset in promoted
               where dataset.PromoteValues
               let values = dataset.Values ?? []
               let old = target.FirstOrDefault(o => o.Name == dataset.Name)?.Values ?? []
               select new DatasetSync(dataset.Name, values, [], [.. old.Select(e => e.Value).Where(v => !values.Any(e => e.Value == v))])];

    /// <summary>A data value as the options file keeps it: trimmed text, numbers in invariant form.</summary>
    public static string Normalize(PropertyType type, string value)
    {
        var text = value.Trim();
        return type != PropertyType.String && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number.ToString("G29", CultureInfo.InvariantCulture)
            : text;
    }

    /// <summary>What changed in the datasets' options and values (the classes are compared as models).</summary>
    public static IEnumerable<ModelChange> CompareOptions(IReadOnlyList<DatasetOptions> before, ModelDocument after)
    {
        foreach (var dataset in after.Datasets)
        {
            var old = before.FirstOrDefault(o => o.Name == (dataset.OriginalName ?? dataset.Name));
            if (dataset.OriginalName is null || old is null)
                continue;
            if (old.Multiple != dataset.Multiple)
                yield return new(ChangeRisk.Risky, dataset.Name, dataset.Multiple
                    ? "Now multi-select: properties using it hold several values. Their current values aren't carried over."
                    : "Now select one: properties using it hold one value. Their current values aren't carried over.");
            if (old.AllowNew != dataset.AllowNew)
                yield return new(ChangeRisk.Safe, dataset.Name, dataset.AllowNew ? "App users can add new values." : "App users can only pick existing values.");
            if (old.PromoteValues != dataset.PromoteValues)
                yield return new(ChangeRisk.Safe, dataset.Name, dataset.PromoteValues ? "Promoting copies its values." : "Promoting leaves each environment's values alone.");
            if (old.Sort != dataset.Sort)
                yield return new(ChangeRisk.Safe, dataset.Name, $"Now {Describe(dataset.Sort)}; its values are reordered and its index replaced.");
        }
        foreach (var sync in Sync(before, after))
        {
            var dataset = after.Datasets.First(d => d.Name == sync.Name);
            var added = dataset.Values.Count(v => v.OriginalValue is null);
            List<string> parts = [];
            if (added > 0)
                parts.Add($"{added} value{(added == 1 ? "" : "s")} added");
            if (sync.Renames.Count > 0)
                parts.Add($"renamed {string.Join(", ", sync.Renames.Select(r => $"{r.From} to {r.To}"))}");
            if (parts.Count == 0 && sync.Removed.Count == 0)
                parts.Add("values reordered or relabeled");
            if (parts.Count > 0)
            {
                var text = string.Join("; ", parts);
                yield return new(ChangeRisk.Safe, dataset.Name, $"{char.ToUpperInvariant(text[0])}{text[1..]}. Written to the Development database when it's saved.");
            }
            if (sync.Removed.Count > 0)
                yield return new(ChangeRisk.Risky, dataset.Name, $"Removed {string.Join(", ", sync.Removed)}. Deleted from the database; a value records still use is kept, retired, until they're changed.");
        }
    }

    private static string Describe(DatasetSort sort) => sort switch
    {
        DatasetSort.ValueAscending => "sorted by data value, ascending",
        DatasetSort.ValueDescending => "sorted by data value, descending",
        DatasetSort.DisplayAscending => "sorted by display value, ascending",
        DatasetSort.DisplayDescending => "sorted by display value, descending",
        _ => "in the order set"
    };

    /// <summary>A relation to a dataset: one value (a has one), or several (a many-to-many the dataset doesn't list).</summary>
    public static void Shape(RelationModel relation, DatasetModel dataset)
    {
        relation.Kind = dataset.Multiple ? RelationKind.HasMany : RelationKind.HasOne;
        relation.InverseProperty = null;
        relation.InverseRelation = dataset.Multiple ? InverseKind.ToMany : InverseKind.SingleSided;
        relation.StoreAsCollection = false;
    }

    /// <summary>
    /// A dataset as a record: <c>Order</c>; <c>Value</c> and <c>DisplayValue</c>, each required and
    /// unique, the one the dataset sorts by indexed in its direction; and <c>Retired</c>.
    /// </summary>
    public static RecordModel Record(DatasetModel dataset)
    {
        string? Original(string name) => dataset.OriginalName is null ? null : name;
        return new RecordModel
        {
            Name = dataset.Name,
            OriginalName = dataset.OriginalName,
            Description = dataset.Description,
            Properties =
            [
                new PropertyModel { Name = OrderProperty, OriginalName = Original(OrderProperty), Type = PropertyType.Int, Position = 0, Description = "Where the value is listed, lowest first." },
                new PropertyModel
                {
                    Name = ValueProperty, OriginalName = Original(ValueProperty), Type = dataset.ValueType, Position = 1, Description = "The data value: what's stored and compared.",
                    Required = true, MaxLength = dataset.ValueType == PropertyType.String ? TextLength : null, Indexed = true, Unique = true,
                    IndexDescending = dataset.Sort == DatasetSort.ValueDescending
                },
                new PropertyModel
                {
                    Name = DisplayProperty, OriginalName = Original(DisplayProperty), Type = PropertyType.String, Position = 2, Description = "What people see.",
                    Required = true, MaxLength = TextLength, Indexed = true, Unique = true, IndexDescending = dataset.Sort == DatasetSort.DisplayDescending
                },
                new PropertyModel
                {
                    Name = RetiredProperty, OriginalName = Original(RetiredProperty), Type = PropertyType.Bool, Position = 3, Default = "false",
                    Description = "Removed from the dataset while records still used it: not offered, and kept until they're changed."
                }
            ]
        };
    }

    /// <summary>What's wrong with the datasets and the relations to them; the models' own checks are <see cref="ModelMapper.Validate"/>'s.</summary>
    public static void Validate(ModelDocument document, DataSourceProvider provider, HashSet<string> modelNames, List<ModelIssue> issues)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var d = 0; d < document.Datasets.Count; d++)
        {
            var dataset = document.Datasets[d];
            var path = $"datasets[{d}]";
            if (string.IsNullOrEmpty(dataset.Name) || !char.IsAsciiLetter(dataset.Name[0]) || !dataset.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                issues.Add(new($"{path}.name", "A dataset name must be a C# identifier: a letter first, then letters, digits or _."));
            else if (modelNames.Contains(dataset.Name))
                issues.Add(new($"{path}.name", $"There's a model named {dataset.Name}; a dataset needs a name of its own."));
            else if (!names.Add(dataset.Name))
                issues.Add(new($"{path}.name", $"There's already a dataset named {dataset.Name}."));
            if (!ValueTypes.Contains(dataset.ValueType))
                issues.Add(new($"{path}.valueType", "A dataset's values are text or a number (int, long, double or decimal)."));
            if (dataset.Multiple && !provider.SupportsNavigations())
                issues.Add(new($"{path}.multiple", $"{provider} can't store multi-select datasets yet: they need a join table."));
            if (!provider.SupportsReferences())
                issues.Add(new($"{path}.name", $"{provider} can't store relations between records, which datasets are."));
            var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var displays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var v = 0; v < dataset.Values.Count; v++)
            {
                var text = dataset.Values[v].Value.Trim();
                var display = dataset.Values[v].Display?.Trim() is { Length: > 0 } shown ? shown : Normalize(dataset.ValueType, text);
                var valuePath = $"{path}.values[{v}]";
                if (text.Length == 0)
                    issues.Add(new($"{valuePath}.value", "A data value can't be empty."));
                else if (dataset.ValueType == PropertyType.String && text.Length > TextLength)
                    issues.Add(new($"{valuePath}.value", $"A data value is at most {TextLength} characters."));
                else if (dataset.ValueType != PropertyType.String && !IsNumber(dataset.ValueType, text))
                    issues.Add(new($"{valuePath}.value", $"{text} isn't {(dataset.ValueType is PropertyType.Int or PropertyType.Long ? "a whole number" : "a number")}."));
                else if (!values.Add(Normalize(dataset.ValueType, text)))
                    issues.Add(new($"{valuePath}.value", $"{text} is listed twice."));
                if (display.Length > TextLength)
                    issues.Add(new($"{valuePath}.display", $"A display value is at most {TextLength} characters."));
                else if (text.Length > 0 && !displays.Add(display))
                    issues.Add(new($"{valuePath}.display", $"{display} is shown twice: display values are unique too."));
            }
        }
    }

    private static bool IsNumber(PropertyType type, string text) => type switch
    {
        PropertyType.Int => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        PropertyType.Long => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        _ => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
    };
}
