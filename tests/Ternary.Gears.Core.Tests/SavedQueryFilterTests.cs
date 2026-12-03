using Ternary.Data.Query;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// A saved builder query on a page runs as the Query Builder runs it: conditions still without
/// their value are left out, rather than refused ("Contains on Title needs a value.").
/// </summary>
public class SavedQueryFilterTests
{
    private static FilterCondition Condition(FilterOperator op, string? value = null, params string[] values)
        => new() { Field = "Title", Operator = op, Value = value, Values = values.Length > 0 ? [.. values] : null };

    [Fact]
    public void Unfinished_conditions_and_the_groups_they_empty_are_left_out()
    {
        var filter = new FilterGroup
        {
            Logic = FilterLogic.And,
            Children =
            [
                Condition(FilterOperator.Contains, ""),
                Condition(FilterOperator.Contains, "   "),
                Condition(FilterOperator.Equals, "Done"),
                Condition(FilterOperator.IsEmpty),
                Condition(FilterOperator.Between, null, "1", ""),
                Condition(FilterOperator.Between, null, "1", "5"),
                Condition(FilterOperator.In, null, " "),
                Condition(FilterOperator.In, null, "a", ""),
                new FilterGroup { Logic = FilterLogic.Or, Children = [Condition(FilterOperator.StartsWith)] },
                new FilterGroup { Logic = FilterLogic.Or, Children = [Condition(FilterOperator.StartsWith), Condition(FilterOperator.EndsWith, "x")] }
            ]
        };

        var complete = PageDataService.Complete(filter)!;

        Assert.Equal(FilterLogic.And, complete.Logic);
        Assert.Equal(5, complete.Children.Count);
        Assert.Equal([FilterOperator.Equals, FilterOperator.IsEmpty, FilterOperator.Between, FilterOperator.In],
            complete.Children.OfType<FilterCondition>().Select(c => c.Operator));
        var inner = Assert.IsType<FilterGroup>(complete.Children[4]);
        Assert.Equal(FilterLogic.Or, inner.Logic);
        Assert.Equal(FilterOperator.EndsWith, Assert.IsType<FilterCondition>(Assert.Single(inner.Children)).Operator);
        Assert.Null(PageDataService.Complete(null));
    }
}
