using System.Text.Json.Nodes;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Page format 3 (App-Design-Plan.md, phase 5): the page, its split panels and a module are stacks,
/// with Columns components putting components side by side, each column with its widths on a
/// desktop, a tablet and a phone. Older pages and modules, laid out on grids, are restacked.
/// </summary>
public class PageColumnsTests
{
    private static PageComponent Columns(JsonArray columns) => new()
    {
        Id = "cols", Type = ComponentCatalog.ColumnsType, Name = "cols", Layout = new() { W = 12, H = 10 },
        Props = { ["columns"] = columns },
        Slots = { ["left"] = [new() { Id = "t1", Type = "text", Name = "leftText", Layout = new() { W = 12, H = 5 } }] }
    };

    private static List<PageIssue> Check(PageComponent component) => PageRules.Validate(new PageDocument { Name = "P", Components = [component] });

    [Fact]
    public void A_columns_widths_are_twelfths_auto_or_fill_on_each_device()
    {
        Assert.Empty(Check(Columns([
            new JsonObject { ["id"] = "left", ["span"] = 8, ["tablet"] = 6, ["phone"] = 12 },
            new JsonObject { ["id"] = "right", ["span"] = "fill", ["phone"] = "auto" }])));
        // Its slots are its columns: one that isn't is reported.
        var stray = Columns([new JsonObject { ["id"] = "right", ["span"] = 12 }]);
        Assert.Contains(Check(stray), i => i.Message.Contains("cols has no column left"));
        Assert.Contains(Check(Columns([new JsonObject { ["id"] = "left", ["span"] = 13 }])), i => i.Message.Contains("1 to 12 twelfths"));
        Assert.Contains(Check(Columns([new JsonObject { ["id"] = "left", ["span"] = 6, ["phone"] = "half" }])), i => i.Message.Contains("1 to 12 twelfths"));
        Assert.Contains(Check(Columns([new JsonObject { ["id"] = "left", ["span"] = 6 }, new JsonObject { ["id"] = "left", ["span"] = 6 }])), i => i.Message.Contains("used twice"));
        Assert.Contains(Check(Columns([new JsonObject { ["id"] = "left" }])), i => i.Message.Contains("1 to 12 twelfths"));
        Assert.Contains(Check(Columns([new JsonObject { ["id"] = "left", ["span"] = 6, ["width"] = 3 }])), i => i.Message.Contains("its widths"));
        Assert.Contains(Check(Columns([])), i => i.Message.Contains("at least one column"));
    }

    [Fact]
    public void An_older_pages_grid_becomes_a_stack_with_columns()
    {
        static JsonObject At(string id, int x, int y, int w, int h) => new()
        {
            ["id"] = id, ["type"] = "text", ["name"] = id, ["layout"] = new JsonObject { ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h }
        };
        var page = new JsonObject
        {
            ["version"] = 2, ["name"] = "Old",
            ["components"] = new JsonArray(
                At("header", 0, 0, 12, 5),
                // Side by side, the right one two high.
                At("left", 0, 5, 6, 10), At("rightTop", 6, 5, 6, 4), At("rightBottom", 6, 9, 6, 6),
                // Alone, narrower than the page.
                At("lone", 3, 18, 6, 5),
                // Apart, with a gap between.
                At("west", 0, 30, 3, 5), At("east", 8, 31, 4, 5)),
            ["frames"] = new JsonArray(new JsonObject
            {
                ["id"] = "split", ["type"] = "splitPanel", ["name"] = "split",
                ["slots"] = new JsonObject { ["body"] = new JsonArray(At("a", 0, 0, 6, 5), At("b", 6, 0, 6, 5)) }
            })
        };
        var upgraded = PageRules.Parse(page.ToJsonString(), "Old.json");

        Assert.Equal(PageRules.Version, upgraded.Version);
        Assert.Empty(PageRules.Validate(upgraded));
        Assert.Equal(["header", "columns1", "lone", "columns2"], upgraded.Components.Select(c => c.Name));
        Assert.Equal(new GridLayout { W = 12, H = 5 }, upgraded.Components[0].Layout, Same);

        var two = upgraded.Components[1];
        Assert.Equal(ComponentCatalog.ColumnsType, two.Type);
        Assert.Equal(10, two.Layout!.H);
        Assert.Equal("""[{"id":"column1","span":6},{"id":"column2","span":6}]""", two.Props["columns"]!.ToJsonString());
        Assert.Equal(["left"], two.Slots["column1"].Select(c => c.Name));
        Assert.Equal(["rightTop", "rightBottom"], two.Slots["column2"].Select(c => c.Name));
        Assert.Equal(new GridLayout { W = 12, H = 6 }, two.Slots["column2"][1].Layout, Same);

        Assert.Equal(new GridLayout { W = 6, H = 5 }, upgraded.Components[2].Layout, Same);

        // The gap between west and east is an empty column.
        var apart = upgraded.Components[3];
        Assert.Equal("""[{"id":"column1","span":3},{"id":"column2","span":5},{"id":"column3","span":4}]""", apart.Props["columns"]!.ToJsonString());
        Assert.Equal(["west"], apart.Slots["column1"].Select(c => c.Name));
        Assert.False(apart.Slots.ContainsKey("column2"));
        Assert.Equal(["east"], apart.Slots["column3"].Select(c => c.Name));

        // A split panel's grid too, with a name the page hasn't used.
        var split = upgraded.Frames[0].Slots["body"];
        Assert.Equal(["columns3"], split.Select(c => c.Name));
    }

    [Fact]
    public void An_older_module_is_restacked_as_a_page_is()
    {
        var module = ModuleRules.Parse("""
            { "version": 2, "name": "Summary", "width": 12, "height": 30,
              "components": [
                { "id": "a", "type": "text", "name": "a", "layout": { "x": 0, "y": 0, "w": 6, "h": 5 } },
                { "id": "b", "type": "text", "name": "b", "layout": { "x": 6, "y": 0, "w": 6, "h": 5 } } ] }
            """, "Summary.json");
        Assert.Equal(PageRules.Version, module.Version);
        Assert.Equal(["columns1"], module.Components.Select(c => c.Name));
        Assert.Equal(["a"], module.Components[0].Slots["column1"].Select(c => c.Name));
    }

    private static readonly IEqualityComparer<GridLayout?> Same = EqualityComparer<GridLayout?>.Create(
        (a, b) => a is not null && b is not null && a.X == b.X && a.Y == b.Y && a.W == b.W && a.H == b.H, l => l?.W ?? 0);
}
