using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Data.Conversion.Providers;
using Ternary.Gears.Converters;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The Converters one property's value goes through, in the order they're tried.</summary>
public sealed class PropertyConverters
{
    public string Property { get; set; } = string.Empty;
    public List<string> Converters { get; set; } = [];
}

/// <summary>The Conversion node's settings.</summary>
public sealed class ConversionSettings
{
    [Picks(SettingPicks.AnyModel)]
    [Display(Name = "Model", Description = "The model the items are shaped like: their properties are listed below.")]
    public string? Model { get; set; }

    [Picks(SettingPicks.Conversions, Of = nameof(Model))]
    [Display(Name = "Converters", Description = "For each property, the Converters its value goes through: the first that reads it wins. They start as its Conversions tab has them, and are this pipeline's own.")]
    public List<PropertyConverters> Conversions { get; set; } = [];
}

/// <summary>
/// Transform &amp; Map: runs each listed property's value through its Converters (assigned on the
/// node, starting from the property's Conversions tab), and writes the value they give back. A
/// value none of them reads is kept as it was, with a field result needing review; a converted
/// one gets an OK. Values that are already typed (a number, a date read as one) aren't touched.
/// </summary>
[NodeType("Conversion", Key = "Conversion", Category = "Transform & Map", Kind = NodeKind.Transform,
    Description = "Converts values with Converters assigned per property, such as '1.234,50 €' into a decimal.")]
public sealed class ConversionNode(GearsDefinitions definitions) : Node<ConversionSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var runners = Transform.Runners(definitions);
        foreach (var entry in Settings.Conversions)
        {
            var chain = Transform.Chain(runners, entry.Converters, out var missing);
            if (missing is not null)
                return Task.FromResult(Failure($"There's no Converter {missing} in this build."));
            if (chain.Count == 0 || context.State.Values[entry.Property] is not JsonValue value || !value.TryGetValue<string>(out var text))
                continue;
            if (string.IsNullOrWhiteSpace(text))
                continue;
            var (success, converted, problem) = SourceRows.Convert(chain, text);
            if (success)
            {
                context.State.Values[entry.Property] = Transform.Json(converted);
                context.State.SetField(entry.Property, FieldResult.Ok(entry.Property));
            }
            else
                context.State.SetField(entry.Property, FieldResult.NeedsReview(problem!, entry.Property));
        }
        return Task.FromResult(Success());
    }
}

/// <summary>How one target property is filled.</summary>
public sealed class MapEntry
{
    /// <summary>The target property.</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>Source properties, in order: the first with a value wins.</summary>
    public List<string> Sources { get; set; } = [];

    /// <summary>Text with source properties in braces (<c>Plan {PlanNumber}</c>); used instead of the sources.</summary>
    public string? Template { get; set; }

    /// <summary>A fixed value; used instead of the sources and the template.</summary>
    public string? Value { get; set; }

    /// <summary>An expression on the item's values (<c>{{ Amount * 100 }}</c>); used instead of everything else.</summary>
    public string? Expression { get; set; }

    /// <summary>Converters for the value on its way in; its type's plain reading otherwise.</summary>
    public List<string> Converters { get; set; } = [];

    /// <summary>The target doesn't apply to these records (a keyword not on their document type): Ignored, not filled.</summary>
    public bool Ignore { get; set; }
}

/// <summary>The Map node's settings.</summary>
public sealed class MapSettings
{
    [Picks(SettingPicks.AnyModel)]
    [Display(Name = "From", Description = "The model the items are shaped like now, for picking their properties.")]
    public string? From { get; set; }

    [Required, Picks(SettingPicks.ModelOrShape)]
    [Display(Name = "To", Description = "The target: the shape or model the items end up as.")]
    public string? Target { get; set; }

    [Picks(SettingPicks.Mappings, Of = nameof(Target))]
    [Display(Name = "Mapping", Description = "What fills each target property. One that isn't listed is filled from the source property of the same name.")]
    public List<MapEntry> Mappings { get; set; } = [];

    [Display(Name = "Trim long text", Description = "Text longer than its target's max length is cut to it, instead of needing review.")]
    public bool TrimToMaxLength { get; set; }

    [Display(Name = "Match by name", Description = "Target properties that aren't listed take the source property of the same name.")]
    public bool MatchByName { get; set; } = true;
}

/// <summary>
/// Transform &amp; Map: gives each item the target's shape. Every target property is filled from
/// its mapping (a fixed value, a template, or the first source property with a value), through
/// its Converters or read plainly as its type, and checked against its rules (required, max
/// length). Each gets a field result: OK, Ignored (no value, and none needed; or marked as not
/// applying), or Needs review (a required value that's missing, one that won't read, text that's
/// too long). Nothing is written until Import.
/// </summary>
[NodeType("Map", Key = "Map", Category = "Transform & Map", Kind = NodeKind.Transform, ChangesShape = true,
    Description = "Maps each item to the target shape or model, property by property, with Converters.")]
public sealed partial class MapNode(GearsDefinitions definitions, GearsModels models) : Node<MapSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (models.Find(Settings.Target ?? string.Empty) is not { } target)
            return Task.FromResult(Failure($"There's no shape or model {Settings.Target} in this build."));
        var runners = Transform.Runners(definitions);
        var source = (JsonObject)context.State.Values.DeepClone();
        var values = new JsonObject();
        List<(string Field, FieldResult Result)> fields = [];
        var provider = new DataTypeConversionProvider();

        foreach (var property in target.Properties.Where(p => p.Name != "Id"))
        {
            var entry = Settings.Mappings.FirstOrDefault(m => string.Equals(m.Target, property.Name, StringComparison.OrdinalIgnoreCase));
            if (entry?.Ignore == true)
            {
                fields.Add((property.Name, FieldResult.Ignored("It doesn't apply to these records.")));
                continue;
            }
            JsonNode? raw;
            string? from;
            try
            {
                (raw, from) = Raw(entry, property.Name, source);
            }
            catch (Expressions.ExpressionException e)
            {
                return Task.FromResult(Failure($"{property.Name}'s expression doesn't read: {e.Message}"));
            }
            if (raw is null)
            {
                fields.Add((property.Name, property.Required
                    ? FieldResult.NeedsReview(from is null ? "It's required, but nothing fills it." : $"It's required, but {from} is empty.", from)
                    : FieldResult.Ignored("No value.", from)));
                continue;
            }

            var chain = Transform.Chain(runners, entry?.Converters ?? [], out var missing);
            if (missing is not null)
                return Task.FromResult(Failure($"There's no Converter {missing} in this build."));
            if (Read(raw, property.Type, chain, provider, out var value) is { } problem)
            {
                fields.Add((property.Name, FieldResult.NeedsReview(problem, from)));
                values[property.Name] = raw.DeepClone();
                continue;
            }
            if (value is string text && property.MaxLength is { } max && text.Length > max)
            {
                if (!Settings.TrimToMaxLength)
                {
                    fields.Add((property.Name, FieldResult.NeedsReview($"It's {text.Length} characters; at most {max} fit.", from)));
                    values[property.Name] = text;
                    continue;
                }
                value = text[..max];
            }
            values[property.Name] = Transform.Json(value);
            fields.Add((property.Name, FieldResult.Ok(from)));
        }

        // The item is now shaped like the target: its values and field results are the map's.
        foreach (var field in context.State.Fields.Keys.ToList())
            context.State.SetField(field, null);
        context.State.Values.Clear();
        foreach (var (name, value) in values)
            context.State.Values[name] = value?.DeepClone();
        context.State.Shape = target.Name;
        foreach (var (field, result) in fields)
            context.State.SetField(field, result);
        return Task.FromResult(Success());
    }

    /// <summary>What fills a target property, and where it came from (for its field result).</summary>
    private (JsonNode? Value, string? From) Raw(MapEntry? entry, string target, JsonObject source)
    {
        if (entry?.Expression is { Length: > 0 } expression)
        {
            var value = Expressions.Expressions.ToJson(Expressions.Expressions.Evaluate(expression, Expressions.Expressions.NamesOf(source)));
            return (value is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s) ? null : value, "an expression");
        }
        // A fixed value or template that's set wins, even empty (which is no value).
        if (entry?.Value is { } fixedValue)
            return (fixedValue.Length == 0 ? null : JsonValue.Create(fixedValue), "a fixed value");
        if (entry?.Template is { } template)
        {
            var used = new List<string>();
            var text = Placeholder().Replace(template, match =>
            {
                var name = match.Groups[1].Value;
                used.Add(name);
                return Text(Find(source, name)) ?? string.Empty;
            });
            return (string.IsNullOrWhiteSpace(text) ? null : JsonValue.Create(text), $"template ({string.Join(", ", used)})");
        }
        var sources = entry?.Sources is { Count: > 0 } listed ? listed : Settings.MatchByName ? [target] : [];
        foreach (var name in sources)
            if (Find(source, name) is { } found && !(found is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s)))
                return (found.DeepClone(), name);
        return (null, sources.Count == 0 ? null : string.Join(", ", sources));
    }

    private static JsonNode? Find(JsonObject source, string name)
        => source.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString().Trim('"')
    };

    /// <summary>Reads a value as the target's type: through its Converters, or plainly. Returns the problem, or null.</summary>
    private static string? Read(JsonNode raw, Type type, IReadOnlyList<ConverterRunner> chain, DataTypeConversionProvider provider, out object? value)
    {
        value = null;
        var clr = Nullable.GetUnderlyingType(type) ?? type;
        if (chain.Count > 0)
        {
            var (success, converted, problem) = SourceRows.Convert(chain, Text(raw) ?? string.Empty);
            value = converted;
            return success ? null : problem;
        }
        try
        {
            value = raw.Deserialize(type, Transform.JsonOptions);
            if (value is not null)
                return null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
        if (Text(raw) is { } text)
        {
            if (clr == typeof(string))
            {
                value = text;
                return null;
            }
            if (provider.TryParse(text, clr, out value) && value is not null)
                return null;
        }
        return $"'{Text(raw)}' can't be read as {Describe(clr)}.";
    }

    private static string Describe(Type type)
        => type == typeof(int) || type == typeof(long) ? "a whole number"
            : type == typeof(decimal) || type == typeof(double) ? "a number"
            : type == typeof(bool) ? "yes or no"
            : type == typeof(DateTime) ? "a date and time"
            : type == typeof(DateOnly) ? "a date"
            : type == typeof(TimeOnly) ? "a time"
            : type == typeof(Guid) ? "a GUID"
            : type.Name;

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Placeholder();
}

/// <summary>What the Transform &amp; Map nodes share: the build's Converters as runners, and values as JSON.</summary>
internal static class Transform
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Dictionary<string, ConverterRunner> Runners(GearsDefinitions definitions)
        => definitions.Converters.Converters.Where(c => c.Name.Length > 0).GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => new ConverterRunner(g.First()), StringComparer.Ordinal);

    public static IReadOnlyList<ConverterRunner> Chain(Dictionary<string, ConverterRunner> runners, IEnumerable<string> names, out string? missing)
    {
        missing = null;
        List<ConverterRunner> chain = [];
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
        {
            if (!runners.TryGetValue(name, out var runner))
            {
                missing = name;
                return [];
            }
            chain.Add(runner);
        }
        return chain;
    }

    public static JsonNode? Json(object? value) => value is null ? null : JsonSerializer.SerializeToNode(value, value.GetType(), JsonOptions);
}
