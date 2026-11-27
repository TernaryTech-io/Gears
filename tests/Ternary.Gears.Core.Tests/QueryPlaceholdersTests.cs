using Ternary.Data.Query;
using Ternary.Gears.Expressions;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Page-Records-Plan step 4: a query's filter values with placeholders, worked out on the server
/// for the person reading (who they are, their groups, today where they are).
/// </summary>
[Collection(nameof(ExpressionDatesTests))]
public class QueryPlaceholdersTests
{
    private sealed class FixedClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    private static readonly QueryReader Alan = new("u-7", "Alan Turing", "alan@example.com", ["Finance", "Audit"]);

    private static QueryModel Query(params FilterNode[] conditions) => new() { Source = "Task", Filter = new FilterGroup { Logic = FilterLogic.And, Children = [.. conditions] } };

    private static FilterCondition Where(string field, string? value, FilterOperator op = FilterOperator.Equals, List<string>? values = null)
        => new() { Field = field, Operator = op, Value = value, Values = values };

    private static List<FilterCondition> Conditions(QueryModel q) => [.. q.Filter!.Children.OfType<FilterCondition>()];

    [Fact]
    public void Who_reads_it_fills_its_placeholders_and_the_query_itself_is_left_as_it_was()
    {
        var query = Query(Where("Owner", "{{ user.email }}"), Where("OwnerId", "{{ user.id }}"), Where("Status", "Open"), Where("Label", "{{ user.name }}'s"));

        var worked = QueryPlaceholders.Resolve(query, Alan);

        Assert.Equal(["alan@example.com", "u-7", "Open", "Alan Turing's"], Conditions(worked).Select(c => c.Value));
        Assert.Equal("{{ user.email }}", Conditions(query)[0].Value);
        // A query without any comes back as it is.
        var plain = Query(Where("Status", "Open"));
        Assert.Same(plain, QueryPlaceholders.Resolve(plain, Alan));
    }

    [Fact]
    public void A_list_fills_is_any_of_and_an_empty_value_leaves_its_condition_out()
    {
        var worked = QueryPlaceholders.Resolve(Query(Where("Team", "{{ user.groups }}", FilterOperator.In)), Alan);
        Assert.Equal(["Finance", "Audit"], Conditions(worked).Single().Values);

        var nobody = new QueryReader("u-8", null, null, []);
        var emptied = QueryPlaceholders.Resolve(Query(Where("Owner", "{{ user.email }}"), Where("Status", "Open"),
            new FilterGroup { Logic = FilterLogic.Or, Children = [Where("Team", "{{ user.groups }}", FilterOperator.In)] }), nobody);
        // The emptied group goes too.
        Assert.Equal(["Status"], emptied.Filter!.Children.Select(c => ((FilterCondition)c).Field));
    }

    [Fact]
    public void Dates_are_the_readers_today_in_their_zone()
    {
        var before = ExpressionDates.Clock;
        ExpressionDates.Clock = new FixedClock(DateTimeOffset.Parse("2026-11-27T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            var query = Query(Where("Due", "{{ addDays(today, -30) }}", FilterOperator.GreaterThanOrEqual),
                Where("Due", null, FilterOperator.Between, ["{{ startOf(today, 'month') }}", "{{ endOf(today, 'month') }}"]));
            Assert.Equal("2026-10-28", Conditions(QueryPlaceholders.Resolve(query, Alan))[0].Value);
            Assert.Equal(["2026-11-01", "2026-11-30"], Conditions(QueryPlaceholders.Resolve(query, Alan))[1].Values);
            // In New York it's still the 26th.
            var there = Alan with { Zone = QueryReader.ZoneOf("America/New_York") };
            Assert.Equal("2026-10-27", Conditions(QueryPlaceholders.Resolve(query, there))[0].Value);
            Assert.Null(QueryReader.ZoneOf("Not/AZone"));
        }
        finally
        {
            ExpressionDates.Clock = before;
        }
    }

    [Fact]
    public void A_placeholder_that_doesnt_read_is_refused_with_its_field()
    {
        var refused = Assert.Throws<GearsException>(() => QueryPlaceholders.Resolve(Query(Where("Owner", "{{ user.email ")), Alan));
        Assert.Equal(GearsError.Validation, refused.Error);
        Assert.StartsWith("The filter on Owner:", refused.Message);
    }
}
