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
                // A condition names another of its properties, and values it can have.
                if (property.ShowWhen is { } when)
                    Assert.NotNull(type.Property(when.Key));
            }
            // An event from a footer button needs footer buttons.
            if (type.Events.Any(e => e.Source == "button"))
                Assert.NotNull(type.Property("footerButtons"));
        }
        // The page and the frames hold components one under another (page format 3); Columns put them side by side.
        Assert.Equal(SlotLayout.Stack, ComponentCatalog.Find(ComponentCatalog.PageType)!.Slots.Single().Layout);
        Assert.Equal(SlotLayout.Stack, ComponentCatalog.Find("sidePanel")!.Slots.Single().Layout);
        Assert.Equal(SlotLayout.Stack, ComponentCatalog.Find("modalPanel")!.Slots.Single().Layout);
        Assert.Equal(SlotLayout.Stack, ComponentCatalog.Find("splitPanel")!.Slots.Single().Layout);
        Assert.Equal("columns", ComponentCatalog.Find(ComponentCatalog.ColumnsType)!.Slots.Single().ListProperty);
        Assert.All(["sidePanel", "modalPanel", "splitPanel"], t => Assert.Equal(["show", "hide", "toggle"], ComponentCatalog.Find(t)!.Methods.Select(m => m.Name)));
        // Ready-made versions name real types, with properties those types have and values they take.
        foreach (var preset in ComponentCatalog.Presets)
        {
            var type = ComponentCatalog.Find(preset.Type)!;
            Assert.True(PageRules.IsValidComponentName(preset.NamePrefix + "1"), preset.Id);
            Assert.Contains(preset.Group, ComponentCatalog.Groups);
            foreach (var (key, value) in preset.Props)
                Assert.Null(PageRules.CheckValue(type.Property(key)!, value!));
        }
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
        Assert.Equal([SlotLayout.Stack, SlotLayout.Stack, null, SlotLayout.Stack, null, SlotLayout.Stack], PageRules.All(back).Select(c => c.Layout));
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
        // On a container's grid, each has a place, inside it, overlapping none.
        PageComponent OnGrid(params GridLayout?[] places) => new()
        {
            Id = "box", Type = "container", Name = "box",
            Slots = { ["body"] = [.. places.Select((at, i) => new PageComponent { Id = $"t{i}", Type = "text", Name = $"boxText{i}", Layout = at })] }
        };
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(OnGrid(new() { X = 0, Y = 0, W = 6, H = 5 }, new() { X = 6, Y = 0, W = 6, H = 5 })))));
        Contains("overlaps boxText0", Issues(p => p.Components.Add(OnGrid(new() { X = 0, Y = 0, W = 6, H = 5 }, new() { X = 4, Y = 2, W = 4, H = 5 }))));
        Contains("outside it", Issues(p => p.Components.Add(OnGrid(new GridLayout { X = 10, Y = 0, W = 4, H = 5 }))));
        Contains("place on box's grid", Issues(p => p.Components.Add(OnGrid((GridLayout?)null))));
        // On the page, a stack, only the width and height count.
        Assert.Empty(PageRules.Validate(With(p => p.Components[1].Layout = new GridLayout { X = 10, Y = 99, W = 6, H = 5 })));
        Contains("1 to 12 columns wide", Issues(p => p.Components[1].Layout = new GridLayout { W = 13, H = 5 }));
        Contains("1 to 12 columns wide", Issues(p => p.Frames[0].Slots["body"][0].Layout = new GridLayout { W = 13, H = 5 }));
        // In a stack only the width and height count, so where it was on a grid can stay.
        Assert.Empty(PageRules.Validate(With(p => p.Frames[0].Slots["body"][0].Layout = new GridLayout { X = 2, Y = 9, W = 6, H = 10 })));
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
        Contains("no component or data item named nowhere", Issues(p => p.Components[1].Events[0].Target = "nowhere"));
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

    [Fact]
    public void A_containers_display_decides_whether_its_body_is_a_grid_or_a_stack()
    {
        var container = new PageComponent
        {
            Id = "c", Type = "container", Name = "box", Layout = new() { X = 0, Y = 20, W = 12, H = 30 },
            Slots = { ["body"] = [new() { Id = "t", Type = "text", Name = "inside", Layout = new() { X = 0, Y = 0, W = 6, H = 5 } },
                                  new() { Id = "t2", Type = "text", Name = "beside", Layout = new() { X = 0, Y = 0, W = 6, H = 5 } }] }
        };
        // On a grid the two overlap; in a stack, places don't matter.
        Contains("overlaps inside", Issues(p => p.Components.Add(container)));
        container.Props["display"] = "stack";
        container.Props["direction"] = "row";
        container.Props["gap"] = "5%";
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(container))));
        Assert.Equal(SlotLayout.Stack, PageRules.All(With(p => p.Components.Add(container))).Single(c => c.Component.Id == "t").Layout);
        container.Props["distribute"] = "around";
        Contains("Distribute:", Issues(p => p.Components.Add(container)));
    }

    [Fact]
    public void A_stepped_containers_slots_are_its_steps()
    {
        JsonArray Steps(params string[] ids) => [.. ids.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["label"] = $"Step {id}" })];
        PageComponent Stepped() => new()
        {
            Id = "s", Type = "steppedContainer", Name = "wizard", Layout = new() { X = 0, Y = 20, W = 12, H = 36 },
            Props = { ["steps"] = Steps("one", "two") },
            Slots = { ["one"] = [new() { Id = "t", Type = "text", Name = "first", Layout = new() { W = 6, H = 5 } }], ["two"] = [] }
        };
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Stepped()))));
        Contains("has no step three", Issues(p => { var s = Stepped(); s.Slots["three"] = []; p.Components.Add(s); }));
        Contains("used twice", Issues(p => { var s = Stepped(); s.Props["steps"] = Steps("one", "one"); p.Components.Add(s); }));
        Contains("at least one step", Issues(p => { var s = Stepped(); s.Props["steps"] = new JsonArray(); s.Slots.Clear(); p.Components.Add(s); }));
        // Without steps of its own, it has the default three.
        Assert.Empty(PageRules.Validate(With(p => { var s = Stepped(); s.Props.Clear(); s.Slots = new() { ["step2"] = [] }; p.Components.Add(s); })));
    }

    [Fact]
    public void An_inputs_rules_are_checked()
    {
        var rules = ComponentCatalog.Find("textInput")!.Property("rules")!;
        JsonObject Rule(string id, string rule, int? length = null, string? pattern = null, string? regex = null)
            => new() { ["id"] = id, ["rule"] = rule, ["length"] = length, ["pattern"] = pattern, ["regex"] = regex };
        Assert.Null(PageRules.CheckValue(rules, new JsonArray(Rule("r", "required"), Rule("min", "minLength", 2), Rule("max", "maxLength", 20),
            Rule("p", "pattern", pattern: "email"), Rule("p2", "pattern", pattern: "custom", regex: @"^[A-Z]{2}\d+$"))));
        Assert.Contains("twice", PageRules.CheckValue(rules, new JsonArray(Rule("a", "required"), Rule("b", "required"))));
        Assert.Contains("more than the maximum", PageRules.CheckValue(rules, new JsonArray(Rule("a", "minLength", 9), Rule("b", "maxLength", 3))));
        Assert.Contains("needs a length", PageRules.CheckValue(rules, new JsonArray(Rule("a", "minLength"))));
        Assert.Contains("one of email", PageRules.CheckValue(rules, new JsonArray(Rule("a", "pattern", pattern: "phone"))));
        Assert.Contains("isn't a regular expression", PageRules.CheckValue(rules, new JsonArray(Rule("a", "pattern", pattern: "custom", regex: "(unclosed"))));
        Assert.Contains("one of required", PageRules.CheckValue(rules, new JsonArray(Rule("a", "custom"))));
    }

    [Fact]
    public void A_selects_options_and_tags_are_checked()
    {
        var options = ComponentCatalog.Find("select")!.Property("options")!;
        JsonObject Option(string value, string label) => new() { ["value"] = value, ["label"] = label };
        Assert.Null(PageRules.CheckValue(options, new JsonArray(Option("a", "A"), Option("b", "B"))));
        Assert.Contains("twice", PageRules.CheckValue(options, new JsonArray(Option("a", "A"), Option("a", "Again"))));
        Assert.Contains("needs a value", PageRules.CheckValue(options, new JsonArray(Option("", "Empty"))));
        var tags = ComponentCatalog.Find("tags")!.Property("value")!;
        Assert.Null(PageRules.CheckValue(tags, new JsonArray("red", "green")));
        Assert.Contains("list of at most", PageRules.CheckValue(tags, new JsonArray("red", "")));
        Assert.Equal(["auto", "json", "sql", "csharp"], ComponentCatalog.Find("codeEditor")!.Property("language")!.Options!.Select(o => o.Value));
        // Dates are real and written YYYY-MM-DD.
        var date = ComponentCatalog.Find("dateInput")!.Property("value")!;
        Assert.Null(PageRules.CheckValue(date, JsonValue.Create("2026-02-28")));
        Assert.Contains("YYYY-MM-DD", PageRules.CheckValue(date, JsonValue.Create("2026-02-30")));
        Assert.Contains("YYYY-MM-DD", PageRules.CheckValue(date, JsonValue.Create("02/28/2026")));
        var dates = ComponentCatalog.Find("datePicker")!.Property("value")!;
        Assert.Null(PageRules.CheckValue(dates, new JsonArray("2026-11-07", "2026-12-25")));
        Assert.Contains("list of at most", PageRules.CheckValue(dates, new JsonArray("2026-11-07", "tomorrow")));
        // Options can have icons; only a tree's have parents, which are its options, without loops.
        JsonObject Node(string value, string? parent = null, string? icon = null) => new() { ["value"] = value, ["label"] = value, ["parent"] = parent, ["icon"] = icon };
        Assert.Null(PageRules.CheckValue(options, new JsonArray(Node("a", icon: "star"))));
        Assert.Contains("icon", PageRules.CheckValue(options, new JsonArray(Node("a", icon: "Not An Icon"))));
        Assert.Contains("no parents", PageRules.CheckValue(options, new JsonArray(Node("a"), Node("b", "a"))));
        var tree = ComponentCatalog.Find("checkboxTree")!.Property("options")!;
        Assert.Null(PageRules.CheckValue(tree, new JsonArray(Node("a"), Node("b", "a"), Node("c", "b"))));
        Assert.Contains("isn't an option", PageRules.CheckValue(tree, new JsonArray(Node("a", "z"))));
        Assert.Contains("under itself", PageRules.CheckValue(tree, new JsonArray(Node("a", "b"), Node("b", "a"))));
        Assert.Contains("deep", PageRules.CheckValue(tree, new JsonArray(Node("a"), Node("b", "a"), Node("c", "b"), Node("d", "c"), Node("e", "d"), Node("f", "e"))));
    }

    [Fact]
    public void A_tabbed_containers_slots_are_its_tabs()
    {
        PageComponent Tabbed() => new()
        {
            Id = "t", Type = "tabbedContainer", Name = "tabs", Layout = new() { X = 0, Y = 20, W = 12, H = 36 },
            Slots = { ["tab1"] = [new() { Id = "x", Type = "text", Name = "inTab", Layout = new() { W = 6, H = 5 } }] }
        };
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Tabbed()))));
        Contains("has no tab tab9", Issues(p => { var t = Tabbed(); t.Slots["tab9"] = []; p.Components.Add(t); }));
        Assert.Equal(SlotLayout.Grid, PageRules.All(With(p => p.Components.Add(Tabbed()))).Single(c => c.Component.Id == "x").Layout);
    }

    [Fact]
    public void A_heros_slides_are_its_slots_each_with_a_background_and_it_is_the_whole_width()
    {
        PageComponent Hero(JsonArray? slides = null, int width = 12) => new()
        {
            Id = "h", Type = ComponentCatalog.Hero, Name = "banner", Layout = new() { X = 0, Y = 20, W = width, H = 50 },
            Props = slides is null ? [] : new() { ["slides"] = slides },
            Slots = { ["slide1"] = [new() { Id = "x", Type = "text", Name = "inSlide", Layout = new() { W = 12, H = 5 } }] }
        };
        JsonObject Slide(string id, Action<JsonObject>? change = null)
        {
            var slide = new JsonObject { ["id"] = id, ["label"] = id, ["background"] = "none" };
            change?.Invoke(slide);
            return slide;
        }

        // Its defaults: two slides, a stack.
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Hero()))));
        Assert.Equal(SlotLayout.Stack, PageRules.All(With(p => p.Components.Add(Hero()))).Single(c => c.Component.Id == "x").Layout);
        // Backgrounds: a color, a picture with a fade.
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Hero([
            Slide("slide1", s => { s["background"] = "color"; s["color"] = "#1d4ed8"; }),
            Slide("slide2", s =>
            {
                s["background"] = "image"; s["image"] = new JsonObject { ["from"] = "url", ["name"] = null, ["url"] = "https://example.com/a.jpg" };
                s["fit"] = "contain"; s["fade"] = "bottom"; s["fadeColor"] = "primary";
            })
        ])))));
        Contains("has no slide slide9", Issues(p => { var h = Hero(); h.Slots["slide9"] = []; p.Components.Add(h); }));
        Contains("at least one slide", Issues(p => p.Components.Add(Hero([]))));
        Contains("the id slide1 is used twice", Issues(p => p.Components.Add(Hero([Slide("slide1"), Slide("slide1")]))));
        Contains("background is none, color or image", Issues(p => p.Components.Add(Hero([Slide("slide1", s => s["background"] = "video")]))));
        Contains("color is one of the theme's", Issues(p => p.Components.Add(Hero([Slide("slide1", s => s["color"] = "pink")]))));
        Contains("fade is none, bottom, top, left or right", Issues(p => p.Components.Add(Hero([Slide("slide1", s => s["fade"] = "middle")]))));
        Contains("a slide has no setting caption", Issues(p => p.Components.Add(Hero([Slide("slide1", s => s["caption"] = "Hi")]))));
        Contains("its URL must start with https://", Issues(p => p.Components.Add(Hero([Slide("slide1", s =>
            s["image"] = new JsonObject { ["from"] = "url", ["url"] = "javascript:alert(1)" })]))));
        Contains("a fixed address", Issues(p => p.Components.Add(Hero([Slide("slide1", s =>
            s["image"] = new JsonObject { ["from"] = "url", ["url"] = "{{ page.params.picture }}" })]))));
        Contains($"at most {ComponentCatalog.MaxSlides} slides", Issues(p => p.Components.Add(Hero([.. Enumerable.Range(1, 13).Select(i => (JsonNode)Slide($"s{i}"))]))));
        // Always the whole width.
        Contains("A hero is the whole width", Issues(p => p.Components.Add(Hero(width: 6))));
        Assert.True(ComponentCatalog.Find(ComponentCatalog.Hero)!.WholeWidth);
        Assert.Equal(ComponentSizing.Fixed, ComponentCatalog.Find(ComponentCatalog.Hero)!.Sizing);

        // Its click: one slide's, or any slide's (no source); not a slide it hasn't.
        Assert.Empty(PageRules.Validate(With(p => { var h = Hero(); h.Events.Add(Handler("c", "click", "details", "show", source: "slide2")); p.Components.Add(h); })));
        Assert.Empty(PageRules.Validate(With(p => { var h = Hero(); h.Events.Add(Handler("c", "click", "details", "show")); p.Components.Add(h); })));
        Contains("needs a slide to listen to; there's none with the id slide7",
            Issues(p => { var h = Hero(); h.Events.Add(Handler("c", "click", "details", "show", source: "slide7")); p.Components.Add(h); }));
        Assert.Equal(["slide", "hidden"], ComponentCatalog.Find(ComponentCatalog.Hero)!.State.Select(s => s.Name));
    }

    [Fact]
    public void A_tables_data_and_columns_are_checked()
    {
        PageComponent Table(JsonObject data, JsonArray? columns = null) => new()
        {
            Id = "tb", Type = "table", Name = "orders", Layout = new() { X = 0, Y = 20, W = 12, H = 40 },
            Props = { ["data"] = data, ["columns"] = columns ?? [] }
        };
        JsonObject Data(Action<JsonObject>? change = null)
        {
            var data = new JsonObject { ["item"] = "orderData", ["pageSize"] = 25, ["filters"] = new JsonArray(), ["sort"] = null };
            change?.Invoke(data);
            return data;
        }

        // Unbound, and bound to the page's data item with a filter and a sort of its own.
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Table(Data(d => d["item"] = null))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Table(Data(d =>
        {
            d["filters"] = new JsonArray(new JsonObject { ["field"] = "Status", ["operator"] = "Equals", ["value"] = "Open" });
            d["sort"] = new JsonObject { ["field"] = "Created", ["descending"] = true };
        }), [new JsonObject { ["field"] = "Number", ["label"] = "No." }, new JsonObject { ["field"] = "Id", ["hidden"] = true }])))));
        Contains("There's no data item missing on the page", Issues(p => p.Components.Add(Table(Data(d => d["item"] = "missing")))));
        Contains("chooses one of the page's data items, not a model", Issues(p => p.Components.Add(Table(Data(d => d["model"] = "Order")))));
        Contains("rows per page must be one of", Issues(p => p.Components.Add(Table(Data(d => d["pageSize"] = 30)))));
        Contains("comparison Gears knows", Issues(p => p.Components.Add(Table(Data(d => d["filters"] = new JsonArray(new JsonObject { ["field"] = "Status", ["operator"] = "Like" }))))));
        Contains("has no setting extra", Issues(p => p.Components.Add(Table(Data(d => d["extra"] = 1)))));
        Contains("Number is listed twice", Issues(p => p.Components.Add(Table(Data(), [new JsonObject { ["field"] = "Number" }, new JsonObject { ["field"] = "Number" }]))));

        // Columns' looks: formats and their options, within range.
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Table(Data(),
        [
            new JsonObject { ["field"] = "Total", ["format"] = "currency", ["currency"] = "EUR", ["decimals"] = 2, ["align"] = "right", ["width"] = 120 },
            new JsonObject { ["field"] = "Placed", ["format"] = "date", ["dateFormat"] = "DD/MM/YYYY" },
            new JsonObject { ["field"] = "Status", ["format"] = "tag", ["tagColors"] = new JsonObject { ["Open"] = "green", ["Closed"] = "secondary" } }
        ])))));
        JsonArray One(JsonObject column) => [column];
        Contains("format isn't one Gears knows", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Total", ["format"] = "money" })))));
        Contains("three-letter code", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Total", ["currency"] = "usd" })))));
        Contains("width must be 30 to 2,000", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Total", ["width"] = 5 })))));
        Contains("decimals must be 0 to 10", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Total", ["decimals"] = 12 })))));
        Contains("one of Tabler's colors", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Status", ["tagColors"] = new JsonObject { ["Open"] = "#00ff00" } })))));
        Contains("has no setting colour", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Status", ["colour"] = "red" })))));
        // An Editable table's column is editable, or not.
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Status", ["editable"] = false }))))));
        Contains("editable must be on or off", Issues(p => p.Components.Add(Table(Data(), One(new() { ["field"] = "Status", ["editable"] = "yes" })))));

        // A filter on another component's value names one on the page, not the table itself.
        JsonObject From(string name) => Data(d => d["filters"] = new JsonArray(new JsonObject { ["field"] = "Status", ["operator"] = "Equals", ["component"] = name }));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Table(From("header"))))));
        Contains("no other component named status", Issues(p => p.Components.Add(Table(From("status")))));
        Contains("no other component named orders", Issues(p => p.Components.Add(Table(From("orders")))));
    }

    [Fact]
    public void A_pages_data_items_are_checked()
    {
        DataItem Item(Action<DataItem>? change = null)
        {
            var item = new DataItem { Id = "d2", Name = "open", Model = "Order" };
            change?.Invoke(item);
            return item;
        }

        Assert.Empty(PageRules.Validate(With(p => p.Data.Add(Item()))));
        Assert.Empty(PageRules.Validate(With(p => p.Data.Add(Item(i => { i.Kind = DataItemKinds.Query; i.Model = null; i.Query = "6542a1b2c3d4e5f601234567"; })))));
        Contains("reads a model, not a saved query", Issues(p => p.Data.Add(Item(i => i.Query = "q1"))));
        // Names and ids: shared with the components', unique, and not kept for Gears.
        Contains("There's already a component named header", Issues(p => p.Data.Add(Item(i => i.Name = "header"))));
        Contains("There's already a data item named orderData", Issues(p => p.Data.Add(Item(i => i.Name = "orderData"))));
        Contains("user is kept for Gears", Issues(p => p.Data.Add(Item(i => i.Name = "user"))));
        Contains("Its id d1 is used twice", Issues(p => p.Data.Add(Item(i => i.Id = "d1"))));
        Contains("at most 50 data items", Issues(p => p.Data.AddRange(Enumerable.Range(0, 50).Select(n => Item(i => { i.Id = $"x{n}"; i.Name = $"x{n}"; })))));
        // A component's own data property ("data" on a container) isn't an item: format 4 has the page's only.
        Contains("A container has no property data", Issues(p => p.Components.Add(new PageComponent
        {
            Id = "box", Type = "container", Name = "box", Layout = new() { X = 0, Y = 40, W = 12, H = 10 }, Props = { ["data"] = new JsonArray() }
        })));

        // Handlers call a data item's refresh, and an item's own load and error run handlers.
        Assert.Empty(PageRules.Validate(With(p => p.Components[1].Events.Add(Handler("again", "click", "orderData", "refresh")))));
        Contains("orderData has no method show", Issues(p => p.Components[1].Events.Add(Handler("again", "click", "orderData", "show"))));
        Assert.Empty(PageRules.Validate(With(p =>
        {
            p.Data.Add(Item());
            p.Frames[0].Events.Add(Handler("again", "show", "open", "refresh"));
        })));
        Assert.Empty(PageRules.Validate(With(p => p.Data[0].Events.Add(Handler("loaded", "load", "details", "show")))));
        Contains("A data item has no event click", Issues(p => p.Data[0].Events.Add(Handler("loaded", "click", "details", "show"))));
        Assert.Equal(["load", "error", "notFound"], ComponentCatalog.DataItemType.Events.Select(e => e.Name));
        Assert.Equal(["refresh", "setRecord"], ComponentCatalog.DataItemType.Methods.Select(m => m.Name));

        var page = With(p => p.Data.Add(Item()));
        Assert.Equal(2, page.Data.Count);
        Assert.Contains("\"data\"", PageRules.Serialize(page));
    }

    [Fact]
    public void Variables_address_values_and_actions_are_checked()
    {
        ComponentEventHandler Act(string action, string? target = null, JsonObject? values = null)
        {
            var handler = new ComponentEventHandler { Id = "a1", Event = "click", Action = action, Target = target };
            foreach (var (key, value) in values ?? [])
                handler.Params[key] = value?.DeepClone();
            return handler;
        }
        List<string> On(ComponentEventHandler handler, Action<PageDocument>? also = null)
            => Issues(p => { also?.Invoke(p); p.Components[1].Events = [handler]; });
        void Fine(ComponentEventHandler handler, Action<PageDocument>? also = null)
        {
            var issues = On(handler, also);
            Assert.True(issues.Count == 0, string.Join(" | ", issues));
        }
        PageVariable Variable(string name = "chosen", string type = "text", JsonNode? start = null) => new() { Id = $"v-{name}", Name = name, Type = type, Default = start };

        // Variables: a name of their own, a type, a starting value that fits it.
        var fine = Issues(p => p.Variables.AddRange([Variable(), Variable("count", "number", 3), Variable("ids", "list", new JsonArray(1, 2))]));
        Assert.True(fine.Count == 0, string.Join(" | ", fine));
        Contains("There's already a component named header", Issues(p => p.Variables.Add(Variable("header"))));
        Contains("There's already a data item named orderData", Issues(p => p.Variables.Add(Variable("orderData"))));
        Contains("There's already a variable named chosen", Issues(p => p.Variables.AddRange([Variable(), new PageVariable { Id = "v2", Name = "chosen" }])));
        Contains("Its type must be text, number", Issues(p => p.Variables.Add(Variable(type: "date"))));
        Contains("Its starting value must be a number", Issues(p => p.Variables.Add(Variable("count", "number", "three"))));
        // Address values: names, types, defaults that fit.
        var addressed = Issues(p => p.Params.AddRange([new() { Name = "ticket", Type = "number", Default = "42" }, new() { Name = "from", Type = "date" }]));
        Assert.True(addressed.Count == 0, string.Join(" | ", addressed));
        Contains("The address already has a value named Ticket", Issues(p => p.Params.AddRange([new() { Name = "ticket" }, new() { Name = "Ticket" }])));
        Contains("Its default must be a number", Issues(p => p.Params.Add(new() { Name = "ticket", Type = "number", Default = "x" })));
        Contains("Its default must be a date", Issues(p => p.Params.Add(new() { Name = "from", Type = "date", Default = "2026-13-01" })));

        // The actions.
        Fine(Act(ComponentCatalog.RefreshData, "orderData"));
        Contains("There's no data item named nothing to refresh here", On(Act(ComponentCatalog.RefreshData, "nothing")));
        Fine(Act(ComponentCatalog.SetVariable, "count", new() { ["value"] = 4 }), p => p.Variables.Add(Variable("count", "number", 3)));
        Contains("count's value must be a number", On(Act(ComponentCatalog.SetVariable, "count", new() { ["value"] = "four" }), p => p.Variables.Add(Variable("count", "number", 3))));
        Contains("There's no page variable named count", On(Act(ComponentCatalog.SetVariable, "count", new() { ["value"] = 4 })));
        Fine(Act(ComponentCatalog.GoTo, values: new() { ["page"] = "Tickets", ["values"] = new JsonObject { ["ticket"] = "42" }, ["newTab"] = true }));
        Fine(Act(ComponentCatalog.GoTo, values: new() { ["url"] = "https://example.com/help" }));
        Fine(Act(ComponentCatalog.GoTo, values: new() { ["url"] = "/apps/help" }));
        Contains("must start with https://", On(Act(ComponentCatalog.GoTo, values: new() { ["url"] = "javascript:alert(1)" })));
        Contains("must start with https://", On(Act(ComponentCatalog.GoTo, values: new() { ["url"] = "//evil.example" })));
        Contains("a page of the app or a URL: one of them", On(Act(ComponentCatalog.GoTo, values: new() { ["page"] = "Tickets", ["url"] = "https://example.com" })));
        Contains("Go to has no target", On(Act(ComponentCatalog.GoTo, "header", new() { ["page"] = "Tickets" })));
        Fine(Act(ComponentCatalog.ShowNotification, values: new() { ["title"] = "Saved", ["look"] = "success", ["duration"] = 0 }));
        Contains("A notification looks neutral, success, warning, error", On(Act(ComponentCatalog.ShowNotification, values: new() { ["title"] = "x", ["look"] = "pink" })));
        Contains("stays 3, 5 or 10 seconds", On(Act(ComponentCatalog.ShowNotification, values: new() { ["title"] = "x", ["duration"] = 7 })));
        Contains("needs a title or a message", On(Act(ComponentCatalog.ShowNotification, values: new() { ["look"] = "error" })));
        Fine(Act(ComponentCatalog.Confirm, values: new() { ["message"] = "Delete it?", ["okLabel"] = "Delete" }));
        Contains("Confirm needs message", On(Act(ComponentCatalog.Confirm, values: new() { ["title"] = "Sure?" })));
        Fine(Act(ComponentCatalog.CopyToClipboard, values: new() { ["text"] = "TK-42" }));
        Contains("Copy to clipboard takes no value", On(Act(ComponentCatalog.CopyToClipboard, values: new() { ["text"] = "x", ["value"] = "y" })));
        Fine(Act(ComponentCatalog.Download, values: new() { ["src"] = new JsonObject { ["from"] = "page", ["name"] = "handbook.pdf" }, ["fileName"] = "Handbook.pdf" }));
        Contains("Download's file", On(Act(ComponentCatalog.Download, values: new() { ["src"] = new JsonObject { ["from"] = "url", ["url"] = "javascript:x" } })));
        Contains("There's no action runQuery", On(Act("runQuery")));

        // Go to's page and its address values, against the other pages.
        var tickets = new PageDocument { Name = "Tickets", Params = [new() { Name = "ticket", Type = "number" }] };
        var linking = With(p => p.Components[1].Events = [Act(ComponentCatalog.GoTo, values: new() { ["page"] = "Tickets", ["values"] = new JsonObject { ["ticket"] = "42" } })]);
        Assert.Empty(PageRules.CheckLinks(linking, [tickets]));
        Assert.Contains(PageRules.CheckLinks(linking, []), i => i.Message == "There's no page named Tickets to go to.");
        var wrong = With(p => p.Components[1].Events = [Act(ComponentCatalog.GoTo, values: new() { ["page"] = "Tickets", ["values"] = new JsonObject { ["id"] = "42" } })]);
        Assert.Contains(PageRules.CheckLinks(wrong, [tickets]), i => i.Message == "Tickets's address takes no value id.");
    }

    [Fact]
    public void Handlers_can_be_off_wait_ask_first_and_follow_an_action()
    {
        ComponentEventHandler Note(string id, string? event_ = "click") => new()
        {
            Id = id, Event = event_ ?? "", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "Saved" }
        };
        ComponentEventHandler Refresh(string id, string? event_ = "click") => new() { Id = id, Event = event_ ?? "", Action = ComponentCatalog.RefreshData, Target = "orderData" };
        List<string> On(params ComponentEventHandler[] handlers) => Issues(p => p.Components[1].Events = [.. handlers]);

        // Off, Debounce and Only when, on an event's handler.
        var waits = Note("a");
        waits.Disabled = true;
        waits.Debounce = 300;
        waits.When = "{{ !orderData.loading }}";
        Assert.Empty(On(waits));
        foreach (var when in (string[])["{{ header.hidden }}", "{{page.params}}", "{{ orderData }}"])
            Assert.Empty(On(new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" }, When = when }));
        Contains("Debounce is 0 to 10,000 milliseconds", On(new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" }, Debounce = 20000 }));
        Assert.Empty(On(new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" }, When = "{{ orderData.total > 0 && !header.hidden }}" }));
        Contains("Only when: it must be one expression and nothing else", On(new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" }, When = "header.hidden" }));
        Contains("Only when: there's no component, data item or variable named nobody.", On(new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" }, When = "{{ nobody.value }}" }));

        // Then and If it fails: handlers after an action, checked as the others are.
        var then = Refresh("a");
        then.OnSuccess = [Note("b", null)];
        then.OnFailure = [Note("c", null)];
        Assert.Empty(On(then));
        Assert.Equal(["a", "b", "c"], PageRules.Flatten([then]).Select(h => h.Id));
        var noEvent = Refresh("a");
        noEvent.OnSuccess = [Note("b")];
        Contains("A handler after an action has no event of its own", On(noEvent));
        var waitsAfter = Refresh("a");
        waitsAfter.OnSuccess = [new() { Id = "b", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" }, Debounce = 100 }];
        Contains("runs straight away, so it has no Debounce", On(waitsAfter));
        var wrongAfter = Refresh("a");
        wrongAfter.OnSuccess = [new() { Id = "b", Action = ComponentCatalog.RefreshData, Target = "nothing" }];
        Contains("There's no data item named nothing to refresh here", On(wrongAfter));
        var twice = Refresh("a");
        twice.OnFailure = [Note("a", null)];
        Contains("needs an id of 1 to 40 letters, digits, - or _, used once", On(twice));
        var cantFail = Note("a");
        cantFail.OnFailure = [Note("b", null)];
        Contains("Show notification can't fail", On(cantFail));
        var asks = new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.Confirm, Params = { ["message"] = "Sure?" }, OnSuccess = [Note("b", null)], OnFailure = [Note("c", null)] };
        Assert.Empty(On(asks));
        // At most three deep.
        var deep = Refresh("a");
        deep.OnSuccess = [Refresh("b", null)];
        deep.OnSuccess[0].OnSuccess = [Refresh("c", null)];
        Assert.Empty(On(deep));
        deep.OnSuccess[0].OnSuccess[0].OnSuccess = [Note("d", null)];
        Contains("go at most 2 deep", On(deep));
        // And at most 100 in all.
        var many = Refresh("a");
        many.OnSuccess = [.. Enumerable.Range(0, PageRules.MaxHandlers).Select(i => Note($"n{i}", null))];
        Contains("at most 100 event handlers here", On(many));

        // Go to after an action is checked against the other pages too.
        var goes = Refresh("a");
        goes.OnSuccess = [new() { Id = "b", Action = ComponentCatalog.GoTo, Params = { ["page"] = "Nowhere" } }];
        Assert.Contains(PageRules.CheckLinks(With(p => p.Components[1].Events = [goes]), []), i => i.Message == "There's no page named Nowhere to go to.");

        // Saved without what's left as it is.
        var saved = PageRules.Serialize(With(p => p.Components[1].Events = [Note("a")]));
        Assert.DoesNotContain("disabled", saved);
        Assert.DoesNotContain("onSuccess", saved);
        Assert.Contains("\"disabled\": true", PageRules.Serialize(With(p => p.Components[1].Events = [waits])));
    }

    [Fact]
    public void Expressions_read_and_name_what_is_there()
    {
        var scope = new ExpressionScope(
            new Dictionary<string, PageComponent>(StringComparer.OrdinalIgnoreCase)
            {
                ["ordersTable"] = new() { Id = "t", Type = "table", Name = "ordersTable" },
                ["nameInput"] = new() { Id = "n", Type = "textInput", Name = "nameInput" }
            },
            [new() { Id = "d", Name = "orders", Model = "Order" }],
            [new() { Id = "v", Name = "chosen", Type = "object" }],
            [new() { Name = "ticket", Type = "number" }]);
        string? Check(string text, bool whole = false) => PageExpressions.Check(text, scope, whole);

        // What reads.
        foreach (var text in (string[])[
            "Hello {{ user.name }}", "{{ ordersTable.selectedRow.Status }}", "{{ orders.total > 0 }}", "{{ chosen.items[0].name }}",
            "{{ page.params.ticket ?? 1 }}", "{{ nameInput.value ? upper(nameInput.value) : 'Nobody' }}", "{{ -orders.total * 2 + 1 }}",
            "{{ count(ordersTable.selectedRows) }} of {{ orders.total }}", "{{ join(['a', 'b'], ' / ') }}", "{{ format(sum(ordersTable.rows, 'price'), 2) }}",
            "{{ app.theme == \"dark\" }}", "{{ date(ordersTable.selectedRow.created, 'datetime') }}", "{{ (1 + 2) % 2 === 1 }}", "{{ ordersTable.rows[nameInput.value] }}",
            "{{ 'a }} b' }}"])
            Assert.True(Check(text) is null, $"{text}: {Check(text)}");

        // What doesn't: Gears' language isn't JavaScript.
        Assert.Equal("an expression isn't closed with }}.", Check("{{ user.name"));
        Assert.Equal("{{ }} is empty: put a name or a value in it.", Check("{{ }}"));
        Assert.Equal("an expression can't have = there (it isn't JavaScript).", Check("{{ chosen = 1 }}"));
        Assert.Equal("an expression can't have { there (it isn't JavaScript).", Check("{{ {a: 1} }}"));
        Assert.Equal("only Gears' functions can be called, by name: count(list).", Check("{{ window.alert(1) }}"));
        Assert.Equal("there's no function eval. Expressions have format, date, count, sum, join, includes, lower, upper, record, round, addDays, addMonths, addYears, startOf, endOf, daysBetween, formatDate.", Check("{{ eval('x') }}"));
        Assert.Equal("there's no component, data item or variable named window.", Check("{{ window.location }}"));
        Assert.Equal("there's no component, data item or variable named constructor.", Check("{{ constructor }}"));
        Assert.Equal("an expression can't go on with orders there.", Check("{{ user orders }}"));
        Assert.Equal("a text in an expression isn't closed with its quote.", Check("{{ 'open }}"));
        Assert.Equal("an expression can't have ` there (it isn't JavaScript).", Check("{{ `x` }}"));
        Assert.StartsWith("an expression nests at most 40 deep.", Check($"{{{{ {new string('(', 50)}1{new string(')', 50)} }}}}"));

        // Names: each is there, with the values it has.
        Assert.Equal("ordersTable has no value selected. It has selectedRow, selectedRows, page, total, rows, hidden.", Check("{{ ordersTable.selected }}"));
        Assert.Equal("orders has no value count. It has loading, error, total.", Check("{{ orders.count }}"));
        Assert.Equal("user has no value password. It has name, email, groups.", Check("{{ user.password }}"));
        Assert.Equal("the page's address has no value id. It has ticket.", Check("{{ page.params.id }}"));
        Assert.Equal("count is a function: call it, as count(list).", Check("{{ count }}"));
        Assert.Equal("count takes 1 value: count(list).", Check("{{ count(1, 2) }}"));
        Assert.Equal("there's no component, data item or variable named nobody.", Check("{{ chosen[nobody] }}"));
        Assert.Null(Check("{{ NAMEINPUT.value }}"));

        // One expression, for what isn't text.
        Assert.Null(Check("{{ orders.total > 0 }}", whole: true));
        Assert.Null(Check("  {{ orders.loading }} ", whole: true));
        Assert.Equal("it must be one expression and nothing else, such as {{ ordersTable.selectedRow }}.", Check("Total: {{ orders.total }}", whole: true));
        Assert.Equal("it must be one expression and nothing else, such as {{ ordersTable.selectedRow }}.", Check("{{ a }}{{ b }}".Replace("a", "orders.total").Replace("b", "orders.total"), whole: true));

        // In a page: bindable properties take them (the others don't), checked with what they can read.
        Assert.Empty(PageRules.Validate(With(p =>
        {
            p.Components[0].Props["value"] = "# Orders: {{ orderData.total }}";
            p.Components[1].Props["disabled"] = "{{ orderData.loading }}";
            p.Components[1].Props["label"] = "{{ orderData.total ?? 0 }} orders";
        })));
        Contains("showDetails.disabled: Disabled: it must be one expression and nothing else",
            Issues(p => p.Components[1].Props["disabled"] = "Busy {{ orderData.loading }}"));
        Contains("showDetails.label: Label: there's no component, data item or variable named nobody.",
            Issues(p => p.Components[1].Props["label"] = "{{ nobody }}"));
        Contains("showDetails.icon: Icon doesn't take expressions ({{ }}).", Issues(p => p.Components[1].Props["icon"] = "{{ orderData.total }}"));
        // Handlers' values, and Set variable's for a variable that isn't text.
        var handler = new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "{{ orderData.total }} orders" } };
        Assert.Empty(Issues(p => p.Components[1].Events = [handler]));
        Contains("Its title: there's no component, data item or variable named nobody.",
            Issues(p => p.Components[1].Events = [new() { Id = "a", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "{{ nobody }}" } }]));
        var setter = new ComponentEventHandler { Id = "a", Event = "click", Action = ComponentCatalog.SetVariable, Target = "count", Params = { ["value"] = "{{ orderData.total + 1 }}" } };
        Assert.Empty(Issues(p => { p.Variables.Add(new() { Id = "v", Name = "count", Type = "number" }); p.Components[1].Events = [setter]; }));
        setter.Params["value"] = "{{ orderData.total }} more";
        Contains("Its value: it must be one expression", Issues(p => { p.Variables.Add(new() { Id = "v", Name = "count", Type = "number" }); p.Components[1].Events = [setter]; }));
        Assert.Empty(PageRules.Validate(With(p =>
            p.Components[1].Events = [new() { Id = "a", Event = "click", Action = ComponentCatalog.GoTo, Params = { ["url"] = "https://example.com/orders/{{ orderData.total }}" } }])));
    }

    [Fact]
    public void Button_groups_split_buttons_and_links_are_checked()
    {
        PageComponent Add(PageDocument p, string type, string name, Dictionary<string, JsonNode?> props, List<ComponentEventHandler>? events = null)
        {
            var c = new PageComponent { Id = name, Type = type, Name = name, Layout = new() { X = 0, Y = 60, W = 4, H = 5 }, Props = props, Events = events ?? [] };
            p.Components.Add(c);
            return c;
        }
        JsonArray Buttons(params JsonObject[] items) => [.. items];
        ComponentEventHandler Click(string @event, string? source) => new() { Id = "h", Event = @event, Source = source, Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" } };

        // A button group: buttons with ids, a label or an icon; its click names one.
        Assert.Empty(PageRules.Validate(With(p => Add(p, "buttonGroup", "actions",
            new() { ["buttons"] = Buttons(new() { ["id"] = "approve", ["label"] = "Approve" }, new() { ["id"] = "bold", ["icon"] = "bold", ["tooltip"] = "Bold", ["disabled"] = true }) },
            [Click("click", "approve")]))));
        // With its default buttons too.
        Assert.Empty(PageRules.Validate(With(p => Add(p, "buttonGroup", "actions", [], [Click("click", "two")]))));
        Contains("click needs a button to listen to; there's none with the id nope", Issues(p => Add(p, "buttonGroup", "actions", [], [Click("click", "nope")])));
        Contains("each button needs a label or an icon", Issues(p => Add(p, "buttonGroup", "actions", new() { ["buttons"] = Buttons(new JsonObject { ["id"] = "a" }) })));
        Contains("the id a is used twice", Issues(p => Add(p, "buttonGroup", "actions",
            new() { ["buttons"] = Buttons(new() { ["id"] = "a", ["label"] = "A" }, new() { ["id"] = "a", ["label"] = "B" }) })));
        Contains("a button group has 1 to 10 buttons", Issues(p => Add(p, "buttonGroup", "actions", new() { ["buttons"] = new JsonArray() })));

        // A split button: its menu's items and lines; itemClick names an item, not a line.
        var menu = Buttons(new() { ["id"] = "draft", ["label"] = "Save as draft", ["icon"] = "file" }, new() { ["id"] = "line", ["divider"] = true },
            new() { ["id"] = "discard", ["label"] = "Discard", ["danger"] = true });
        Assert.Empty(PageRules.Validate(With(p => Add(p, "splitButton", "saveMenu", new() { ["items"] = menu.DeepClone() },
            [Click("click", null), new() { Id = "h2", Event = "itemClick", Source = "discard", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" } }]))));
        Contains("itemClick needs a menu item to listen to; there's none with the id line",
            Issues(p => Add(p, "splitButton", "saveMenu", new() { ["items"] = menu.DeepClone() }, [Click("itemClick", "line")])));
        Contains("each item needs a label of at most 100 characters", Issues(p => Add(p, "splitButton", "saveMenu", new() { ["items"] = Buttons(new JsonObject { ["id"] = "x" }) })));
        Contains("click isn't from a part of the split button", Issues(p => Add(p, "splitButton", "saveMenu", [], [Click("click", "draft")])));

        // A link: nowhere, a URL (https, a path, or an expression), or a page with its address values.
        foreach (var target in (JsonObject[])[
            new() { ["to"] = "none" }, new() { ["to"] = "url", ["url"] = "https://example.com", ["newTab"] = true }, new() { ["to"] = "url", ["url"] = "/apps/help" },
            new() { ["to"] = "url", ["url"] = "https://example.com/orders/{{ orderData.total }}" }, new() { ["to"] = "page", ["page"] = "Tickets", ["values"] = new JsonObject { ["ticket"] = "{{ orderData.total }}" } }])
            Assert.True(PageRules.Validate(With(p => Add(p, "link", "help", new() { ["text"] = "Help", ["target"] = target.DeepClone() }))) is [], target.ToJsonString());
        Contains("the URL must start with https://", Issues(p => Add(p, "link", "help", new() { ["target"] = new JsonObject { ["to"] = "url", ["url"] = "javascript:alert(1)" } })));
        Contains("choose the page it goes to", Issues(p => Add(p, "link", "help", new() { ["target"] = new JsonObject { ["to"] = "page" } })));
        Contains("there's no component, data item or variable named nobody", Issues(p => Add(p, "link", "help", new() { ["target"] = new JsonObject { ["to"] = "url", ["url"] = "https://x.io/{{ nobody }}" } })));
        Contains("it goes to a page, a URL, or nowhere", Issues(p => Add(p, "link", "help", new() { ["target"] = new JsonObject { ["to"] = "mail" } })));
        // Its page is checked against the other pages, as Go to's is.
        var tickets = new PageDocument { Name = "Tickets", Params = [new() { Name = "ticket", Type = "number" }] };
        var linked = With(p => Add(p, "link", "help", new() { ["target"] = new JsonObject { ["to"] = "page", ["page"] = "Tickets", ["values"] = new JsonObject { ["id"] = "1" } } }));
        Assert.Contains(PageRules.CheckLinks(linked, [tickets]), i => i.Message == "Tickets's address takes no value id.");
        Assert.Contains(PageRules.CheckLinks(linked, []), i => i.Message == "There's no page named Tickets to go to.");
    }

    [Fact]
    public void Toasts_and_notifications_are_checked()
    {
        ComponentEventHandler Notify(Dictionary<string, JsonNode?> values) => new() { Id = "n", Event = "click", Action = ComponentCatalog.ShowNotification, Params = values };
        List<string> Handler(Dictionary<string, JsonNode?> values) => Issues(p => p.Components[1].Events = [Notify(values)]);

        // Show notification: a preset, or custom with its own icon and color (the theme's or any).
        Assert.Empty(Handler(new() { ["title"] = "Saved", ["look"] = "warning", ["duration"] = 0 }));
        Assert.Empty(Handler(new() { ["title"] = "Saved", ["look"] = "custom", ["icon"] = "rocket", ["color"] = "#ae3ec9" }));
        Assert.Empty(Handler(new() { ["title"] = "Saved", ["look"] = "custom", ["color"] = "info" }));
        Contains("Only a custom notification has its own icon and color", Handler(new() { ["title"] = "Saved", ["icon"] = "rocket" }));
        Contains("A notification's color is one of", Handler(new() { ["title"] = "Saved", ["look"] = "custom", ["color"] = "red" }));
        Contains("A notification's icon must be a Tabler icon's name", Handler(new() { ["title"] = "Saved", ["look"] = "custom", ["icon"] = "Not An Icon" }));
        Contains("A notification looks neutral, success, warning, error, custom", Handler(new() { ["title"] = "Saved", ["look"] = "loud" }));

        // Where the page's notifications show.
        Assert.Empty(PageRules.Validate(With(p => p.Props["toastPosition"] = "top-center")));
        Contains("it must be one of top-start", Issues(p => p.Props["toastPosition"] = "middle"));

        // A toast: a frame, shown by its show method (with other text, which can be an expression), and its events.
        PageComponent Toast(Dictionary<string, JsonNode?> props) => new()
        {
            Id = "t", Type = "toast", Name = "savedToast", Props = props,
            Events = [new() { Id = "c", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "Clicked" } }]
        };
        Assert.Empty(PageRules.Validate(With(p =>
        {
            p.Frames.Add(Toast(new() { ["title"] = "Saved {{ orderData.total }}", ["look"] = "custom", ["icon"] = "rocket", ["color"] = "#ae3ec9", ["duration"] = "0" }));
            p.Components[1].Events = [new() { Id = "s", Event = "click", Action = ComponentCatalog.ControlComponent, Target = "savedToast", Method = "show",
                Params = { ["message"] = "{{ orderData.total }} saved" } }];
        })));
        Contains("it must be one of 3, 5, 10, 0", Issues(p => p.Frames.Add(Toast(new() { ["duration"] = "7" }))));
        Contains("goes on the canvas or in a container, not among the frames", Issues(p => p.Frames.Add(new PageComponent { Id = "x", Type = "text", Name = "text9" })));
        Contains("there's no component, data item or variable named nobody", Issues(p => p.Frames.Add(Toast(new() { ["message"] = "{{ nobody }}" }))));
        Contains("belongs to the page", Issues(p => p.Components.Add(new PageComponent { Id = "y", Type = "toast", Name = "toast2", Layout = new() { X = 0, Y = 60, W = 3, H = 3 } })));
    }

    [Fact]
    public void Run_script_handlers_are_checked()
    {
        ComponentEventHandler Run(Dictionary<string, JsonNode?> values) => new() { Id = "r", Event = "click", Action = ComponentCatalog.RunScript, Params = values };
        List<string> Using(Dictionary<string, JsonNode?> values) => Issues(p =>
        {
            p.Variables.Add(new() { Id = "v", Name = "total", Type = "number", Default = 0 });
            p.Components[1].Events = [Run(values)];
        });
        // Its script isn't an expression ({{ }} in it is the script's own), and its result goes in a variable.
        Assert.Empty(Using(new() { ["script"] = "const rows = await gears.read('orderData'); return rows.length // {{ not an expression }}", ["result"] = "total" }));
        Contains("Run script needs script", Using(new() { ["script"] = "  " }));
        Contains("Run script's result goes in a variable; there's no variable named sum", Using(new() { ["script"] = "return 1", ["result"] = "sum" }));
        Contains("Run script's script must be at most 20,000 characters", Using(new() { ["script"] = new string('x', 20_001) }));
        Assert.True(ComponentCatalog.ActionTypes.Single(a => a.Name == ComponentCatalog.RunScript).CanFail);
        Assert.True(PageRules.HasScripts(With(p => p.Components[1].Events = [Run(new() { ["script"] = "return 1" })])));
        Assert.False(PageRules.HasScripts(With(_ => { })));
        // A component's transformer is a script too.
        Assert.True(PageRules.HasScripts(With(p => p.Components.Add(new PageComponent
        {
            Id = "tt", Type = "table", Name = "scripted", Layout = new() { X = 0, Y = 40, W = 12, H = 10 },
            Props = { ["data"] = new JsonObject { ["item"] = "orderData", ["transform"] = "return rows" } }
        }))));
    }

    [Fact]
    public void Modules_are_checked_as_pages_and_placed_with_their_inputs()
    {
        ModuleDocument Module() => new()
        {
            Name = "Customer summary", Width = 6, Height = 40,
            Data = [new() { Id = "d", Name = "orders", Model = "Order" }],
            Variables = [new() { Id = "i1", Name = "customerId", Type = "text", Input = true, Required = true }, new() { Id = "i2", Name = "title", Type = "text", Input = true, Default = "Orders" },
                new() { Id = "v1", Name = "opened", Type = "number", Default = 0 }],
            Components =
            [
                new() { Id = "t", Type = "text", Name = "heading", Layout = new() { X = 0, Y = 0, W = 12, H = 4 }, Props = { ["value"] = "## {{ title }} for {{ customerId }}" } },
                new() { Id = "tb", Type = "table", Name = "ordersTable", Layout = new() { X = 0, Y = 4, W = 12, H = 30 }, Props = { ["data"] = new JsonObject { ["item"] = "orders", ["filters"] = new JsonArray(new JsonObject { ["field"] = "CustomerId", ["operator"] = "Equals", ["component"] = "customerId" }) } },
                    Events = [new() { Id = "h", Event = "rowClick", Action = ComponentCatalog.SetVariable, Target = "opened", Params = { ["value"] = "{{ opened + 1 }}" } }] }
            ]
        };
        // Its inputs read by name (in expressions and its data item's filter), its variables set by its handlers.
        Assert.Empty(ModuleRules.Validate(Module()));
        var bad = Module();
        bad.Components[1].Events[0].Target = "title";
        Assert.Contains(ModuleRules.Validate(bad), i => i.Message.StartsWith("title is an input: the page sets it"));
        bad = Module();
        bad.Components.Add(new() { Id = "m", Type = ComponentCatalog.Module, Name = "inner", Layout = new() { X = 0, Y = 40, W = 12, H = 10 }, Props = { ["module"] = "Other" } });
        Assert.Contains(ModuleRules.Validate(bad), i => i.Message == "A module can't hold another module, yet.");
        bad = Module();
        bad.Width = 13;
        bad.Components[0].Props["value"] = "{{ nobody }}";
        Assert.Contains(ModuleRules.Validate(bad), i => i.Message == "Its width is 1 to 12 columns.");
        Assert.Contains(ModuleRules.Validate(bad), i => i.Message.Contains("there's no component, data item or variable named nobody"));

        // Placed on a page: it names a module, sets its inputs (fixed, or an expression), and the page reads into it.
        PageComponent Placed(JsonObject inputs) => new()
        {
            Id = "cs", Type = ComponentCatalog.Module, Name = "customerSummary1", Layout = new() { X = 0, Y = 60, W = 6, H = 40 },
            Props = { ["module"] = "Customer summary", ["inputs"] = inputs }
        };
        var page = With(p =>
        {
            p.Components.Add(Placed(new JsonObject { ["customerId"] = "{{ orderData.total }}", ["title"] = "Recent" }));
            p.Components[0].Props["value"] = "{{ customerSummary1.ordersTable.selectedRow.Id }}";
        });
        Assert.Empty(PageRules.Validate(page));
        Assert.Empty(PageRules.CheckModules(page, [Module()]));
        Assert.Contains(PageRules.CheckModules(page, []), i => i.Message == "There's no module named Customer summary.");
        var missing = With(p => p.Components.Add(Placed(new JsonObject { ["title"] = "Recent", ["colour"] = "red" })));
        Assert.Contains(PageRules.CheckModules(missing, [Module()]), i => i.Message == "Customer summary needs its input customerId.");
        Assert.Contains(PageRules.CheckModules(missing, [Module()]), i => i.Message == "Customer summary has no input colour.");
        Contains("Inputs customerId: there's no component, data item or variable named nobody",
            Issues(p => p.Components.Add(Placed(new JsonObject { ["customerId"] = "{{ nobody }}" }))));
        // The module's file round-trips, its inputs marked.
        var text = ModuleRules.Serialize(Module());
        Assert.Contains("\"input\": true", text);
        Assert.Equal(["customerId", "title"], ModuleRules.Parse(text, "m.json").Inputs.Select(i => i.Name));
    }

    [Fact]
    public void Forms_edit_a_record_with_their_inputs_fields()
    {
        PageComponent Input(string name, string type, int y, string? field) => new()
        {
            Id = name, Type = type, Name = name, Layout = new() { X = 0, Y = y, W = 12, H = 9 }, Props = field is null ? [] : new() { ["field"] = field }
        };
        PageComponent Form(params PageComponent[] inputs) => new()
        {
            Id = "form", Type = ComponentCatalog.Form, Name = "orderForm", Layout = new() { X = 0, Y = 60, W = 6, H = 48 },
            Props = { ["data"] = new JsonObject { ["item"] = "order" }, ["mode"] = "edit" },
            Events = [new() { Id = "ok", Event = "success", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "Saved {{ orderForm.record.Id }}" } }],
            Slots = { ["body"] = [.. inputs] }
        };

        // Each input edits a field of the Record item it's bound to; a container inside the form holds inputs too.
        Assert.Empty(Issues(p =>
        {
            p.Params.Add(new() { Name = "order", Type = "text" });
            p.Data.Add(new() { Id = "d2", Name = "order", Kind = DataItemKinds.Record, Model = "Order", RecordId = "{{ page.params.order ?? \"\" }}" });
            p.Components.Add(Form(Input("customerInput", "textInput", 0, "Customer"), Input("totalInput", "numberInput", 9, "Total"),
                new PageComponent { Id = "box", Type = "container", Name = "box", Layout = new() { X = 0, Y = 18, W = 12, H = 20 },
                    Slots = { ["body"] = [Input("shippedInput", "dateInput", 0, "Shipped"), Input("noteInput", "textArea", 9, null)] } }));
        }));
        // Every input has the Field setting, first; nothing else does.
        Assert.Equal("field", ComponentCatalog.Find("textInput")!.Properties[0].Key);
        Assert.Equal("field", ComponentCatalog.Find("checkbox")!.Properties[0].Key);
        Assert.Null(ComponentCatalog.Find("button")!.Property("field"));
        Assert.Contains("Forms", ComponentCatalog.Groups);

        Contains("customerInput already edits Customer in orderForm", Issues(p => p.Components.Add(Form(Input("customerInput", "textInput", 0, "Customer"), Input("other", "textInput", 9, "Customer")))));
        Contains("Field is for an input in a form", Issues(p => p.Components.Add(Input("loose", "textInput", 60, "Customer"))));
        Contains("A form can't go inside another (orderForm)", Issues(p => p.Components.Add(Form(new PageComponent
        {
            Id = "inner", Type = ComponentCatalog.Form, Name = "innerForm", Layout = new() { X = 0, Y = 0, W = 12, H = 20 }
        }))));
        Contains("Mode: it must be one of create, edit, view", Issues(p => p.Components.Add(Form() is var f && (f.Props["mode"] = "delete") is not null ? f : f)));
        Contains("Field: it must be a field's name", Issues(p => p.Components.Add(Form(Input("x", "textInput", 0, "two words")))));
        Assert.Equal(["values", "record", "dirty", "valid", "mode", "hidden"], ComponentCatalog.Find(ComponentCatalog.Form)!.State.Select(s => s.Name));
    }

    [Fact]
    public void List_views_show_their_rows_through_a_template()
    {
        PageComponent List(params PageComponent[] template) => new()
        {
            Id = "list", Type = ComponentCatalog.ListView, Name = "ticketList", Layout = new() { X = 0, Y = 60, W = 6, H = 40 },
            Props = { ["data"] = new JsonObject { ["item"] = "orderData", ["pageSize"] = 10 }, ["searchable"] = true },
            Events = [new() { Id = "ic", Event = "itemClick", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "{{ item.Subject }} ({{ index + 1 }})" } }],
            Slots = { ["body"] = [.. template] }
        };
        PageComponent At(string id, string type, int y, Dictionary<string, JsonNode?> props, List<ComponentEventHandler>? events = null)
            => new() { Id = id, Type = type, Name = id, Layout = new() { X = 0, Y = y, W = 12, H = 4 }, Props = props, Events = events ?? [] };

        // Its template reads the row (item, index), and its handlers know it, as do the list's own.
        var subject = At("subjectText", "text", 0, new() { ["value"] = "**{{ item.Subject }}** #{{ index }}" });
        var open = At("openButton", "button", 4, new() { ["label"] = "Open {{ item.Id }}", ["disabled"] = "{{ item.Closed }}" },
            [new() { Id = "o", Event = "click", Action = ComponentCatalog.ControlComponent, Target = "details", Method = "show" },
             new() { Id = "v", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "{{ item.Subject }}" } }]);
        Assert.Empty(Issues(p => p.Components.Add(List(subject, open))));
        // A container in the template: its components have the row too.
        Assert.Empty(Issues(p => p.Components.Add(List(new PageComponent
        {
            Id = "box", Type = "container", Name = "box", Layout = new() { X = 0, Y = 0, W = 12, H = 10 },
            Slots = { ["body"] = [At("inner", "text", 0, new() { ["value"] = "{{ item.Subject }}" })] }
        }))));

        // Outside a template, there's no row.
        Contains("item is a List view's row", Issues(p => p.Components[0].Props["value"] = "{{ item.Subject }}"));
        Contains("index is a number", Issues(p => p.Components.Add(List(At("t", "text", 0, new() { ["value"] = "{{ index.x }}" })))));
        // The template shows data: no inputs, no lists inside it.
        Contains("ticketList's template shows its rows: inputs aren't allowed", Issues(p => p.Components.Add(List(At("nameInput", "textInput", 0, [])))));
        Contains("A list view can't go inside ticketList's template", Issues(p => p.Components.Add(List(new PageComponent
        {
            Id = "inner", Type = ComponentCatalog.ListView, Name = "innerList", Layout = new() { X = 0, Y = 0, W = 12, H = 20 }
        }))));
        // item and index are kept for the row.
        Contains("item is kept for Gears", Issues(p => p.Variables.Add(new() { Id = "v1", Name = "item", Type = "text" })));
        // Its values for others.
        Assert.Equal(["selectedItem", "items", "page", "total", "hidden"], ComponentCatalog.Find(ComponentCatalog.ListView)!.State.Select(s => s.Name));

        // The Grid view works the same way, in columns; both take the user's filters and sort choices, and how they page.
        var grid = List(subject, open);
        grid.Type = ComponentCatalog.GridView;
        grid.Props["columns"] = "auto";
        grid.Props["cardWidth"] = 300;
        grid.Props["filterFields"] = new JsonArray("Status", "Priority");
        grid.Props["sortFields"] = new JsonArray("Subject");
        grid.Props["paging"] = "scroll";
        Assert.Empty(Issues(p => p.Components.Add(grid)));
        Contains("it must be a list of at most 10 fields, each once", Issues(p => p.Components.Add(List() is var l && (l.Props["filterFields"] = new JsonArray("A", "A")) is not null ? l : l)));
        Contains("it must be one of pages, more, scroll", Issues(p => p.Components.Add(List() is var l && (l.Props["paging"] = "infinite") is not null ? l : l)));
        Contains("A list view has no property columns", Issues(p => p.Components.Add(List() is var l && (l.Props["columns"] = "2") is not null ? l : l)));
        Contains("A grid view can't go inside ticketList's template", Issues(p => p.Components.Add(List(new PageComponent
        {
            Id = "inner", Type = ComponentCatalog.GridView, Name = "innerGrid", Layout = new() { X = 0, Y = 0, W = 12, H = 20 }
        }))));
    }

    [Fact]
    public void Html_and_iframes_are_checked()
    {
        List<string> Put(string type, Dictionary<string, JsonNode?> props, List<ComponentEventHandler>? events = null) => Issues(p => p.Components.Add(
            new PageComponent { Id = "x", Type = type, Name = "embed", Layout = new() { X = 0, Y = 60, W = 6, H = 12 }, Props = props, Events = events ?? [] }));

        // HTML: markup with values, links and images that are https or the app's own, and data-action.
        Assert.Empty(Put("html", []));
        Assert.Empty(Put("html", new()
        {
            ["html"] = "<div class=\"x\" style=\"color: var(--tblr-primary)\"><h3>{{ orderData.total }} orders</h3><a href=\"/apps/help\">Help</a> <a href='https://example.com?a=1&amp;b=2'>Site</a> "
                + "<a href=\"#top\">Top</a> <a href=\"mailto:a@b.co\">Mail</a><img src=\"https://example.com/a.png\" alt=\"\"><button data-action=\"approve\">Approve</button><a href=\"{{ orderData.total }}\">x</a></div>",
            ["css"] = "h3 { color: var(--tblr-primary); background: url('https://example.com/bg.png'); } :host { display: block; }"
        }, [new() { Id = "a", Event = "click", Source = "approve", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "Approved" } },
            new() { Id = "b", Event = "click", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "Any click" } }]));
        foreach (var (html, problem) in new[]
        {
            ("<script>alert(1)</script>", "it can't have <script>"),
            ("<SCRIPT src=\"https://x.io/a.js\"></SCRIPT>", "it can't have <script>"),
            ("<form><button>Go</button></form>", "it can't have <form>"),
            ("<style>p { color: red }</style>", "its styles go in CSS"),
            ("<iframe src=\"https://x.io\"></iframe>", "it can't have <iframe>"),
            ("<img src=x onerror=\"alert(1)\">", "<img> can't have onerror"),
            ("<a href=\"javascript:alert(1)\">x</a>", "<a>'s href must be an https address"),
            ("<a href=\"jav&#x61;script:alert(1)\">x</a>", "<a>'s href must be an https address"),
            ("<img src=\"http://x.io/a.png\">", "<img>'s src must be an https address"),
            ("<img src=\"data:image/png;base64,AAAA\">", "<img>'s src must be an https address"),
            ("<a href=\"//evil.io\">x</a>", "<a>'s href must be an https address"),
            ("<div style=\"background:url(http://x.io/a.png)\">x</div>", "<div>'s style: url() must be an https address"),
        })
            Contains(problem, Put("html", new() { ["html"] = html }));
        Contains("it can't @import", Put("html", new() { ["css"] = "@import url('https://x.io/a.css');" }));
        Contains("url() must be an https address", Put("html", new() { ["css"] = "div { background: url(http://x.io/a.png) }" }));
        Contains("there's no component, data item or variable named nobody", Put("html", new() { ["html"] = "<p>{{ nobody }}</p>" }));
        Contains("CSS doesn't take expressions", Put("html", new() { ["css"] = "p { color: {{ orderData.total }} }" }));
        Contains("click's data-action is a name", Put("html", [], [new() { Id = "a", Event = "click", Source = "two words", Action = ComponentCatalog.ShowNotification, Params = { ["title"] = "x" } }]));

        // An iframe: https or a path on the app, its sandbox's switches.
        Assert.Empty(Put("iframe", new() { ["url"] = "https://maps.example.com/embed?q=1", ["allowForms"] = true, ["referrer"] = "origin" }));
        Assert.Empty(Put("iframe", new() { ["url"] = "/apps/report" }));
        Assert.Empty(Put("iframe", new() { ["url"] = "https://example.com/orders/{{ orderData.total }}" }));
        Contains("Address: it must start with https://", Put("iframe", new() { ["url"] = "http://example.com" }));
        Contains("Address: it must start with https://", Put("iframe", new() { ["url"] = "javascript:alert(1)" }));
        Contains("it must be one of no-referrer", Put("iframe", new() { ["referrer"] = "unsafe-url" }));

        // The project's allowed domains: a site on the list or under it; a path on the app; not a site from an expression.
        PageDocument Framed(string url) => With(p => p.Components.Add(new PageComponent { Id = "x", Type = "iframe", Name = "embed", Layout = new() { X = 0, Y = 60, W = 6, H = 12 }, Props = { ["url"] = url } }));
        string[] domains = ["example.com", "maps.google.com"];
        Assert.Empty(PageRules.CheckFrameDomains(Framed("https://evil.io"), null));
        foreach (var url in new[] { "https://example.com/a", "https://www.example.com", "https://maps.google.com/x?y=1", "/apps/report", "https://example.com/{{ orderData.total }}" })
            Assert.True(PageRules.CheckFrameDomains(Framed(url), domains) is [], url);
        Assert.Contains(PageRules.CheckFrameDomains(Framed("https://evil.io/a"), domains), i => i.Message.StartsWith("evil.io isn't one of the sites"));
        Assert.Contains(PageRules.CheckFrameDomains(Framed("https://example.com.evil.io/a"), domains), i => i.Message.StartsWith("example.com.evil.io isn't"));
        Assert.Contains(PageRules.CheckFrameDomains(Framed("https://google.com"), domains), i => i.Message.StartsWith("google.com isn't"));
        Assert.Contains(PageRules.CheckFrameDomains(Framed("{{ orderData.total }}"), domains), i => i.Message.Contains("written out, not from an expression"));
        Assert.True(PageRules.IsDomain("maps.example.org"));
        Assert.False(PageRules.IsDomain("https://example.com"));
        Assert.Empty(Views.AppBuilderRules.ValidateFrameDomains(["example.com", "a.b.example.co.uk"]));
        Assert.Single(Views.AppBuilderRules.ValidateFrameDomains(["example.com/path"]));
    }

    [Fact]
    public void Times_and_dates_and_times_are_checked()
    {
        List<string> Input(string type, Dictionary<string, JsonNode?> props) => Issues(p => p.Components.Add(
            new PageComponent { Id = "when", Type = type, Name = "when", Layout = new() { X = 0, Y = 60, W = 6, H = 9 }, Props = props }));

        // A time: 24-hour, with seconds or not; its hours, seconds and list.
        Assert.Empty(Input("timeInput", new() { ["value"] = "09:30", ["min"] = "08:00", ["max"] = "17:30:00", ["hours"] = "12", ["seconds"] = true, ["step"] = "15" }));
        Assert.Empty(Input("timeInput", new() { ["value"] = "{{ upper(\"09:30\") }}", ["step"] = "none" }));
        foreach (var wrong in new[] { "9:30", "24:00", "12:60", "09:30 PM", "2026-11-09T09:30:00Z" })
            Contains("it must be a time of day, 24-hour", Input("timeInput", new() { ["value"] = wrong }));
        Contains("it must be one of none, 1, 5, 15, 30, 60", Input("timeInput", new() { ["step"] = "10" }));

        // A date and time: always UTC, with Z.
        Assert.Empty(Input("dateTimeInput", new() { ["value"] = "2026-11-09T14:30:00Z", ["min"] = "2026-01-01T00:00Z", ["max"] = "2026-12-31T23:59:59.999Z", ["format"] = "iso" }));
        foreach (var wrong in new[] { "2026-11-09T14:30:00", "2026-11-09T14:30:00+01:00", "2026-11-09", "2026-02-30T10:00:00Z", "14:30" })
            Contains("it must be a date and time in UTC", Input("dateTimeInput", new() { ["value"] = wrong }));
        // It has no inline calendar.
        Contains("has no property inline", Input("dateTimeInput", new() { ["inline"] = true }));
    }

    [Fact]
    public void Components_declare_what_others_can_read()
    {
        string[] State(string type) => [.. ComponentCatalog.Find(type)!.State.Select(s => s.Name)];
        Assert.Equal(["value", "hidden"], State("textInput"));
        Assert.Equal(["selectedRow", "selectedRows", "page", "total", "rows", "hidden"], State("editableTable"));
        Assert.Equal(["selectedPoint", "data", "hidden"], State("barChart"));
        Assert.Equal(["value", "compareValue", "trend", "hidden"], State("trendCard"));
        Assert.Equal(["step", "hidden"], State("steppedContainer"));
        Assert.Equal(["params", "record"], State(ComponentCatalog.PageType));
        Assert.Equal(["loading", "error", "total", "record", "found"], ComponentCatalog.DataItemType.State.Select(s => s.Name));
        Assert.Contains(ComponentCatalog.Find(ComponentCatalog.PageType)!.Events, e => e.Name == "paramsChange");
        // Every type's values have a known type, and each name once.
        foreach (var type in ComponentCatalog.Types)
        {
            Assert.All(type.State, s => Assert.Contains(s.Type, (string[])["text", "number", "boolean", "date", "list", "object"]));
            Assert.Equal(type.State.Count, type.State.Select(s => s.Name).Distinct().Count());
        }
        Assert.Equal(ComponentCatalog.Actions, ComponentCatalog.Dto.Actions.Select(a => a.Name));
    }

    [Fact]
    public void A_charts_fields_are_checked()
    {
        PageComponent Chart(string type, JsonObject chart, JsonNode? option = null)
        {
            var component = new PageComponent
            {
                Id = "ch", Type = type, Name = "sales", Layout = new() { X = 0, Y = 20, W = 6, H = 40 },
                Props =
                {
                    ["data"] = new JsonObject { ["item"] = "orderData", ["pageSize"] = 25, ["filters"] = new JsonArray(), ["sort"] = null },
                    ["chart"] = chart
                }
            };
            if (option is not null)
                component.Props["option"] = option;
            return component;
        }
        JsonObject Fields(Action<JsonObject>? change = null)
        {
            var chart = new JsonObject
            {
                ["x"] = new JsonObject { ["field"] = "Placed", ["bucket"] = "Month" }, ["splitBy"] = "Region",
                ["series"] = new JsonArray(new JsonObject { ["field"] = "Total", ["aggregate"] = "Sum", ["label"] = "Revenue", ["color"] = "green" },
                    new JsonObject { ["field"] = null, ["aggregate"] = "Count", ["type"] = "line" }),
                ["limit"] = 12, ["order"] = "value", ["descending"] = true
            };
            change?.Invoke(chart);
            return chart;
        }

        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Chart("barChart", Fields())))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Chart("customChart", Fields(), new JsonObject { ["series"] = new JsonArray() })))));
        Contains("groups dates by Year, Month or Day", Issues(p => p.Components.Add(Chart("lineChart", Fields(c => c["x"] = new JsonObject { ["field"] = "Placed", ["bucket"] = "Week" })))));
        Contains("its X axis needs a field", Issues(p => p.Components.Add(Chart("lineChart", Fields(c => c["x"] = new JsonObject())))));
        Contains("total must be Count, Sum", Issues(p => p.Components.Add(Chart("barChart", Fields(c => c["series"] = new JsonArray(new JsonObject { ["aggregate"] = "Median" }))))));
        Contains("Sum needs a field", Issues(p => p.Components.Add(Chart("barChart", Fields(c => c["series"] = new JsonArray(new JsonObject { ["aggregate"] = "Sum" }))))));
        Contains("drawn as a bar, line or area", Issues(p => p.Components.Add(Chart("mixedChart", Fields(c => c["series"] = new JsonArray(new JsonObject { ["aggregate"] = "Count", ["type"] = "pie" }))))));
        Contains("limit must be 0 to 1,000", Issues(p => p.Components.Add(Chart("pieChart", Fields(c => c["limit"] = 5000)))));
        Contains("has no setting colour", Issues(p => p.Components.Add(Chart("pieChart", Fields(c => c["colour"] = "red")))));
        Contains("must be a JSON object", Issues(p => p.Components.Add(Chart("customChart", Fields(), new JsonArray()))));
    }

    [Fact]
    public void A_cards_totals_are_checked()
    {
        PageComponent Card(JsonNode total) => new()
        {
            Id = "cd", Type = "trendCard", Name = "revenue", Layout = new() { X = 0, Y = 20, W = 3, H = 20 },
            Props = { ["data"] = new JsonObject { ["item"] = "orderData", ["pageSize"] = 25, ["filters"] = new JsonArray(), ["sort"] = null }, ["total"] = total }
        };
        JsonObject Total(string aggregate, string? field = null, JsonObject? trend = null) => new() { ["aggregate"] = aggregate, ["field"] = field, ["trend"] = trend };
        JsonObject Periods(string bucket = "Month", int periods = 12) => new() { ["field"] = "Placed", ["bucket"] = bucket, ["periods"] = periods };

        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Card(Total("Count"))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Card(Total("Sum", "Total", Periods()))))));
        Contains("must be Count, Sum, Average", Issues(p => p.Components.Add(Card(Total("Median", "Total")))));
        Contains("Average needs a field", Issues(p => p.Components.Add(Card(Total("Average")))));
        Contains("years, months or days", Issues(p => p.Components.Add(Card(Total("Count", trend: Periods("Week"))))));
        Contains("2 to 60 periods", Issues(p => p.Components.Add(Card(Total("Count", trend: Periods(periods: 100))))));
        Contains("need a date field", Issues(p => p.Components.Add(Card(Total("Count", trend: new JsonObject { ["bucket"] = "Month" })))));
    }

    [Fact]
    public void An_image_grids_pictures_and_fields_are_checked()
    {
        PageComponent Grid(JsonNode? images = null, JsonNode? gallery = null)
        {
            var grid = new PageComponent { Id = "gr", Type = "imageGrid", Name = "photos", Layout = new() { X = 0, Y = 20, W = 6, H = 36 } };
            if (images is not null) grid.Props["images"] = images;
            if (gallery is not null) grid.Props["gallery"] = gallery;
            return grid;
        }
        JsonObject Picture(string from, string? name, string? url = null) => new()
        {
            ["src"] = new JsonObject { ["from"] = from, ["name"] = name, ["url"] = url }, ["alt"] = "A picture", ["caption"] = "Caption"
        };

        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Grid(new JsonArray(Picture("page", "a.png"), Picture("url", null, "https://example.com/b.png")))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Grid(gallery: new JsonObject { ["image"] = "Photo", ["from"] = "storage", ["caption"] = "Name", ["alt"] = null })))));
        Contains("a picture: its URL must start with https://", Issues(p => p.Components.Add(Grid(new JsonArray(Picture("url", null, "javascript:x"))))));
        Contains("at most 100 pictures", Issues(p => p.Components.Add(Grid(new JsonArray([.. Enumerable.Range(0, 101).Select(_ => (JsonNode)Picture("page", "a.png"))])))));
        Contains("a picture has no setting title", Issues(p => p.Components.Add(Grid(new JsonArray(new JsonObject { ["src"] = Picture("page", "a.png")["src"]!.DeepClone(), ["title"] = "x" })))));
        Contains("URLs (url), File Storage names (storage) or page files (page)", Issues(p => p.Components.Add(Grid(gallery: new JsonObject { ["image"] = "Photo", ["from"] = "disk" }))));
    }

    [Fact]
    public void An_images_source_is_checked()
    {
        PageComponent Image(JsonNode src) => new()
        {
            Id = "im", Type = "image", Name = "hero", Layout = new() { X = 0, Y = 20, W = 4, H = 24 }, Props = { ["src"] = src }
        };
        JsonObject Source(string from, string? name = null, string? url = null) => new() { ["from"] = from, ["name"] = name, ["url"] = url };

        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Image(Source("page", "hero.png"))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Image(Source("storage", "Team photo.jpg"))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Image(Source("url", url: "https://example.com/a.png"))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Image(Source("url", url: "/apps/logo.png"))))));
        Assert.Empty(PageRules.Validate(With(p => p.Components.Add(Image(Source("page"))))));
        Contains("no folders", Issues(p => p.Components.Add(Image(Source("page", "../secrets.png")))));
        Contains("must start with https://", Issues(p => p.Components.Add(Image(Source("url", url: "javascript:alert(1)")))));
        Contains("must start with https://", Issues(p => p.Components.Add(Image(Source("url", url: "//evil.example/a.png")))));
        Contains("comes from the page's files", Issues(p => p.Components.Add(Image(Source("disk", "a.png")))));
        Contains("has no setting path", Issues(p => p.Components.Add(Image(new JsonObject { ["from"] = "page", ["path"] = "a" }))));
    }

    [Fact]
    public void A_pictures_url_can_be_an_expression_of_what_it_reads()
    {
        void Picture(PageDocument p, string url) => p.Components.Add(new PageComponent
        {
            Id = "avatar", Type = "circularImage", Name = "avatar", Layout = new() { X = 0, Y = 60, W = 2, H = 10 },
            Props = { ["src"] = new JsonObject { ["from"] = "url", ["name"] = null, ["url"] = url } }
        });
        // Read from what the page has; an address that isn't one is still refused.
        Assert.Empty(PageRules.Validate(With(p =>
        {
            p.Variables.Add(new PageVariable { Id = "v", Name = "photo", Type = "text", Default = "" });
            Picture(p, "{{ photo }}");
        })));
        Contains("Image: there's no component, data item or variable named nothing", Issues(p => Picture(p, "{{ nothing.url }}")));
        Contains("its URL must start with https://", Issues(p => Picture(p, "javascript:alert(1)")));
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
        Data = [new() { Id = "d1", Name = "orderData", Model = "Order" }],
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
