using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Pipelines;

/// <summary>What a profile compares values with (decision 39): a model's or shape's properties.</summary>
public sealed record ProfileTarget(string Name, IReadOnlyList<ProfileTargetProperty> Properties);

/// <summary>A target property: its type, whether it's required, and its longest text.</summary>
public sealed record ProfileTargetProperty(string Name, Type Type, bool Required, int? MaxLength);

/// <summary>
/// How many distinct values and formats a profile lists for each property, so a column of ids
/// doesn't make a row for every value: past the limit they're counted as <see cref="ProfileKind.Other"/>.
/// One per run and node in a worker (<see cref="For"/>), or per profile on the server.
/// </summary>
public sealed class ProfileLimits
{
    public const int MaxValues = 100;
    public const int MaxFormats = 30;

    private readonly Dictionary<(string, ProfileKind), HashSet<string>> _admitted = [];
    private static readonly ConcurrentDictionary<(Guid, string), ProfileLimits> Running = new();

    /// <summary>A run's node's limits in this process (each worker lists its own first values).</summary>
    public static ProfileLimits For(Guid runId, string nodeId)
    {
        // A long-running worker sees many runs: start again rather than grow.
        if (Running.Count > 2000)
            Running.Clear();
        return Running.GetOrAdd((runId, nodeId), _ => new ProfileLimits());
    }

    /// <summary>Whether a value (or format) of a property is listed: it already is, or there's room.</summary>
    public bool Admit(string property, ProfileKind kind, string key)
    {
        lock (_admitted)
        {
            if (!_admitted.TryGetValue((property, kind), out var keys))
                _admitted[(property, kind)] = keys = new HashSet<string>(StringComparer.Ordinal);
            if (keys.Contains(key))
                return true;
            if (keys.Count >= (kind == ProfileKind.Format ? MaxFormats : MaxValues))
                return false;
            keys.Add(key);
            return true;
        }
    }
}

/// <summary>
/// Profiles values for Analyze (decision 38): per property, whether it's there, empty or null,
/// its common values and formats, its range and lengths, and (with a target) the values that
/// won't fit it.
/// </summary>
public static class ValueProfiler
{
    /// <summary>How much of a value or format a profile keeps.</summary>
    public const int KeyLength = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The measures of one item's values, against the target when there is one.</summary>
    public static IEnumerable<(string Property, ProfileKind Kind, string Key)> Profile(JsonObject values, ProfileTarget? target, ProfileLimits limits)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            var property = target?.Properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            // A target's own name for it, so the source's and the target's line up.
            var shown = property?.Name ?? name;
            seen.Add(shown);
            foreach (var measure in Measure(shown, value, property, limits))
                yield return measure;
            if (target is not null && property is null)
                yield return (shown, ProfileKind.Misfit, $"Not in {target.Name}");
        }
        // The target's properties the item doesn't have.
        if (target is not null)
            foreach (var property in target.Properties.Where(p => !seen.Contains(p.Name)))
                foreach (var measure in Measure(property.Name, null, property, limits))
                    yield return measure;
    }

    private static IEnumerable<(string, ProfileKind, string)> Measure(string name, JsonNode? value, ProfileTargetProperty? target, ProfileLimits limits)
    {
        yield return (name, ProfileKind.Seen, "");
        if (value is null || value.GetValueKind() == JsonValueKind.Null)
        {
            yield return (name, ProfileKind.Null, "");
            if (target is { Required: true })
                yield return (name, ProfileKind.Misfit, "Missing, but required");
            yield break;
        }

        string text;
        if (value is JsonValue v && v.TryGetValue<string>(out var s))
        {
            text = s;
            if (string.IsNullOrWhiteSpace(s))
            {
                yield return (name, ProfileKind.Empty, "");
                if (target is { Required: true })
                    yield return (name, ProfileKind.Misfit, "Empty, but required");
            }
            var length = s.Length.ToString(CultureInfo.InvariantCulture);
            yield return (name, ProfileKind.MinLength, length);
            yield return (name, ProfileKind.MaxLength, length);
            if (s.Length > 0 && s.Length <= 40)
            {
                var format = Format(s);
                // Past the limit, counted as Other under "format" (values' Other has no key).
                yield return limits.Admit(name, ProfileKind.Format, format) ? (name, ProfileKind.Format, format) : (name, ProfileKind.Other, "format");
            }
            if (decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                // A number in text: its range is a number's.
                var key = number.ToString(CultureInfo.InvariantCulture);
                yield return (name, ProfileKind.Min, key);
                yield return (name, ProfileKind.Max, key);
            }
            else if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) && LooksLikeDate(s))
            {
                // A date alone without its midnight; both sort as text.
                var key = date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                yield return (name, ProfileKind.Min, key);
                yield return (name, ProfileKind.Max, key);
            }
        }
        else
        {
            text = value.ToJsonString();
            if (value.GetValueKind() == JsonValueKind.Number)
            {
                yield return (name, ProfileKind.Min, text);
                yield return (name, ProfileKind.Max, text);
            }
        }

        var cut = text.Length > KeyLength ? text[..KeyLength] : text;
        yield return limits.Admit(name, ProfileKind.Value, cut) ? (name, ProfileKind.Value, cut) : (name, ProfileKind.Other, "");

        if (target is not null && Misfit(value, target) is { } why)
            yield return (name, ProfileKind.Misfit, why);
    }

    /// <summary>Why a value won't fit a target property; null when it will.</summary>
    public static string? Misfit(JsonNode value, ProfileTargetProperty target)
    {
        var type = Nullable.GetUnderlyingType(target.Type) ?? target.Type;
        if (type == typeof(string))
        {
            var text = value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
            return target.MaxLength is { } max && text.Length > max ? $"Longer than {max}" : null;
        }
        try
        {
            value.Deserialize(target.Type, Json);
            return null;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            // Text that reads as the type: "42" for an Int, "2026-01-31" for a date.
            if (value is JsonValue v && v.TryGetValue<string>(out var s))
            {
                if (string.IsNullOrWhiteSpace(s))
                    return null;
                try
                {
                    if (TypeDescriptor.GetConverter(type).ConvertFromInvariantString(s.Trim()) is not null)
                        return null;
                }
                catch (Exception) { }
            }
            return $"Not {Article(Describe(type))}";
        }
    }

    /// <summary>A text's format: digits as 9, a run of capitals as A and of small letters as a, the rest as it is.</summary>
    public static string Format(string text)
    {
        var format = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var mark = char.IsDigit(c) ? '9' : char.IsUpper(c) ? 'A' : char.IsLetter(c) ? 'a' : c;
            if (mark is 'A' or 'a' && format.Length > 0 && format[^1] == mark)
                continue;
            format.Append(mark);
        }
        return format.ToString();
    }

    // Text DateTime reads, that has digits and a date's separator: not "1" or "May".
    private static bool LooksLikeDate(string s) => s.Length >= 6 && s.Count(char.IsDigit) >= 4 && (s.Contains('-') || s.Contains('/'));

    private static string Describe(Type type) => type == typeof(int) || type == typeof(long) || type == typeof(short) ? "whole number"
        : type == typeof(decimal) || type == typeof(double) || type == typeof(float) ? "number"
        : type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) ? "date"
        : type == typeof(bool) ? "yes or no"
        : type == typeof(Guid) ? "GUID"
        : type.Name;

    private static string Article(string noun) => noun.Length > 0 && "aeiouAEIOU".Contains(noun[0]) ? $"an {noun}" : $"a {noun}";

    /// <summary>Whether a kind keeps the extreme seen (with its key) rather than a count per key.</summary>
    public static bool IsExtreme(ProfileKind kind) => kind is ProfileKind.Min or ProfileKind.Max or ProfileKind.MinLength or ProfileKind.MaxLength;

    /// <summary>Whether <paramref name="candidate"/> is further out than <paramref name="current"/> for an extreme kind.</summary>
    public static bool Beyond(ProfileKind kind, string candidate, string current)
    {
        var order = Compare(candidate, current);
        return kind is ProfileKind.Min or ProfileKind.MinLength ? order < 0 : order > 0;
    }

    // Numbers as numbers, dates as dates (their keys are sortable), the rest as text.
    private static int Compare(string a, string b)
        => decimal.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            ? x.CompareTo(y)
            : double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var q)
                ? p.CompareTo(q)
                : string.CompareOrdinal(a, b);

    /// <summary>
    /// Tallies added up: counts summed per key; for the extremes, the furthest key with the
    /// counts summed.
    /// </summary>
    public static IReadOnlyList<ProfileTally> Merge(IEnumerable<ProfileTally> tallies)
    {
        var sums = new Dictionary<(Guid, string, string, ProfileKind, string), int>();
        var extremes = new Dictionary<(Guid, string, string, ProfileKind), (string Key, int Count)>();
        foreach (var t in tallies)
        {
            if (IsExtreme(t.Kind))
            {
                var key = (t.RunId, t.NodeId, t.Property, t.Kind);
                extremes[key] = extremes.TryGetValue(key, out var e)
                    ? (Beyond(t.Kind, t.Key, e.Key) ? t.Key : e.Key, e.Count + t.Count)
                    : (t.Key, t.Count);
            }
            else
            {
                var key = (t.RunId, t.NodeId, t.Property, t.Kind, t.Key);
                sums[key] = sums.GetValueOrDefault(key) + t.Count;
            }
        }
        return [.. sums.Select(s => new ProfileTally(s.Key.Item1, s.Key.Item2, s.Key.Item3, s.Key.Item4, s.Key.Item5, s.Value)),
            .. extremes.Select(e => new ProfileTally(e.Key.Item1, e.Key.Item2, e.Key.Item3, e.Key.Item4, e.Value.Key, e.Value.Count))];
    }
}

/// <summary>A value (or format, or reason) and how many had it.</summary>
public sealed record ValueCount(string Value, int Count);

/// <summary>
/// A property's profile, as the Studio shows it: how many items had it, and of those how many
/// were null or empty; its listed values (most common first) and how many more there were; its
/// formats; its range and lengths; the values that won't fit the target; and what needs attention.
/// </summary>
public sealed record PropertyProfile(string Property, int Seen, int Null, int Empty, IReadOnlyList<ValueCount> Common, int Distinct, int Others,
    IReadOnlyList<ValueCount> Formats, string? Min, string? Max, int? MinLength, int? MaxLength, IReadOnlyList<ValueCount> Misfits,
    IReadOnlyList<string> Attention);

/// <summary>Builds <see cref="PropertyProfile"/>s from a profile's tallies.</summary>
public static class ProfileReport
{
    /// <summary>The most common values (and formats) a property's profile lists.</summary>
    public const int Shown = 10;

    /// <summary>Each property's profile, those needing attention first, then by name.</summary>
    public static IReadOnlyList<PropertyProfile> Properties(IEnumerable<ProfileTally> tallies)
        => [.. ValueProfiler.Merge(tallies).GroupBy(t => t.Property, StringComparer.OrdinalIgnoreCase)
            .Select(g => Property(g.Key, [.. g]))
            .OrderBy(p => p.Attention.Count == 0).ThenBy(p => p.Property, StringComparer.OrdinalIgnoreCase)];

    private static PropertyProfile Property(string name, List<ProfileTally> tallies)
    {
        int Sum(ProfileKind kind, string? key = null) => tallies.Where(t => t.Kind == kind && (key is null || t.Key == key)).Sum(t => t.Count);
        string? Extreme(ProfileKind kind) => tallies.FirstOrDefault(t => t.Kind == kind)?.Key;
        int? Length(ProfileKind kind) => Extreme(kind) is { } k && int.TryParse(k, out var n) ? n : null;
        List<ValueCount> Top(ProfileKind kind, int take = int.MaxValue) => [.. tallies.Where(t => t.Kind == kind)
            .OrderByDescending(t => t.Count).ThenBy(t => t.Key, StringComparer.Ordinal).Take(take).Select(t => new ValueCount(t.Key, t.Count))];

        var seen = Sum(ProfileKind.Seen);
        var nulls = Sum(ProfileKind.Null);
        var empty = Sum(ProfileKind.Empty);
        var values = Top(ProfileKind.Value);
        var formats = Top(ProfileKind.Format);
        var misfits = Top(ProfileKind.Misfit);
        var attention = new List<string>();
        foreach (var misfit in misfits)
            attention.Add($"{misfit.Count:N0} {(misfit.Count == 1 ? "value" : "values")}: {misfit.Value.ToLowerInvariant()}.");
        var missing = nulls + empty;
        if (missing > 0 && missing < seen && !misfits.Any(m => m.Value.Contains("required", StringComparison.OrdinalIgnoreCase)))
            attention.Add($"{Percent(missing, seen)} empty or missing.");
        var formatted = formats.Sum(f => f.Count) + Sum(ProfileKind.Other, "format");
        if (formats.Count > 1 && formats[0].Count < formatted * 0.9)
            attention.Add($"{formats.Count + (Sum(ProfileKind.Other, "format") > 0 ? "+" : "")} formats: the most common is {Percent(formats[0].Count, formatted)} of them.");
        return new PropertyProfile(name, seen, nulls, empty, [.. values.Take(Shown)], values.Count, Sum(ProfileKind.Other, ""), [.. formats.Take(Shown)],
            Extreme(ProfileKind.Min), Extreme(ProfileKind.Max), Length(ProfileKind.MinLength), Length(ProfileKind.MaxLength), misfits, attention);
    }

    private static string Percent(int part, int whole) => whole == 0 ? "0%" : part * 100 / whole is var p && p == 0 ? "under 1%" : $"{p}%";
}
