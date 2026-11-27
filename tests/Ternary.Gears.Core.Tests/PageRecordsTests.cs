using System.Text.Json;
using Ternary.Data.Query;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>Page-Records-Plan step 2: one-record data items, the page's record, and their rules and read.</summary>
public class PageRecordsTests
{
    private static PageDocument Page(params DataItem[] items) => new()
    {
        Name = "Project",
        Params = [new() { Name = "id", Type = "text" }],
        Data = [.. items]
    };

    private static DataItem One(string name = "project", string? recordId = "{{ page.params.id }}", bool pageRecord = false)
        => new() { Id = $"d-{name}", Name = name, Model = "Project", One = true, RecordId = recordId, PageRecord = pageRecord };

    private static List<string> Issues(PageDocument page) => [.. PageRules.Validate(page).Select(i => $"{i.Path}: {i.Message}")];

    [Fact]
    public void A_one_record_item_is_a_models_by_a_record_id_that_reads()
    {
        Assert.Empty(Issues(Page(One(pageRecord: true))));
        // Its record, and the page's, are read by expressions elsewhere on the page.
        var page = Page(One(pageRecord: true));
        page.Props["title"] = "{{ project.record.Name }} ({{ page.record.Status }}, {{ project.found }})";
        Assert.Empty(Issues(page));

        Assert.Contains(Issues(Page(One(recordId: null))), i => i.Contains("Say which record it loads"));
        Assert.Contains(Issues(Page(One(recordId: "{{ page.params.nope }}"))), i => i.Contains("data.project.recordId") && i.Contains("has no value nope"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-q", Name = "q", Query = "abc", One = true, RecordId = "1" })), i => i.Contains("not a saved query"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-r", Name = "rows", Model = "Project", RecordId = "1" })), i => i.Contains("Only an item that loads one record"));
    }

    [Fact]
    public void The_pages_record_is_one_of_the_pages_own_items_and_only_one()
    {
        Assert.Contains(Issues(Page(One("a", pageRecord: true), One("b", pageRecord: true))), i => i.Contains("One data item can be the page's record"));
        var page = Page();
        page.Components.Add(new PageComponent
        {
            Id = "c", Type = "container", Name = "box", Layout = new() { X = 0, Y = 0, W = 12, H = 10 }, Data = [One("inside", pageRecord: true)]
        });
        Assert.Contains(Issues(page), i => i.Contains("one of the page's own data items"));
    }

    [Fact]
    public void One_record_is_read_by_its_field_or_none_without_an_id()
    {
        var item = One();
        var by = PageDataService.RecordCondition(item, new Dictionary<string, JsonElement> { [PageDataService.RecordValue] = JsonSerializer.SerializeToElement("42") });
        var condition = Assert.IsType<FilterCondition>(by);
        Assert.Equal(("Id", FilterOperator.Equals, "42"), (condition.Field, condition.Operator, condition.Value));

        item.RecordField = "Code";
        Assert.Equal("Code", Assert.IsType<FilterCondition>(PageDataService.RecordCondition(item,
            new Dictionary<string, JsonElement> { [PageDataService.RecordValue] = JsonSerializer.SerializeToElement(7) })).Field);

        // No id (or an empty one): a condition no record meets.
        foreach (var values in new Dictionary<string, JsonElement>?[] { null, new() { [PageDataService.RecordValue] = JsonSerializer.SerializeToElement("  ") } })
        {
            var none = Assert.IsType<FilterGroup>(PageDataService.RecordCondition(item, values));
            Assert.Equal([FilterOperator.IsEmpty, FilterOperator.IsNotEmpty], none.Children.Cast<FilterCondition>().Select(c => c.Operator));
        }
    }

    [Fact]
    public void Its_record_field_isnt_saved_when_its_the_id()
    {
        var json = JsonSerializer.Serialize(One(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("keyField", json);
        Assert.Contains("\"one\":true", json);
    }

    // ---- Step 3: expression filters ----

    private static DataItem Tasks(params DataFilter[] filters) => new() { Id = "d-tasks", Name = "tasks", Model = "Task", Filters = [.. filters] };

    private static Dictionary<string, JsonElement> Values(params (string Key, object? Value)[] values)
        => values.ToDictionary(v => v.Key, v => JsonSerializer.SerializeToElement(v.Value));

    [Fact]
    public void An_expression_filter_takes_the_value_the_page_sends_for_its_place()
    {
        var item = Tasks(new DataFilter { Field = "Status", Value = "Open" }, new DataFilter { Field = "ProjectId", Expression = "{{ page.record.Id }}" });

        var conditions = PageDataService.ConditionsOf(item, Values(("$expr1", "p-7"))).Cast<FilterCondition>().ToList();
        Assert.Equal([("Status", "Open"), ("ProjectId", "p-7")], conditions.Select(c => (c.Field, c.Value)));
        // A number, and a list for In.
        Assert.Equal("7", PageDataService.ConditionsOf(item, Values(("$expr1", 7))).Cast<FilterCondition>().Last().Value);
        var many = Tasks(new DataFilter { Field = "Status", Operator = FilterOperator.In, Expression = "{{ chosen }}" });
        Assert.Equal(["a", "b"], PageDataService.ConditionsOf(many, Values(("$expr0", new[] { "a", "b" }))).Cast<FilterCondition>().Single().Values);
    }

    [Fact]
    public void An_empty_value_skips_the_filter_shows_no_rows_or_rows_where_its_empty()
    {
        DataFilter Filter(FilterWhenEmpty? when) => new() { Field = "ProjectId", Expression = "{{ page.record.Id }}", WhenEmpty = when };

        Assert.Empty(PageDataService.ConditionsOf(Tasks(Filter(null)), null));
        Assert.Empty(PageDataService.ConditionsOf(Tasks(Filter(FilterWhenEmpty.Skip)), Values(("$expr0", ""))));
        var none = Assert.IsType<FilterGroup>(Assert.Single(PageDataService.ConditionsOf(Tasks(Filter(FilterWhenEmpty.None)), Values(("$expr0", null)))));
        Assert.Equal([FilterOperator.IsEmpty, FilterOperator.IsNotEmpty], none.Children.Cast<FilterCondition>().Select(c => c.Operator));
        var empty = Assert.IsType<FilterCondition>(Assert.Single(PageDataService.ConditionsOf(Tasks(Filter(FilterWhenEmpty.Empty)), null)));
        Assert.Equal(("ProjectId", FilterOperator.IsEmpty), (empty.Field, empty.Operator));
        // A component's value has When empty too.
        var component = Tasks(new DataFilter { Field = "Owner", Component = "picker", WhenEmpty = FilterWhenEmpty.None });
        Assert.IsType<FilterGroup>(Assert.Single(PageDataService.ConditionsOf(component, Values(("picker", "  ")))));
    }

    [Fact]
    public void An_expression_filter_is_checked_as_expressions_are()
    {
        var page = Page(One(pageRecord: true), Tasks(new DataFilter { Field = "ProjectId", Expression = "{{ page.record.Id }}" }));
        Assert.Empty(Issues(page));

        Assert.Contains(Issues(Page(Tasks(new DataFilter { Field = "ProjectId", Expression = "{{ nothing.here }}" }))),
            i => i.Contains("data.tasks.filters[0]") && i.Contains("there's no component, data item or variable named nothing"));
        Assert.Contains(Issues(Page(Tasks(new DataFilter { Field = "ProjectId", Expression = "plain text" }))), i => i.Contains("expression needs {{ }}"));
        Assert.Contains(Issues(Page(Tasks(new DataFilter { Field = "ProjectId", Expression = "{{ page.params.id }}", Component = "x" }))), i => i.Contains("not both"));
        Assert.Contains(Issues(Page(Tasks(new DataFilter { Field = "ProjectId", Value = "1", WhenEmpty = FilterWhenEmpty.None }))), i => i.Contains("takes a fixed value"));
    }
}
