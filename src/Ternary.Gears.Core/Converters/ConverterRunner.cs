using System.Globalization;
using System.Text.RegularExpressions;
using Ternary.Data.Conversion.ExpressionBuilders;
using Ternary.Data.Conversion.Extensions;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Converters;

/// <summary>A step a value went through, and the value after it (as text).</summary>
/// <param name="Step">What was done: "Removed €", "Read as a number (de-DE)".</param>
/// <param name="Value">The value after it.</param>
public sealed record ConverterStep(string Step, string Value);

/// <summary>What a Converter made of a value.</summary>
/// <param name="Success">Whether it was converted. An empty value succeeds, as nothing (<see cref="Value"/> null).</param>
/// <param name="Value">The value, typed as the Converter's output (<c>decimal</c>, <c>DateTime</c>, <c>DateOnly</c>…).</param>
/// <param name="Problem">Why it wasn't converted.</param>
/// <param name="Steps">Each step it went through, in order.</param>
public sealed record ConverterResult(bool Success, object? Value, string? Problem, IReadOnlyList<ConverterStep> Steps)
{
    /// <summary>The value as text, the same in every culture: <c>1234.5</c>, <c>2026-12-31T23:59:00.0000000Z</c>, <c>2026-12-31</c>.</summary>
    public string? Shown => ConverterRunner.Show(Value);
}

/// <summary>
/// Runs a Simple Converter (<see cref="ConverterDefinition"/>) on values, in Gears (see
/// Gears-Plan.md, "Converters"). In order: the value's characters are removed or replaced, it's
/// trimmed, then read as the output with the Converter's culture and options (number styles; date
/// styles, exact formats then the date pattern; for text, the extract pattern and casing). Values
/// that already have the output's type (a workbook's numbers and dates) are taken as they are. A
/// runner is built once per Converter and can be used from several threads.
/// </summary>
public sealed class ConverterRunner
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private readonly ConverterDefinition definition;
    private readonly CultureInfo culture;
    private readonly NumberStyles numberStyles;
    private readonly DateTimeStyles dateStyles;
    private readonly Regex? extract;
    private readonly Regex? datePattern;

    /// <summary>A runner for <paramref name="definition"/>, which <see cref="ConverterSettings.Validate"/> has passed.</summary>
    /// <exception cref="GearsException">The definition can't be run (<see cref="GearsError.Validation"/>).</exception>
    public ConverterRunner(ConverterDefinition definition)
    {
        this.definition = definition;
        culture = string.IsNullOrEmpty(definition.Culture)
            ? CultureInfo.InvariantCulture
            : ConverterSettings.CultureOf(definition.Culture) ?? throw new GearsException(GearsError.Validation, $"{definition.Culture} isn't a culture .NET knows.");
        numberStyles = definition.NumberStyles.Count == 0
            ? DefaultNumberStyles(definition.Output)
            : definition.NumberStyles.Aggregate(NumberStyles.None, (all, flag) => all | Enum.Parse<NumberStyles>(flag));
        dateStyles = definition.DateStyles.Aggregate(DateTimeStyles.None, (all, flag) => all | Enum.Parse<DateTimeStyles>(flag));
        if (!string.IsNullOrEmpty(definition.Extract))
            extract = new Regex(definition.Extract, RegexOptions.CultureInvariant, RegexTimeout);
        if (!string.IsNullOrEmpty(definition.DatePattern))
            datePattern = new Regex(DatePatternOf(definition.DatePattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    }

    /// <summary>The Converter it runs.</summary>
    public ConverterDefinition Definition => definition;

    /// <summary>Converts <paramref name="input"/>; never throws for a value it can't convert.</summary>
    public ConverterResult Run(object? input)
    {
        List<ConverterStep> steps = [];
        if (input is null or DBNull)
            return Empty(steps, "Nothing came in.");
        if (input is not string)
        {
            if (Typed(input) is { } typed)
            {
                steps.Add(new("Taken as it came: it's already " + OutputName(definition.Output), Show(typed)!));
                return new ConverterResult(true, typed, null, steps);
            }
            input = input is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : input.ToString();
        }
        var text = (string)input!;
        steps.Add(new("Came in", text));

        // 1. Prepare the value.
        foreach (var replace in definition.Replace.Where(r => r.Find.Length > 0))
        {
            var next = text.Replace(replace.Find, replace.With ?? "", StringComparison.Ordinal);
            if (next == text)
                continue;
            text = next;
            steps.Add(new(replace.With is null ? $"Removed {Quote(replace.Find)}" : $"Replaced {Quote(replace.Find)} with {Quote(replace.With)}", text));
        }
        if (definition.Trim && text.Trim() is var trimmed && trimmed != text)
        {
            text = trimmed;
            steps.Add(new("Trimmed", text));
        }
        if (text.Length == 0)
            return Empty(steps, "Empty: nothing to convert.");

        // 2. Read it, as its output.
        try
        {
            return definition.Output switch
            {
                PropertyType.String => Text(text, steps),
                PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double => Number(text, steps),
                PropertyType.DateTime or PropertyType.Date or PropertyType.Time => Date(text, steps),
                PropertyType.Bool => Bool(text, steps),
                PropertyType.Guid => Guid.TryParse(text, out var guid) ? Done(guid, "Read as a GUID", steps) : Failed(steps, $"{Quote(text)} isn't a GUID."),
                _ => Failed(steps, $"{definition.Output} isn't an output a Converter gives.")
            };
        }
        catch (RegexMatchTimeoutException)
        {
            return Failed(steps, "A pattern took too long on this value.");
        }
        catch (ArgumentException e)
        {
            return Failed(steps, e.Message);
        }
    }

    private ConverterResult Text(string text, List<ConverterStep> steps)
    {
        if (extract is not null)
        {
            var match = extract.Match(text);
            if (!match.Success)
                return Failed(steps, $"{Quote(text)} doesn't match the extract pattern.");
            var kept = match.Groups["value"] is { Success: true } named ? named
                : match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1]
                : match.Groups[0];
            text = kept.Value;
            steps.Add(new("Extracted", text));
        }
        if (definition.Casing is { } casing)
        {
            text = text.ToCase(casing);
            steps.Add(new($"Cased ({casing})", text));
        }
        return new ConverterResult(true, text, null, steps);
    }

    private ConverterResult Number(string text, List<ConverterStep> steps)
    {
        var how = $"Read as {OutputName(definition.Output)} ({CultureName})";
        object? value = definition.Output switch
        {
            PropertyType.Int => int.TryParse(text, numberStyles, culture, out var i) ? i : null,
            PropertyType.Long => long.TryParse(text, numberStyles, culture, out var l) ? l : null,
            PropertyType.Decimal => decimal.TryParse(text, numberStyles, culture, out var m) ? m : null,
            _ => double.TryParse(text, numberStyles, culture, out var d) && double.IsFinite(d) ? d : null
        };
        return value is null
            ? Failed(steps, $"{Quote(text)} isn't {OutputName(definition.Output)} written in {CultureName}, with these number styles.")
            : Done(value, how, steps);
    }

    private ConverterResult Date(string text, List<ConverterStep> steps)
    {
        DateTime? read = null;
        string how = "";
        if (definition.DateFormats.Count > 0 && DateTime.TryParseExact(text, [.. definition.DateFormats], culture, dateStyles, out var exact))
        {
            read = exact;
            how = $"Read with an exact format ({CultureName})";
        }
        else if (datePattern is not null && FromPattern(text) is { } found)
        {
            if (found.Value is not { } fromPattern)
                return Failed(steps, found.Problem!);
            read = fromPattern;
            how = $"Read with the date pattern {definition.DatePattern}";
        }
        else if (definition.DateFormats.Count == 0 && datePattern is null && DateTime.TryParse(text, culture, dateStyles, out var loose))
        {
            read = loose;
            how = $"Read as {CultureName} writes dates";
        }
        // A value with a zone (Assume universal or local, or one written with its offset) is kept in
        // UTC, as Gears keeps date and time values: .NET would hand it back in the server's own zone.
        if (read is { Kind: DateTimeKind.Local } local)
            read = local.ToUniversalTime();
        if (read is not { } value)
            return Failed(steps, definition.DateFormats.Count > 0 || datePattern is not null
                ? $"{Quote(text)} doesn't fit the exact formats{(datePattern is null ? "" : " or the date pattern")}."
                : $"{Quote(text)} isn't a date {CultureName} reads.");
        return definition.Output switch
        {
            PropertyType.Date => Done(DateOnly.FromDateTime(value), how, steps),
            PropertyType.Time => Done(TimeOnly.FromDateTime(value), how, steps),
            _ => Done(value, how, steps)
        };
    }

    /// <summary>
    /// The date pattern's match, as a date: its year, month (a number or an English name), day,
    /// hour (with am or pm), minute, second and fraction. <see langword="null"/> when it doesn't
    /// match; a null date and a problem when it matches something that isn't a date.
    /// </summary>
    private (DateTime? Value, string? Problem)? FromPattern(string text)
    {
        var match = datePattern!.Match(text);
        if (!match.Success)
            return null;
        string? Group(string name) => match.Groups[name] is { Success: true } g ? g.Value : null;
        var hasDate = Group("year") is not null || Group("month") is not null || Group("day") is not null;
        if (!hasDate && definition.Output != PropertyType.Time)
            return (null, $"The date pattern found only a time in {Quote(text)}; the date's needed.");

        var year = 1;
        if (Group("yyyy") is { } four)
            year = int.Parse(four, CultureInfo.InvariantCulture);
        else if (Group("yy") is { } two)
            year = culture.Calendar.ToFourDigitYear(int.Parse(two, CultureInfo.InvariantCulture));
        var month = Group("month") is { } m ? MonthOf(m) : 1;
        var day = Group("day") is { } d ? int.Parse(d, CultureInfo.InvariantCulture) : 1;
        var hour = Group("hour") is { } h ? int.Parse(h, CultureInfo.InvariantCulture) : 0;
        if (Group("designator") is { } t)
        {
            if (hour is < 1 or > 12)
                return (null, $"{hour} isn't an hour on a 12-hour clock, in {Quote(text)}.");
            var pm = t.StartsWith('p') || t.StartsWith('P');
            hour = hour % 12 + (pm ? 12 : 0);
        }
        var minute = Group("minute") is { } mi ? int.Parse(mi, CultureInfo.InvariantCulture) : 0;
        var second = Group("second") is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : 0;
        // A fraction's first seven digits are ticks; any more are past what a DateTime holds.
        var ticks = Group("fractional") is { } f ? long.Parse(f.PadRight(7, '0')[..7], CultureInfo.InvariantCulture) : 0;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), Math.Clamp(month, 1, 12)) || hour > 23 || minute > 59 || second > 59)
            return (null, $"{Quote(match.Value)} matches the date pattern, but isn't a real date and time.");
        var kind = dateStyles.HasFlag(DateTimeStyles.AssumeUniversal) ? DateTimeKind.Utc
            : dateStyles.HasFlag(DateTimeStyles.AssumeLocal) ? DateTimeKind.Local : DateTimeKind.Unspecified;
        return (new DateTime(year, month, day, hour, minute, second, kind).AddTicks(ticks), null);
    }

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static int MonthOf(string text)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : Array.IndexOf(Months, text.Length >= 3 ? text[..3].ToLowerInvariant() : text.ToLowerInvariant()) + 1;

    private static readonly string[] Yes = ["true", "yes", "y", "1", "on"];
    private static readonly string[] No = ["false", "no", "n", "0", "off"];

    private ConverterResult Bool(string text, List<ConverterStep> steps)
    {
        var word = text.ToLowerInvariant();
        return Yes.Contains(word) ? Done(true, "Read as yes", steps)
            : No.Contains(word) ? Done(false, "Read as no", steps)
            : Failed(steps, $"{Quote(text)} isn't yes or no (true, yes, y, 1, on; false, no, n, 0, off).");
    }

    /// <summary>A value that already has the output's type (or a number that fits it) as the output; otherwise null.</summary>
    private object? Typed(object input)
    {
        try
        {
            return (definition.Output, input) switch
            {
                (PropertyType.String, _) => null,
                (PropertyType.Bool, bool b) => b,
                (PropertyType.Guid, Guid g) => g,
                (PropertyType.DateTime, DateTime dt) => dt,
                (PropertyType.DateTime, DateTimeOffset dto) => dto.UtcDateTime,
                (PropertyType.Date, DateTime dt) => DateOnly.FromDateTime(dt),
                (PropertyType.Date, DateOnly d) => d,
                (PropertyType.Time, DateTime dt) => TimeOnly.FromDateTime(dt),
                (PropertyType.Time, TimeOnly t) => t,
                (PropertyType.Time, TimeSpan span) => TimeOnly.FromTimeSpan(span),
                (PropertyType.Int, IConvertible n) when IsNumber(input) && Whole(n) => n.ToInt32(CultureInfo.InvariantCulture),
                (PropertyType.Long, IConvertible n) when IsNumber(input) && Whole(n) => n.ToInt64(CultureInfo.InvariantCulture),
                (PropertyType.Decimal, IConvertible n) when IsNumber(input) => n.ToDecimal(CultureInfo.InvariantCulture),
                (PropertyType.Double, IConvertible n) when IsNumber(input) => n.ToDouble(CultureInfo.InvariantCulture),
                _ => null
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static bool IsNumber(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static bool Whole(IConvertible n) => decimal.Truncate(n.ToDecimal(CultureInfo.InvariantCulture)) == n.ToDecimal(CultureInfo.InvariantCulture);

    private string CultureName => culture.Name.Length == 0 ? "Invariant" : culture.Name;

    private static ConverterResult Done(object value, string how, List<ConverterStep> steps)
    {
        steps.Add(new(how, Show(value)!));
        return new ConverterResult(true, value, null, steps);
    }

    private static ConverterResult Failed(List<ConverterStep> steps, string problem) => new(false, null, problem, steps);

    private static ConverterResult Empty(List<ConverterStep> steps, string why)
    {
        steps.Add(new(why, ""));
        return new ConverterResult(true, null, null, steps);
    }

    private static string Quote(string text) => $"'{(text.Length > 60 ? text[..57] + "…" : text)}'";

    /// <summary>A converted value as text, the same in every culture.</summary>
    internal static string? Show(object? value) => value switch
    {
        null => null,
        DateTime dt => dt.ToString("o", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString(t.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    private static string OutputName(PropertyType type) => type switch
    {
        PropertyType.Int => "a whole number (Int)",
        PropertyType.Long => "a whole number (Long)",
        PropertyType.Decimal => "a decimal",
        PropertyType.Double => "a number (Double)",
        PropertyType.DateTime => "a date and time",
        PropertyType.Date => "a date",
        PropertyType.Time => "a time",
        PropertyType.Bool => "yes or no",
        PropertyType.Guid => "a GUID",
        _ => "text"
    };

    /// <summary>The number styles a type is read with when none are chosen, as .NET's own parsing has them.</summary>
    internal static NumberStyles DefaultNumberStyles(PropertyType type) => type switch
    {
        PropertyType.Int or PropertyType.Long => NumberStyles.Integer,
        PropertyType.Decimal => NumberStyles.Number,
        _ => NumberStyles.Float | NumberStyles.AllowThousands
    };

    /// <summary>
    /// A date pattern's format as <see cref="DateTimeExpressionBuilder"/> takes it, and its regex.
    /// The builder knows h and hh (0 to 29) but not H or HH, and a single f of eight digits or
    /// more: H runs become h, f runs become f, and the fraction is widened to any digits.
    /// </summary>
    internal static string DatePatternOf(string format)
    {
        var normal = Regex.Replace(Regex.Replace(format, "H+", m => new string('h', Math.Min(m.Length, 2))), "[fF]+", "f");
        var regex = DateTimeExpressionBuilder.Create(normal).BuildRegEx();
        return regex.Replace(@"(?<f>[0-9]{7}\w+)", @"(?<f>[0-9]+)", StringComparison.Ordinal);
    }

    /// <summary>The letters a date pattern's format can have: anything else would be dropped by the builder, unmatched.</summary>
    internal const string DatePatternLetters = "yMdhHmsfFtT";
}
