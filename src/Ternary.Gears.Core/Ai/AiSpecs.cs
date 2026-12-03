using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Ai;

/// <summary>
/// A model as the AI reads and writes it (AI-Studio-Plan step 2): the parts of a
/// <see cref="RecordModel"/> it builds with, a small, steady contract. Saving one keeps what it
/// doesn't name of the model that was there (a property's form settings, conversions, where it's
/// stored), so a change by chat never wipes what a builder set by hand.
/// </summary>
[Description("A model: a kind of record the project keeps, such as Customer or Job. Send the whole model: properties and relations left out are removed.")]
public sealed class AiModel
{
    [Description("Its name: a C# identifier in PascalCase, singular (Customer, WorkOrder).")]
    public string Name { get; set; } = "";

    [Description("What it's for, in a sentence.")]
    public string? Description { get; set; }

    [Description("Its values. An Id is added by Gears; don't list one.")]
    public List<AiProperty> Properties { get; set; } = [];

    [Description("Its links to other models, or to a dataset (a pick list).")]
    public List<AiRelation> Relations { get; set; } = [];
}

/// <summary>A property as the AI sends it.</summary>
public sealed class AiProperty
{
    [Description("Its name: a C# identifier in PascalCase (FirstName, DueDate).")]
    public string Name { get; set; } = "";

    [Description("Its type: String, Int, Long, Decimal, Double, Bool, DateTime, Date, Time or Guid.")]
    public PropertyType Type { get; set; } = PropertyType.String;

    [Description("Whether a record must have a value.")]
    public bool Required { get; set; }

    [Description("Whether it may be empty (null). Most optional values are nullable.")]
    public bool Nullable { get; set; }

    [Description("Whether it holds a list of values of its type.")]
    public bool Array { get; set; }

    [Description("For text: the most characters (100 for a name, 2000 for notes).")]
    public int? MaxLength { get; set; }

    [Description("For text: the fewest characters.")]
    public int? MinLength { get; set; }

    [Description("For text: Plain, Markdown, Code or Json.")]
    public TextFormat? TextFormat { get; set; }

    [Description("Whether it's a file (a document or picture kept in the project's storage).")]
    public bool File { get; set; }

    [Description("What a form shows as its label, when not its name split into words.")]
    public string? Label { get; set; }

    [Description("Help shown with it on forms.")]
    public string? Description { get; set; }

    [Description("A new record's value, as text (\"Open\", \"0\", \"true\").")]
    public string? Default { get; set; }

    [Description("For numbers and dates: the smallest value, as text.")]
    public string? Minimum { get; set; }

    [Description("For numbers and dates: the largest value, as text.")]
    public string? Maximum { get; set; }

    [Description("For Decimal: the digits in all (18 for money).")]
    public int? Precision { get; set; }

    [Description("For Decimal: the digits after the point (2 for money).")]
    public int? Scale { get; set; }

    [Description("Whether no two records may have the same value.")]
    public bool Unique { get; set; }

    [Description("Whether it's indexed, for values often searched or sorted by.")]
    public bool Indexed { get; set; }
}

/// <summary>A relation as the AI sends it.</summary>
public sealed class AiRelation
{
    [Description("Its name, as a property of this model (Customer, Tasks).")]
    public string Name { get; set; } = "";

    [Description("HasOne (this record points at one: a Job's Customer, or one value of a dataset) or HasMany (this record has a list: a Customer's Jobs).")]
    public RelationKind Kind { get; set; } = RelationKind.HasOne;

    [Description("The model (or dataset) it links to.")]
    public string Target { get; set; } = "";

    [Description("The relation on the target that is its other side (a Job's Customer and a Customer's Jobs), if there is one.")]
    public string? InverseProperty { get; set; }
}

/// <summary>A dataset (a pick list) as the AI sends it.</summary>
[Description("A dataset: a list of values a property picks from, such as a job's statuses or a ticket's priorities. A model uses it through a HasOne relation (one value) to it.")]
public sealed class AiDataset
{
    [Description("Its name: a C# identifier in PascalCase (JobStatus, Priority).")]
    public string Name { get; set; } = "";

    [Description("What it's for.")]
    public string? Description { get; set; }

    [Description("Its values' type: String, or a number type.")]
    public PropertyType ValueType { get; set; } = PropertyType.String;

    [Description("Whether a property using it holds several values (a multi-select) rather than one.")]
    public bool Multiple { get; set; }

    [Description("Whether app users can add a value from a form.")]
    public bool AllowNew { get; set; }

    [Description("Its values, in order.")]
    public List<AiDatasetValue> Values { get; set; } = [];
}

/// <summary>A dataset's value.</summary>
public sealed class AiDatasetValue
{
    [Description("The value kept (\"open\", or a number as text).")]
    public string Value { get; set; } = "";

    [Description("What people see (\"Open\"), when not the value.")]
    public string? Display { get; set; }
}

/// <summary>What a change did: kept or not, what it means, and what was wrong.</summary>
/// <param name="Saved">Whether the change is in the draft (it's committed when the turn ends).</param>
/// <param name="Summary">What it did, or why not.</param>
/// <param name="Issues">What's wrong, when it wasn't kept: fix these and send it again.</param>
/// <param name="Warnings">What to tell the builder (data a removal loses, say).</param>
public sealed record AiChangeResult([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool Saved, string Summary, IReadOnlyList<string> Issues, IReadOnlyList<string> Warnings)
{
    public static AiChangeResult Done(string summary, params string[] warnings) => new(true, summary, [], warnings);
    public static AiChangeResult Refused(string summary, IEnumerable<string> issues) => new(false, summary, [.. issues], []);
}

/// <summary>Maps between Gears' model documents and what the AI reads and writes.</summary>
public static class AiSpecs
{
    /// <summary>How the AI's JSON is read and written: camelCase, enums by name, no empty values written.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        // What the model reads back: apostrophes and the like as they are, not '.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Read-only once a tool takes it, which needs its resolver set.
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
    };

    /// <summary>A model as the AI reads it.</summary>
    public static AiModel Of(RecordModel model) => new()
    {
        Name = model.Name, Description = model.Description,
        Properties = [.. model.Properties.Select(p => new AiProperty
        {
            Name = p.Name, Type = p.Type, Required = p.Required, Nullable = p.Nullable, Array = p.Array, MaxLength = p.MaxLength, MinLength = p.MinLength,
            TextFormat = p.TextFormat, File = p.File, Label = p.Label, Description = p.Description, Default = p.Default, Minimum = p.Minimum, Maximum = p.Maximum,
            Precision = p.Precision, Scale = p.Scale, Unique = p.Unique, Indexed = p.Indexed
        })],
        Relations = [.. model.Relations.Select(r => new AiRelation { Name = r.Name, Kind = r.Kind, Target = r.Target, InverseProperty = r.InverseProperty })]
    };

    /// <summary>A dataset as the AI reads it.</summary>
    public static AiDataset Of(DatasetModel dataset) => new()
    {
        Name = dataset.Name, Description = dataset.Description, ValueType = dataset.ValueType, Multiple = dataset.Multiple, AllowNew = dataset.AllowNew,
        Values = [.. dataset.Values.Select(v => new AiDatasetValue { Value = v.Value, Display = v.Display })]
    };

    /// <summary>
    /// <paramref name="spec"/> over <paramref name="existing"/> (none for a new model): its name,
    /// description, properties and relations as sent; what it doesn't name kept as it was (a
    /// property's form settings, conversions, column and stored name; the model's source and kind).
    /// </summary>
    public static RecordModel Apply(AiModel spec, RecordModel? existing)
    {
        var model = existing is null ? new RecordModel() : Clone(existing);
        model.Name = spec.Name.Trim();
        model.Description = Empty(spec.Description);
        model.Properties = [.. spec.Properties.Select(p =>
        {
            var before = existing?.Properties.FirstOrDefault(e => Same(e.Name, p.Name));
            var property = before is null ? new PropertyModel() : Clone(before);
            property.Name = p.Name.Trim();
            property.Type = p.Type;
            property.Required = p.Required;
            property.Nullable = p.Nullable;
            property.Array = p.Array;
            property.MaxLength = p.MaxLength;
            property.MinLength = p.MinLength;
            property.TextFormat = p.TextFormat;
            property.File = p.File;
            property.Label = Empty(p.Label);
            property.Description = Empty(p.Description);
            property.Default = Empty(p.Default);
            property.Minimum = Empty(p.Minimum);
            property.Maximum = Empty(p.Maximum);
            property.Precision = p.Precision;
            property.Scale = p.Scale;
            property.Unique = p.Unique;
            property.Indexed = p.Indexed;
            return property;
        })];
        model.Relations = [.. spec.Relations.Select(r =>
        {
            var before = existing?.Relations.FirstOrDefault(e => Same(e.Name, r.Name));
            var relation = before is null ? new RelationModel() : Clone(before);
            relation.Name = r.Name.Trim();
            relation.Kind = r.Kind;
            relation.Target = r.Target.Trim();
            relation.InverseProperty = Empty(r.InverseProperty);
            if (relation.InverseProperty is null)
                relation.InverseRelation = null;
            return relation;
        })];
        return model;
    }

    /// <summary><paramref name="spec"/> over <paramref name="existing"/>: its values keep what they were read as.</summary>
    public static DatasetModel Apply(AiDataset spec, DatasetModel? existing)
    {
        var dataset = existing is null ? new DatasetModel() : Clone(existing);
        dataset.Name = spec.Name.Trim();
        dataset.Description = Empty(spec.Description);
        dataset.ValueType = spec.ValueType;
        dataset.Multiple = spec.Multiple;
        dataset.AllowNew = spec.AllowNew;
        dataset.Values = [.. spec.Values.Select(v =>
        {
            var before = existing?.Values.FirstOrDefault(e => e.Value == v.Value.Trim());
            return new DatasetValue { Value = v.Value.Trim(), Display = Empty(v.Display), OriginalValue = before?.OriginalValue };
        })];
        return dataset;
    }

    internal static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? Empty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static readonly JsonSerializerOptions Copy = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>A deep copy, through JSON.</summary>
    internal static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Copy), Copy)!;
}
