using System.Text.Json.Nodes;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Each component type's sizing (App-Design-Plan.md, phase 3), and page format 2: a component that
/// holds others has a Height instead of "Expand content to fit", and older pages and modules are
/// brought up to date as they're read.
/// </summary>
public class PageSizingTests
{
    [Fact]
    public void Each_type_says_how_its_height_is_decided()
    {
        Assert.Equal(ComponentSizing.Hug, ComponentCatalog.SizingOf("textInput"));
        Assert.Equal(ComponentSizing.Hug, ComponentCatalog.SizingOf("button"));
        Assert.Equal(ComponentSizing.Hug, ComponentCatalog.SizingOf("statCard"));
        Assert.Equal(ComponentSizing.Fixed, ComponentCatalog.SizingOf("barChart"));
        Assert.Equal(ComponentSizing.Fixed, ComponentCatalog.SizingOf("sparkline"));
        Assert.Equal(ComponentSizing.Fixed, ComponentCatalog.SizingOf("iframe"));
        Assert.Equal(ComponentSizing.Container, ComponentCatalog.SizingOf("collapsibleContainer"));
        Assert.Equal(ComponentSizing.Container, ComponentCatalog.SizingOf("table"));
        Assert.Equal(ComponentSizing.Container, ComponentCatalog.SizingOf(ComponentCatalog.Module));

        // Every one that holds others or rows has a Height, Fit content unless set; no component
        // has Expand content to fit any more (panels do).
        foreach (var type in ComponentCatalog.Types.Where(t => t.Placement == ComponentPlacement.Content))
        {
            Assert.Null(type.Property("expandToFit"));
            if (type.Sizing == ComponentSizing.Container)
                Assert.Equal("auto", type.Property("height")?.Default?.GetValue<string>());
        }
        Assert.NotNull(ComponentCatalog.Find("sidePanel")!.Property("expandToFit"));
    }

    [Fact]
    public void An_older_pages_expand_content_to_fit_becomes_its_height()
    {
        const string json = """
            {
              "version": 1, "name": "Old",
              "components": [
                { "id": "c1", "type": "container", "name": "outer", "layout": { "x": 0, "y": 0, "w": 12, "h": 30 }, "props": { "expandToFit": true },
                  "slots": { "body": [
                    { "id": "c2", "type": "container", "name": "inner", "layout": { "x": 0, "y": 0, "w": 6, "h": 20 }, "props": { "expandToFit": false } }
                  ] } },
                { "id": "t1", "type": "table", "name": "people", "layout": { "x": 0, "y": 30, "w": 12, "h": 30 }, "props": { "height": "auto" } }
              ],
              "frames": [
                { "id": "p1", "type": "sidePanel", "name": "panel", "props": { "expandToFit": true },
                  "slots": { "body": [ { "id": "c3", "type": "form", "name": "form1", "props": { "expandToFit": false, "height": "auto" } } ] } }
              ]
            }
            """;
        var page = PageRules.Parse(json, "Old.json");

        Assert.Equal(PageRules.Version, page.Version);
        var outer = page.Components[0];
        Assert.False(outer.Props.ContainsKey("expandToFit"));
        Assert.False(outer.Props.ContainsKey("height"));
        var inner = outer.Slots["body"][0];
        Assert.False(inner.Props.ContainsKey("expandToFit"));
        Assert.Equal("fixed", inner.Props["height"]!.GetValue<string>());
        Assert.Equal("auto", page.Components[1].Props["height"]!.GetValue<string>());
        // A panel keeps its own; what's in it is upgraded, and a Height already set stays.
        Assert.True(page.Frames[0].Props["expandToFit"]!.GetValue<bool>());
        Assert.Equal("auto", page.Frames[0].Slots["body"][0].Props["height"]!.GetValue<string>());
        Assert.False(page.Frames[0].Slots["body"][0].Props.ContainsKey("expandToFit"));
    }

    [Fact]
    public void A_current_page_is_left_as_it_is()
    {
        var component = new PageComponent { Id = "c1", Type = "container", Name = "c1", Props = { ["expandToFit"] = JsonValue.Create(false) } };
        PageRules.Upgrade(PageRules.Version, [component]);
        Assert.True(component.Props.ContainsKey("expandToFit"));
    }
}
