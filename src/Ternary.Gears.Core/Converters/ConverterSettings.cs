using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ternary.Data.Types;
using Ternary.Data.Conversion.ExpressionBuilders;
using Ternary.Gears.Modeling;
using Ternary.Gears.Views;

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

/// <summary>A property's Converters, in the order they're tried (<see cref="ConverterUses"/>).</summary>
/// <param name="Model">The model's name.</param>
/// <param name="Property">The property's name.</param>
/// <param name="Converters">Its Converters, each for one data source or any.</param>
public sealed record ConverterUse(string Model, string Property, List<PropertyConversion> Converters);

/// <summary>Something wrong with a Converter: where (<c>converters[2].culture</c>) and what.</summary>
public sealed record ConverterIssue(string Path, string Message);

/// <summary>
/// The project's Converters (<c>.gears/converters.json</c>, beside the pages, so they're promoted
/// with the project): their checks, reading and writing them, and what a save changed.
/// </summary>
public static class ConverterSettings
{
    /// <summary>The settings file, beside the pages.</summary>
    public const string Path = ".gears/converters.json";

    /// <summary>The most Converters a project keeps.</summary>
    public const int MaxConverters = 200;

    /// <summary>The single <see cref="System.Globalization.NumberStyles"/> flags a Converter can choose.</summary>
    public static readonly IReadOnlyList<string> NumberStyleFlags = SingleFlags<NumberStyles>();

    /// <summary>The single <see cref="System.Globalization.DateTimeStyles"/> flags a Converter can choose.</summary>
    public static readonly IReadOnlyList<string> DateStyleFlags = SingleFlags<DateTimeStyles>();

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The file's Converters; none when it's missing.</summary>
    /// <exception cref="GearsException">It isn't valid JSON (<see cref="GearsError.Validation"/>).</exception>
    public static ConvertersFile Parse(string? json) => AppBuilderRules.Parse<ConvertersFile>(json, Path);

    /// <summary>The file's bytes at a commit; none when it's missing there.</summary>
    /// <exception cref="GearsException">It isn't valid JSON (<see cref="GearsError.Validation"/>).</exception>
    public static ConvertersFile Parse(byte[]? bytes) => Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes));

    /// <summary>The file in a working copy.</summary>
    public static ConvertersFile Read(string root)
    {
        var file = System.IO.Path.Combine(root, Path);
        return Parse(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>Writes the file to a working copy; with no Converters or uses left, removes it.</summary>
    public static void Write(string root, ConvertersFile settings)
    {
        var file = System.IO.Path.Combine(root, Path);
        if (settings.Converters.Count == 0 && settings.Uses.Count == 0)
        {
            if (File.Exists(file))
                File.Delete(file);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AppBuilderRules.Serialize(settings));
    }

    /// <summary>What's wrong with the Converters; empty when they can be saved.</summary>
    public static List<ConverterIssue> Validate(ConvertersFile settings)
    {
        List<ConverterIssue> issues = [];
        if (settings.Converters.Count > MaxConverters)
            issues.Add(new("converters", $"A project keeps at most {MaxConverters} Converters."));
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < settings.Converters.Count; i++)
            ValidateOne(settings.Converters[i], $"converters[{i}]", names, issues);
        return issues;
    }

    private static void ValidateOne(ConverterDefinition c, string path, HashSet<string> names, List<ConverterIssue> issues)
    {
        var name = c.Name.Trim();
        if (name.Length == 0)
            issues.Add(new($"{path}.name", "A Converter needs a name."));
        else if (name.Length > 100 || !Regex.IsMatch(name, @"^[\p{L}\p{N}][\p{L}\p{N} _\-]*$"))
            issues.Add(new($"{path}.name", "A name is letters, digits, spaces, - and _, at most 100 characters, starting with a letter or digit."));
        else if (!names.Add(name))
            issues.Add(new($"{path}.name", $"There's another Converter named {name}."));
        if (c.Description is { Length: > 500 })
            issues.Add(new($"{path}.description", "A description is at most 500 characters."));

        if (c.Replace.Count > 50)
            issues.Add(new($"{path}.replace", "At most 50 characters to remove or replace."));
        for (var r = 0; r < c.Replace.Count; r++)
        {
            if (c.Replace[r].Find.Length == 0)
                issues.Add(new($"{path}.replace[{r}].find", "Type the characters to find."));
            if (c.Replace[r].Find.Length > 100 || c.Replace[r].With is { Length: > 100 })
                issues.Add(new($"{path}.replace[{r}].find", "What's found, and what it's replaced with, are at most 100 characters each."));
        }

        if (!string.IsNullOrEmpty(c.Culture) && CultureOf(c.Culture) is null)
            issues.Add(new($"{path}.culture", $"{c.Culture} isn't a culture .NET knows."));

        var number = c.Output is PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double;
        var date = c.Output is PropertyType.DateTime or PropertyType.Date or PropertyType.Time;
        var text = c.Output == PropertyType.String;

        if (c.NumberStyles.Count > 0 && !number)
            issues.Add(new($"{path}.numberStyles", "Number styles are for numbers."));
        foreach (var flag in c.NumberStyles.Where(f => !NumberStyleFlags.Contains(f)))
            issues.Add(new($"{path}.numberStyles", $"{flag} isn't a number style."));
        // .NET reads hexadecimal and binary only as whole numbers, with nothing but white space around them.
        var radix = c.NumberStyles.Where(f => f is nameof(System.Globalization.NumberStyles.AllowHexSpecifier) or nameof(System.Globalization.NumberStyles.AllowBinarySpecifier)).ToList();
        if (radix.Count > 0 && number)
        {
            if (radix.Count > 1 || c.Output is not (PropertyType.Int or PropertyType.Long))
                issues.Add(new($"{path}.numberStyles", "Hexadecimal or binary (one of them) is for whole numbers: Int or Long."));
            else if (c.NumberStyles.Any(f => !radix.Contains(f) && f is not (nameof(System.Globalization.NumberStyles.AllowLeadingWhite) or nameof(System.Globalization.NumberStyles.AllowTrailingWhite))))
                issues.Add(new($"{path}.numberStyles", "With hexadecimal or binary, only leading and trailing white space can be allowed too."));
        }

        if (!date && (c.DateStyles.Count > 0 || c.DateFormats.Count > 0 || !string.IsNullOrEmpty(c.DatePattern)))
            issues.Add(new($"{path}.dateStyles", "Date styles, formats and patterns are for dates and times."));
        foreach (var flag in c.DateStyles.Where(f => !DateStyleFlags.Contains(f)))
            issues.Add(new($"{path}.dateStyles", $"{flag} isn't a date style."));
        if (date && DateStylesProblem(c.DateStyles) is { } stylesProblem)
            issues.Add(new($"{path}.dateStyles", stylesProblem));
        if (c.DateFormats.Count > 20 || c.DateFormats.Any(f => f.Length is 0 or > 100))
            issues.Add(new($"{path}.dateFormats", "At most 20 exact formats, each 1 to 100 characters."));
        else if (c.DateFormats.FirstOrDefault(f => !UsableFormat(f)) is { } unusable)
            issues.Add(new($"{path}.dateFormats", $"{unusable} isn't a date format .NET can read with."));
        if (!string.IsNullOrEmpty(c.DatePattern) && PatternProblem(c.DatePattern) is { } patternProblem)
            issues.Add(new($"{path}.datePattern", patternProblem));

        if (!string.IsNullOrEmpty(c.Extract))
        {
            if (!text)
                issues.Add(new($"{path}.extract", "Extracting is for text."));
            else if (c.Extract.Length > 500)
                issues.Add(new($"{path}.extract", "The pattern is at most 500 characters."));
            else if (RegexProblem(c.Extract) is { } regexProblem)
                issues.Add(new($"{path}.extract", regexProblem));
        }
        if (c.Casing is { } casing && (!text || casing == CasingOption.None))
            issues.Add(new($"{path}.casing", text ? "Choose a casing, or none." : "Casing is for text."));
    }

    /// <summary>A culture by name (<c>de-DE</c>), one .NET knows; <see langword="null"/> when it isn't.</summary>
    public static CultureInfo? CultureOf(string name)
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

    /// <summary>The cultures a Converter can read with: name and display name, neutral and specific.</summary>
    public static IReadOnlyList<(string Name, string Label)> Cultures() => cultures.Value;

    private static readonly Lazy<IReadOnlyList<(string, string)>> cultures = new(() =>
        [.. CultureInfo.GetCultures(CultureTypes.NeutralCultures | CultureTypes.SpecificCultures)
            .Where(c => c.Name.Length > 0)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => (c.Name, c.EnglishName))]);

    /// <summary>Why a date pattern can't be used; <see langword="null"/> when it can.</summary>
    internal static string? PatternProblem(string format)
    {
        if (format.Length > 100)
            return "A date pattern is at most 100 characters.";
        // Letters the builder doesn't know are dropped, so the pattern would never match: refuse them.
        if (format.FirstOrDefault(ch => char.IsLetter(ch) && !ConverterRunner.DatePatternLetters.Contains(ch)) is var other && other != default)
            return $"'{other}' isn't part of a date pattern: use y, M, d, h or H, m, s, f and t, with separators between them.";
        try
        {
            var regex = ConverterRunner.DatePatternOf(format);
            if (!Regex.IsMatch(regex, @"\(\?<(year|month|day|hour)>"))
                return $"{format} has no year, month, day or hour to read.";
            _ = new Regex(regex, RegexOptions.None, RegexTimeout);
            return null;
        }
        catch (Exception e) when (e is NotImplementedException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return $"{format} can't be made into a date pattern: {e.Message}";
        }
    }

    /// <summary>Date styles .NET won't read with together; <see langword="null"/> when they go together.</summary>
    private static string? DateStylesProblem(List<string> styles)
    {
        bool Has(DateTimeStyles flag) => styles.Contains(flag.ToString());
        if (Has(DateTimeStyles.AssumeLocal) && Has(DateTimeStyles.AssumeUniversal))
            return "Assume local and Assume universal can't both be chosen.";
        if (Has(DateTimeStyles.RoundtripKind) && (Has(DateTimeStyles.AssumeLocal) || Has(DateTimeStyles.AssumeUniversal) || Has(DateTimeStyles.AdjustToUniversal)))
            return "Roundtrip kind keeps the value's own zone: it can't go with Assume local, Assume universal or Adjust to universal.";
        return null;
    }

    /// <summary>Whether .NET can read with an exact format (it refuses a format that's only white space, or a lone unknown specifier).</summary>
    private static bool UsableFormat(string format)
    {
        try
        {
            _ = DateTime.TryParseExact("", format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            _ = DateTime.MinValue.ToString(format, CultureInfo.InvariantCulture);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string? RegexProblem(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, RegexTimeout);
            return null;
        }
        catch (ArgumentException e)
        {
            return $"It isn't a regular expression .NET reads: {e.Message}";
        }
    }

    /// <summary>
    /// Each Converter's name as saved (trimmed), with no settings its output doesn't use. Lists
    /// are copied, so the file never shares them with the caller.
    /// </summary>
    public static ConvertersFile Normalize(ConvertersFile settings) => new()
    {
        Converters = [.. settings.Converters.Select(c =>
        {
            var number = c.Output is PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double;
            var date = c.Output is PropertyType.DateTime or PropertyType.Date or PropertyType.Time;
            var text = c.Output == PropertyType.String;
            return new ConverterDefinition
            {
                Name = c.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(c.Description) ? null : c.Description.Trim(),
                Output = c.Output,
                Replace = [.. c.Replace.Select(r => new ConverterReplace { Find = r.Find, With = r.With })],
                Trim = c.Trim,
                // Only numbers and dates are read in a culture.
                Culture = (number || date) && !string.IsNullOrWhiteSpace(c.Culture) ? c.Culture.Trim() : null,
                NumberStyles = number ? [.. c.NumberStyles.Distinct()] : [],
                DateStyles = date ? [.. c.DateStyles.Distinct()] : [],
                DateFormats = date ? [.. c.DateFormats.Select(f => f.Trim()).Where(f => f.Length > 0)] : [],
                DatePattern = date && !string.IsNullOrWhiteSpace(c.DatePattern) ? c.DatePattern.Trim() : null,
                Extract = text && !string.IsNullOrEmpty(c.Extract) ? c.Extract : null,
                Casing = text && c.Casing is not CasingOption.None ? c.Casing : null
            };
        })]
    };

    /// <summary>What a save did, for the commit message ("Added EU Money").</summary>
    public static List<string> Describe(ConvertersFile before, ConvertersFile after)
    {
        var was = before.Converters.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var now = after.Converters.ToDictionary(c => c.Name, StringComparer.Ordinal);
        List<string> lines = [];
        lines.AddRange(after.Converters.Where(c => !was.ContainsKey(c.Name)).Select(c => $"Added {c.Name}"));
        lines.AddRange(before.Converters.Where(c => !now.ContainsKey(c.Name)).Select(c => $"Removed {c.Name}"));
        lines.AddRange(after.Converters.Where(c => was.TryGetValue(c.Name, out var old) && AppBuilderRules.Serialize(old) != AppBuilderRules.Serialize(c))
            .Select(c => $"Changed {c.Name}"));
        if (lines.Count == 0 && !before.Converters.Select(c => c.Name).SequenceEqual(after.Converters.Select(c => c.Name)))
            lines.Add("Reordered");
        return lines;
    }

    /// <summary>A flags enum's single flags (powers of two), by name.</summary>
    private static List<string> SingleFlags<T>() where T : struct, Enum
        => [.. Enum.GetValues<T>().Where(v => { var n = Convert.ToInt64(v, CultureInfo.InvariantCulture); return n != 0 && (n & (n - 1)) == 0; })
            .Select(v => v.ToString())];
}
