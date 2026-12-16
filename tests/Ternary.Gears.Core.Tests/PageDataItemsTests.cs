using System.Text.Json;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pages;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Page format 4's data items (page-data-plan.md Phase 1): Model, Record and Query items on the
/// page only, child items kept to their parent's record, the kinds each component takes, components'
/// own filters, and how a Record item and a child item are read.
/// </summary>
public class PageDataItemsTests
{
    private static PageDocument Page(params DataItem[] items) => new()
    {
        Name = "Project",
        Params = [new() { Name = "id", Type = "text" }],
        Data = [.. items]
    };

    private static DataItem Record(string name = "project", string? recordId = "{{ page.params.id }}", string model = "Project")
        => new() { Id = $"d-{name}", Name = name, Kind = DataItemKinds.Record, Model = model, RecordId = recordId };

    private static DataItem Rows(string name = "projects", string model = "Project") => new() { Id = $"d-{name}", Name = name, Model = model };

    private static DataItem Child(string name, DataItem parent, string relation, string model, string kind = DataItemKinds.Model)
        => new() { Id = $"d-{name}", Name = name, Kind = kind, Model = model, Parent = parent.Id, Relation = relation };

    private static PageComponent Reading(string type, string name, string item, params DataFilter[] filters) => new()
    {
        Id = $"c-{name}", Type = type, Name = name, Layout = new() { W = 12, H = 10 },
        Props = { ["data"] = JsonSerializer.SerializeToNode(new DataBinding { Item = item, Filters = [.. filters] }, PageDataService.Json) }
    };

    private static List<string> Issues(PageDocument page) => [.. PageRules.Validate(page).Select(i => $"{i.Path}: {i.Message}")];

    // ---- Kinds ----

    [Fact]
    public void A_handler_sets_a_record_items_record_and_only_a_record_items()
    {
        static ComponentEventHandler Set(string target) => new()
        {
            Id = "h", Event = "rowClick", Action = ComponentCatalog.ControlComponent, Target = target, Method = PageRules.SetRecord,
            Params = { ["id"] = "{{ peopleTable.selectedRow.Id }}" }
        };
        PageDocument With(ComponentEventHandler handler, params DataItem[] items)
        {
            var page = Page(items);
            page.Components.Add(Reading("table", "peopleTable", "projects"));
            page.Components[0].Events.Add(handler);
            return page;
        }
        var record = Record(recordId: null);
        Assert.Empty(Issues(With(Set("project"), record, Rows())));
        Assert.Contains(Issues(With(Set("projects"), record, Rows())), i => i.Contains("projects is a Model item: only a Record item has a record to set"));
        Assert.Contains(Issues(With(Set("projectClient"), record, Rows(), Child("projectClient", record, "Client", "Client", DataItemKinds.Record))),
            i => i.Contains("projectClient is a child item"));
        var noId = Set("project");
        noId.Params.Clear();
        Assert.Contains(Issues(With(noId, record, Rows())), i => i.Contains("project.setRecord needs id"));
    }

    [Fact]
    public void A_record_item_names_its_record_by_an_expression_that_reads()
    {
        var page = Page(Record());
        page.Props["title"] = "{{ project.record.Name }} ({{ project.found }})";
        Assert.Empty(Issues(page));

        // Without a Record id it reads none, until a handler sets its record.
        Assert.Empty(Issues(Page(Record(recordId: null))));
        Assert.Contains(Issues(Page(Record(recordId: "{{ page.params.nope }}"))), i => i.Contains("data.project.recordId") && i.Contains("has no value nope"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-r", Name = "rows", Model = "Project", RecordId = "1" })), i => i.Contains("Only a Record item has a Record id"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-x", Name = "x", Kind = "list", Model = "Project" })), i => i.Contains("Its kind must be model, record, query"));
    }

    [Fact]
    public void Each_kind_gives_expressions_its_own_state_and_the_page_has_no_record()
    {
        var page = Page(Record(), Rows());
        page.Props["title"] = "{{ projects.total }} {{ projects.loading }} {{ project.record.Name }}";
        Assert.Empty(Issues(page));

        page.Props["title"] = "{{ projects.record.Name }}";
        Assert.Contains(Issues(page), i => i.Contains("projects has no value record"));
        page.Props["title"] = "{{ project.total }}";
        Assert.Contains(Issues(page), i => i.Contains("project has no value total"));
        page.Props["title"] = "{{ page.record.Name }}";
        Assert.Contains(Issues(page), i => i.Contains("page has no value record"));
    }

    [Fact]
    public void A_query_item_reads_a_saved_query_alone_and_only_a_model_item_includes()
    {
        Assert.Empty(Issues(Page(new DataItem { Id = "d-q", Name = "mine", Kind = DataItemKinds.Query, Query = "abc" })));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-q", Name = "mine", Kind = DataItemKinds.Query, Query = "abc", Model = "Task" })), i => i.Contains("it has no model"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-q", Name = "mine", Kind = DataItemKinds.Query, Query = "abc", Include = ["Client"] })), i => i.Contains("query's joins"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-m", Name = "rows", Model = "Task", Query = "abc" })), i => i.Contains("reads a model, not a saved query"));
        var record = Record();
        record.Include = ["Client"];
        Assert.Contains(Issues(Page(record)), i => i.Contains("its related records are child items"));
        var rows = Rows();
        rows.Include = ["Client"];
        Assert.Empty(Issues(Page(rows)));
    }

    [Fact]
    public void A_refresh_interval_is_never_or_five_seconds_to_a_day()
    {
        foreach (var seconds in new[] { 0, 5, 86_400 })
            Assert.Empty(Issues(Page(new DataItem { Id = "d-a", Name = "a", Model = "Task", RefreshSeconds = seconds })));
        foreach (var seconds in new[] { 1, -5, 86_401 })
            Assert.Contains(Issues(Page(new DataItem { Id = "d-a", Name = "a", Model = "Task", RefreshSeconds = seconds })), i => i.Contains("refreshes every 5 to 86,400 seconds"));
    }

    [Fact]
    public void It_is_saved_with_its_kind_and_without_what_it_doesnt_set()
    {
        var json = JsonSerializer.Serialize(Rows(), PageRules.Json);
        Assert.Contains("\"kind\": \"model\"", json);
        Assert.DoesNotContain("refreshSeconds", json);
        Assert.DoesNotContain("include", json);
        Assert.DoesNotContain("parent", json);
    }

    [Fact]
    public void Settings_a_data_item_doesnt_have_are_named_not_dropped()
    {
        var page = PageRules.Parse("""
            { "name": "Old", "data": [ { "id": "d1", "name": "jobs", "model": "Job", "one": true, "filters": [], "colour": "red" } ], "components": [] }
            """, "Old.json");
        var issues = Issues(page);
        Assert.Contains(issues, i => i.Contains("has no one: one record is a Record item (kind record), read in expressions as jobs.record"));
        Assert.Contains(issues, i => i.Contains("has no filters: it reads its model whole, and each component that reads it filters"));
        Assert.Contains(issues, i => i.Contains("has no setting colour"));
    }

    // ---- Child items ----

    [Fact]
    public void A_child_item_follows_a_relation_of_a_record_item()
    {
        var project = Record();
        var page = Page(project, Child("projectClient", project, "Client", "Client", DataItemKinds.Record), Child("projectTasks", project, "Tasks", "Task"));
        page.Props["title"] = "{{ projectClient.record.Name }}: {{ projectTasks.total }}";
        Assert.Empty(Issues(page));

        // A child of a child: the client's orders.
        var client = Child("projectClient", project, "Client", "Client", DataItemKinds.Record);
        Assert.Empty(Issues(Page(project, client, Child("clientOrders", client, "Orders", "Order"))));
    }

    [Fact]
    public void A_child_items_parent_is_another_record_item_of_the_page_without_going_round()
    {
        var rows = Rows();
        Assert.Contains(Issues(Page(Child("tasks", Record("gone"), "Tasks", "Task"))), i => i.Contains("isn't one of the page's other data items"));
        Assert.Contains(Issues(Page(rows, Child("tasks", rows, "Tasks", "Task"))), i => i.Contains("child item's parent is a Record item"));

        var a = Record("a");
        var b = Child("b", a, "Parent", "Project", DataItemKinds.Record);
        a.Parent = b.Id;
        a.Relation = "Parent";
        a.RecordId = null;
        Assert.Contains(Issues(Page(a, b)), i => i.Contains("go round in a circle"));

        var noRelation = Child("tasks", Record(), "Tasks", "Task");
        noRelation.Relation = null;
        Assert.Contains(Issues(Page(Record(), noRelation)), i => i.Contains("Say which of its parent's relations"));
        var withId = Child("client", Record(), "Client", "Client", DataItemKinds.Record);
        withId.RecordId = "{{ page.params.id }}";
        Assert.Contains(Issues(Page(Record(), withId)), i => i.Contains("comes from its parent's"));
        Assert.Contains(Issues(Page(new DataItem { Id = "d-r", Name = "r", Model = "Task", Relation = "Tasks" })), i => i.Contains("Only a child item reads a relation"));
    }

    [Fact]
    public void A_child_is_read_by_its_parents_value_or_reads_nothing_without_one()
    {
        // A project's tasks: the task's ProjectId is the project's Id.
        var tasks = new PageDataRelated("Tasks", "Task", true, "Id", "ProjectId");
        Dictionary<string, JsonElement> Sent(object? value) => new() { [PageDataService.ParentValue] = JsonSerializer.SerializeToElement(value) };
        var by = Assert.IsType<FilterCondition>(PageDataService.ParentCondition(tasks, Sent("p-7")));
        Assert.Equal(("ProjectId", FilterOperator.Equals, "p-7"), (by.Field, by.Operator, by.Value));
        // The page sends the parent's record: its field the relation starts from, by name, then in any case.
        Assert.Equal("p-7", PageDataService.ParentValueOf(tasks, Sent(new Dictionary<string, object> { ["Id"] = "p-7", ["Name"] = "Apollo" })));
        Assert.Equal("p-7", PageDataService.ParentValueOf(tasks, Sent(new Dictionary<string, object> { ["id"] = "p-7" })));
        Assert.Equal("12", PageDataService.ParentValueOf(tasks, Sent(new Dictionary<string, object> { ["Id"] = 12 })));
        foreach (var values in new Dictionary<string, JsonElement>?[] { null, Sent(""), Sent(new Dictionary<string, object?> { ["Id"] = null }), Sent(new Dictionary<string, object> { ["Name"] = "x" }) })
        {
            var none = Assert.IsType<FilterGroup>(PageDataService.ParentCondition(tasks, values));
            Assert.Equal([FilterOperator.IsEmpty, FilterOperator.IsNotEmpty], none.Children.Cast<FilterCondition>().Select(c => c.Operator));
        }
    }

    [Fact]
    public void A_record_item_is_read_by_its_field_or_none_without_an_id()
    {
        var item = Record();
        var by = Assert.IsType<FilterCondition>(PageDataService.RecordCondition(item,
            new Dictionary<string, JsonElement> { [PageDataService.RecordValue] = JsonSerializer.SerializeToElement("42") }));
        Assert.Equal(("Id", FilterOperator.Equals, "42"), (by.Field, by.Operator, by.Value));
        item.RecordField = "Code";
        Assert.Equal("Code", Assert.IsType<FilterCondition>(PageDataService.RecordCondition(item,
            new Dictionary<string, JsonElement> { [PageDataService.RecordValue] = JsonSerializer.SerializeToElement(7) })).Field);
        Assert.IsType<FilterGroup>(PageDataService.RecordCondition(item, null));
    }

    /// <summary>A project has one client (who lists its projects) and lists its tasks (single-sided, so each task keeps ProjectId); people and skills list each other.</summary>
    private static ModelDocument Tracker() => new()
    {
        Models =
        [
            new() { Name = "Client", Relations = [new() { Name = "Projects", Kind = RelationKind.HasMany, Target = "Project", InverseProperty = "Client" }] },
            new()
            {
                Name = "Project",
                Relations =
                [
                    new() { Name = "Client", Kind = RelationKind.HasOne, Target = "Client", InverseProperty = "Projects" },
                    new() { Name = "Tasks", Kind = RelationKind.HasMany, Target = "Task" },
                    new() { Name = "Status", Kind = RelationKind.HasOne, Target = "Status", InverseRelation = InverseKind.SingleSided }
                ]
            },
            new() { Name = "Task" },
            new() { Name = "Person", Relations = [new() { Name = "Skills", Kind = RelationKind.HasMany, Target = "Skill", InverseProperty = "People" }] },
            new() { Name = "Skill", Relations = [new() { Name = "People", Kind = RelationKind.HasMany, Target = "Person", InverseProperty = "Skills" }] }
        ],
        Datasets = [new DatasetModel { Name = "Status" }]
    };

    [Fact]
    public void A_models_relations_are_its_has_ones_and_has_manys_by_one_field_each_side()
    {
        var document = Tracker();
        var related = PageDataService.RelatedOf(document.Models.First(m => m.Name == "Project"), document, []);
        Assert.Equal(
            [("Client", "Client", false, "ClientId", "Id"), ("Tasks", "Task", true, "Id", "ProjectId")],
            related.Select(r => (r.Name, r.Target, r.Many, r.Key, r.TargetKey)).OrderBy(r => r.Name));
        // From a task, its project: the key it keeps.
        var back = Assert.Single(PageDataService.RelatedOf(document.Models.First(m => m.Name == "Task"), document, []));
        Assert.Equal(("Project.Tasks", "Project", false, "ProjectId", "Id"), (back.Name, back.Target, back.Many, back.Key, back.TargetKey));
        // A many-to-many isn't one yet, even with its join table.
        JoinTable[] tables = [new("PersonSkill", null, [("Person", "PeopleId"), ("Skill", "SkillsId")])];
        Assert.Empty(PageDataService.RelatedOf(document.Models.First(m => m.Name == "Person"), document, tables));
    }

    // ---- Components ----

    [Fact]
    public void A_form_takes_a_record_item_and_a_table_a_model_or_query_item()
    {
        var page = Page(Record(), Rows(), new DataItem { Id = "d-q", Name = "mine", Kind = DataItemKinds.Query, Query = "abc" });
        page.Components = [Reading("form", "projectForm", "project"), Reading("table", "projectsTable", "projects")];
        page.Components[1].Layout = new() { Y = 10, W = 12, H = 10 };
        Assert.Empty(Issues(page));

        page.Components = [Reading("form", "projectForm", "projects")];
        Assert.Contains(Issues(page), i => i.Contains("A form edits one record: choose a Record item"));
        page.Components = [Reading("table", "projectsTable", "project")];
        Assert.Contains(Issues(page), i => i.Contains("project is a Record item, one record"));
        page.Components = [Reading("table", "projectsTable", "nothing")];
        Assert.Contains(Issues(page), i => i.Contains("There's no data item nothing on the page"));
    }

    [Fact]
    public void A_components_filters_are_checked_where_it_is()
    {
        var page = Page(Record(), Rows("tasks", "Task"));
        page.Components = [Reading("table", "tasksTable", "tasks",
            new DataFilter { Field = "Status", Value = "Open" },
            new DataFilter { Field = "ProjectId", Expression = "{{ project.record.Id }}", WhenEmpty = FilterWhenEmpty.None })];
        Assert.Empty(Issues(page));

        DataFilter[] wrong =
        [
            new() { Field = "ProjectId", Expression = "{{ nothing.here }}" },
            new() { Field = "ProjectId", Expression = "plain text" },
            new() { Field = "ProjectId", Expression = "{{ page.params.id }}", Component = "x" },
            new() { Field = "ProjectId", Value = "1", WhenEmpty = FilterWhenEmpty.None },
            new() { Field = "Owner", Component = "picker" }
        ];
        string[] said = ["there's no component, data item or variable named nothing", "expression needs {{ }}", "not both", "takes a fixed value", "no other component named picker"];
        for (var i = 0; i < wrong.Length; i++)
        {
            page.Components = [Reading("table", "tasksTable", "tasks", wrong[i])];
            Assert.Contains(Issues(page), issue => issue.Contains(said[i]));
        }

        page.Components = [Reading("table", "tasksTable", "tasks", [.. Enumerable.Range(0, 11).Select(n => new DataFilter { Field = "Name", Value = $"{n}" })])];
        Assert.Contains(Issues(page), i => i.Contains("at most 10"));
    }

    [Fact]
    public void A_binding_has_filters_a_sort_and_a_transformer_and_nothing_else()
    {
        var page = Page(Rows("tasks", "Task"));
        var table = Reading("table", "tasksTable", "tasks");
        table.Props["data"]!["transform"] = "return rows";
        page.Components = [table];
        Assert.Empty(Issues(page));
        Assert.True(PageRules.HasScripts(page));

        table.Props["data"]!["filter"] = new System.Text.Json.Nodes.JsonObject { ["field"] = "Name", ["operator"] = "Equals", ["value"] = "x" };
        Assert.Contains(Issues(page), i => i.Contains("its filters are a list now"));
    }
}
