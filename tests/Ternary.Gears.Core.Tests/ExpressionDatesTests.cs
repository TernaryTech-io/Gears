using Ternary.Gears.Expressions;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Page-Records-Plan step 1, on the server's side alone: today and now by the clock, and a
/// moment's day in the time zone a call sets (UTC otherwise). The cases both sides share are in
/// ExpressionCases.json (the Pipelines tests' ExpressionTests).
/// </summary>
[Collection(nameof(ExpressionDatesTests))]
[CollectionDefinition(nameof(ExpressionDatesTests), DisableParallelization = true)]
public class ExpressionDatesTests
{
    private sealed class FixedClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    private static object? Run(string text, Func<string, object?>? names = null) => Expressions.Expressions.Evaluate(text, names ?? (_ => null));

    private static T At<T>(string utc, Func<T> body)
    {
        var before = ExpressionDates.Clock;
        ExpressionDates.Clock = new FixedClock(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            return body();
        }
        finally
        {
            ExpressionDates.Clock = before;
        }
    }

    [Fact]
    public void Today_and_now_are_the_clocks_in_UTC_unless_a_zone_is_set()
    {
        Assert.Equal("2026-11-27", At("2026-11-27T03:00:00Z", () => Run("{{ today }}")));
        Assert.Equal("2026-11-27T03:00:00Z", At("2026-11-27T03:00:00Z", () => Run("{{ now }}")));
        using (ExpressionDates.InZone(TimeZoneInfo.FindSystemTimeZoneById("America/New_York")))
        {
            // 03:00 UTC is still the 26th in New York.
            Assert.Equal("2026-11-26", At("2026-11-27T03:00:00Z", () => Run("{{ today }}")));
            Assert.Equal("2026-11-27T03:00:00Z", At("2026-11-27T03:00:00Z", () => Run("{{ now }}")));
            Assert.Equal("2026-11-01", At("2026-11-27T03:00:00Z", () => Run("{{ startOf(today, 'month') }}")));
        }
        // Out of the zone's using, UTC again.
        Assert.Equal("2026-11-27", At("2026-11-27T03:00:00Z", () => Run("{{ today }}")));
    }

    [Fact]
    public void A_moments_day_is_the_zones()
    {
        Assert.Equal("2026-11-27T00:00:00Z", Run("{{ startOf('2026-11-27T03:00:00Z', 'day') }}"));
        Assert.Equal("2026-11-30T23:59:59Z", Run("{{ endOf('2026-11-27T03:00:00Z', 'month') }}"));
        Assert.Equal("2026-11-27 03:00", Run("{{ formatDate('2026-11-27T03:00:00Z', 'yyyy-MM-dd HH:mm') }}"));
        using (ExpressionDates.InZone(TimeZoneInfo.FindSystemTimeZoneById("America/New_York")))
        {
            // The 26th's midnight in New York (UTC-5 in November) is 05:00 UTC.
            Assert.Equal("2026-11-26T05:00:00Z", Run("{{ startOf('2026-11-27T03:00:00Z', 'day') }}"));
            Assert.Equal("2026-11-27T04:59:59Z", Run("{{ endOf('2026-11-27T03:00:00Z', 'day') }}"));
            Assert.Equal("2026-11-26 10:00 PM", Run("{{ formatDate('2026-11-27T03:00:00Z', 'yyyy-MM-dd hh:mm tt') }}"));
            Assert.Equal(1.0, Run("{{ daysBetween('2026-11-27T03:00:00Z', '2026-11-27T12:00:00Z') }}"));
            // A date alone has no zone.
            Assert.Equal("2026-11-30", Run("{{ endOf('2026-11-27', 'month') }}"));
        }
    }

    [Fact]
    public void A_name_the_expression_reads_wins_over_the_dates()
        => Assert.Equal("mine", Run("{{ today }}", name => name == "today" ? "mine" : null));

    [Fact]
    public void The_pages_checker_knows_the_date_functions_and_names()
    {
        var scope = new ExpressionScope(new Dictionary<string, PageComponent>(), [], [], [], []);
        Assert.Null(PageExpressions.Check("{{ addDays(today, -30) }}", scope, true));
        Assert.Null(PageExpressions.Check("{{ formatDate(startOf(now, 'month'), 'MMM yyyy') }}", scope, true));
        Assert.Contains("addMonths takes 2", PageExpressions.Check("{{ addMonths(today) }}", scope, true));
    }
}
