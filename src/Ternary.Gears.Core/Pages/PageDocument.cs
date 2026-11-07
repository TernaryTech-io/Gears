using System.Text.Json.Nodes;

namespace Ternary.Gears.Pages;

/// <summary>
/// A page built in the Page Builder, as saved in <c>.gears/pages/{name}.json</c>: its properties,
/// the components on its canvas, its frames (side, modal and split panels), and its event handlers.
/// </summary>
public sealed class PageDocument
{
    /// <summary>The file format's version.</summary>
    public int Version { get; set; } = PageRules.Version;

    /// <summary>The page's name: its file, its place in the menu, and its address in the app.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The page's properties (<see cref="ComponentCatalog.PageType"/>), by key; those left out have their defaults.</summary>
    public Dictionary<string, JsonNode?> Props { get; set; } = [];

    /// <summary>The components on the page's canvas, a 12-column grid.</summary>
    public List<PageComponent> Components { get; set; } = [];

    /// <summary>The page's frames: side, modal and split panels.</summary>
    public List<PageComponent> Frames { get; set; } = [];

    /// <summary>What happens on the page's own events (<c>load</c>). Phase 2.</summary>
    public List<ComponentEventHandler> Events { get; set; } = [];
}

/// <summary>A component on a page.</summary>
public sealed class PageComponent
{
    /// <summary>Stays the same when it's renamed or moved; unique on the page.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Its type, from <see cref="ComponentCatalog"/>.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The name people and event handlers know it by (<c>sidePanel1</c>); unique on the page.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Its place on a grid; in a stack, only the height (and none means its content's height). Frames have none.</summary>
    public GridLayout? Layout { get; set; }

    /// <summary>Its properties, by key; those left out have their defaults.</summary>
    public Dictionary<string, JsonNode?> Props { get; set; } = [];

    /// <summary>A container's components, by slot (<c>body</c>).</summary>
    public Dictionary<string, List<PageComponent>> Slots { get; set; } = [];

    /// <summary>What happens on its events. Phase 2.</summary>
    public List<ComponentEventHandler> Events { get; set; } = [];
}

/// <summary>A place on a grid, in columns and rows (<see cref="ComponentCatalog.RowHeight"/> pixels each).</summary>
public sealed class GridLayout
{
    /// <summary>The first column, from 0.</summary>
    public int X { get; set; }

    /// <summary>The first row, from 0.</summary>
    public int Y { get; set; }

    /// <summary>The columns it spans, 1 to 12.</summary>
    public int W { get; set; } = ComponentCatalog.Columns;

    /// <summary>The rows it spans.</summary>
    public int H { get; set; }
}

/// <summary>What happens when a component's event happens (Page Builder phase 2).</summary>
public sealed class ComponentEventHandler
{
    /// <summary>Unique among the component's handlers.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The event, one the component's type declares.</summary>
    public string Event { get; set; } = string.Empty;

    /// <summary>For an event from a part of the component: which one (a footer button's id).</summary>
    public string? Source { get; set; }

    /// <summary>What it does, one of <see cref="ComponentCatalog.Actions"/>.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>For <see cref="ComponentCatalog.ControlComponent"/>: the component's name.</summary>
    public string? Target { get; set; }

    /// <summary>For <see cref="ComponentCatalog.ControlComponent"/>: the method, one the target's type declares.</summary>
    public string? Method { get; set; }

    /// <summary>The method's or action's values, by name.</summary>
    public Dictionary<string, JsonNode?> Params { get; set; } = [];
}

/// <summary>A button in a side or modal panel's footer.</summary>
public sealed class FooterButton
{
    /// <summary>Unique in the footer; event handlers name the button by it.</summary>
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    /// <summary><c>solid</c>, <c>outline</c> or <c>ghost</c>.</summary>
    public string Variant { get; set; } = "solid";

    /// <summary>One of the button colors.</summary>
    public string Color { get; set; } = "primary";
}
