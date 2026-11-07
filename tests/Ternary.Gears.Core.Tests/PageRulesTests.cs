using System.Text.Json.Nodes;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

public class PageRulesTests
{
    [Fact]
    public void The_catalog_is_consistent()
    {
        var types = ComponentCatalog.Types;
        Assert.Equal(types.Count, types.Select(t => t.Type).Distinct().Count());
        Assert.Equal(ComponentPlacement.Page, ComponentCatalog.Find(ComponentCatalog.PageType)!.Placement);
        foreach (var type in types)
        {
            Assert.True(type.Placement == ComponentPlacement.Page || ComponentCatalog.Groups.Contains(type.Group), $"{type.Type}'s group");
            Assert.True(PageRules.IsValidComponentName(type.NamePrefix + "1"), $"{type.Type}'s name prefix");
            Assert.Equal(type.Properties.Count, type.Properties.Select(p => p.Key).Distinct().Count());
            Assert.Equal(type.Events.Count, type.Events.Select(e => e.Name).Distinct().Count());
            Assert.Equal(type.Methods.Count, type.Methods.Select(m => m.Name).Distinct().Count());
            if (type.Placement == ComponentPlacement.Content)
                Assert.True(type.Width is >= 1 and <= ComponentCatalog.Columns && type.Height >= 1, $"{type.Type}'s size");
            foreach (var property in type.Properties)
            {
                Assert.Contains(property.Section, ComponentCatalog.Sections);
                if (property.Kind is PropertyKind.Choice or PropertyKind.Size or PropertyKind.Color)
                    Assert.NotEmpty(property.Options!);
                // Every default is a value the property takes.
                if (property.Default is { } value)
                    Assert.Null(PageRules.CheckValue(property, value));
            }
            // An event from a footer button needs footer buttons.
            if (type.Events.Any(e => e.Source == "button"))
                Assert.NotNull(type.Property("footerButtons"));
        }
        // The frames hold components: the panels stack, the split panel has a grid.
        Assert.Equal(SlotLayout.Stack, ComponentCatalog.Find("sidePanel")!.Slots.Single().Layout);
        Assert.Equal(SlotLayout.Stack, ComponentCatalog.Find("modalPanel")!.Slots.Single().Layout);
        Assert.Equal(SlotLayout.Grid, ComponentCatalog.Find("splitPanel")!.Slots.Single().Layout);
        Assert.All(["sidePanel", "modalPanel", "splitPanel"], t => Assert.Equal(["show", "hide", "toggle"], ComponentCatalog.Find(t)!.Methods.Select(m => m.Name)));
    }

    [Fact]
    public void A_page_round_trips_without_empty_values()
    {
        var page = Sample();
        Assert.Empty(PageRules.Validate(page));
        var text = PageRules.Serialize(page);
        Assert.DoesNotContain("\"slots\": {}", text);
        Assert.DoesNotContain("\"events\": []", text);
        Assert.DoesNotContain("\"params\"", text);
        var back = PageRules.Parse(text, "Orders.json");
        Assert.Equal(text, PageRules.Serialize(back));
        Assert.Equal(["header", "save", "details", "panelText", "split", "splitText"], PageRules.All(back).Select(c => c.Component.Id));
        Assert.Equal([SlotLayout.Grid, SlotLayout.Grid, null, SlotLayout.Stack, null, SlotLayout.Grid], PageRules.All(back).Select(c => c.Layout));
    }

    [Fact]
    public void Newer_or_broken_files_are_refused()
    {
        Assert.Equal(GearsError.Validation, Assert.Throws<GearsException>(() => PageRules.Parse("{\"version\": 9, \"name\": \"X\"}", "X.json")).Error);
        Assert.Equal(GearsError.Validation, Assert.Throws<GearsException>(() => PageRules.Parse("[1]", "X.json")).Error);
    }

    [Theory]
    [InlineData("33%", null)]
    [InlineData("480px", null)]
    [InlineData("40%", null)]
    [InlineData("120%", "percentage")]
    [InlineData("50px", "from 200")]
    [InlineData("wide", "one of 25%")]
    [InlineData("4em", "px or %")]
    public void Sizes_are_presets_or_sizes_in_their_units(string value, string? problem)
    {
        var width = ComponentCatalog.Find("sidePanel")!.Property("width")!;
        var found = PageRules.CheckValue(width, JsonValue.Create(value));
        if (problem is null)
            Assert.Null(found);
        else
            Assert.Contains(problem, found);
    }

    [Fact]
    public void Values_fit_their_kinds()
    {
        var button = ComponentCatalog.Find("button")!;
        Assert.Contains("true or false", PageRules.CheckValue(button.Property("disabled")!, JsonValue.Create("yes")));
        Assert.Contains("one of solid", PageRules.CheckValue(button.Property("variant")!, JsonValue.Create("dashed")));
        Assert.Null(PageRules.CheckValue(button.Property("color")!, JsonValue.Create("#e8590c")));
        Assert.Contains("#rrggbb", PageRules.CheckValue(button.Property("color")!, JsonValue.Create("chartreuse")));
        Assert.Contains("icon", PageRules.CheckValue(button.Property("icon")!, JsonValue.Create("Not An Icon")));
        Assert.Contains("at most 100", PageRules.CheckValue(button.Property("label")!, JsonValue.Create(new string('x', 101))));

        var footer = ComponentCatalog.Find("sidePanel")!.Property("footerButtons")!;
        Assert.Null(PageRules.CheckValue(footer, Buttons(("save", "Save"), ("cancel", "Cancel"))));
        Assert.Contains("used twice", PageRules.CheckValue(footer, Buttons(("save", "Save"), ("save", "Again"))));
        Assert.Contains("label", PageRules.CheckValue(footer, Buttons(("save", ""))));
        Assert.Contains("at most 6", PageRules.CheckValue(footer, Buttons([.. Enumerable.Range(1, 7).Select(i => ($"b{i}", "B"))])));
    }

    [Fact]
    public void Placement_names_and_layout_are_checked()
    {
        Contains("overlaps header", Issues(p => p.Components[1].Layout = new GridLayout { X = 0, Y = 2, W = 4, H = 5 }));
        Contains("outside it", Issues(p => p.Components[1].Layout!.X = 10));
        Contains("place on canvas", Issues(p => p.Components[1].Layout = null));
        Contains("stack full width", Issues(p => p.Frames[0].Slots["body"][0].Layout = new GridLayout { X = 2, W = 6, H = 5 }));
        Assert.Empty(PageRules.Validate(With(p => p.Frames[0].Slots["body"][0].Layout = new GridLayout { H = 10 })));
        Contains("belongs to the page", Issues(p => p.Components.Add(new PageComponent { Id = "x", Type = "modalPanel", Name = "modal1", Layout = new() { Y = 50, H = 5 } })));
        Contains("not among the frames", Issues(p => p.Frames.Add(new PageComponent { Id = "x", Type = "text", Name = "text9" })));
        Contains("no component type", Issues(p => p.Components.Add(new PageComponent { Id = "x", Type = "chart", Name = "chart1", Layout = new() { Y = 50, H = 5 } })));
        Contains("already a component named Header", Issues(p => p.Components[1].Name = "Header"));
        Contains("used twice", Issues(p => p.Components[1].Id = "header"));
        Contains("kept for Gears", Issues(p => p.Components[1].Name = "page"));
        Contains("Name it with a letter", Issues(p => p.Components[1].Name = "1st"));
        Contains("doesn't hold components", Issues(p => p.Components[1].Slots["body"] = []));
        Contains("at most one on each side", Issues(p => p.Frames.Add(new PageComponent { Id = "x", Type = "splitPanel", Name = "split2" })));
        Assert.Empty(PageRules.Validate(With(p => p.Frames.Add(new PageComponent { Id = "x", Type = "splitPanel", Name = "split2", Props = { ["position"] = "left" } }))));
        Contains("no property", Issues(p => p.Components[1].Props["colour"] = "red"));
        Contains("Width:", Issues(p => p.Frames[0].Props["width"] = "huge"));
        Contains("Name the page", Issues(p => p.Name = "Orders/1"));
    }

    [Fact]
    public void Event_handlers_name_real_events_components_and_methods()
    {
        Assert.Empty(PageRules.Validate(Sample()));
        Contains("no event submit", Issues(p => p.Components[1].Events[0].Event = "submit"));
        Contains("no component named nowhere", Issues(p => p.Components[1].Events[0].Target = "nowhere"));
        Contains("no method open", Issues(p => p.Components[1].Events[0].Method = "open"));
        Contains("no action", Issues(p => p.Components[1].Events[0].Action = "runQuery"));
        Contains("has no events", Issues(p => p.Components[0].Events.Add(Handler("h", "click", "details", "show"))));
        Contains("takes no source", Issues(p => p.Components[1].Events[0].Source = "save"));
        // A footer button's click names the button.
        Assert.Empty(PageRules.Validate(With(p => p.Frames[0].Events.Add(Handler("h", "footerButtonClick", "details", "hide", source: "close")))));
        Contains("none with the id other", Issues(p => p.Frames[0].Events.Add(Handler("h", "footerButtonClick", "details", "hide", source: "other"))));
        // Methods' parameters.
        Contains("needs value", Issues(p => p.Components[1].Events.Add(Handler("h2", "click", "header", "setValue"))));
        var withValue = Handler("h2", "click", "header", "setValue");
        withValue.Params["value"] = "Saved";
        Assert.Empty(PageRules.Validate(With(p => p.Components[1].Events.Add(withValue))));
        Contains("used once", Issues(p => p.Components[1].Events.Add(Handler("open", "click", "details", "hide"))));
        Assert.Empty(PageRules.Validate(With(p => p.Events.Add(Handler("onLoad", "load", "details", "show")))));
    }

    private static List<string> Issues(Action<PageDocument> change)
        => [.. PageRules.Validate(With(change)).Select(i => $"{i.Path}: {i.Message}")];

    private static void Contains(string text, List<string> issues)
    {
        Assert.True(issues.Any(i => i.Contains(text, StringComparison.Ordinal)), $"No issue with \"{text}\" in: {string.Join(" | ", issues)}");
    }

    private static PageDocument With(Action<PageDocument> change)
    {
        var page = Sample();
        change(page);
        return page;
    }

    private static JsonArray Buttons(params (string Id, string Label)[] buttons)
        => [.. buttons.Select(b => (JsonNode)new JsonObject { ["id"] = b.Id, ["label"] = b.Label })];

    private static ComponentEventHandler Handler(string id, string @event, string target, string method, string? source = null)
        => new() { Id = id, Event = @event, Source = source, Action = ComponentCatalog.ControlComponent, Target = target, Method = method };

    /// <summary>A heading and a button on the canvas that opens a side panel with text in it, and a split panel with text.</summary>
    private static PageDocument Sample() => new()
    {
        Name = "Orders",
        Props = { ["title"] = "Orders", ["maxWidth"] = "1200px" },
        Components =
        [
            new() { Id = "header", Type = "text", Name = "header", Layout = new() { X = 0, Y = 0, W = 12, H = 5 }, Props = { ["value"] = "# Orders", ["size"] = "heading" } },
            new()
            {
                Id = "save", Type = "button", Name = "showDetails", Layout = new() { X = 0, Y = 5, W = 3, H = 5 }, Props = { ["label"] = "Details", ["icon"] = "eye" },
                Events = [Handler("open", "click", "details", "show")]
            }
        ],
        Frames =
        [
            new()
            {
                Id = "details", Type = "sidePanel", Name = "details",
                Props = { ["title"] = "Details", ["width"] = "50%", ["footerButtons"] = Buttons(("close", "Close")) },
                Slots = { ["body"] = [new() { Id = "panelText", Type = "text", Name = "panelText" }] }
            },
            new()
            {
                Id = "split", Type = "splitPanel", Name = "split", Props = { ["width"] = "30%", ["resizable"] = true },
                Slots = { ["body"] = [new() { Id = "splitText", Type = "text", Name = "splitText", Layout = new() { W = 12, H = 5 } }] }
            }
        ]
    };
}
