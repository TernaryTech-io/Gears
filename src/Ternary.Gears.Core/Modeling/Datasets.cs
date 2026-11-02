using Ternary.Data;

namespace Ternary.Gears.Modeling;

/// <summary>A dataset's options as <c>.gears/datasets.json</c> keeps them (the class is in the spec).</summary>
/// <param name="Name">The dataset's class.</param>
/// <param name="Multiple">Multi-select.</param>
/// <param name="AllowNew">App users can add values.</param>
/// <param name="PromoteValues">Promoting copies its values.</param>
public sealed record DatasetOptions(string Name, bool Multiple, bool AllowNew, bool PromoteValues);

/// <summary>
/// Datasets in a model document. In the spec a dataset is an ordinary record class (<c>Order</c>,
/// <c>Value</c>); what makes it one is its entry in <c>.gears/datasets.json</c>. Reading moves those
/// records out of the models (<see cref="Split"/>); saving puts them back (<see cref="Expand"/>), so
/// the diff, the merge and migrations treat them like any model.
/// </summary>
public static class Datasets
{
    /// <summary>The options file, beside the spec.</summary>
    public const string Path = ".gears/datasets.json";

    /// <summary>The value's property, and the order's.</summary>
    public const string ValueProperty = "Value", OrderProperty = "Order";

    /// <summary>The types a dataset's value can have.</summary>
    public static readonly IReadOnlySet<PropertyType> ValueTypes = new HashSet<PropertyType>
    {
        PropertyType.String, PropertyType.Int, PropertyType.Long, PropertyType.Double, PropertyType.Decimal
    };

    /// <summary>A new text value's longest length.</summary>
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
                PromoteValues = option.PromoteValues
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

    /// <summary>The options file's entries for <paramref name="document"/>'s datasets.</summary>
    public static List<DatasetOptions> Options(ModelDocument document)
        => [.. document.Datasets.OrderBy(d => d.Name, StringComparer.Ordinal).Select(d => new DatasetOptions(d.Name, d.Multiple, d.AllowNew, d.PromoteValues))];

    /// <summary>What changed in the datasets' options (the classes are compared as models).</summary>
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
        }
    }

    /// <summary>A relation to a dataset: one value (a has one), or several (a many-to-many the dataset doesn't list).</summary>
    public static void Shape(RelationModel relation, DatasetModel dataset)
    {
        relation.Kind = dataset.Multiple ? RelationKind.HasMany : RelationKind.HasOne;
        relation.InverseProperty = null;
        relation.InverseRelation = dataset.Multiple ? InverseKind.ToMany : InverseKind.SingleSided;
        relation.StoreAsCollection = false;
    }

    /// <summary>A dataset as a record: <c>Order</c>, then <c>Value</c> (required and unique).</summary>
    public static RecordModel Record(DatasetModel dataset)
    {
        var existing = dataset.OriginalName is not null;
        return new RecordModel
        {
            Name = dataset.Name,
            OriginalName = dataset.OriginalName,
            Description = dataset.Description,
            Properties =
            [
                new PropertyModel { Name = OrderProperty, OriginalName = existing ? OrderProperty : null, Type = PropertyType.Int, Position = 0, Description = "Where the value is listed, lowest first." },
                new PropertyModel
                {
                    Name = ValueProperty, OriginalName = existing ? ValueProperty : null, Type = dataset.ValueType, Position = 1,
                    Required = true, MaxLength = dataset.ValueType == PropertyType.String ? TextLength : null, Indexed = true, Unique = true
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
        }
    }
}
