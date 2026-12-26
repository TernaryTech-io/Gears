using System.Text.Json.Nodes;
using Gears.Expressions;

namespace Gears.Pipelines.Tests;

/// <summary>
/// Automation A4, step 4: the {{ }} expressions on the server give the same result as the
/// Studio's for every shared case (ExpressionCases.json, which src/Studio's
/// <c>npm run test:expressions</c> runs against expressions.ts), and format and date show values
/// in the invariant culture.
/// </summary>
public sealed class ExpressionTests
{
    private static readonly JsonObject Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ExpressionCases.json")))!.AsObject();

    public static TheoryData<string> Expressions()
        => [.. Cases["cases"]!.AsArray().Select(c => (string)c!["expression"]!)];

    [Theory]
    [MemberData(nameof(Expressions))]
    public void A_shared_case_gives_the_same_result(string expression)
    {
        var expected = Cases["cases"]!.AsArray().First(c => (string)c!["expression"]! == expression)!;
        var names = Gears.Expressions.Expressions.NamesOf(Cases["names"]!.AsObject());
        // record('Model', key, 'Source'?): the cases' records, by Source/Model then key.
        RecordReader records = (model, key, source) => Cases["records"]?[source is null ? model : $"{source}/{model}"]?[key] is { } found
            ? Gears.Expressions.Expressions.FromJson(found) : null;
        if (expected["error"] is { } error)
        {
            var thrown = Assert.Throws<ExpressionException>(() => Gears.Expressions.Expressions.Evaluate(expression, names, records));
            Assert.Contains((string)error!, thrown.Message);
            Assert.NotNull(Gears.Expressions.Expressions.Check(expression));
            return;
        }
        var result = Gears.Expressions.Expressions.ToJson(Gears.Expressions.Expressions.Evaluate(expression, names, records));
        Assert.Equal(expected["result"]?.ToJsonString() ?? "null", result?.ToJsonString() ?? "null");
    }

    [Fact]
    public void Format_and_date_use_the_invariant_culture_on_the_server()
    {
        var names = Gears.Expressions.Expressions.NamesOf(new JsonObject { ["total"] = 1234.5, ["since"] = "2026-01-31", ["at"] = "2026-01-31T14:05:00" });
        object? Run(string text) => Gears.Expressions.Expressions.Evaluate(text, names);
        Assert.Equal("1,234.5", Run("{{ format(total) }}"));
        Assert.Equal("1,234.50", Run("{{ format(total, 2) }}"));
        Assert.Equal("Jan 31, 2026", Run("{{ date(since) }}"));
        Assert.Equal("2:05 PM", Run("{{ date(at, 'time') }}"));
        Assert.Equal("", Run("{{ date(missing) }}"));
        Assert.True(Gears.Expressions.Expressions.Test("{{ total > 1000 && since }}", names));
        Assert.True(Gears.Expressions.Expressions.Has("a {{ b }}"));
        Assert.Null(Gears.Expressions.Expressions.Check("{{ total }}"));
    }
}
