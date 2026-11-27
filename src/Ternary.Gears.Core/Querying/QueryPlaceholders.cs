using System.Globalization;
using System.Text.Json;
using Ternary.Data.Query;
using Ternary.Gears.Expressions;

namespace Ternary.Gears.Querying;

/// <summary>
/// Who reads a query, for its placeholders (Page-Records-Plan step 4): the signed-in person (their
/// id, name, email and User Groups in the environment) and the time zone their days are in.
/// </summary>
public sealed record QueryReader(string Id, string? Name, string? Email, IReadOnlyList<string> Groups, TimeZoneInfo? Zone = null)
{
    /// <summary>A time zone by its IANA or Windows id; null for none, or one this machine doesn't know.</summary>
    public static TimeZoneInfo? ZoneOf(string? id)
        => !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var zone) ? zone : null;
}

/// <summary>
/// A saved query's (or the Query Builder's) filter values with <c>{{ }}</c> in them, worked out on
/// the server for the person reading, each time it's read (Page-Records-Plan step 4):
/// <c>{{ user.email }}</c>, <c>{{ user.id }}</c>, <c>{{ includes(user.groups, 'Finance') }}</c>, and
/// dates (<c>{{ addDays(today, -30) }}</c>) in the reader's time zone. The browser never says who's
/// reading. A value that comes out empty leaves its condition out, as a page's filters do.
/// </summary>
public static class QueryPlaceholders
{
    /// <summary>Whether a query has a placeholder in a filter value.</summary>
    public static bool Has(QueryModel query) => query.Filter is { } filter && Conditions(filter).Any(c => Holds(c.Value) || (c.Values ?? []).Any(Holds));

    private static bool Holds(string? value) => value is not null && value.Contains("{{", StringComparison.Ordinal);

    private static IEnumerable<FilterCondition> Conditions(FilterGroup group)
        => group.Children.SelectMany(c => c switch { FilterCondition condition => [condition], FilterGroup inner => Conditions(inner), _ => [] });

    /// <summary>
    /// A copy of <paramref name="query"/> with its placeholders worked out for <paramref name="reader"/>
    /// (the query itself unchanged); one without any comes back as it is.
    /// </summary>
    /// <exception cref="GearsException">A placeholder doesn't read, or names what isn't there.</exception>
    public static QueryModel Resolve(QueryModel query, QueryReader reader)
    {
        if (!Has(query))
            return query;
        var copy = JsonSerializer.Deserialize<QueryModel>(JsonSerializer.Serialize(query))!;
        var user = new Dictionary<string, object?>
        {
            ["id"] = reader.Id, ["name"] = reader.Name, ["email"] = reader.Email,
            ["groups"] = reader.Groups.Select(g => (object?)g).ToList()
        };
        object? Names(string name) => name == "user" ? user : null;
        using (ExpressionDates.InZone(reader.Zone ?? TimeZoneInfo.Utc))
            copy.Filter = Worked(copy.Filter!, Names);
        return copy;
    }

    private static FilterGroup Worked(FilterGroup group, Func<string, object?> names)
    {
        List<FilterNode> kept = [];
        foreach (var child in group.Children)
        {
            if (child is FilterGroup inner)
            {
                var worked = Worked(inner, names);
                if (worked.Children.Count > 0)
                    kept.Add(worked);
                continue;
            }
            if (child is not FilterCondition condition)
            {
                kept.Add(child);
                continue;
            }
            if (Holds(condition.Value))
            {
                var value = Evaluate(condition, condition.Value!, names);
                if (value.Count == 0)
                    continue;
                if (condition.Operator is FilterOperator.In or FilterOperator.NotIn)
                {
                    condition.Values = value;
                    condition.Value = null;
                }
                else
                    condition.Value = value[0];
            }
            if (condition.Values is { Count: > 0 } values && values.Any(Holds))
            {
                List<string> worked = [];
                foreach (var each in values)
                    worked.AddRange(Holds(each) ? Evaluate(condition, each, names) : [each]);
                if (condition.Operator == FilterOperator.Between ? worked.Count != 2 : worked.Count == 0)
                    continue;
                condition.Values = worked;
            }
            kept.Add(condition);
        }
        group.Children = kept;
        return group;
    }

    /// <summary>A placeholder's value as the query takes it: invariant text, a list's each; empty for nothing.</summary>
    private static List<string> Evaluate(FilterCondition condition, string text, Func<string, object?> names)
    {
        object? value;
        try
        {
            value = Expressions.Expressions.Evaluate(text, names);
        }
        catch (ExpressionException e)
        {
            throw new GearsException(GearsError.Validation, $"The filter on {condition.Field}: {e.Message}");
        }
        static string? Text(object? v) => v switch
        {
            null => null,
            string s => s.Trim().Length == 0 ? null : s,
            double d => d.ToString(CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => Expressions.Expressions.Display(v)
        };
        return value is List<object?> list ? [.. list.Select(Text).OfType<string>()] : Text(value) is { } one ? [one] : [];
    }
}
