using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Pages;

/// <summary>Where a component goes: on a grid or in a stack, as a frame of the page, or the page itself.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ComponentPlacement>))]
public enum ComponentPlacement
{
    /// <summary>On a grid (the page's canvas, a split panel, a container) or in a stack (a side or modal panel).</summary>
    Content,
    /// <summary>Belongs to the page rather than its grid: the side, modal and split panels.</summary>
    Frame,
    /// <summary>The page itself.</summary>
    Page
}

/// <summary>How a container lays out its children.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SlotLayout>))]
public enum SlotLayout
{
    /// <summary>The 12-column grid: each child has a column, row, width and height.</summary>
    Grid,
    /// <summary>One column, top to bottom, each child full width.</summary>
    Stack
}

/// <summary>What a property holds, and so how the inspector edits it and how it's checked.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PropertyKind>))]
public enum PropertyKind
{
    /// <summary>One line of text.</summary>
    Text,
    /// <summary>Markdown, several lines.</summary>
    Markdown,
    /// <summary>A number, within <see cref="PropertyDefinition.Min"/> and <see cref="PropertyDefinition.Max"/>.</summary>
    Number,
    /// <summary>On or off.</summary>
    Boolean,
    /// <summary>One of <see cref="PropertyDefinition.Options"/>.</summary>
    Choice,
    /// <summary>One of <see cref="PropertyDefinition.Options"/> or, when <see cref="PropertyDefinition.Units"/> are given, a custom size such as <c>480px</c> or <c>40%</c>.</summary>
    Size,
    /// <summary>One of <see cref="PropertyDefinition.Options"/> (the theme's colors) or a color as <c>#rrggbb</c>.</summary>
    Color,
    /// <summary>A Tabler icon's name, such as <c>check</c>; empty for none.</summary>
    Icon,
    /// <summary>A panel footer's buttons: a list of <see cref="FooterButton"/>.</summary>
    Buttons
}

/// <summary>A choice a property offers.</summary>
public sealed record PropertyOption(string Value, string Label, string? Hint = null);

/// <summary>A property of a component type, shown in the inspector.</summary>
/// <param name="Key">The key it's saved under, in the component's <c>props</c>.</param>
/// <param name="Section">The inspector section: Content, Interaction, Appearance or Spacing.</param>
public sealed record PropertyDefinition(string Key, string Label, string Section, PropertyKind Kind)
{
    /// <summary>The value when it isn't set.</summary>
    public JsonNode? Default { get; init; }

    /// <summary>For <see cref="PropertyKind.Choice"/>, <see cref="PropertyKind.Size"/> and <see cref="PropertyKind.Color"/>.</summary>
    public IReadOnlyList<PropertyOption>? Options { get; init; }

    /// <summary>For <see cref="PropertyKind.Size"/>: the units a custom size can be in (<c>px</c>, <c>%</c>); none means presets only.</summary>
    public IReadOnlyList<string>? Units { get; init; }

    /// <summary>For numbers and custom sizes: the smallest and largest values.</summary>
    public double? Min { get; init; }

    /// <inheritdoc cref="Min"/>
    public double? Max { get; init; }

    /// <summary>For text: the longest it can be.</summary>
    public int? MaxLength { get; init; }

    /// <summary>Whether it will take an expression bound to other values (Page Builder phase 2); plain values only until then.</summary>
    public bool Bindable { get; init; }

    /// <summary>A line of help under it in the inspector.</summary>
    public string? Help { get; init; }
}

/// <summary>Something a component reports, which event handlers (phase 2) act on.</summary>
/// <param name="Name">How handlers name it, such as <c>show</c>.</param>
/// <param name="Source">When it comes from a part of the component, what kind of part (<c>button</c>: a footer button, named by the handler's <c>source</c>).</param>
public sealed record EventDefinition(string Name, string Label, string Description, string? Source = null);

/// <summary>A value a method takes.</summary>
public sealed record MethodParameter(string Name, string Label, PropertyKind Kind, bool Required = false);

/// <summary>Something other components' event handlers can tell a component to do.</summary>
public sealed record MethodDefinition(string Name, string Label, string Description, IReadOnlyList<MethodParameter> Parameters);

/// <summary>A place a container holds components in.</summary>
public sealed record SlotDefinition(string Name, string Label, SlotLayout Layout);

/// <summary>A kind of component: what the builder offers, the inspector edits and the runtime renders.</summary>
/// <param name="Type">How saved components name it, such as <c>sidePanel</c>.</param>
/// <param name="Group">Its group in the Components tab.</param>
/// <param name="NamePrefix">New components are named this and a number: <c>sidePanel1</c>.</param>
/// <param name="Width">A new component's width in columns, on a grid.</param>
/// <param name="Height">A new component's height in rows, on a grid.</param>
public sealed record ComponentType(string Type, string Label, string Icon, string Group, string Description, ComponentPlacement Placement,
    string NamePrefix, int Width, int Height,
    IReadOnlyList<PropertyDefinition> Properties, IReadOnlyList<EventDefinition> Events, IReadOnlyList<MethodDefinition> Methods,
    IReadOnlyList<SlotDefinition> Slots)
{
    /// <summary>A property by key; <see langword="null"/> when there's none.</summary>
    public PropertyDefinition? Property(string key) => Properties.FirstOrDefault(p => p.Key == key);
}

/// <summary>The component types, the grid they're placed on, and the actions event handlers can take.</summary>
public sealed record ComponentCatalogDto(int Columns, int RowHeight, IReadOnlyList<string> Groups, IReadOnlyList<string> Sections,
    IReadOnlyList<string> Actions, IReadOnlyList<ComponentType> Types);

/// <summary>
/// The Page Builder's component types, defined once for the builder, the inspector, the checks on
/// save and the app runtime. Phase 1 has the page, the three frames (side, modal and split panels),
/// and Text, Button and Container. Each declares its events and methods so event handlers
/// (phase 2) can connect them.
/// </summary>
public static class ComponentCatalog
{
    /// <summary>The grid's columns.</summary>
    public const int Columns = 12;

    /// <summary>A grid row's height, in pixels.</summary>
    public const int RowHeight = 8;

    /// <summary>The page's own type.</summary>
    public const string PageType = "page";

    /// <summary>The Components tab's groups, in order.</summary>
    public static readonly IReadOnlyList<string> Groups = ["Frames", "Containers", "Text", "Buttons"];

    /// <summary>The inspector's sections, in order.</summary>
    public static readonly IReadOnlyList<string> Sections = ["Content", "Interaction", "Appearance", "Spacing"];

    /// <summary>The actions an event handler can take. Phase 2 adds more (run a query, open a page, …).</summary>
    public static readonly IReadOnlyList<string> Actions = [ControlComponent];

    /// <summary>Calls one of another component's methods (show a panel, …).</summary>
    public const string ControlComponent = "controlComponent";

    private const string Content = "Content", Interaction = "Interaction", Appearance = "Appearance", Spacing = "Spacing";

    #region Shared properties

    private static readonly IReadOnlyList<PropertyOption> Colors =
    [
        new("default", "Default"), new("primary", "Accent"), new("secondary", "Secondary"), new("muted", "Muted"),
        new("success", "Success"), new("warning", "Warning"), new("danger", "Danger"), new("info", "Info")
    ];

    private static readonly IReadOnlyList<PropertyOption> ButtonColors =
        [new("primary", "Accent"), new("secondary", "Secondary"), new("success", "Success"), new("warning", "Warning"), new("danger", "Danger"), new("info", "Info")];

    private static readonly IReadOnlyList<PropertyOption> Variants = [new("solid", "Solid"), new("outline", "Outline"), new("ghost", "Ghost")];

    private static PropertyDefinition Hidden(bool initially) => new("hidden", "Hidden", Appearance, PropertyKind.Boolean)
    {
        Default = initially,
        Bindable = true,
        Help = initially ? "Hidden until something shows it." : null
    };

    private static PropertyDefinition Padding() => new("padding", "Padding", Spacing, PropertyKind.Choice)
    {
        Default = "normal",
        Options = [new("normal", "Normal"), new("none", "None")]
    };

    private static PropertyDefinition ExpandToFit() => new("expandToFit", "Expand content to fit", Appearance, PropertyKind.Boolean)
    {
        Default = false,
        Help = "Grow with the content instead of scrolling."
    };

    private static PropertyDefinition Position() => new("position", "Position", Appearance, PropertyKind.Choice)
    {
        Default = "right",
        Options = [new("left", "Left"), new("right", "Right")]
    };

    private static IEnumerable<PropertyDefinition> HeaderAndFooter(string title) =>
    [
        new("title", "Title", Content, PropertyKind.Text) { Default = title, MaxLength = 200, Bindable = true },
        new("showHeader", "Header", Content, PropertyKind.Boolean) { Default = true, Help = "The title and a close button." },
        new("showFooter", "Footer", Content, PropertyKind.Boolean) { Default = true },
        new("footerButtons", "Footer buttons", Content, PropertyKind.Buttons)
        {
            Default = new JsonArray(),
            Help = "Each one's click is an event of the panel."
        },
        new("closeOnOutsideClick", "Close when clicking outside", Interaction, PropertyKind.Boolean) { Default = true }
    ];

    private static IReadOnlyList<EventDefinition> ShowAndHide(string what) =>
    [
        new("show", "Show", $"The {what} is shown."),
        new("hide", "Hide", $"The {what} is hidden.")
    ];

    private static IReadOnlyList<MethodDefinition> ShowHideToggle(string what) =>
    [
        new("show", "Show", $"Shows the {what}.", []),
        new("hide", "Hide", $"Hides the {what}.", []),
        new("toggle", "Toggle", $"Shows the {what} if it's hidden, hides it if it's shown.", [])
    ];

    private static readonly EventDefinition FooterButtonClick = new("footerButtonClick", "Footer button click",
        "A footer button is clicked. The handler names the button.", "button");

    #endregion

    /// <summary>Every type, the page first.</summary>
    public static readonly IReadOnlyList<ComponentType> Types =
    [
        new(PageType, "Page", "file", "", "The page itself: its title, address and width.", ComponentPlacement.Page, "page", 0, 0,
            [
                new("title", "Title", Content, PropertyKind.Text) { MaxLength = 200, Bindable = true, Help = "Shown at the top of the page. Empty for none." },
                new("browserTitle", "Browser title", Content, PropertyKind.Text) { MaxLength = 200, Bindable = true, Help = "The browser tab's title. Empty for the page's name." },
                new("maxWidth", "Max width", Spacing, PropertyKind.Size)
                {
                    Default = "100%",
                    Options = [new("100%", "Full width")],
                    Units = ["px", "%"],
                    Min = 320,
                    Max = 4000,
                    Help = "The canvas's widest, such as 1200px."
                },
                Padding()
            ],
            [new("load", "Load", "The page is opened.")],
            [],
            [new("body", "Canvas", SlotLayout.Grid)]),

        new("sidePanel", "Side panel", "layout-sidebar-right", "Frames",
            "Slides in from the right or left to show information or a form.", ComponentPlacement.Frame, "sidePanel", 0, 0,
            [
                .. HeaderAndFooter("Side panel"),
                Position(),
                new("showOverlay", "Show overlay", Appearance, PropertyKind.Boolean) { Default = true },
                ExpandToFit(),
                Hidden(true),
                new("width", "Width", Spacing, PropertyKind.Size)
                {
                    Default = "25%",
                    Options = [new("25%", "Quarter"), new("33%", "Third"), new("50%", "Half")],
                    Units = ["px", "%"],
                    Min = 200,
                    Max = 2000,
                    Help = "Of the window's width, or a custom width."
                },
                Padding()
            ],
            [.. ShowAndHide("side panel"), FooterButtonClick],
            ShowHideToggle("side panel"),
            [new("body", "Body", SlotLayout.Stack)]),

        new("modalPanel", "Modal panel", "app-window", "Frames",
            "Opens in the middle of the page, over an overlay, to show information or a form.", ComponentPlacement.Frame, "modalPanel", 0, 0,
            [
                .. HeaderAndFooter("Modal panel"),
                new("size", "Size", Appearance, PropertyKind.Size)
                {
                    Default = "medium",
                    Options = [new("small", "Small", "380px"), new("medium", "Medium", "540px"), new("large", "Large", "800px"), new("full", "Full screen")],
                    Units = ["px", "%"],
                    Min = 200,
                    Max = 2000
                },
                new("showOverlay", "Show overlay", Appearance, PropertyKind.Boolean) { Default = true },
                ExpandToFit(),
                Hidden(true),
                Padding()
            ],
            [.. ShowAndHide("modal panel"), FooterButtonClick],
            ShowHideToggle("modal panel"),
            [new("body", "Body", SlotLayout.Stack)]),

        new("splitPanel", "Split panel", "layout-columns", "Frames",
            "A fixed panel beside the page's canvas, with its own grid.", ComponentPlacement.Frame, "splitPanel", 0, 0,
            [
                Position(),
                new("resizable", "Resize handle", Interaction, PropertyKind.Boolean) { Default = false, Help = "People can drag its edge to change its width." },
                ExpandToFit(),
                Hidden(false),
                new("width", "Width", Spacing, PropertyKind.Size)
                {
                    Default = "50%",
                    Options = [new("25%", "Quarter"), new("33%", "Third"), new("50%", "Half")],
                    Units = ["px", "%"],
                    Min = 100,
                    Max = 2000
                },
                Padding()
            ],
            ShowAndHide("split panel"),
            ShowHideToggle("split panel"),
            [new("body", "Body", SlotLayout.Grid)]),

        new("container", "Container", "box", "Containers", "A card around other components, with its own grid.", ComponentPlacement.Content, "container", 6, 30,
            [
                new("title", "Title", Content, PropertyKind.Text) { MaxLength = 200, Bindable = true, Help = "Shown as the card's header. Empty for none." },
                ExpandToFit(),
                Hidden(false),
                Padding()
            ],
            [],
            [new("show", "Show", "Shows the container.", []), new("hide", "Hide", "Hides the container.", [])],
            [new("body", "Body", SlotLayout.Grid)]),

        new("text", "Text", "typography", "Text", "Text or Markdown.", ComponentPlacement.Content, "text", 4, 5,
            [
                new("value", "Value", Content, PropertyKind.Markdown) { Default = "Text", MaxLength = 20_000, Bindable = true },
                new("format", "Format", Content, PropertyKind.Choice) { Default = "markdown", Options = [new("markdown", "Markdown"), new("plain", "Plain text")] },
                new("align", "Alignment", Appearance, PropertyKind.Choice)
                {
                    Default = "left",
                    Options = [new("left", "Left"), new("center", "Centre"), new("right", "Right")]
                },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "default", Options = Colors },
                new("size", "Size", Appearance, PropertyKind.Choice)
                {
                    Default = "normal",
                    Options = [new("small", "Small"), new("normal", "Normal"), new("large", "Large"), new("heading", "Heading")]
                },
                Hidden(false)
            ],
            [],
            [
                new("setValue", "Set value", "Changes the text.", [new("value", "Value", PropertyKind.Markdown, true)]),
                new("show", "Show", "Shows the text.", []),
                new("hide", "Hide", "Hides the text.", [])
            ],
            []),

        new("button", "Button", "click", "Buttons", "A button that runs its click handlers.", ComponentPlacement.Content, "button", 3, 5,
            [
                new("label", "Label", Content, PropertyKind.Text) { Default = "Button", MaxLength = 100, Bindable = true },
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "" },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                new("variant", "Style", Appearance, PropertyKind.Choice) { Default = "solid", Options = Variants },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "primary", Options = ButtonColors },
                new("fullWidth", "Full width", Appearance, PropertyKind.Boolean) { Default = true, Help = "Fill its place on the grid." },
                Hidden(false)
            ],
            [new("click", "Click", "The button is clicked.")],
            [
                new("click", "Click", "Clicks the button, running its click handlers.", []),
                new("show", "Show", "Shows the button.", []),
                new("hide", "Hide", "Hides the button.", [])
            ],
            [])
    ];

    private static readonly Dictionary<string, ComponentType> ByType = Types.ToDictionary(t => t.Type, StringComparer.Ordinal);

    /// <summary>A type by name; <see langword="null"/> when there's none.</summary>
    public static ComponentType? Find(string? type) => type is not null && ByType.TryGetValue(type, out var found) ? found : null;

    /// <summary>The catalog as the Studio gets it.</summary>
    public static ComponentCatalogDto Dto { get; } = new(Columns, RowHeight, Groups, Sections, Actions, Types);
}
