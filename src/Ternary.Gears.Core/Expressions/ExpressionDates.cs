using System.Globalization;
using System.Text.RegularExpressions;

namespace Ternary.Gears.Expressions;

/// <summary>
/// Dates in the <c>{{ }}</c> language (Page-Records-Plan step 1), as the Studio's dates.ts has
/// them. A date alone is text, <c>YYYY-MM-DD</c>, and stays a date: the calendar's arithmetic, no
/// time zone. A moment is ISO 8601 and comes back in UTC (<c>2026-11-27T15:30:00Z</c>); where a
/// moment's day matters (startOf, endOf, daysBetween, formatDate, today) it's
/// <see cref="Zone"/>'s, UTC unless one's set for the call. Anything else isn't a date: the
/// functions give null (formatDate gives empty text).
/// </summary>
public static partial class ExpressionDates
{
    private static readonly AsyncLocal<TimeZoneInfo?> CallZone = new();

    /// <summary>The time zone a moment's day is read in: UTC, unless <see cref="InZone"/> set one for this call.</summary>
    public static TimeZoneInfo Zone => CallZone.Value ?? TimeZoneInfo.Utc;

    /// <summary>The clock today and now read (tests set their own).</summary>
    public static TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Reads days in <paramref name="zone"/> until the result is disposed (a query worked out for a reader where they are).</summary>
    public static IDisposable InZone(TimeZoneInfo zone)
    {
        var before = CallZone.Value;
        CallZone.Value = zone;
        return new Restore(() => CallZone.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private abstract record Parsed;
    private sealed record Day(DateOnly Value) : Parsed;
    private sealed record Moment(DateTimeOffset Value) : Parsed;

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateOnlyText();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}")]
    private static partial Regex MomentText();

    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex Offset();

    [GeneratedRegex("yyyy|yy|MMMM|MMM|MM|M|dd|d|HH|H|hh|h|mm|ss|tt|'[^']*'")]
    private static partial Regex Tokens();

    private static Parsed? Parse(object? v)
    {
        if (v is not string text)
            return null;
        var t = text.Trim();
        if (DateOnlyText().IsMatch(t))
            return DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? new Day(d) : null;
        if (!MomentText().IsMatch(t))
            return null;
        // A moment without an offset is UTC.
        var withOffset = Offset().IsMatch(t) ? t : t.Replace(' ', 'T') + "Z";
        return DateTimeOffset.TryParse(withOffset, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at) ? new Moment(at.ToUniversalTime()) : null;
    }

    private static string Text(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Text(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    private static DateTime Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Zone).DateTime;
    private static DateOnly DayOf(Parsed p) => p is Day d ? d.Value : DateOnly.FromDateTime(Local(((Moment)p).Value));

    private static int? Whole(object? n) => n switch
    {
        double d when double.IsFinite(d) => (int)Math.Truncate(d),
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) => (int)Math.Truncate(d),
        _ => null
    };

    /// <summary>The day today, in <see cref="Zone"/>: YYYY-MM-DD.</summary>
    public static string Today() => Text(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), Zone).DateTime));

    /// <summary>This moment, in UTC.</summary>
    public static string Now() => Text(Clock.GetUtcNow());

    /// <summary>today or now, by name; null for any other name.</summary>
    public static string? Named(string name) => name switch { "today" => Today(), "now" => Now(), _ => null };

    /// <summary>Days or months added; a date stays a date, a moment a moment (its UTC time kept).</summary>
    public static string? Add(object? v, object? amount, bool months)
    {
        if (Parse(v) is not { } p || Whole(amount) is not { } n)
            return null;
        return p switch
        {
            Day d => Text(months ? d.Value.AddMonths(n) : d.Value.AddDays(n)),
            Moment m => Text(months ? m.Value.AddMonths(n) : m.Value.AddDays(n)),
            _ => null
        };
    }

    private static DateOnly First(DateOnly d, string unit) => unit switch
    {
        "month" => new DateOnly(d.Year, d.Month, 1),
        "year" => new DateOnly(d.Year, 1, 1),
        "week" => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)),
        _ => d
    };

    private static DateOnly Next(DateOnly d, string unit) => unit switch
    {
        "month" => First(d, unit).AddMonths(1),
        "year" => new DateOnly(d.Year + 1, 1, 1),
        "week" => First(d, unit).AddDays(7),
        _ => d.AddDays(1)
    };

    /// <summary>The first (or last) day of the day, week (from Monday), month or year a date is in; for a moment, that moment in <see cref="Zone"/>.</summary>
    public static string? Bound(object? v, object? unitText, bool end)
    {
        if (Parse(v) is not { } p || unitText is not string u || u.ToLowerInvariant() is not ("day" or "week" or "month" or "year") || u.ToLowerInvariant() is not { } unit)
            return null;
        if (p is Day d)
            return Text(end ? Next(d.Value, unit).AddDays(-1) : First(d.Value, unit));
        var day = DayOf(p);
        var midnight = (end ? Next(day, unit) : First(day, unit)).ToDateTime(TimeOnly.MinValue);
        var at = new DateTimeOffset(midnight, Zone.GetUtcOffset(midnight));
        return Text(end ? at.AddSeconds(-1) : at);
    }

    /// <summary>Whole days from one date to another.</summary>
    public static double? DaysBetween(object? a, object? b)
        => Parse(a) is { } x && Parse(b) is { } y ? DayOf(y).DayNumber - DayOf(x).DayNumber : null;

    /// <summary>A date in a pattern (yyyy, MM, dd, MMM, MMMM, HH, hh, mm, ss, tt; text in quotes kept); a moment's in <see cref="Zone"/>.</summary>
    public static string Format(object? v, object? pattern)
    {
        if (Parse(v) is not { } p || pattern is not string text)
            return string.Empty;
        var at = p is Moment m ? Local(m.Value) : DayOf(p).ToDateTime(TimeOnly.MinValue);
        var parts = new Dictionary<string, string>
        {
            ["yyyy"] = at.Year.ToString("0000", CultureInfo.InvariantCulture), ["yy"] = (at.Year % 100).ToString("00", CultureInfo.InvariantCulture),
            ["MMMM"] = at.ToString("MMMM", CultureInfo.InvariantCulture), ["MMM"] = at.ToString("MMM", CultureInfo.InvariantCulture),
            ["MM"] = at.Month.ToString("00", CultureInfo.InvariantCulture), ["M"] = at.Month.ToString(CultureInfo.InvariantCulture),
            ["dd"] = at.Day.ToString("00", CultureInfo.InvariantCulture), ["d"] = at.Day.ToString(CultureInfo.InvariantCulture),
            ["HH"] = at.Hour.ToString("00", CultureInfo.InvariantCulture), ["H"] = at.Hour.ToString(CultureInfo.InvariantCulture),
            ["hh"] = (at.Hour % 12 == 0 ? 12 : at.Hour % 12).ToString("00", CultureInfo.InvariantCulture),
            ["h"] = (at.Hour % 12 == 0 ? 12 : at.Hour % 12).ToString(CultureInfo.InvariantCulture),
            ["mm"] = at.Minute.ToString("00", CultureInfo.InvariantCulture), ["ss"] = at.Second.ToString("00", CultureInfo.InvariantCulture),
            ["tt"] = at.Hour < 12 ? "AM" : "PM"
        };
        return Tokens().Replace(text, t => t.Value.StartsWith('\'') ? t.Value[1..^1] : parts[t.Value]);
    }
}
