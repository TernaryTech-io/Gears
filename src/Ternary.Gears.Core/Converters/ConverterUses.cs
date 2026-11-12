using Ternary.Gears.Modeling;
using Ternary.Gears.Views;

namespace Ternary.Gears.Converters;

/// <summary>
/// The properties' Converters (each property's Conversions tab). The model document carries them
/// on each property (<see cref="PropertyModel.Conversions"/>), so, as with form settings, a model or
/// property rename moves them and a deletion drops them when the document is saved. They're kept in
/// <c>.gears/converters.json</c> beside the Converters, by model and property.
/// </summary>
public static class ConverterUses
{
    /// <summary>The most Converters a property takes.</summary>
    public const int MaxPerProperty = 20;

    /// <summary>The uses <paramref name="document"/>'s properties carry, under their current names.</summary>
    public static List<ConverterUse> Options(ModelDocument document)
        => [.. from model in document.Models
               from property in model.Properties
               where property.Conversions is { Count: > 0 }
               orderby model.Name, property.Name
               select new ConverterUse(model.Name, property.Name,
                   [.. property.Conversions!.Select(c => new PropertyConversion { Converter = c.Converter.Trim(), Source = string.IsNullOrWhiteSpace(c.Source) ? null : c.Source.Trim() })])];

    /// <summary>Puts each use on its property of <paramref name="models"/>.</summary>
    public static void Apply(IEnumerable<RecordModel> models, IReadOnlyList<ConverterUse> uses)
    {
        if (uses.Count == 0)
            return;
        foreach (var model in models)
            foreach (var property in model.Properties)
                if (uses.FirstOrDefault(u => u.Model == model.Name && u.Property == property.Name) is { } use)
                    property.Conversions = [.. use.Converters.Select(c => new PropertyConversion { Converter = c.Converter, Source = c.Source })];
    }

    /// <summary>Whether two sets of uses are the same.</summary>
    public static bool Same(IReadOnlyList<ConverterUse> a, IReadOnlyList<ConverterUse> b) => Text(a) == Text(b);

    /// <summary>
    /// Follows renamed data sources (by their <c>OriginalName</c>), and drops Converters tied to a
    /// data source the document no longer has: they could never be used.
    /// </summary>
    public static void Remap(ModelDocument document)
    {
        var renamed = document.DataSources.Where(s => s.OriginalName is { Length: > 0 } && s.OriginalName != s.Name)
            .ToDictionary(s => s.OriginalName!, s => s.Name, StringComparer.Ordinal);
        var names = document.DataSources.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var property in document.Models.SelectMany(m => m.Properties).Where(p => p.Conversions is not null))
        {
            foreach (var conversion in property.Conversions!)
                if (conversion.Source is { } source && !names.Contains(source) && renamed.TryGetValue(source, out var now))
                    conversion.Source = now;
            property.Conversions.RemoveAll(c => c.Source is { } source && !names.Contains(source));
            if (property.Conversions.Count == 0)
                property.Conversions = null;
        }
    }

    /// <summary>What's wrong with the properties' Converters, given the project's <paramref name="converters"/>.</summary>
    public static List<ModelIssue> Validate(ModelDocument document, IReadOnlyList<ConverterDefinition> converters)
    {
        List<ModelIssue> issues = [];
        var byName = converters.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var sources = document.DataSources.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        for (var m = 0; m < document.Models.Count; m++)
            for (var p = 0; p < document.Models[m].Properties.Count; p++)
            {
                var property = document.Models[m].Properties[p];
                if (property.Conversions is not { Count: > 0 } conversions)
                    continue;
                var path = $"models[{m}].properties[{p}].conversions";
                if (property.Array || property.File)
                {
                    issues.Add(new(path, "Lists and files aren't converted: remove their Converters."));
                    continue;
                }
                if (conversions.Count > MaxPerProperty)
                    issues.Add(new(path, $"A property takes at most {MaxPerProperty} Converters."));
                HashSet<(string, string?)> seen = [];
                for (var c = 0; c < conversions.Count; c++)
                {
                    var name = conversions[c].Converter.Trim();
                    var source = string.IsNullOrWhiteSpace(conversions[c].Source) ? null : conversions[c].Source!.Trim();
                    if (name.Length == 0)
                        issues.Add(new($"{path}[{c}].converter", "Choose a Converter."));
                    else if (!byName.TryGetValue(name, out var converter))
                        issues.Add(new($"{path}[{c}].converter", $"There's no Converter named {name}. Build it under Schema › Converters, or remove it here."));
                    else if (converter.Output != property.Type)
                        issues.Add(new($"{path}[{c}].converter", $"{name} gives a {converter.Output}, but {property.Name} is a {property.Type}."));
                    else if (!seen.Add((name, source)))
                        issues.Add(new($"{path}[{c}].converter", source is null ? $"{name} is already used for any source." : $"{name} is already used for {source}."));
                    if (source is not null && !sources.Contains(source))
                        issues.Add(new($"{path}[{c}].source", $"There's no data source named {source}."));
                }
            }
        return issues;
    }

    /// <summary>The properties whose Converters a save changes (safe: nothing in the database changes).</summary>
    public static IEnumerable<ModelChange> CompareOptions(IReadOnlyList<ConverterUse> before, ModelDocument after)
    {
        foreach (var model in after.Models)
            foreach (var property in model.Properties)
            {
                var was = before.FirstOrDefault(u => u.Model == (model.OriginalName ?? model.Name) && u.Property == (property.OriginalName ?? property.Name))?.Converters ?? [];
                var now = property.Conversions ?? [];
                if (Text(was) != Text(now))
                    yield return new(ChangeRisk.Safe, $"{model.Name}.{property.Name}", now.Count == 0 ? "Its Converters were removed." : "Its Converters changed.");
            }
    }

    /// <summary>
    /// The order a property's Converters are tried for a value from <paramref name="source"/>: those
    /// tied to it first, then those for any source, each in their order.
    /// </summary>
    public static IEnumerable<PropertyConversion> Chain(IEnumerable<PropertyConversion> conversions, string? source)
    {
        var list = conversions as IReadOnlyList<PropertyConversion> ?? [.. conversions];
        return list.Where(c => source is not null && c.Source == source).Concat(list.Where(c => c.Source is null));
    }

    /// <summary>
    /// The uses after Converters are renamed (<paramref name="renames"/>, from old name to new)
    /// or removed (not in <paramref name="names"/>), with how many were dropped.
    /// </summary>
    public static (List<ConverterUse> Uses, int Dropped) Follow(IReadOnlyList<ConverterUse> uses, IReadOnlyDictionary<string, string> renames, IReadOnlySet<string> names)
    {
        var dropped = 0;
        List<ConverterUse> kept = [];
        foreach (var use in uses)
        {
            List<PropertyConversion> converters = [];
            foreach (var c in use.Converters)
            {
                var name = renames.TryGetValue(c.Converter, out var now) ? now : c.Converter;
                if (names.Contains(name))
                    converters.Add(new PropertyConversion { Converter = name, Source = c.Source });
                else
                    dropped++;
            }
            if (converters.Count > 0)
                kept.Add(use with { Converters = converters });
        }
        return (kept, dropped);
    }

    private static string Text(IReadOnlyList<ConverterUse> uses)
        => AppBuilderRules.Serialize(uses.OrderBy(u => u.Model, StringComparer.Ordinal).ThenBy(u => u.Property, StringComparer.Ordinal).ToList());

    private static string Text(IReadOnlyList<PropertyConversion> conversions) => AppBuilderRules.Serialize(conversions);
}
