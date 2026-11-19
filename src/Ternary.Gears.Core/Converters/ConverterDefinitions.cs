using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ternary.Data.Types;
using Ternary.Data.Conversion.ExpressionBuilders;
using System.Text.Json;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Converters;

/// <summary>One preparing step: <see cref="Find"/> is removed, or replaced with <see cref="With"/>.</summary>
public sealed class ConverterReplace
{
    /// <summary>The characters to find, as typed (not a pattern).</summary>
    public string Find { get; set; } = "";

    /// <summary>What they're replaced with; <see langword="null"/> removes them.</summary>
    public string? With { get; set; }
}

/// <summary>
/// A Converter (Simple): turns an incoming value into its <see cref="Output"/> type. Its input is
/// prepared (<see cref="Replace"/>, <see cref="Trim"/>), then read with its <see cref="Culture"/>
/// and its output's options; text output can then be cased. See Gears-Plan.md, "Converters".
/// </summary>
public sealed class ConverterDefinition
{
    /// <summary>Its name, unique in the project; properties use it by name.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// On a save, its name when it was read (<see langword="null"/> when new), so a rename moves the
    /// properties' uses. Never saved.
    /// </summary>
    public string? OriginalName { get; set; }

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }

    /// <summary>The type it gives: properties of this type can use it.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PropertyType>))]
    public PropertyType Output { get; set; } = PropertyType.String;

    /// <summary>Characters removed or replaced first, in order.</summary>
    public List<ConverterReplace> Replace { get; set; } = [];

    /// <summary>Whether white space at the ends is trimmed, after <see cref="Replace"/>.</summary>
    public bool Trim { get; set; } = true;

    /// <summary>The incoming value's culture (<c>de-DE</c>); <see langword="null"/> for the invariant culture.</summary>
    public string? Culture { get; set; }

    /// <summary>For a number: the <see cref="System.Globalization.NumberStyles"/> flags it's read with, by name; none for the default.</summary>
    public List<string> NumberStyles { get; set; } = [];

    /// <summary>For a date: the <see cref="System.Globalization.DateTimeStyles"/> flags it's read with, by name.</summary>
    public List<string> DateStyles { get; set; } = [];

    /// <summary>For a date: exact formats (<c>dd.MM.yyyy</c>), tried in order.</summary>
    public List<string> DateFormats { get; set; } = [];

    /// <summary>
    /// For a date .NET doesn't read well: a format (<c>yyyy-MM-dd HH:mm:ss.fffffffff</c>) that
    /// <see cref="DateTimeExpressionBuilder"/> turns into a pattern. Tried after <see cref="DateFormats"/>.
    /// </summary>
    public string? DatePattern { get; set; }

    /// <summary>For text: a regex whose <c>value</c> group, else first group, else whole match is kept.</summary>
    public string? Extract { get; set; }

    /// <summary>For text: the casing it's given; <see langword="null"/> to leave it.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<CasingOption>))]
    public CasingOption? Casing { get; set; }
}

/// <summary><c>.gears/converters.json</c>: the project's Converters, by name.</summary>
public sealed class ConvertersFile
{
    /// <summary>The Converters, in the order they're listed.</summary>
    public List<ConverterDefinition> Converters { get; set; } = [];

    /// <summary>The properties that use them (each property's Conversions tab), by model and property.</summary>
    public List<ConverterUse> Uses { get; set; } = [];
}

/// <summary>A property's Converters, in the order they're tried (<c>ConverterUses</c>).</summary>
/// <param name="Model">The model's name.</param>
/// <param name="Property">The property's name.</param>
/// <param name="Converters">Its Converters, each for one data source or any.</param>
public sealed record ConverterUse(string Model, string Property, List<PropertyConversion> Converters);

/// <summary>Something wrong with a Converter: where (<c>converters[2].culture</c>) and what.</summary>
public sealed record ConverterIssue(string Path, string Message);

/// <summary>The cultures a Converter can name.</summary>
public static class ConverterCulture
{
    /// <summary>A culture .NET knows by <paramref name="name"/> (<c>de-DE</c>); null for one it doesn't.</summary>
    public static CultureInfo? Of(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}

/// <summary>Reads <c>.gears/converters.json</c> where Gears Core isn't (the Worker reads the copy it was built with).</summary>
public static class ConvertersJson
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The file's Converters and uses; the defaults for an empty one.</summary>
    /// <exception cref="JsonException">It isn't a Converters file.</exception>
    public static ConvertersFile Parse(string? json)
        => string.IsNullOrWhiteSpace(json) ? new ConvertersFile() : JsonSerializer.Deserialize<ConvertersFile>(json, Json) ?? new ConvertersFile();
}
