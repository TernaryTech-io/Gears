using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Pages;

/// <summary>
/// How a component's height is decided (App-Design-Plan.md): its place on the grid is the least
/// height of one that hugs its content or holds others, and the height of a fixed one.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ComponentSizing>))]
public enum ComponentSizing
{
    /// <summary>As tall as its content (text, inputs, buttons, cards), at least its place.</summary>
    Hug,
    /// <summary>Its place's height (charts, pictures, a PDF, an iframe, editors): it has no height of its own.</summary>
    Fixed,
    /// <summary>Grows with what it holds (containers, forms, modules, lists, tables), unless its Height is Fixed, when it scrolls inside its place.</summary>
    Container
}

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
    Buttons,
    /// <summary>A stepped container's steps: a list of <see cref="ContainerStep"/>, each with its own slot.</summary>
    Steps,
    /// <summary>
    /// A Columns component's columns: a list of <see cref="PageColumn"/>, each with its own slot (a
    /// stack) and its width on a desktop, a tablet and a phone.
    /// </summary>
    ColumnSpans,
    /// <summary>
    /// A hero's slides: a list of <see cref="HeroSlide"/>, each with its own slot and background (none,
    /// a color or a picture, with an optional fade to transparent).
    /// </summary>
    Slides,
    /// <summary>An input's validation rules: a list of <see cref="ValidationRule"/>.</summary>
    Rules,
    /// <summary>A select's options: a list of <see cref="SelectOption"/>.</summary>
    Options,
    /// <summary>A checkbox tree's options: a list of <see cref="SelectOption"/>, each under its <see cref="SelectOption.Parent"/> (or at the top).</summary>
    TreeOptions,
    /// <summary>A list of words (Tags' default tags).</summary>
    Tags,
    /// <summary>A date, as <c>YYYY-MM-DD</c>.</summary>
    Date,
    /// <summary>A list of dates, each <c>YYYY-MM-DD</c>.</summary>
    Dates,
    /// <summary>A time of day, 24-hour: <c>HH:mm</c> or <c>HH:mm:ss</c>.</summary>
    Time,
    /// <summary>A list of a data item's fields, by name (a List or Grid view's filters and sort choices).</summary>
    Fields,
    /// <summary>An input's field in its Form: one of the form's model's properties, by name.</summary>
    FormField,
    /// <summary>A Module component's inputs: each input's value by name (text, which can hold expressions; a number; yes or no).</summary>
    ModuleInputs,
    /// <summary>A moment, always in UTC: ISO 8601 with <c>Z</c> (<c>YYYY-MM-DDTHH:mm:ssZ</c>).</summary>
    DateTime,
    /// <summary>HTML, with <c>{{ }}</c> values in it; cleaned before it's drawn, and checked on save (<see cref="PageRules.HtmlProblem"/>).</summary>
    Html,
    /// <summary>CSS, kept inside its component.</summary>
    Css,
    /// <summary>Where a data component's rows come from: a <see cref="DataBinding"/> (a model or a saved query, and a model's guard rails).</summary>
    Data,
    /// <summary>A data component's columns, in order: each a field, with its label and whether it's hidden.</summary>
    Columns,
    /// <summary>A chart's fields: its X axis (and a date's bucket), a second field, a size, a split, and its series with their totals (<see cref="ChartMapping"/>).</summary>
    Chart,
    /// <summary>A JSON object (a custom chart's ECharts options).</summary>
    Json,
    /// <summary>An image: <c>{ from, name, url }</c>, from a file kept with the pages, the environment's File Storage (by name), or a URL.</summary>
    Image,
    /// <summary>A PDF, from where an <see cref="Image"/> can come from.</summary>
    Pdf,
    /// <summary>An image grid's own pictures: a list of <c>{ src, alt, caption }</c>, each <c>src</c> as an <see cref="Image"/>'s.</summary>
    Images,
    /// <summary>
    /// An image grid's fields, when its pictures are a model's rows: <c>{ image, from, caption, alt }</c>,
    /// <c>from</c> saying what the image field holds (a URL, a File Storage name, or a page file's name).
    /// </summary>
    Gallery,
    /// <summary>
    /// A total of a data property's rows (the one it names, <c>data</c> or <c>compareData</c>):
    /// <c>{ aggregate, field, trend }</c>, the trend being recent periods by a date field, for a sparkline.
    /// </summary>
    Total,
    /// <summary>A button group's buttons: <c>{ id, label, icon, tooltip, disabled }</c> (<see cref="GroupButton"/>).</summary>
    ButtonItems,
    /// <summary>A menu's items: <c>{ id, label, icon, disabled, danger, divider }</c> (<see cref="MenuItem"/>).</summary>
    MenuItems,
    /// <summary>Where a link goes: <c>{ to, page, values, url, newTab }</c> (<see cref="LinkTarget"/>).</summary>
    Link,
    /// <summary>A Module component's data inputs: for each, by name, the page's data item it's given (of the input's kind and model).</summary>
    ModuleDataInputs,
    /// <summary>
    /// A container's filters (<see cref="ContainerFilter"/>): each a model's, added to the filters of every
    /// component inside it that reads a Model item of that model.
    /// </summary>
    ContainerFilters
}

/// <summary>Shows a property in the inspector only while another one has one of these values (the stack's settings while the layout is a stack).</summary>
public sealed record PropertyCondition(string Key, IReadOnlyList<string> Values);

/// <summary>A choice a property offers; with an <paramref name="Icon"/> (a Tabler icon), the inspector shows the icon and the label as its tooltip.</summary>
public sealed record PropertyOption(string Value, string Label, string? Hint = null, string? Icon = null);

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

    /// <summary>When it applies: shown only while another property has one of these values.</summary>
    public PropertyCondition? ShowWhen { get; init; }

    /// <summary>For numbers: the unit shown beside them (<c>px</c>).</summary>
    public string? Unit { get; init; }

    /// <summary>For options: each can have an icon (a segment control's).</summary>
    public bool OptionIcons { get; init; }

    /// <summary>
    /// For text: what the inspector offers to pick it from (<see cref="PropertyPickers"/>); the
    /// value is still the text it was (a name, or names separated by commas).
    /// </summary>
    public string? Picker { get; init; }
}

/// <summary>What a text property can be picked from in the inspector.</summary>
public static class PropertyPickers
{
    /// <summary>One of the project's storages, by name; empty for App files.</summary>
    public const string Storage = "storage";

    /// <summary>One file type, by its model's name.</summary>
    public const string FileType = "fileType";

    /// <summary>Several file types, their names separated by commas.</summary>
    public const string FileTypes = "fileTypes";
}

/// <summary>Something a component reports, which event handlers (phase 2) act on.</summary>
/// <param name="Name">How handlers name it, such as <c>show</c>.</param>
/// <param name="Source">When it comes from a part of the component: the property listing the parts (<c>footerButtons</c>, a button group's <c>buttons</c>, a menu's <c>items</c>), the handler's <c>source</c> naming one by its id.</param>
public sealed record EventDefinition(string Name, string Label, string Description, string? Source = null);

/// <summary>A value others can read of a component (for expressions: <c>ticketsTable.selectedRow</c>); its type is <c>text</c>, <c>number</c>, <c>boolean</c>, <c>date</c>, <c>list</c> or <c>object</c>.</summary>
public sealed record StateDefinition(string Name, string Type, string Description);

/// <summary>Something an event handler does (<see cref="ComponentEventHandler.Action"/>), with the values it takes in <see cref="ComponentEventHandler.Params"/>.</summary>
/// <param name="Target">What <see cref="ComponentEventHandler.Target"/> names: <c>component</c>, <c>dataItem</c>, <c>variable</c>, or <see langword="null"/> for none.</param>
public sealed record ActionDefinition(string Name, string Label, string Description, string? Target, IReadOnlyList<MethodParameter> Parameters, bool CanFail = false);

/// <summary>A value a method takes.</summary>
public sealed record MethodParameter(string Name, string Label, PropertyKind Kind, bool Required = false);

/// <summary>Something other components' event handlers can tell a component to do.</summary>
public sealed record MethodDefinition(string Name, string Label, string Description, IReadOnlyList<MethodParameter> Parameters);

/// <summary>A place a container holds components in.</summary>
/// <param name="Layout">How it lays them out; see <paramref name="LayoutProperty"/>.</param>
/// <param name="LayoutProperty">A Choice property (<c>display</c>) whose value, <c>grid</c> or <c>stack</c>, sets the layout instead.</param>
/// <param name="ListProperty">A list property (<c>steps</c>): the component has one such slot per item, named by the item's id, instead of one named <paramref name="Name"/>.</param>
public sealed record SlotDefinition(string Name, string Label, SlotLayout Layout, string? LayoutProperty = null, string? ListProperty = null);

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

    /// <summary>The values others can read of it (<see cref="ComponentCatalog.StateOf"/>).</summary>
    public IReadOnlyList<StateDefinition> State => ComponentCatalog.StateOf(this);

    /// <summary>Whether it's always as wide as where it is (12 columns): a hero.</summary>
    public bool WholeWidth => Type == ComponentCatalog.Hero;

    /// <summary>How its height is decided (<see cref="ComponentCatalog.SizingOf"/>).</summary>
    public ComponentSizing Sizing => ComponentCatalog.SizingOf(Type);
}

/// <summary>
/// A ready-made version of a component in the Components tab: a type with some of its properties
/// set (an Email input is a Text input with an icon and the email pattern). It's saved as the type.
/// </summary>
/// <param name="Id">Names it in the Components tab.</param>
/// <param name="NamePrefix">Components made from it are named this and a number: <c>emailInput1</c>.</param>
public sealed record ComponentPreset(string Id, string Type, string Label, string Icon, string Group, string Description, string NamePrefix,
    IReadOnlyDictionary<string, JsonNode?> Props);

/// <summary>The component types, the ready-made versions of some, the grid they're placed on, and the actions event handlers can take.</summary>
/// <param name="Footer">What the Application's footer holds (<see cref="FooterRules"/>).</param>
public sealed record ComponentCatalogDto(int Columns, int RowHeight, IReadOnlyList<string> Groups, IReadOnlyList<string> Sections,
    IReadOnlyList<ActionDefinition> Actions, IReadOnlyList<ComponentType> Types, IReadOnlyList<ComponentPreset> Presets, ComponentType DataItem,
    IReadOnlyList<string> VariableTypes, IReadOnlyList<string> ParamTypes, FooterCatalog Footer);

/// <summary>What the Application's footer holds: these component types, and of the page's properties only these.</summary>
public sealed record FooterCatalog(IReadOnlyList<string> Types, IReadOnlyList<string> Props);

/// <summary>
/// The Page Builder's component types, defined once for the builder, the inspector, the checks on
/// save and the app runtime. Phase 1 has the page, the three frames (side, modal and split panels),
/// the containers (Container, Collapsible container, Stepped container), and Text and Button. Each declares its events and methods so event handlers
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
    public static readonly IReadOnlyList<string> Groups = ["Frames", "Containers", "Forms", "Tables", "Charts", "Presentation", "Text Inputs", "Select Inputs", "Number Inputs", "Date Inputs", "Text", "Buttons"];

    /// <summary>Rows per page a data component offers; 0 is no pages.</summary>
    public static readonly IReadOnlyList<int> PageSizes = [10, 25, 50, 100, 250, 0];

    /// <summary>The containers, which hold other components (on a grid or in a stack).</summary>
    public static readonly IReadOnlySet<string> Containers = new HashSet<string> { "container", "collapsibleContainer", "steppedContainer", "tabbedContainer" };

    /// <summary>The List view: a data item's rows, each shown by its template (its body), with <c>item</c> and <c>index</c>.</summary>
    public const string ListView = "listView", GridView = "gridView";

    /// <summary>The Form: its inputs edit one record of its data item's model.</summary>
    public const string Form = "form";

    /// <summary>A module placed on a page (<see cref="ModuleDocument"/>), by name, with its inputs' values.</summary>
    public const string Module = "module";

    /// <summary>Columns side by side (<see cref="PageColumn"/>), each a stack of components: how a page lays components beside each other.</summary>
    public const string ColumnsType = "columns";

    /// <summary>
    /// A hero: slides (<see cref="HeroSlide"/>) shown one at a time, fading from one to the next, each
    /// a container on its own background; always 12 columns wide, and on the page itself it can reach
    /// the window's edges.
    /// </summary>
    public const string Hero = "hero";

    /// <summary>The most slides a hero has.</summary>
    public const int MaxSlides = 12;

    /// <summary>The Field setting every input has: in a form, the model's property it edits.</summary>
    private static readonly PropertyDefinition FormFieldProperty = new("field", "Field", "Content", PropertyKind.FormField)
    {
        Help = "In a form: the property of its model this input edits. Its kind, label, Required and the model's rules follow it."
    };

    /// <summary>The types with every input given the Field setting.</summary>
    private static List<ComponentType> WithFormFields(List<ComponentType> types)
        => [.. types.Select(t => InputValues.ContainsKey(t.Type) ? t with { Properties = [FormFieldProperty, .. t.Properties] } : t)];

    /// <summary>Whether a type repeats its template for each row (the List view and the Grid view).</summary>
    public static bool IsRepeating(string type) => type is ListView or GridView;

    /// <summary>The kinds of data item a component's data properties take (page-data-plan.md): a form edits a Record item's record; the rest show rows.</summary>
    public static IReadOnlyList<string> KindsFor(string type)
        => type == Form ? [DataItemKinds.Record] : [DataItemKinds.Model, DataItemKinds.Query];

    /// <summary>The state a data item of <paramref name="kind"/> gives expressions: <c>record</c> and <c>found</c> for a Record item, <c>total</c> for the others.</summary>
    public static IReadOnlyList<string> ItemStateFor(string kind)
        => kind == DataItemKinds.Record ? ["loading", "error", "record", "found"] : ["loading", "error", "total"];

    /// <summary>Whether a type is an input (it holds a value that's typed or chosen).</summary>
    public static bool IsInput(string type) => InputValues.ContainsKey(type);

    /// <summary>The inspector's sections, in order.</summary>
    public static readonly IReadOnlyList<string> Sections = ["Content", "Interaction", "Validation", "Appearance", "Layout", "Spacing"];

    /// <summary>Calls one of another component's methods (show a panel, …), or a data item's.</summary>
    public const string ControlComponent = "controlComponent";

    /// <summary>The actions' names.</summary>
    public const string RefreshData = "refreshData", SetVariable = "setVariable", GoTo = "goTo", ShowNotification = "showNotification",
        Confirm = "confirm", CopyToClipboard = "copyToClipboard", Download = "download", RunScript = "runScript", RunAutomation = "runAutomation";

    /// <summary>The most characters a Run script handler's script has.</summary>
    public const int MaxScript = 20_000;

    /// <summary>A notification's looks: four presets, or custom (its own icon and color).</summary>
    public static readonly IReadOnlyList<string> NotificationLooks = ["neutral", "success", "warning", "error", "custom"];

    /// <summary>Where a page's notifications show: a corner, or the middle of the top or bottom.</summary>
    public static readonly IReadOnlyList<PropertyOption> NotificationPositions =
    [
        new("top-start", "Top left"), new("top-center", "Top"), new("top-end", "Top right"),
        new("bottom-start", "Bottom left"), new("bottom-center", "Bottom"), new("bottom-end", "Bottom right")
    ];

    /// <summary>How long a notification stays, in seconds; 0 until it's closed.</summary>
    public static readonly IReadOnlyList<int> NotificationDurations = [3, 5, 10, 0];

    /// <summary>What event handlers can do. Run script comes with part 6.</summary>
    public static readonly IReadOnlyList<ActionDefinition> ActionTypes =
    [
        new(ControlComponent, "Control component", "Calls one of a component's methods (show a panel, set a value, refresh a table). A save, a refresh or a check can fail.", "component", [], true),
        new(RefreshData, "Refresh data", "Every component reading a data item loads again. It fails when one of them can't.", "dataItem", [], true),
        new(SetVariable, "Set variable", "Sets a page variable.", "variable", [new("value", "Value", PropertyKind.Text)]),
        new(GoTo, "Go to", "Opens a page of the app (with values for its address) or a URL, here or in a new tab.", null,
            [new("page", "Page", PropertyKind.Text), new("values", "Address values", PropertyKind.Json), new("url", "URL", PropertyKind.Text),
             new("newTab", "In a new tab", PropertyKind.Boolean)]),
        new(ShowNotification, "Show notification", "Shows a notification: neutral, success, warning, error, or its own icon and color.", null,
            [new("title", "Title", PropertyKind.Text), new("message", "Message", PropertyKind.Text), new("look", "Look", PropertyKind.Choice),
             new("icon", "Icon", PropertyKind.Icon), new("color", "Color", PropertyKind.Color), new("duration", "Stays for", PropertyKind.Number)]),
        new(Confirm, "Confirm", "Asks first: the handlers after it run only on OK. Its Then runs on OK, and its If it fails on Cancel.", null,
            [new("title", "Title", PropertyKind.Text), new("message", "Message", PropertyKind.Text, true), new("okLabel", "OK label", PropertyKind.Text),
             new("cancelLabel", "Cancel label", PropertyKind.Text)], true),
        new(CopyToClipboard, "Copy to clipboard", "Copies text. It fails when the browser refuses.", null, [new("text", "Text", PropertyKind.Text, true)], true),
        new(Download, "Download", "Downloads a file: kept with the page, in File Storage, or at a URL.", null,
            [new("src", "File", PropertyKind.Pdf, true), new("fileName", "File name", PropertyKind.Text)]),
        new(RunScript, "Run script",
            "Runs JavaScript in a sandbox: it reads the page's values, calls components' methods, sets variables and reads data, through gears. Its result can go in a variable for Then. It fails when it throws or runs past the time limit.",
            null, [new("script", "Script", PropertyKind.Text, true), new("result", "Result in", PropertyKind.Text)], true),
        new(RunAutomation, "Run automation",
            "Runs a workflow or a pipeline with a Page action trigger on rows (a table's selected rows), as the signed-in person. A workflow's result can go in a variable for Then; a pipeline starts an item per row. It fails when it can't run, or the person's role is below the trigger's.",
            null, [new("kind", "Pipeline or workflow", PropertyKind.Choice, true), new("name", "Automation", PropertyKind.Text, true), new("rows", "Rows", PropertyKind.Json),
                new("values", "Values", PropertyKind.Json), new("model", "The rows' model", PropertyKind.Text), new("result", "Result in", PropertyKind.Text)], true)
    ];

    /// <summary>The actions' names, in order.</summary>
    public static readonly IReadOnlyList<string> Actions = [.. ActionTypes.Select(a => a.Name)];

    /// <summary>The types of page variables, and of what a value others can read is.</summary>
    public static readonly IReadOnlyList<string> VariableTypes = ["text", "number", "boolean", "list", "object"];

    /// <summary>The types of a page's address values.</summary>
    public static readonly IReadOnlyList<string> ParamTypes = ["text", "number", "boolean", "date"];

    /// <summary>
    /// The values others can read of a component of <paramref name="type"/> (for expressions):
    /// an input's value, a table's selected rows and page, a chart's point, a container's step, a
    /// data item's state; and whether it's hidden, for what can be.
    /// </summary>
    /// <summary>The types that hold others or a list of rows, and grow with them (<see cref="ComponentSizing.Container"/>).</summary>
    private static readonly HashSet<string> Holding =
        ["container", "collapsibleContainer", "steppedContainer", "tabbedContainer", "form", Module, "listView", "gridView", "table", "advancedTable", "editableTable"];

    /// <summary>The types with no height of their own: their place's (<see cref="ComponentSizing.Fixed"/>). Charts are too.</summary>
    private static readonly HashSet<string> Placed =
        ["image", "circularImage", "icon", "divider", "imageGrid", "pdfViewer", "iframe", "html", "textArea", "codeEditor", "richTextEditor", "listBox", "recordFiles", Hero];

    /// <summary>How a type's height is decided: it holds others, it takes its place's, or it hugs its content.</summary>
    public static ComponentSizing SizingOf(string type) =>
        Holding.Contains(type) ? ComponentSizing.Container
        : Placed.Contains(type) || type.EndsWith("Chart", StringComparison.Ordinal) || type is "sparkline" or "heatMap" ? ComponentSizing.Fixed
        : ComponentSizing.Hug;

    public static IReadOnlyList<StateDefinition> StateOf(ComponentType type)
    {
        List<StateDefinition> state = [];
        if (InputValues.GetValueOrDefault(type.Type) is { } kind)
            state.Add(new("value", kind, "Its value."));
        switch (type.Type)
        {
            case "table" or "advancedTable" or EditableTable:
                state.AddRange([
                    new("selectedRow", "object", "The row selected (the last, with several)."), new("selectedRows", "list", "The rows selected."),
                    new("page", "number", "The page shown."), new("total", "number", "How many rows its data and filters give."),
                    new("rows", "list", "The rows shown.")]);
                break;
            case var chart when ChartTypes.Contains(chart):
                state.AddRange([new("selectedPoint", "object", "The point clicked last."), new("data", "list", "The rows behind it.")]);
                break;
            case "statCard" or "trendCard":
                state.Add(new("value", "number", "Its value."));
                if (type.Type == "trendCard")
                    state.AddRange([new("compareValue", "number", "The value compared with."), new("trend", "number", "The change, in percent.")]);
                break;
            case "imageGrid":
                state.AddRange([new("selectedImage", "object", "The picture clicked last (its address, caption, alt text and row)."),
                    new("page", "number", "The page shown."), new("total", "number", "How many pictures there are.")]);
                break;
            case "recordFiles":
                state.AddRange([new("files", "list", "The record's files shown: each with its id, name, size, type and what it's linked as."), new("count", "number", "How many.")]);
                break;
            case "pdfViewer":
                state.AddRange([new("page", "number", "The page shown."), new("pages", "number", "How many pages it has.")]);
                break;
            case "collapsibleContainer":
                state.Add(new("collapsed", "boolean", "Whether it's folded."));
                break;
            case "toast":
                state.Add(new("open", "boolean", "Whether it's showing."));
                break;
            case Form:
                state.AddRange([new("values", "object", "Its inputs' values, by field."), new("record", "object", "The record loaded, or saved last; null for none."),
                    new("dirty", "boolean", "Whether a value differs from the record's (or, creating, from the start)."),
                    new("valid", "boolean", "Whether every input is fine (once they've been checked)."), new("mode", "text", "create, edit or view.")]);
                break;
            case ListView or GridView:
                state.AddRange([new("selectedItem", "object", "The row selected; null for none."), new("items", "list", "The rows shown."),
                    new("page", "number", "The page shown."), new("total", "number", "How many rows its data and search give.")]);
                break;
            case "steppedContainer":
                state.Add(new("step", "text", "The step shown (its id)."));
                break;
            case "tabbedContainer":
                state.Add(new("tab", "text", "The tab shown (its value)."));
                break;
            case Hero:
                state.Add(new("slide", "text", "The slide shown (its id)."));
                break;
            case "dataItem":
                state.AddRange([new("loading", "boolean", "Whether a component reading it is loading."),
                    new("error", "text", "Why the last load failed; empty when it didn't."),
                    new("total", "number", "A Model or Query item: how many rows it has."),
                    new("record", "object", "A Record item: the record, by field; null while it loads or when there's none."),
                    new("found", "boolean", "A Record item: whether there's one.")]);
                break;
            case PageType:
                state.Add(new("params", "object", "The values in the page's address, by name."));
                state.Add(new("record", "object", "The page's record (its data item marked so), by field; null for none."));
                break;
        }
        if (type.Property("hidden") is not null)
            state.Add(new("hidden", "boolean", "Whether it's hidden."));
        return state;
    }

    /// <summary>What an input's value is.</summary>
    private static readonly Dictionary<string, string> InputValues = new()
    {
        ["textInput"] = "text", ["textArea"] = "text", ["codeEditor"] = "text", ["richTextEditor"] = "text", ["select"] = "text", ["radioGroup"] = "text",
        ["segmentedControl"] = "text", ["listBox"] = "text", ["dateInput"] = "date", ["timeInput"] = "text", ["dateTimeInput"] = "text", ["numberInput"] = "number", ["rating"] = "number", ["slider"] = "number",
        ["checkbox"] = "boolean", ["switch"] = "boolean", ["multiSelect"] = "list", ["tags"] = "list", ["checkboxGroup"] = "list", ["checkboxTree"] = "list",
        ["switchGroup"] = "list", ["dateRange"] = "list", ["datePicker"] = "list", ["fileInput"] = "text"
    };

    private const string Content = "Content", Interaction = "Interaction", Validation = "Validation", Appearance = "Appearance", Layout = "Layout", Spacing = "Spacing";

    #region Shared properties

    internal static readonly IReadOnlyList<PropertyOption> Colors =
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

    /// <summary>
    /// How a file component classifies what's uploaded (File-Storage-Plan S6b step 5, decision 6):
    /// None leaves it Unclassified; Fixed gives every upload one file type, its fields' defaults
    /// filled in; Ask has the person pick a type (from those allowed, and in categories they may
    /// add to) and fill in its fields, one answer for the files dropped together.
    /// </summary>
    private static PropertyDefinition[] Classify() =>
    [
        new("classify", "Classify", Content, PropertyKind.Choice)
        {
            Default = "none",
            Options = [new("none", "None"), new("fixed", "Fixed"), new("ask", "Ask")],
            Help = "None: uploads are Unclassified. Fixed: each gets the file type below. Ask: the person picks a type and fills in its fields."
        },
        new("fileType", "File type", Content, PropertyKind.Text)
        {
            Default = "", MaxLength = 200, Picker = PropertyPickers.FileType, ShowWhen = new("classify", ["fixed"]),
            Help = "The file type every upload gets: a file type model's name, such as Contract. Its fields get their defaults."
        },
        new("fileTypes", "File types offered", Content, PropertyKind.Text)
        {
            Default = "", MaxLength = 1000, Picker = PropertyPickers.FileTypes, ShowWhen = new("classify", ["ask"]),
            Help = "The file types to choose from. None offers every one the person may add."
        }
    ];

    private static PropertyDefinition Padding() => new("padding", "Padding", Spacing, PropertyKind.Choice)
    {
        Default = "normal",
        Options = [new("normal", "Normal"), new("none", "None")]
    };

    // A panel's: grow with its content (a modal down the page) instead of scrolling inside it.
    private static PropertyDefinition ExpandToFit() => new("expandToFit", "Expand content to fit", Appearance, PropertyKind.Boolean)
    {
        Default = false,
        Help = "Grow with the content instead of scrolling."
    };

    /// <summary>
    /// The Height of a component that holds others or rows: Fit content (its place is a least
    /// height, and it grows with what's in it, pushing what's below down) or Fixed (its place's
    /// height; what's in it scrolls). Before page format 2, "Expand content to fit".
    /// </summary>
    private static PropertyDefinition Height() => new("height", "Height", Appearance, PropertyKind.Choice)
    {
        Default = "auto",
        Options = [new("auto", "Fit content"), new("fixed", "Fixed")],
        Help = "Fit content grows with what's in it, pushing what's below down; Fixed keeps its place's height, and what's in it scrolls."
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

    private static readonly PropertyCondition WhenStack = new("display", ["stack"]);

    /// <summary>A number input that's typed and formatted (not the stepper).</summary>
    private static readonly PropertyCondition Formatted = new("format", ["number", "currency", "percent"]);

    /// <summary>
    /// What every container has: a header and footer (unless it brings its own), a border, its
    /// layout (a grid, or a stack with its direction, distribution, alignment, gap and wrapping),
    /// and its padding and margin.
    /// </summary>
    /// <summary>A container's filters, which the components inside it reading a Model item of the filter's model add to their own (Page-Data-Plan Q2).</summary>
    private static PropertyDefinition ContainerFilters() => new("filters", "Filters", Content, PropertyKind.ContainerFilters)
    {
        Default = new JsonArray(),
        Help = "Filters on a model, for every component inside that reads a Model item of it, on top of its own: a dashboard's date range, say. "
            + "A value can be fixed, a component's or an expression's."
    };

    private static IEnumerable<PropertyDefinition> ContainerProperties(string title, bool header, bool footer) =>
    [
        .. header
            ? new PropertyDefinition[]
            {
                new("showHeader", "Header", Content, PropertyKind.Boolean) { Default = true },
                new("title", "Title", Content, PropertyKind.Text) { Default = title, MaxLength = 200, Bindable = true, ShowWhen = new("showHeader", ["true"]) }
            }
            : [new("title", "Title", Content, PropertyKind.Text) { Default = title, MaxLength = 200, Bindable = true }],
        .. footer
            ? new PropertyDefinition[]
            {
                new("showFooter", "Footer", Content, PropertyKind.Boolean) { Default = false },
                new("footerButtons", "Footer buttons", Content, PropertyKind.Buttons)
                {
                    Default = new JsonArray(),
                    Help = "Each one's click is an event of the container.",
                    ShowWhen = new("showFooter", ["true"])
                }
            }
            : [],
        new("showBorder", "Show border", Appearance, PropertyKind.Boolean) { Default = true },
        new("borderColor", "Border color", Appearance, PropertyKind.Color) { Default = "default", Options = Colors, ShowWhen = new("showBorder", ["true"]) },
        new("borderWidth", "Border thickness", Appearance, PropertyKind.Number) { Default = 1, Min = 1, Max = 8, Unit = "px", ShowWhen = new("showBorder", ["true"]) },
        Height(),
        Hidden(false),
        new("display", "Display", Layout, PropertyKind.Choice)
        {
            Default = "grid",
            Options = [new("grid", "Grid"), new("stack", "Stack")],
            Help = "A grid places components by column and row; a stack lines them up one after another."
        },
        new("direction", "Direction", Layout, PropertyKind.Choice)
        {
            Default = "column",
            Options = [new("column", "Column", "Top to bottom"), new("row", "Row", "Left to right")],
            ShowWhen = WhenStack
        },
        new("distribute", "Distribute", Layout, PropertyKind.Choice)
        {
            Default = "start",
            Options =
            [
                new("start", "Start", Icon: "arrow-bar-to-up"), new("center", "Center", Icon: "arrow-bar-both"),
                new("end", "End", Icon: "arrow-bar-to-down"), new("space-between", "Space between", Icon: "arrow-autofit-content")
            ],
            Help = "Along the direction: left to right in a row, top to bottom in a column.",
            ShowWhen = WhenStack
        },
        new("align", "Align", Layout, PropertyKind.Choice)
        {
            Default = "start",
            Options = [new("start", "Start", Icon: "arrow-bar-to-up"), new("center", "Center", Icon: "arrow-bar-both"), new("end", "End", Icon: "arrow-bar-to-down")],
            Help = "Across the direction: top to bottom in a row, left to right in a column.",
            ShowWhen = WhenStack
        },
        new("gap", "Gap", Layout, PropertyKind.Size)
        {
            Default = "8px",
            Options = [new("0px", "None"), new("8px", "Small"), new("16px", "Medium"), new("24px", "Large")],
            Units = ["px", "%"],
            Min = 0,
            Max = 200,
            ShowWhen = WhenStack
        },
        new("wrap", "Allow wrap", Layout, PropertyKind.Boolean) { Default = false, Help = "Components that don't fit go on to another line.", ShowWhen = WhenStack },
        Padding(),
        new("margin", "Margin", Spacing, PropertyKind.Choice)
        {
            Default = "normal",
            Options = [new("normal", "Normal"), new("none", "None")],
            Help = "The space around it in its place."
        }
    ];

    // ---- Inputs ----

    /// <summary>An input's label: its text, whether it's shown, and (for most) whether it sits above or to the left.</summary>
    private static IEnumerable<PropertyDefinition> FieldProperties(bool labelPosition) =>
    [
        new("label", "Label", Content, PropertyKind.Text) { Default = "Label", MaxLength = 200, Bindable = true },
        new("showLabel", "Show label", Content, PropertyKind.Boolean) { Default = true },
        .. labelPosition
            ? new PropertyDefinition[]
            {
                new("labelPosition", "Label position", Content, PropertyKind.Choice)
                {
                    Default = "top",
                    Options = [new("top", "Top"), new("left", "Left")],
                    ShowWhen = new("showLabel", ["true"])
                }
            }
            : []
    ];

    private static PropertyDefinition HelpText() =>
        new("helpText", "Help text", Content, PropertyKind.Text) { Default = "", MaxLength = 500, Bindable = true, Help = "A line under the input." };

    private static IEnumerable<PropertyDefinition> Editable() =>
    [
        new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
        new("readOnly", "Read only", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true }
    ];

    private static PropertyDefinition Rules() =>
        new("rules", "Validation rules", Validation, PropertyKind.Rules) { Default = new JsonArray(), Help = "Checked once it's been left, then on every change, and when validate() is called." };

    private static PropertyDefinition Required() =>
        new("required", "Required", Validation, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "Something must be chosen or entered." };

    private static PropertyDefinition Margin() => new("margin", "Margin", Spacing, PropertyKind.Choice)
    {
        Default = "normal",
        Options = [new("normal", "Normal"), new("none", "None")],
        Help = "The space around it in its place."
    };

    private static JsonArray OptionList(params (string Value, string Label, string? Icon)[] options)
        => [.. options.Select(o => (JsonNode)new JsonObject { ["value"] = o.Value, ["label"] = o.Label, ["icon"] = o.Icon })];

    private static PropertyDefinition ChoiceOptions(JsonArray? defaults = null) => new("options", "Options", Content, PropertyKind.Options)
    {
        Default = defaults ?? OptionList(("option1", "Option 1", null), ("option2", "Option 2", null), ("option3", "Option 3", null)),
        Help = "Each option's value is what's held when it's chosen; its label is what's shown."
    };

    private static PropertyDefinition Orientation() => new("orientation", "Orientation", Appearance, PropertyKind.Choice)
    {
        Default = "vertical",
        Options = [new("vertical", "Vertical", Icon: "layout-rows"), new("horizontal", "Horizontal", Icon: "layout-columns")]
    };

    private static PropertyDefinition Chosen(string label) =>
        new("value", label, Content, PropertyKind.Tags) { Default = new JsonArray(), Bindable = true, Help = "Options' values." };

    /// <summary>What every date input has: how dates show, the earliest and latest, the week, and an inline calendar.</summary>
    private static IEnumerable<PropertyDefinition> DateProperties(int months) =>
    [
        new("format", "Format", Appearance, PropertyKind.Choice)
        {
            Default = "locale",
            Options = [new("locale", "As the browser does"), new("MM/DD/YYYY", "MM/DD/YYYY"), new("DD/MM/YYYY", "DD/MM/YYYY"), new("DD.MM.YYYY", "DD.MM.YYYY"), new("iso", "YYYY-MM-DD")],
            Help = "How dates show; the value is always YYYY-MM-DD."
        },
        new("inline", "Show the calendar", Appearance, PropertyKind.Boolean) { Default = false, Help = "The calendar in place, rather than a field that opens it." },
        new("months", "Months shown", Appearance, PropertyKind.Number) { Default = months, Min = 1, Max = 3, Help = "Side by side in the calendar." },
        new("firstWeekday", "Week starts on", Appearance, PropertyKind.Choice) { Default = "0", Options = [new("0", "Sunday"), new("1", "Monday")] },
        new("weekNumbers", "Week numbers", Appearance, PropertyKind.Boolean) { Default = false },
        new("min", "Earliest", Validation, PropertyKind.Date) { Help = "Dates before it can't be chosen. Empty for none." },
        new("max", "Latest", Validation, PropertyKind.Date) { Help = "Dates after it can't be chosen. Empty for none." }
    ];

    /// <summary>What the Time and Date and time inputs have: 12 or 24 hours, seconds, and the list's step.</summary>
    private static IEnumerable<PropertyDefinition> TimeProperties() =>
    [
        new("hours", "Hours", Appearance, PropertyKind.Choice)
        {
            Default = "locale",
            Options = [new("locale", "Auto", "As the browser does"), new("24", "24-hour", "14:30"), new("12", "12-hour", "2:30 PM")],
            Help = "How times show and are typed; the value is always 24-hour."
        },
        new("seconds", "Seconds", Appearance, PropertyKind.Boolean) { Default = false, Help = "Typed and kept with seconds (HH:mm:ss)." },
        new("step", "List of times", Appearance, PropertyKind.Choice)
        {
            Default = "30",
            Options = [new("none", "None"), new("1", "Every minute"), new("5", "Every 5 minutes"), new("15", "Every 15 minutes"), new("30", "Every 30 minutes"), new("60", "Every hour")],
            Help = "The times offered by the clock button; any time can still be typed."
        }
    ];

    /// <summary>
    /// The List view and the Grid view: a data item's rows, each drawn by the template (their body),
    /// narrowed by a search and the user's filters, sorted by their choice, a page at a time (or
    /// more on request, or as it scrolls).
    /// </summary>
    private static ComponentType Repeating(string type, string label, string icon, string description, int width, int height)
    {
        var grid = type == GridView;
        var what = grid ? "card" : "row";
        var whole = grid ? "grid" : "list";
        return new(type, label, icon, "Containers", description, ComponentPlacement.Content, type, width, height,
            [
                new("data", "Data", Content, PropertyKind.Data)
                {
                    Default = NoData(),
                    Help = "One of the page's data items; rows per page is how many a page shows. Each row is item (and index) in the template's expressions."
                },
                .. ContainerProperties(grid ? "Cards" : "List", header: true, footer: false).Where(p => p.Key != "padding"),
                .. grid
                    ? new PropertyDefinition[]
                    {
                        new("columns", "Columns", Layout, PropertyKind.Choice)
                        {
                            Default = "3",
                            Options = [new("1", "1"), new("2", "2"), new("3", "3"), new("4", "4"), new("5", "5"), new("6", "6"), new("auto", "As many as fit")],
                            Help = "Fewer on a phone."
                        },
                        new("cardWidth", "Card width", Layout, PropertyKind.Number)
                        {
                            Default = 240, Min = 120, Max = 800, Unit = "px", ShowWhen = new("columns", ["auto"]), Help = "The narrowest a card gets; as many fit as can."
                        },
                        new("cardGap", "Gap", Layout, PropertyKind.Choice)
                        {
                            Default = "medium", Options = [new("small", "Small"), new("medium", "Medium"), new("large", "Large")]
                        },
                        new("cardBorder", "Card border", Appearance, PropertyKind.Boolean) { Default = true }
                    }
                    : [
                        new("separator", "Between rows", Appearance, PropertyKind.Choice)
                        {
                            Default = "divider", Options = [new("divider", "A line"), new("gap", "A gap"), new("none", "Nothing")]
                        }
                    ],
                new("rowPadding", grid ? "Card padding" : "Row padding", Spacing, PropertyKind.Choice)
                {
                    Default = "normal", Options = [new("none", "None"), new("small", "Small"), new("normal", "Normal")], Help = $"Around each {what}'s template."
                },
                new("selectable", "Select on click", Interaction, PropertyKind.Boolean) { Default = true, Help = $"Clicking a {what} selects it (shaded), as selectedItem." },
                new("searchable", "Search", Interaction, PropertyKind.Boolean) { Default = false, Help = "A search box over the rows' text fields, run on the server." },
                new("searchPlaceholder", "Search placeholder", Interaction, PropertyKind.Text)
                {
                    Default = "Search…", MaxLength = 100, Bindable = true, ShowWhen = new("searchable", ["true"])
                },
                new("filterFields", "Filters", Interaction, PropertyKind.Fields)
                {
                    Default = new JsonArray(), Help = "Fields the app's user filters by, each a choice of its values, in a bar above."
                },
                new("sortFields", "Sort choices", Interaction, PropertyKind.Fields)
                {
                    Default = new JsonArray(), Help = "Fields the app's user can sort by, either way. Until they choose, the data's own order."
                },
                new("paging", "Paging", Interaction, PropertyKind.Choice)
                {
                    Default = "pages", Options = [new("pages", "Pages"), new("more", "Load more"), new("scroll", "As it scrolls")],
                    Help = "Rows per page at a time: a pager, a Load more button, or more loading as it's scrolled to the end."
                },
                new("emptyText", "Empty state", Appearance, PropertyKind.Text) { Default = "Nothing to show", MaxLength = 200, Bindable = true }
            ],
            [
                new("itemClick", "Item click", $"A {what} is clicked; its handlers have it as item."),
                new("load", "Load", "A page of rows has loaded."),
                new("error", "Error", "Rows couldn't be loaded."),
                new("pageChange", "Page change", "Another page is shown (or more is loaded)."),
                new("search", "Search", "The search or the user's filters change.")
            ],
            [
                new("refresh", "Refresh", "Loads its rows again.", []),
                new("setPage", "Set page", "Shows a page of rows.", [new("page", "Page", PropertyKind.Number, true)]),
                new("selectItem", "Select item", $"Selects a {what} by its place (0 is the first).", [new("index", "Index", PropertyKind.Number, true)]),
                new("clearSelection", "Clear selection", $"Selects no {what}.", []),
                new("setSearch", "Set search", "Searches the rows.", [new("text", "Text", PropertyKind.Text, true)]),
                new("clearFilters", "Clear filters", "Clears the search and the user's filters.", []),
                new("show", "Show", $"Shows the {whole}.", []),
                new("hide", "Hide", $"Hides the {whole}.", [])
            ],
            [new("body", "Template", SlotLayout.Grid, LayoutProperty: "display")]);
    }

    /// <summary>What Text and Text block have: the value (Markdown or plain), its alignment, color and size.</summary>
    private static IEnumerable<PropertyDefinition> TextProperties(string value) =>
    [
        new("value", "Value", Content, PropertyKind.Markdown) { Default = value, MaxLength = 20_000, Bindable = true },
        new("format", "Format", Content, PropertyKind.Choice) { Default = "markdown", Options = [new("markdown", "Markdown"), new("plain", "Plain text")] },
        new("align", "Alignment", Appearance, PropertyKind.Choice)
        {
            Default = "left",
            Options = [new("left", "Left", Icon: "arrow-bar-to-left"), new("center", "Centre", Icon: "arrow-bar-both"), new("right", "Right", Icon: "arrow-bar-to-right")]
        },
        new("color", "Color", Appearance, PropertyKind.Color) { Default = "default", Options = Colors },
        new("size", "Size", Appearance, PropertyKind.Choice)
        {
            Default = "normal",
            Options = [new("small", "Small"), new("normal", "Normal"), new("large", "Large"), new("heading", "Heading")]
        },
        Hidden(false)
    ];

    private static IReadOnlyList<MethodDefinition> TextMethods(string what) =>
    [
        new("setValue", "Set value", $"Changes the {what}.", [new("value", "Value", PropertyKind.Markdown, true)]),
        new("show", "Show", $"Shows the {what}.", []),
        new("hide", "Hide", $"Hides the {what}.", [])
    ];

    private static IReadOnlyList<EventDefinition> InputEvents(bool submit) =>
    [
        new("change", "Change", "The value changes."),
        .. submit ? new EventDefinition[] { new("submit", "Submit", "Enter is pressed in it.") } : [],
        new("focus", "Focus", "It gets the focus."),
        new("blur", "Blur", "It loses the focus.")
    ];

    private static IReadOnlyList<MethodDefinition> InputMethods(string what) =>
    [
        new("setValue", "Set value", "Changes the value.", [new("value", "Value", PropertyKind.Text, true)]),
        new("clearValue", "Clear value", "Empties it.", []),
        new("resetValue", "Reset value", "Goes back to the default value.", []),
        new("focus", "Focus", $"Puts the cursor in the {what}.", []),
        new("validate", "Validate", "Checks it and shows what's wrong.", []),
        new("clearValidation", "Clear validation", "Hides what's wrong until it's checked again.", []),
        new("show", "Show", $"Shows the {what}.", []),
        new("hide", "Hide", $"Hides the {what}.", [])
    ];

    /// <summary>The chart types, by how they read their data (<see cref="ChartMapping"/>).</summary>
    public static readonly IReadOnlySet<string> ChartTypes = new HashSet<string>
    {
        "barChart", "stackedBarChart", "lineChart", "mixedChart", "pieChart", "scatterChart", "bubbleChart", "sparkline",
        "funnelChart", "heatMap", "treemapChart", "sunburstChart", "sankeyChart", "waterfallChart", "customChart"
    };

    /// <summary>A chart's fields before any are chosen: a count of the rows, the first 12 groups by the X axis.</summary>
    private static JsonObject NoChart() => new()
    {
        ["x"] = null, ["y"] = null, ["size"] = null, ["splitBy"] = null,
        ["series"] = new JsonArray(new JsonObject { ["field"] = null, ["aggregate"] = "Count" }),
        ["limit"] = 12, ["order"] = "x", ["descending"] = false
    };

    /// <summary>
    /// What every chart has: its data (as a table's), its fields and series, then its own settings,
    /// the legend, how values are written, the empty state, hidden and margin.
    /// </summary>
    private static PropertyDefinition[] ChartProperties(string fieldsHelp, params PropertyDefinition[] own) =>
    [
        new("data", "Data", Content, PropertyKind.Data)
        {
            Default = NoData(),
            Help = "One of the page's data items: a model of the Project Database or an External Data Source, or a shared saved query. The chart totals its rows on the server."
        },
        new("chart", "Series", Content, PropertyKind.Chart) { Default = NoChart(), Help = fieldsHelp },
        .. own,
        new("legend", "Legend", Appearance, PropertyKind.Choice)
        {
            Default = "auto",
            Options = [new("auto", "Auto"), new("top", "Top"), new("bottom", "Bottom"), new("right", "Right"), new("hidden", "Hidden")],
            Help = "Auto shows it below when there's more than one series, or slices."
        },
        new("valueFormat", "Value format", Appearance, PropertyKind.Choice)
        {
            Default = "auto",
            Options = [new("auto", "Auto"), new("number", "Number"), new("compact", "Compact (1.2k)"), new("currency", "Currency"), new("percent", "Percent")]
        },
        new("currency", "Currency", Appearance, PropertyKind.Text) { Default = "USD", MaxLength = 3, ShowWhen = new("valueFormat", ["currency"]) },
        new("emptyText", "Empty state", Appearance, PropertyKind.Text) { Default = "No data", MaxLength = 200, Bindable = true },
        Hidden(false),
        Margin()
    ];

    private static readonly IReadOnlyList<EventDefinition> ChartEvents =
    [
        new("pointClick", "Point click", "A bar, point or slice is clicked; it becomes selectedPoint."),
        new("load", "Load", "Its data is loaded."),
        new("error", "Error", "Its data couldn't be loaded.")
    ];

    private static readonly IReadOnlyList<MethodDefinition> ChartMethods =
    [
        new("refresh", "Refresh", "Loads its data again.", []),
        new("show", "Show", "Shows the chart.", []),
        new("hide", "Hide", "Hides the chart.", [])
    ];

    private static ComponentType Chart(string type, string label, string icon, string description, string fieldsHelp, int width, int height,
        params PropertyDefinition[] own)
        => new(type, label, icon, "Charts", description, ComponentPlacement.Content, type, width, height,
            ChartProperties(fieldsHelp, own), ChartEvents, ChartMethods, []);

    private static PropertyDefinition ShowLabels(bool initially) => new("showLabels", "Show values", Appearance, PropertyKind.Boolean) { Default = initially };
    private static PropertyDefinition Smooth() => new("smooth", "Smooth lines", Appearance, PropertyKind.Boolean) { Default = true };
    private static PropertyDefinition BarOrientation() => new("orientation", "Bar orientation", Appearance, PropertyKind.Choice)
    {
        Default = "vertical", Options = [new("vertical", "Vertical"), new("horizontal", "Horizontal")]
    };

    /// <summary>A card's total before one is chosen: a count of the rows.</summary>
    private static JsonObject NoTotal() => new() { ["aggregate"] = "Count", ["field"] = null, ["trend"] = null };

    private static readonly IReadOnlyList<PropertyOption> CardColors =
        [new("primary", "Accent"), new("success", "Success"), new("warning", "Warning"), new("error", "Danger"), new("info", "Info"), new("neutral", "Neutral")];

    /// <summary>What the Stat card and Trend card share: the label, the value (fixed, or a total of data), its format, the line under it and the icon.</summary>
    private static PropertyDefinition[] CardProperties(bool trend) =>
    [
        new("label", "Label", Content, PropertyKind.Text) { Default = trend ? "Revenue" : "Orders", MaxLength = 100, Bindable = true },
        new("valueFrom", "Value", Content, PropertyKind.Choice)
        {
            Default = "data", Options = [new("data", "A total"), new("fixed", "Fixed")],
            Help = "A total of a model's or saved query's rows, worked out on the server; or a value typed here."
        },
        new("value", "Fixed value", Content, PropertyKind.Text) { Default = "", MaxLength = 100, Bindable = true, ShowWhen = new("valueFrom", ["fixed"]) },
        new("data", "Data", Content, PropertyKind.Data)
        {
            Default = NoData(), ShowWhen = new("valueFrom", ["data"]),
            Help = "One of the page's data items: a model, or a shared saved query that doesn't group its rows; with a filter of its own if wanted."
        },
        new("total", "Total", Content, PropertyKind.Total)
        {
            Default = NoTotal(), ShowWhen = new("valueFrom", ["data"]),
            Help = trend ? "The value: a count, sum, average, minimum or maximum; and, for the sparkline, the same total over recent periods." : "The value: a count, sum, average, minimum or maximum."
        },
        .. trend
            ? new PropertyDefinition[]
            {
                new("compareData", "Compared with", Content, PropertyKind.Data)
                {
                    Default = NoData(), ShowWhen = new("valueFrom", ["data"]),
                    Help = "The rows to compare with, set up as the value's (the same model with last month's filter, say)."
                },
                new("compareTotal", "Compared total", Content, PropertyKind.Total) { Default = NoTotal(), ShowWhen = new("valueFrom", ["data"]) },
                new("trend", "Fixed trend", Content, PropertyKind.Number)
                {
                    Default = null, Min = -1_000_000, Max = 1_000_000, Unit = "%", ShowWhen = new("valueFrom", ["fixed"]), Help = "The change, in percent."
                },
                new("trendLabel", "Trend label", Content, PropertyKind.Text) { Default = "vs last month", MaxLength = 100, Bindable = true },
                new("trendGood", "Good when it goes", Appearance, PropertyKind.Choice)
                {
                    Default = "up", Options = [new("up", "Up"), new("down", "Down", "Costs, errors, waiting times")]
                },
                new("sparkline", "Sparkline", Appearance, PropertyKind.Choice)
                {
                    Default = "line", Options = [new("none", "None"), new("line", "Line"), new("bar", "Bars")],
                    Help = "The value's total over recent periods (Total › Over time)."
                }
            }
            : [],
        new("format", "Format", Appearance, PropertyKind.Choice)
        {
            Default = "auto",
            Options = [new("auto", "Auto"), new("number", "Number"), new("compact", "Compact (1.2k)"), new("currency", "Currency"), new("percent", "Percent")]
        },
        new("currency", "Currency", Appearance, PropertyKind.Text) { Default = "USD", MaxLength = 3, ShowWhen = new("format", ["currency"]) },
        new("prefix", "Prefix", Appearance, PropertyKind.Text) { Default = "", MaxLength = 10 },
        new("suffix", "Suffix", Appearance, PropertyKind.Text) { Default = "", MaxLength = 10, Help = "Such as h, kg or items." },
        new("detail", "Detail", Content, PropertyKind.Text) { Default = trend ? "" : "This month", MaxLength = 200, Bindable = true, Help = "A line under the value." },
        new("icon", "Icon", Appearance, PropertyKind.Icon) { Default = trend ? "" : "shopping-cart" },
        new("color", "Color", Appearance, PropertyKind.Choice) { Default = "primary", Options = CardColors, Help = "The icon's and the sparkline's." },
        Hidden(false),
        Margin()
    ];

    private static readonly IReadOnlyList<EventDefinition> CardEvents =
    [
        new("click", "Click", "The card is clicked; with a click handler, it's a button."),
        new("load", "Load", "Its totals are loaded."),
        new("error", "Error", "Its totals couldn't be loaded.")
    ];

    private static readonly IReadOnlyList<MethodDefinition> CardMethods =
    [
        new("refresh", "Refresh", "Works out its totals again.", []),
        new("show", "Show", "Shows the card.", []),
        new("hide", "Hide", "Hides the card.", [])
    ];

    private static readonly IReadOnlyList<PropertyOption> ClickActions =
        [new("none", "Nothing"), new("lightbox", "Enlarge", "Shows it larger, over the page"), new("event", "Event", "Runs its click handlers")];

    /// <summary>An image or PDF before one is chosen.</summary>
    private static JsonObject NoSource() => new() { ["from"] = "page", ["name"] = null, ["url"] = null };

    private const string SourceHelp = "With the page: uploaded here, deployed and promoted with the page. File Storage: each environment's own file by that name. Or a URL, which can be an expression: {{ item.url }} in a List view's template.";

    /// <summary>What an Image and a Circular image share: the picture, its alternative text, and what a click does.</summary>
    private static PropertyDefinition[] PictureProperties(string label) =>
    [
        new("src", label, Content, PropertyKind.Image) { Default = NoSource(), Help = SourceHelp },
        new("alt", "Alt text", Content, PropertyKind.Text)
        {
            Default = "", MaxLength = 300, Bindable = true, ShowWhen = new("decorative", ["false"]),
            Help = "What the image shows, for those who can't see it."
        },
        new("decorative", "Decorative", Content, PropertyKind.Boolean) { Default = false, Help = "It adds nothing to the page's meaning, so screen readers skip it." },
        new("clickAction", "On click", Interaction, PropertyKind.Choice)
        {
            Default = "none",
            Options = ClickActions
        }
    ];

    private static readonly IReadOnlyList<EventDefinition> PictureEvents =
    [
        new("click", "Click", "It's clicked (On click: Run its click handlers)."),
        new("load", "Load", "The image is loaded."),
        new("error", "Error", "The image couldn't be loaded.")
    ];

    private static IReadOnlyList<MethodDefinition> ShowHide(string what) =>
    [
        new("show", "Show", $"Shows the {what}.", []),
        new("hide", "Hide", $"Hides the {what}.", [])
    ];

    private const string CategoryHelp = "The X axis (a date by year, month or day), an optional split into a series per value, and the series: each a field and how it's totaled.";

    /// <summary>The Editable table's type: it edits a model of the Project Database, through the environment's app.</summary>
    public const string EditableTable = "editableTable";

    /// <summary>A data component's binding before one is chosen.</summary>
    private static JsonObject NoData() => new() { ["item"] = null, ["pageSize"] = 25, ["filters"] = new JsonArray(), ["sort"] = null };

    /// <summary>
    /// What Table and Advanced table share: the data and columns, selection and sorting, the look
    /// (empty state, row height, border, stripes, scrollbars), height and margin; the Advanced
    /// table adds the tools its users have (search, a filter on each heading, choosing columns,
    /// downloading as CSV).
    /// </summary>
    private static IEnumerable<PropertyDefinition> TableProperties(bool advanced, bool editable = false) =>
    [
        new("data", "Data", Content, PropertyKind.Data)
        {
            Default = NoData(),
            Help = editable
                ? "One of the page's data items, reading a model of the Project Database. Changes are saved through the environment's app."
                : "One of the page's data items: a model of the Project Database or an External Data Source, or a shared saved query."
        },
        new("columns", "Columns", Content, PropertyKind.Columns)
        {
            Default = new JsonArray(),
            Help = editable
                ? "The fields shown, in order, how each looks, and which can be edited. Fields not listed are shown after them, apart from Id and keys."
                : "The fields shown, in order, and how each looks. Fields not listed are shown after them, apart from Id and keys."
        },
        new("selection", "Row selection", Interaction, PropertyKind.Choice)
        {
            Default = editable ? "multiple" : "none",
            Options = [new("none", "None"), new("single", "One"), new("multiple", "Several")],
            Help = "One: clicking a row selects it. Several: each row has a checkbox."
        },
        new("sortable", "Sort by heading", Interaction, PropertyKind.Boolean) { Default = true, Help = "Clicking a heading sorts every row by it, not just the page." },
        new("emptyText", "Empty state", Appearance, PropertyKind.Text) { Default = "No rows found", MaxLength = 200, Bindable = true },
        new("rowHeight", "Row height", Appearance, PropertyKind.Choice)
        {
            Default = "medium",
            Options = [new("small", "Small", "32px"), new("medium", "Medium", "40px"), new("large", "Large", "48px")]
        },
        new("showBorder", "Show table border", Appearance, PropertyKind.Boolean) { Default = true },
        new("striped", "Striped rows", Appearance, PropertyKind.Boolean) { Default = false },
        new("alwaysShowScrollbars", "Always show scrollbars", Appearance, PropertyKind.Boolean) { Default = false },
        .. advanced ? AdvancedTableTools() : [],
        .. editable ? EditableTableTools() : [],
        Hidden(false),
        Height(),
        Margin()
    ];

    private static IEnumerable<PropertyDefinition> AdvancedTableTools() =>
    [
        new("searchable", "Search box", Interaction, PropertyKind.Boolean) { Default = true, Help = "Searches every text column shown (contains), on the server." },
        new("searchPlaceholder", "Search placeholder", Interaction, PropertyKind.Text)
        {
            Default = "Search…", MaxLength = 100, ShowWhen = new("searchable", ["true"])
        },
        new("headingFilters", "Filter by heading", Interaction, PropertyKind.Boolean) { Default = true, Help = "A filter on each heading, applied with the table's own." },
        new("columnChooser", "Choose columns", Interaction, PropertyKind.Boolean) { Default = true, Help = "Its users show and hide columns; the browser remembers them." },
        new("download", "Download as CSV", Interaction, PropertyKind.Boolean) { Default = true, Help = "Every row matching, up to the environment's result limit." }
    ];

    private static IEnumerable<PropertyDefinition> EditableTableTools() =>
    [
        new("allowAdd", "Add rows", Interaction, PropertyKind.Boolean) { Default = true, Help = "An Add row button; new rows are saved with the other changes." },
        new("allowDelete", "Delete rows", Interaction, PropertyKind.Boolean)
        {
            Default = true, Help = "Deletes the selected rows (Row selection: Several) when the changes are saved, after asking."
        }
    ];

    private static IReadOnlyList<EventDefinition> TableEvents(bool advanced, bool editable = false) =>
    [
        new("rowClick", "Row click", "A row is clicked."),
        new("selectionChange", "Selection change", "Rows are selected or unselected."),
        new("sortChange", "Sort change", "A heading is clicked to sort by it."),
        new("pageChange", "Page change", "Another page of rows is shown."),
        new("load", "Load", "Rows are loaded."),
        new("error", "Error", "Rows couldn't be loaded."),
        .. advanced
            ? new EventDefinition[] { new("search", "Search", "The search changes."), new("filterChange", "Filter change", "A heading's filter changes.") }
            : [],
        .. editable
            ? new EventDefinition[]
            {
                new("change", "Change", "A cell is changed, or a row is added or marked to be deleted."),
                new("save", "Save", "The changes are saved."),
                new("saveError", "Save error", "The changes couldn't all be saved.")
            }
            : []
    ];

    private static IReadOnlyList<MethodDefinition> TableMethods(bool advanced, bool editable = false) =>
    [
        new("refresh", "Refresh", "Loads the rows again.", []),
        new("setPage", "Set page", "Shows a page of rows.", [new("page", "Page", PropertyKind.Number, true)]),
        new("selectRow", "Select row", "Selects a row by its Id, or its place on the page (from 1).", [new("row", "Row", PropertyKind.Text, true)]),
        new("clearSelection", "Clear selection", "Unselects every row.", []),
        new("setSort", "Set sort", "Sorts by a field.", [new("field", "Field", PropertyKind.Text, true), new("descending", "Descending", PropertyKind.Boolean)]),
        new("setFilter", "Set filter", "Gives its filter this value, instead of its own.", [new("value", "Value", PropertyKind.Text, true)]),
        new("clearFilter", "Clear filter", "Turns its filter off until it's set again.", []),
        .. advanced
            ? new MethodDefinition[]
            {
                new("setSearch", "Set search", "Searches for this text, as its search box does.", [new("text", "Text", PropertyKind.Text, true)]),
                new("clearFilters", "Clear filters", "Clears the search and the headings' filters.", []),
                new("download", "Download", "Downloads the rows matching as CSV.", [])
            }
            : [],
        .. editable
            ? new MethodDefinition[]
            {
                new("save", "Save", "Saves the changes: edited cells, added rows and rows to delete.", []),
                new("discard", "Discard", "Undoes the changes not saved yet.", []),
                new("addRow", "Add row", "Adds an empty row to fill in.", [])
            }
            : [],
        new("show", "Show", "Shows the table.", []),
        new("hide", "Hide", "Hides the table.", [])
    ];

    /// <summary>An HTML component's click names the clicked element's <c>data-action</c> (any name, or none).</summary>
    public const string HtmlActionSource = "data-action";

    private static readonly EventDefinition FooterButtonClick = new("footerButtonClick", "Footer button click",
        "A footer button is clicked. The handler names the button.", "footerButtons");

    private static readonly IReadOnlyList<PropertyOption> ButtonSizes = [new("sm", "Small"), new("md", "Medium"), new("lg", "Large")];

    #endregion

    /// <summary>Every type, the page first.</summary>
    public static readonly IReadOnlyList<ComponentType> Types = WithFormFields(
    [
        new(PageType, "Page", "file", "", "The page itself: its title, address and width.", ComponentPlacement.Page, "page", 0, 0,
            [
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "", Help = "Its icon in the app's menu. Empty for the default." },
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
                Padding(),
                new("toastPosition", "Notifications", Appearance, PropertyKind.Choice)
                {
                    Default = "bottom-end",
                    Options = NotificationPositions,
                    Help = "Where its notifications show: Show notification's, and its toasts'."
                },
                new("header", "Show the header", Appearance, PropertyKind.Boolean)
                {
                    Default = true,
                    Help = "Whether the page's header (its title, or the breadcrumbs) shows at the top. Off, a Full width hero first on the page reaches up to the navigation."
                },
                new("footer", "Show the footer", Appearance, PropertyKind.Boolean)
                {
                    Default = true,
                    Help = "Whether the Application's footer shows under this page. Only while the theme has a footer (Theme Designer › Layout)."
                }
            ],
            [new("load", "Load", "The page is opened."), new("paramsChange", "Address change", "The values in its address change while it's open.")],
            [],
            // A page is a stack: components one under another, Columns side by side (page format 3).
            [new("body", "Canvas", SlotLayout.Stack)]),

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
                    Options = [new("small", "Small", "380px"), new("medium", "Medium", "540px"), new("large", "Large", "800px"), new("xlarge", "Extra large", "1140px"),
                        new("full", "Full screen")],
                    Help = "A preset, a custom width, or drag its edge on the canvas.",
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

        new("toast", "Toast", "message-2", "Frames",
            "A notification kept under a name, so several handlers show the same one.", ComponentPlacement.Frame, "toast", 0, 0,
            [
                new("title", "Title", Content, PropertyKind.Text) { Default = "Saved", MaxLength = 200, Bindable = true },
                new("message", "Message", Content, PropertyKind.Text) { Default = "", MaxLength = 1000, Bindable = true, Help = "Under the title. Empty for none." },
                new("look", "Look", Appearance, PropertyKind.Choice)
                {
                    Default = "success",
                    Options = [new("neutral", "Neutral"), new("success", "Success"), new("warning", "Warning"), new("error", "Error"), new("custom", "Custom")],
                    Help = "A preset's icon and color, or Custom: its own."
                },
                new("icon", "Icon", Appearance, PropertyKind.Icon) { Default = "bell", ShowWhen = new("look", ["custom"]) },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "primary", Options = Colors, ShowWhen = new("look", ["custom"]) },
                new("duration", "Stays for", Interaction, PropertyKind.Choice)
                {
                    Default = "5",
                    Options = [new("3", "3 seconds"), new("5", "5 seconds"), new("10", "10 seconds"), new("0", "Until it's closed")],
                    Help = "It can always be closed. Where it shows is the page's Notifications."
                }
            ],
            [
                new("show", "Show", "The toast is shown."),
                new("hide", "Hide", "The toast closes (by itself, closed, or hidden)."),
                new("click", "Click", "The toast is clicked. With a click handler, it's clickable.")
            ],
            [
                new("show", "Show", "Shows the toast (again, if it's showing). A title or message given here is shown instead of its own.",
                    [new("title", "Title", PropertyKind.Text), new("message", "Message", PropertyKind.Text)]),
                new("hide", "Hide", "Closes the toast.", [])
            ],
            []),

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
            [new("body", "Body", SlotLayout.Stack)]),

        new(ColumnsType, "Columns", "layout-columns", "Containers",
            "Columns side by side, each holding components one under another. Each column has its width on a desktop, a tablet and a phone (full width unless set).",
            ComponentPlacement.Content, "columns", 12, 10,
            [
                new("columns", "Columns", Content, PropertyKind.ColumnSpans)
                {
                    Default = new JsonArray(
                        new JsonObject { ["id"] = "column1", ["span"] = 6 },
                        new JsonObject { ["id"] = "column2", ["span"] = 6 }),
                    Help = "Each column's width in twelfths (or as wide as its content, or the rest), on a desktop, a tablet and a phone."
                },
                new("align", "Align", Layout, PropertyKind.Choice)
                {
                    Default = "start",
                    Options = [new("start", "Top", Icon: "arrow-bar-to-up"), new("center", "Middle", Icon: "arrow-bar-both"), new("end", "Bottom", Icon: "arrow-bar-to-down"), new("stretch", "Stretch", Icon: "arrows-vertical")],
                    Help = "How columns of different heights line up. Stretch makes them all as tall as the tallest."
                },
                new("gap", "Gap", Layout, PropertyKind.Choice)
                {
                    Default = "theme",
                    Options = [new("theme", "Theme"), new("none", "None"), new("small", "Small"), new("medium", "Medium"), new("large", "Large")],
                    Help = "The space between columns, and between rows of them when they wrap. Theme is the space between components above and below each other; all follow the density."
                },
                Hidden(false),
                Margin()
            ],
            [],
            [new("show", "Show", "Shows the columns.", []), new("hide", "Hide", "Hides the columns.", [])],
            [new("column", "Column", SlotLayout.Stack, ListProperty: "columns")]),

        new("container", "Container", "box", "Containers", "A card around other components, laid out on its own grid or in a stack.", ComponentPlacement.Content, "container", 6, 30,
            [.. ContainerProperties("Container", header: true, footer: true), ContainerFilters()],
            [FooterButtonClick],
            [new("show", "Show", "Shows the container.", []), new("hide", "Hide", "Hides the container.", [])],
            [new("body", "Body", SlotLayout.Grid, LayoutProperty: "display")]),

        new(Module, "Module", "packages", "Containers", "A module placed on the page: its components, data and variables, with the values of its inputs.",
            ComponentPlacement.Content, "module", 12, 30,
            [
                new("module", "Module", Content, PropertyKind.Text) { Default = "", MaxLength = 80, Help = "The module it shows. Changing the module changes it here." },
                new("inputs", "Inputs", Content, PropertyKind.ModuleInputs)
                {
                    Default = new JsonObject(), Help = "Each input's value: fixed, or an expression ({{ ordersTable.selectedRow.CustomerId }}). Left empty, its default."
                },
                new("dataInputs", "Data inputs", Content, PropertyKind.ModuleDataInputs)
                {
                    Default = new JsonObject(), Help = "The page's data item each of its data inputs reads: one of the same kind and model (a Record of Customer). One that's given none reads nothing."
                },
                // Its place is a least height: a form that grows with its record makes it taller, not a scroll bar.
                Height(),
                Hidden(false),
                Margin()
            ],
            [],
            [new("show", "Show", "Shows the module.", []), new("hide", "Hide", "Hides the module.", [])],
            []),

        Repeating(ListView, "List view", "list-details", "A data item's rows, each shown by the template you build: one under another, with a search, filters and pages.", 6, 48),
        Repeating(GridView, "Grid view", "layout-grid", "A data item's rows as cards, each shown by the template you build, in columns, with a search, filters and pages.", 12, 48),

        new(Form, "Form", "forms", "Forms", "Inputs that create, edit or show one record of a model, with Submit and Reset.", ComponentPlacement.Content, Form, 6, 48,
            [
                new("data", "Data", Content, PropertyKind.Data)
                {
                    Default = NoData(),
                    Help = "One of the page's Record items, of a model of the Project Database or a read-write database: the record it edits or shows. Saved through the environment's app."
                },
                new("mode", "Mode", Content, PropertyKind.Choice)
                {
                    Default = "create", Options = [new("create", "Create"), new("edit", "Edit"), new("view", "View")],
                    Help = "Create a record, or edit or show its Record item's record."
                },
                .. ContainerProperties("Form", header: true, footer: false),
                new("showFooter", "Footer", Content, PropertyKind.Boolean) { Default = true, Help = "Submit and Reset. Without it, buttons call submit() and reset()." },
                new("submitLabel", "Submit label", Content, PropertyKind.Text) { Default = "Submit", MaxLength = 50, Bindable = true, ShowWhen = new("showFooter", ["true"]) },
                new("resetLabel", "Reset label", Content, PropertyKind.Text)
                {
                    Default = "Reset", MaxLength = 50, Bindable = true, ShowWhen = new("showFooter", ["true"]), Help = "Cancel, say. Empty for no second button."
                },
                new("refreshAfterSave", "Refresh after saving", Interaction, PropertyKind.Boolean) { Default = true, Help = "The page's data items on its model load again." },
                new("clearAfterCreate", "Clear after creating", Interaction, PropertyKind.Boolean) { Default = true, Help = "Ready for the next record." },
                new(SubmitRules.ViewersCanSubmit, "Viewers can submit", Interaction, PropertyKind.Boolean)
                {
                    Default = false, ShowWhen = new("mode", ["create"]),
                    Help = "People who only view can submit it too: Viewers, people given the app, and anyone signed in on a page open to everyone. "
                        + "They create records with it, setting only its inputs' fields, and upload into its file inputs (up to 16 MB a file)."
                }
            ],
            [
                new("submit", "Submit", "Submit is pressed (or submit() called). The record's saved after it, if every input is fine."),
                new("success", "Success", "The record was saved; record is it."),
                new("error", "Error", "The record couldn't be saved or loaded, or an input isn't fine."),
                new("reset", "Reset", "The form went back to its record (or, creating, its start)."),
                new("change", "Change", "An input's value changed."),
                new("load", "Load", "A record was loaded.")
            ],
            [
                new("submit", "Submit", "Checks the inputs and saves the record. It fails when it isn't saved.", []),
                new("reset", "Reset", "Goes back to the record (or, creating, the start).", []),
                new("clear", "Clear", "Empties every input.", []),
                new("setMode", "Set mode", "Creates, edits or views.", [new("mode", "Mode", PropertyKind.Text, true)]),
                new("validate", "Validate", "Checks every input and shows what's wrong.", []),
                new("show", "Show", "Shows the form.", []),
                new("hide", "Hide", "Hides the form.", [])
            ],
            [new("body", "Fields", SlotLayout.Grid, LayoutProperty: "display")]),


        new("collapsibleContainer", "Collapsible container", "layout-bottombar-collapse", "Containers",
            "A container whose header folds its body away and opens it again.", ComponentPlacement.Content, "collapsibleContainer", 6, 30,
            [
                .. ContainerProperties("Collapsible container", header: false, footer: true),
                ContainerFilters(),
                new("collapsed", "Collapsed", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "Folded when the page opens." }
            ],
            [new("expand", "Expand", "The body is opened."), new("collapse", "Collapse", "The body is folded away."), FooterButtonClick],
            [
                new("expand", "Expand", "Opens the body.", []),
                new("collapse", "Collapse", "Folds the body away.", []),
                new("toggleCollapse", "Toggle collapse", "Opens the body if it's folded, folds it if it's open.", []),
                new("show", "Show", "Shows the container.", []),
                new("hide", "Hide", "Hides the container.", [])
            ],
            [new("body", "Body", SlotLayout.Grid, LayoutProperty: "display")]),

        new("steppedContainer", "Stepped container", "progress", "Containers",
            "Steps, each with its own components, with Previous and Next to move between them.", ComponentPlacement.Content, "steppedContainer", 12, 36,
            [
                new("steps", "Steps", Content, PropertyKind.Steps)
                {
                    Default = new JsonArray(
                        new JsonObject { ["id"] = "step1", ["label"] = "Step 1" },
                        new JsonObject { ["id"] = "step2", ["label"] = "Step 2" },
                        new JsonObject { ["id"] = "step3", ["label"] = "Step 3" }),
                    Help = "Each step holds its own components. Choose a step on the canvas to edit it."
                },
                new("showStepNumbers", "Show step numbers", Appearance, PropertyKind.Boolean) { Default = true },
                new("indicateCompleted", "Indicate completed steps", Appearance, PropertyKind.Boolean) { Default = false, Help = "Steps before the current one show a check." },
                new("showFooter", "Footer", Content, PropertyKind.Boolean) { Default = true, Help = "Previous and Next." },
                new("previousLabel", "Previous label", Content, PropertyKind.Text) { Default = "Previous", MaxLength = 50, ShowWhen = new("showFooter", ["true"]) },
                new("nextLabel", "Next label", Content, PropertyKind.Text) { Default = "Next", MaxLength = 50, ShowWhen = new("showFooter", ["true"]) },
                .. ContainerProperties("", header: false, footer: false).Where(p => p.Key != "title"),
                ContainerFilters()
            ],
            [new("stepChange", "Step change", "Another step is shown.")],
            [
                new("next", "Next", "Shows the next step.", []),
                new("previous", "Previous", "Shows the step before.", []),
                new("setStep", "Set step", "Shows a step, by its id.", [new("step", "Step", PropertyKind.Text, true)]),
                new("show", "Show", "Shows the container.", []),
                new("hide", "Hide", "Hides the container.", [])
            ],
            [new("step", "Step", SlotLayout.Grid, LayoutProperty: "display", ListProperty: "steps")]),

        new("tabbedContainer", "Tabbed container", "layout-navbar", "Containers",
            "Tabs, each with its own components, across the top or down the side, with icons, labels or both.", ComponentPlacement.Content, "tabbedContainer", 12, 36,
            [
                new("tabs", "Tabs", Content, PropertyKind.Options)
                {
                    Default = new JsonArray(
                        new JsonObject { ["value"] = "tab1", ["label"] = "Tab 1", ["icon"] = "home" },
                        new JsonObject { ["value"] = "tab2", ["label"] = "Tab 2", ["icon"] = "user" },
                        new JsonObject { ["value"] = "tab3", ["label"] = "Tab 3", ["icon"] = "settings" }),
                    OptionIcons = true,
                    Help = "Each tab holds its own components; its value names it (setTab takes it). Choose a tab on the canvas to edit it."
                },
                new("tabPosition", "Tabs", Appearance, PropertyKind.Choice)
                {
                    Default = "top",
                    Options = [new("top", "Across the top", Icon: "layout-navbar"), new("left", "Down the side", Icon: "layout-sidebar")],
                    Help = "Across the top (horizontal) or down the left side (vertical)."
                },
                new("tabDisplay", "Tab shows", Appearance, PropertyKind.Choice)
                {
                    Default = "both",
                    Options = [new("both", "Icon and label"), new("label", "Label"), new("icon", "Icon")],
                    Help = "With the icon alone, the label is the tab's tooltip."
                },
                .. ContainerProperties("", header: false, footer: true).Where(p => p.Key != "title"),
                ContainerFilters()
            ],
            [new("tabChange", "Tab change", "Another tab is shown."), FooterButtonClick],
            [
                new("setTab", "Set tab", "Shows a tab, by its value.", [new("tab", "Tab", PropertyKind.Text, true)]),
                new("show", "Show", "Shows the container.", []),
                new("hide", "Hide", "Hides the container.", [])
            ],
            [new("tab", "Tab", SlotLayout.Grid, LayoutProperty: "display", ListProperty: "tabs")]),

        new(Hero, "Hero", "carousel-horizontal", "Containers",
            "Slides shown one at a time, fading from one to the next, each a container of its own on a picture, a color or nothing; dots move between them. "
            + "Always the whole width: the theme's page width, or the window's.",
            ComponentPlacement.Content, "hero", 12, 50,
            [
                new("slides", "Slides", Content, PropertyKind.Slides)
                {
                    Default = new JsonArray(
                        new JsonObject { ["id"] = "slide1", ["label"] = "Slide 1", ["background"] = "none" },
                        new JsonObject { ["id"] = "slide2", ["label"] = "Slide 2", ["background"] = "none" }),
                    Help = "Each slide holds its own components, on its own background. Choose a slide's dot on the canvas to edit it."
                },
                new("fullWidth", "Full width", Appearance, PropertyKind.Boolean)
                {
                    Default = false,
                    Help = "Out to the window's edges (beside the navigation), as the footer is; otherwise the theme's page width. On the page itself, not inside another component."
                },
                new("indicators", "Indicators", Appearance, PropertyKind.Choice)
                {
                    Default = "horizontal",
                    Options = [new("horizontal", "Across the bottom", Icon: "dots"), new("vertical", "Down the side", Icon: "dots-vertical"), new("none", "None", Icon: "circle-off")],
                    Help = "Dots, one for each slide; clicking one shows it."
                },
                new("showArrows", "Arrows", Appearance, PropertyKind.Boolean) { Default = false, Help = "Previous and next, at the sides." },
                new("controls", "Dots and arrows", Appearance, PropertyKind.Choice)
                {
                    Default = "auto",
                    Options = [new("auto", "Auto"), new("light", "Light"), new("dark", "Dark")],
                    Help = "Auto: white on a picture or a color, the text's color on a slide without a background."
                },
                new("autoPlay", "Auto play", Interaction, PropertyKind.Boolean) { Default = false, Help = "Moves on to the next slide by itself, after the last back to the first. It waits while the pointer is on it." },
                new("interval", "Every", Interaction, PropertyKind.Number) { Default = 5, Min = 1, Max = 600, Unit = "s", ShowWhen = new("autoPlay", ["true"]) },
                .. ContainerProperties("", header: false, footer: false)
                    .Where(p => p.Key is not ("title" or "height"))
                    .Select(p => p.Key switch
                    {
                        "display" => p with { Default = "stack" },
                        "distribute" or "align" => p with { Default = "center" },
                        "showBorder" => p with { Default = false },
                        "margin" => p with { Default = "none" },
                        _ => p
                    })
            ],
            [
                new("click", "Click", "A slide is clicked (not a button, link or field on it). A handler can be for one slide, or any.", "slides"),
                new("slideChange", "Slide change", "Another slide is shown.")
            ],
            [
                new("next", "Next", "Shows the next slide (after the last, the first).", []),
                new("previous", "Previous", "Shows the slide before (before the first, the last).", []),
                new("setSlide", "Set slide", "Shows a slide, by its id.", [new("slide", "Slide", PropertyKind.Text, true)]),
                new("show", "Show", "Shows the hero.", []),
                new("hide", "Hide", "Hides the hero.", [])
            ],
            [new("slide", "Slide", SlotLayout.Grid, LayoutProperty: "display", ListProperty: "slides")]),

        new("fileInput", "File input", "file-upload", "Forms",
            "A file, picked or dropped, kept in the environment's File Storage. Its value is the file's id, name, size and type, as JSON; with Several files, a JSON list of them.",
            ComponentPlacement.Content, "fileInput", 6, 11,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Drop a file here, or choose one", MaxLength = 200, Bindable = true },
                HelpText(),
                new("accept", "Accepted files", Validation, PropertyKind.Text)
                {
                    Default = "",
                    MaxLength = 500,
                    Help = "images, documents, or extensions such as .pdf, .docx. Empty for any file."
                },
                new("maxSize", "Largest file", Validation, PropertyKind.Number) { Min = 1, Unit = "MB", Help = "In App files up to 100 MB, their own limit; in a storage, up to its limit. Empty for the limit." },
                new("storage", "Storage", Content, PropertyKind.Text)
                {
                    MaxLength = Files.StorageDefinitions.MaxName, Picker = PropertyPickers.Storage,
                    Help = "Where the files go: a storage on the Storages page. Empty for App files, the Project Database's own. A form's File property sets it from its Form tab."
                },
                new("multiple", "Several files", Content, PropertyKind.Boolean) { Default = false, Help = "Takes a list of files, as a Files property keeps them." },
                .. Classify(),
                .. Editable(),
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("file input"),
            []),

        // A record's files (File-Storage-Plan S5 step 4): by its File properties, and linked without one.
        new("recordFiles", "Record files", "files", "Forms",
            "A record's files: the ones its File properties hold and the ones linked to it, to open, add and unlink.",
            ComponentPlacement.Content, "recordFiles", 6, 30,
            [
                new("model", "Model", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Help = "The record's model, by name: Project." },
                new("record", "Record", Content, PropertyKind.Text)
                {
                    Default = "", MaxLength = 500, Bindable = true,
                    Help = "The record's id, as {{ projectForm.value.id }} or {{ projects.selectedRow.Id }}. Empty shows nothing."
                },
                new("title", "Title", Content, PropertyKind.Text) { Default = "Files", MaxLength = 200, Bindable = true },
                new("linkAs", "Link as", Content, PropertyKind.Text)
                {
                    Default = "", MaxLength = 100, Help = "What files added here are linked as, such as Drawing; none when empty. Only files linked so are shown when it's set."
                },
                new("storage", "Storage", Content, PropertyKind.Text)
                {
                    MaxLength = Files.StorageDefinitions.MaxName, Picker = PropertyPickers.Storage, Help = "Where added files go: a storage on the Storages page. Empty for App files."
                },
                new("canAdd", "Add files", Interaction, PropertyKind.Boolean) { Default = true, Help = "People can upload files here, which are linked to the record." },
                .. Classify(),
                new("canUnlink", "Unlink", Interaction, PropertyKind.Boolean) { Default = true, Help = "People can take a linked file off the record (the file stays in File Storage)." },
                Hidden(false),
                Margin()
            ],
            [
                new("add", "Add", "A file was added and linked to the record."),
                new("unlink", "Unlink", "A file was unlinked from the record.")
            ],
            [
                new("refresh", "Refresh", "Reads the record's files again.", []),
                new("show", "Show", "Shows the list.", []),
                new("hide", "Hide", "Hides the list.", [])
            ],
            []),

        new("textInput", "Text input", "forms", "Text Inputs", "A line of text to type, with a label, an icon, a mask and validation rules.", ComponentPlacement.Content, "textInput", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "", Help = "Shown inside the input, at its start." },
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true },
                new("value", "Default value", Content, PropertyKind.Text) { Default = "", MaxLength = 10_000, Bindable = true, Help = "What it holds when the page opens." },
                HelpText(),
                .. Editable(),
                new("mask", "Mask", Validation, PropertyKind.Text)
                {
                    Default = "",
                    MaxLength = 200,
                    Help = "0 is a digit, a a letter, * either; other characters are typed for you, as in (000) 000-0000. Empty for none."
                },
                Rules(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: true),
            InputMethods("input"),
            []),

        new("textArea", "Text area", "align-left", "Text Inputs", "Several lines of text to type, with a label and validation rules.", ComponentPlacement.Content, "textArea", 6, 14,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true },
                new("value", "Default value", Content, PropertyKind.Markdown) { Default = "", MaxLength = 100_000, Bindable = true, Help = "What it holds when the page opens." },
                HelpText(),
                .. Editable(),
                Rules(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("text area"),
            []),

        new("codeEditor", "Code editor", "code", "Text Inputs", "Code to read or edit, highlighted as JSON, SQL or C#, or as it looks.", ComponentPlacement.Content, "codeEditor", 6, 26,
            [
                .. FieldProperties(labelPosition: false),
                new("value", "Default code", Content, PropertyKind.Markdown) { Default = "", MaxLength = 200_000, Bindable = true, Help = "What it holds when the page opens." },
                new("language", "Language", Content, PropertyKind.Choice)
                {
                    Default = "auto",
                    Options = [new("auto", "Auto detect"), new("json", "JSON"), new("sql", "SQL"), new("csharp", "C#")],
                    Help = "How it's highlighted. Auto detect looks at the code."
                },
                HelpText(),
                new("readOnly", "Read only", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "Shown to read and copy, not to change." },
                new("lineNumbers", "Line numbers", Appearance, PropertyKind.Boolean) { Default = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            [.. InputMethods("code editor").Where(m => m.Name is not ("validate" or "clearValidation"))],
            []),

        new("richTextEditor", "Rich text editor", "writing", "Text Inputs", "Formatted text (headings, lists, links, tables), edited as it looks and kept as HTML.",
            ComponentPlacement.Content, "richTextEditor", 6, 36,
            [
                .. FieldProperties(labelPosition: false),
                new("value", "Default content", Content, PropertyKind.Markdown) { Default = "", MaxLength = 200_000, Bindable = true, Help = "HTML, such as <p>Hello</p>. What it holds when the page opens." },
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true },
                HelpText(),
                new("toolbar", "Toolbar", Appearance, PropertyKind.Choice)
                {
                    Default = "full",
                    Options = [new("full", "Full"), new("basic", "Basic"), new("minimal", "Minimal")],
                    Help = "Full: headings, formatting, lists, links, images, tables and the HTML. Basic: headings, formatting, lists and links. Minimal: bold, italic and lists."
                },
                new("menubar", "Menu bar", Appearance, PropertyKind.Boolean) { Default = false },
                new("statusbar", "Status bar", Appearance, PropertyKind.Boolean) { Default = false, Help = "The path to the cursor and the word count." },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            [.. InputMethods("editor").Where(m => m.Name != "focus")],
            []),

        new("select", "Select", "selector", "Select Inputs", "One choice from a list, which can be searched.", ComponentPlacement.Content, "select", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("options", "Options", Content, PropertyKind.Options)
                {
                    Default = new JsonArray(
                        new JsonObject { ["value"] = "option1", ["label"] = "Option 1" },
                        new JsonObject { ["value"] = "option2", ["label"] = "Option 2" },
                        new JsonObject { ["value"] = "option3", ["label"] = "Option 3" }),
                    Help = "Each option's value is what the select holds; its label is what's shown."
                },
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Choose…", MaxLength = 200, Bindable = true },
                new("value", "Default value", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true, Help = "An option's value, or empty for none." },
                HelpText(),
                new("searchable", "Searchable", Interaction, PropertyKind.Boolean) { Default = true },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("select"),
            []),

        new("multiSelect", "Multi select", "list-check", "Select Inputs", "Several choices from a list, which can be searched; the chosen ones are listed in the field.",
            ComponentPlacement.Content, "multiSelect", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("options", "Options", Content, PropertyKind.Options)
                {
                    Default = new JsonArray(
                        new JsonObject { ["value"] = "option1", ["label"] = "Option 1" },
                        new JsonObject { ["value"] = "option2", ["label"] = "Option 2" },
                        new JsonObject { ["value"] = "option3", ["label"] = "Option 3" }),
                    Help = "Each option's value is what the select holds; its label is what's shown."
                },
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Choose…", MaxLength = 200, Bindable = true },
                new("value", "Default values", Content, PropertyKind.Tags) { Default = new JsonArray(), Bindable = true, Help = "Options' values, chosen when the page opens." },
                HelpText(),
                new("searchable", "Searchable", Interaction, PropertyKind.Boolean) { Default = true },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("multi select"),
            []),

        new("checkbox", "Checkbox", "checkbox", "Select Inputs", "One checkbox, with its label beside it.", ComponentPlacement.Content, "checkbox", 4, 5,
            [
                new("label", "Label", Content, PropertyKind.Text) { Default = "Checkbox", MaxLength = 200, Bindable = true },
                new("value", "Checked", Content, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "Whether it's checked when the page opens." },
                HelpText(),
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                new("required", "Required", Validation, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "It must be checked (to accept terms, say)." },
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("checkbox"),
            []),

        new("checkboxGroup", "Checkbox group", "list-check", "Select Inputs", "Several choices from a few, as checkboxes.", ComponentPlacement.Content, "checkboxGroup", 4, 14,
            [.. FieldProperties(labelPosition: true), ChoiceOptions(), Chosen("Default checked"), HelpText(), Orientation(),
             new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true }, Required(), Hidden(false), Margin()],
            InputEvents(submit: false),
            InputMethods("checkbox group"),
            []),

        new("checkboxTree", "Checkbox tree", "binary-tree", "Select Inputs", "Checkboxes in a tree: checking a parent checks everything under it.",
            ComponentPlacement.Content, "checkboxTree", 4, 18,
            [
                .. FieldProperties(labelPosition: false),
                new("options", "Options", Content, PropertyKind.TreeOptions)
                {
                    Default = new JsonArray(
                        new JsonObject { ["value"] = "group1", ["label"] = "Group 1" },
                        new JsonObject { ["value"] = "item1", ["label"] = "Item 1", ["parent"] = "group1" },
                        new JsonObject { ["value"] = "item2", ["label"] = "Item 2", ["parent"] = "group1" },
                        new JsonObject { ["value"] = "group2", ["label"] = "Group 2" },
                        new JsonObject { ["value"] = "item3", ["label"] = "Item 3", ["parent"] = "group2" }),
                    Help = "Each option sits under its parent, or at the top. Its value is held when it's checked (the leaves, those without options under them)."
                },
                Chosen("Default checked"),
                HelpText(),
                new("collapsed", "Start folded", Appearance, PropertyKind.Boolean) { Default = false },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("checkbox tree"),
            []),

        new("listBox", "List box", "list", "Select Inputs", "A list that's always shown, to choose one or several, with a search if you like.",
            ComponentPlacement.Content, "listBox", 4, 22,
            [
                .. FieldProperties(labelPosition: false),
                ChoiceOptions(),
                new("multiple", "Multiple", Content, PropertyKind.Boolean) { Default = false, Help = "Several can be chosen." },
                Chosen("Default chosen"),
                HelpText(),
                new("searchable", "Searchable", Interaction, PropertyKind.Boolean) { Default = false },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("list box"),
            []),

        new("radioGroup", "Radio group", "circle-dot", "Select Inputs", "One choice from a few, as radio buttons, or as cards.", ComponentPlacement.Content, "radioGroup", 4, 14,
            [
                .. FieldProperties(labelPosition: true),
                ChoiceOptions(),
                new("value", "Default value", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true, Help = "An option's value, or empty for none." },
                HelpText(),
                Orientation(),
                new("variant", "Style", Appearance, PropertyKind.Choice) { Default = "list", Options = [new("list", "Radios"), new("cards", "Cards")] },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("radio group"),
            []),

        new("segmentedControl", "Segment control", "toggle-left", "Select Inputs", "One choice from a few, as joined buttons, with icons if you like (like Padding: Normal or None).",
            ComponentPlacement.Content, "segmentedControl", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("options", "Options", Content, PropertyKind.Options)
                {
                    Default = OptionList(("left", "Left", "align-left"), ("center", "Center", "align-center"), ("right", "Right", "align-right")),
                    OptionIcons = true,
                    Help = "Each option's value is what's held when it's chosen; its label and icon are what's shown."
                },
                new("value", "Default value", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true, Help = "An option's value; empty for the first." },
                HelpText(),
                new("iconOnly", "Icons only", Appearance, PropertyKind.Boolean) { Default = false, Help = "Labels become the buttons' tooltips." },
                new("fullWidth", "Full width", Appearance, PropertyKind.Boolean) { Default = true },
                new("size", "Size", Appearance, PropertyKind.Choice) { Default = "md", Options = [new("sm", "Small"), new("md", "Medium")] },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            [.. InputMethods("segment control").Where(m => m.Name is not ("validate" or "clearValidation"))],
            []),

        new("switch", "Switch", "toggle-right", "Select Inputs", "On or off, with its label beside it.", ComponentPlacement.Content, "switch", 4, 5,
            [
                new("label", "Label", Content, PropertyKind.Text) { Default = "Switch", MaxLength = 200, Bindable = true },
                new("value", "On", Content, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "Whether it's on when the page opens." },
                HelpText(),
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                new("required", "Required", Validation, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "It must be on." },
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("switch"),
            []),

        new("switchGroup", "Switch group", "toggle-right", "Select Inputs", "Several choices from a few, as switches.", ComponentPlacement.Content, "switchGroup", 4, 14,
            [.. FieldProperties(labelPosition: true), ChoiceOptions(), Chosen("Default on"), HelpText(), Orientation(),
             new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true }, Required(), Hidden(false), Margin()],
            InputEvents(submit: false),
            InputMethods("switch group"),
            []),

        new("dateInput", "Single date", "calendar", "Date Inputs", "A date, typed or chosen on a calendar.", ComponentPlacement.Content, "dateInput", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Choose a date", MaxLength = 200, Bindable = true },
                new("value", "Default date", Content, PropertyKind.Date) { Bindable = true, Help = "Empty for none." },
                HelpText(),
                .. DateProperties(1),
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("date input"),
            []),

        new("dateRange", "Date range", "calendar-week", "Date Inputs", "A range of dates, from one to another.", ComponentPlacement.Content, "dateRange", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Choose dates", MaxLength = 200, Bindable = true },
                new("from", "Default from", Content, PropertyKind.Date) { Help = "Empty for none." },
                new("to", "Default to", Content, PropertyKind.Date) { Help = "Empty for none." },
                HelpText(),
                .. DateProperties(2),
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("date range"),
            []),

        new("timeInput", "Time", "clock", "Date Inputs", "A time of day, typed or chosen from a list.", ComponentPlacement.Content, "timeInput", 3, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true, Help = "Empty: the time's pattern, such as HH:mm." },
                new("value", "Default time", Content, PropertyKind.Time) { Bindable = true, Help = "24-hour, HH:mm. Empty for none." },
                HelpText(),
                .. TimeProperties(),
                new("min", "Earliest", Validation, PropertyKind.Time) { Help = "The list starts here, and a time before it is wrong. Empty for none." },
                new("max", "Latest", Validation, PropertyKind.Time) { Help = "The list ends here, and a time after it is wrong. Empty for none." },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("time input"),
            []),

        new("dateTimeInput", "Date and time", "calendar-time", "Date Inputs",
            "A date and a time, kept in UTC and shown in the user's time zone.", ComponentPlacement.Content, "dateTimeInput", 6, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Choose a date", MaxLength = 200, Bindable = true },
                new("value", "Default", Content, PropertyKind.DateTime) { Bindable = true, Help = "Kept in UTC; shown here in your time zone. Empty for none." },
                HelpText(),
                .. DateProperties(1).Where(p => p.Key is "format" or "firstWeekday" or "weekNumbers"),
                .. TimeProperties(),
                new("min", "Earliest", Validation, PropertyKind.DateTime) { Help = "Earlier moments can't be chosen. Empty for none." },
                new("max", "Latest", Validation, PropertyKind.DateTime) { Help = "Later moments can't be chosen. Empty for none." },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("date and time input"),
            []),

        new("datePicker", "Date picker", "calendar-plus", "Date Inputs", "Several dates, each chosen on a calendar.", ComponentPlacement.Content, "datePicker", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Choose dates", MaxLength = 200, Bindable = true },
                new("value", "Default dates", Content, PropertyKind.Dates) { Default = new JsonArray(), Bindable = true },
                HelpText(),
                .. DateProperties(1),
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("date picker"),
            []),

        new("numberInput", "Number input", "123", "Number Inputs",
            "A number: with − and + buttons, or formatted as a number, a currency or a percentage, with an icon.", ComponentPlacement.Content, "numberInput", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("format", "Format", Content, PropertyKind.Choice)
                {
                    Default = "stepper",
                    Options = [new("stepper", "Stepper"), new("number", "Number"), new("currency", "Currency"), new("percent", "Percent")],
                    Help = "Stepper: − and + buttons. Number, Currency and Percent: typed, with thousands separators, and an icon if you like."
                },
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "", ShowWhen = Formatted },
                new("currencySymbol", "Currency symbol", Content, PropertyKind.Text) { Default = "$", MaxLength = 5, ShowWhen = new("format", ["currency"]) },
                new("decimals", "Decimals", Content, PropertyKind.Number) { Default = 0, Min = 0, Max = 6, ShowWhen = Formatted },
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true },
                new("value", "Default value", Content, PropertyKind.Number) { Bindable = true, Help = "What it holds when the page opens; empty for none. A percentage is 12.5 for 12.5%." },
                HelpText(),
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                new("min", "Minimum", Validation, PropertyKind.Number) { Help = "Empty for none." },
                new("max", "Maximum", Validation, PropertyKind.Number) { Help = "Empty for none." },
                new("step", "Step", Validation, PropertyKind.Number) { Default = 1, Min = 0.000001, Help = "What − and + add or take away.", ShowWhen = new("format", ["stepper"]) },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("number input"),
            []),

        new("slider", "Slider", "adjustments-horizontal", "Number Inputs", "A number chosen by dragging a handle, or a range between two.",
            ComponentPlacement.Content, "slider", 4, 10,
            [
                .. FieldProperties(labelPosition: true),
                new("range", "Range", Content, PropertyKind.Boolean) { Default = false, Help = "Two handles, for a range from one number to another." },
                new("value", "Default value", Content, PropertyKind.Number) { Default = 50, Bindable = true, ShowWhen = new("range", ["false"]) },
                new("from", "Default from", Content, PropertyKind.Number) { Default = 20, ShowWhen = new("range", ["true"]) },
                new("to", "Default to", Content, PropertyKind.Number) { Default = 80, ShowWhen = new("range", ["true"]) },
                HelpText(),
                new("min", "Minimum", Content, PropertyKind.Number) { Default = 0 },
                new("max", "Maximum", Content, PropertyKind.Number) { Default = 100 },
                new("step", "Step", Content, PropertyKind.Number) { Default = 1, Min = 0.000001 },
                new("tooltips", "Show values", Appearance, PropertyKind.Boolean) { Default = true, Help = "Each handle's value above it." },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Hidden(false),
                Margin()
            ],
            [new("change", "Change", "The value changes.")],
            [
                new("setValue", "Set value", "Changes the value (a number, or [from, to] for a range).", [new("value", "Value", PropertyKind.Text, true)]),
                new("resetValue", "Reset value", "Goes back to the default value.", []),
                new("show", "Show", "Shows the slider.", []),
                new("hide", "Hide", "Hides the slider.", [])
            ],
            []),

        new("rating", "Rating", "star", "Number Inputs", "A rating out of five (or any number up to ten), as stars, hearts or circles.",
            ComponentPlacement.Content, "rating", 4, 8,
            [
                .. FieldProperties(labelPosition: true),
                new("max", "Out of", Content, PropertyKind.Number) { Default = 5, Min = 1, Max = 10 },
                new("value", "Default rating", Content, PropertyKind.Number) { Min = 0, Max = 10, Bindable = true, Help = "Empty for none." },
                HelpText(),
                new("shape", "Shape", Appearance, PropertyKind.Choice)
                {
                    Default = "star",
                    Options = [new("star", "Star", Icon: "star"), new("heart", "Heart", Icon: "heart"), new("circle", "Circle", Icon: "circle")]
                },
                new("color", "Color", Appearance, PropertyKind.Color)
                {
                    Default = "yellow",
                    Options = [new("yellow", "Yellow"), new("orange", "Orange"), new("red", "Red"), new("pink", "Pink"), new("primary", "Accent"), new("green", "Green"), new("azure", "Blue")]
                },
                new("size", "Size", Appearance, PropertyKind.Choice) { Default = "md", Options = [new("sm", "Small"), new("md", "Medium"), new("lg", "Large")] },
                new("clearable", "Clearable", Interaction, PropertyKind.Boolean) { Default = true, Help = "Clicking the chosen rating again clears it." },
                .. Editable(),
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            [.. InputMethods("rating").Where(m => m.Name != "focus")],
            []),

        new("tags", "Tags", "tags", "Text Inputs", "Several words or values, typed and shown as tags.", ComponentPlacement.Content, "tags", 4, 9,
            [
                .. FieldProperties(labelPosition: true),
                new("placeholder", "Placeholder", Content, PropertyKind.Text) { Default = "Add a tag…", MaxLength = 200, Bindable = true },
                new("value", "Default tags", Content, PropertyKind.Tags) { Default = new JsonArray(), Bindable = true },
                HelpText(),
                new("allowDuplicates", "Allow duplicates", Interaction, PropertyKind.Boolean) { Default = false },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                Required(),
                Hidden(false),
                Margin()
            ],
            InputEvents(submit: false),
            InputMethods("tags"),
            []),

        new("text", "Text", "typography", "Text", "Text or Markdown.", ComponentPlacement.Content, "text", 4, 5,
            [.. TextProperties("Text")], [], TextMethods("text"), []),

        new("textBlock", "Text block", "align-justified", "Text", "Longer text over several lines: paragraphs, lists and headings, in Markdown.",
            ComponentPlacement.Content, "textBlock", 6, 24,
            [.. TextProperties("## A heading\n\nA paragraph of text, which wraps onto as many lines as it needs.\n\n- A list\n- Of points")],
            [], TextMethods("text block"), []),

        new("table", "Table", "table", "Tables", "Rows from a model or a saved query, a page at a time.", ComponentPlacement.Content, "table", 12, 40,
            [.. TableProperties(advanced: false)], TableEvents(advanced: false), TableMethods(advanced: false), []),

        new("advancedTable", "Advanced table", "table-options", "Tables",
            "A table its users search, filter by heading, choose columns of and download as CSV.", ComponentPlacement.Content, "advancedTable", 12, 48,
            [.. TableProperties(advanced: true)], TableEvents(advanced: true), TableMethods(advanced: true), []),

        new(EditableTable, "Editable table", "table-row", "Tables",
            "An Advanced table whose cells are edited in place, rows added and deleted, and the changes saved together.", ComponentPlacement.Content, EditableTable, 12, 48,
            [.. TableProperties(advanced: true, editable: true)], TableEvents(advanced: true, editable: true), TableMethods(advanced: true, editable: true), []),

        Chart("barChart", "Bar chart", "chart-bar", "Totals by category as bars, grouped or stacked.", CategoryHelp, 6, 40,
            BarOrientation(),
            new PropertyDefinition("barMode", "Bar mode", Appearance, PropertyKind.Choice) { Default = "group", Options = [new("group", "Group"), new("stack", "Stack")] },
            ShowLabels(false)),
        Chart("stackedBarChart", "Stacked bar chart", "chart-bar-popular", "Bars split into stacked parts: a split field, or several series.", CategoryHelp, 6, 40,
            BarOrientation(),
            new PropertyDefinition("percent", "100% stacked", Appearance, PropertyKind.Boolean) { Default = false, Help = "Each bar shows its parts' shares." },
            ShowLabels(false)),
        Chart("lineChart", "Line chart", "chart-line", "Totals over time or categories as lines, or areas.", CategoryHelp, 6, 40,
            new PropertyDefinition("area", "Fill as areas", Appearance, PropertyKind.Boolean) { Default = false },
            new PropertyDefinition("stacked", "Stack", Appearance, PropertyKind.Boolean) { Default = false },
            Smooth(),
            new PropertyDefinition("showPoints", "Show points", Appearance, PropertyKind.Boolean) { Default = false }),
        Chart("mixedChart", "Mixed chart", "chart-area-line", "Bars and lines on one axis: each series is drawn as a bar, line or area.", CategoryHelp, 6, 40,
            Smooth()),
        Chart("pieChart", "Pie chart", "chart-pie", "Each category's share of the whole, as slices.",
            "The slices (a field; a date by year, month or day) and one total. Small slices beyond the limit are left out.", 4, 40,
            new PropertyDefinition("donut", "Donut", Appearance, PropertyKind.Boolean) { Default = false },
            new PropertyDefinition("labels", "Slice labels", Appearance, PropertyKind.Choice)
            {
                Default = "percent", Options = [new("none", "None"), new("percent", "Percent"), new("value", "Value"), new("name", "Name")]
            }),
        Chart("scatterChart", "Scatter chart", "chart-scatter", "Each row as a point: two numbers, colored by an optional split.",
            "The X and Y fields (numbers or dates), and an optional field to color points by. Rows aren't totaled.", 6, 40,
            new PropertyDefinition("pointSize", "Point size", Appearance, PropertyKind.Number) { Default = 8, Min = 2, Max = 30 }),
        Chart("bubbleChart", "Bubble chart", "chart-bubble", "Each row as a bubble: two numbers, and a third as its size.",
            "The X, Y and size fields, and an optional field to color bubbles by. Rows aren't totaled.", 6, 40,
            new PropertyDefinition("maxSize", "Largest bubble", Appearance, PropertyKind.Number) { Default = 40, Min = 10, Max = 100 }),
        Chart("sparkline", "Sparkline", "activity", "A small line with no axes, for a trend beside a number.",
            "The X axis (usually a date by day or month) and one total.", 4, 12,
            new PropertyDefinition("area", "Fill as an area", Appearance, PropertyKind.Boolean) { Default = true }),
        Chart("funnelChart", "Funnel chart", "chart-funnel", "Stages narrowing by their totals, such as a sales pipeline.",
            "The stages (a field) and one total.", 4, 40,
            new PropertyDefinition("sort", "Order", Appearance, PropertyKind.Choice)
            {
                Default = "descending", Options = [new("descending", "Largest first"), new("ascending", "Smallest first"), new("none", "As grouped")]
            },
            ShowLabels(true)),
        Chart("heatMap", "Heat map", "chart-grid-dots", "A grid of two fields, each cell shaded by its total.",
            "The X and Y fields (dates by year, month or day on X) and one total.", 6, 40,
            ShowLabels(false)),
        Chart("treemapChart", "Treemap", "chart-treemap", "Rectangles sized by their totals, with an optional second level inside.",
            "The groups, an optional sub-group, and one total.", 6, 40,
            ShowLabels(true)),
        Chart("sunburstChart", "Sunburst chart", "chart-arcs", "Rings of groups and sub-groups, sized by their totals.",
            "The inner ring, the outer ring, and one total.", 4, 40),
        Chart("sankeyChart", "Sankey chart", "chart-sankey", "Flows from one field's values to another's, as wide as their totals.",
            "Where flows start (a field), where they end (another field), and one total.", 6, 40),
        Chart("waterfallChart", "Waterfall chart", "chart-candle", "Each category's total as a step up or down from the last, to a running total.",
            "The steps (a field) and one total; a negative total steps down.", 6, 40,
            new PropertyDefinition("showTotal", "Show the total", Appearance, PropertyKind.Boolean) { Default = true }),
        new("customChart", "Custom chart", "braces", "Charts", "Any ECharts chart, from its options as JSON, with its data's rows passed in.",
            ComponentPlacement.Content, "customChart", 6, 40,
            [
                new("data", "Data", Content, PropertyKind.Data)
                {
                    Default = NoData(),
                    Help = "Optional. Its rows (with the series' totals, when there are series) are the options' dataset: a header row, then a row each."
                },
                new("chart", "Series", Content, PropertyKind.Chart) { Default = NoChart(), Help = CategoryHelp },
                new("option", "ECharts options", Content, PropertyKind.Json)
                {
                    Default = JsonNode.Parse("""{ "xAxis": { "type": "category" }, "yAxis": {}, "series": [{ "type": "bar", "encode": { "x": 0, "y": 1 } }] }"""),
                    Help = "ECharts' options (echarts.apache.org): the theme's colors, text and tooltip are applied first, then these. The data is the dataset."
                },
                new("emptyText", "Empty state", Appearance, PropertyKind.Text) { Default = "No data", MaxLength = 200, Bindable = true },
                Hidden(false),
                Margin()
            ],
            ChartEvents, ChartMethods, []),

        new("statCard", "Stat card", "number", "Presentation", "A figure for an overview: a label, a value (a total of data, or fixed), a line under it and an icon.",
            ComponentPlacement.Content, "statCard", 3, 14, CardProperties(trend: false), CardEvents, CardMethods, []),

        new("trendCard", "Trend card", "trending-up", "Presentation",
            "A figure and its change from a second total, in percent, green when it's good, with recent values as a sparkline.",
            ComponentPlacement.Content, "trendCard", 3, 20, CardProperties(trend: true), CardEvents, CardMethods, []),

        new("imageGrid", "Image grid", "layout-grid", "Presentation",
            "Pictures in a grid: a list set here, or a model's rows; clicking one shows it larger, with next and previous.",
            ComponentPlacement.Content, "imageGrid", 6, 36,
            [
                new("itemsFrom", "Images", Content, PropertyKind.Choice)
                {
                    Default = "list", Options = [new("list", "A list"), new("data", "A model's rows")],
                    Help = "Pictures set here, or each row's image field (with the data's filter, order and rows per page)."
                },
                new("images", "Pictures", Content, PropertyKind.Images) { Default = new JsonArray(), ShowWhen = new("itemsFrom", ["list"]) },
                new("data", "Data", Content, PropertyKind.Data)
                {
                    Default = NoData(), ShowWhen = new("itemsFrom", ["data"]),
                    Help = "One of the page's data items; rows per page is how many pictures a page shows."
                },
                new("gallery", "Fields", Content, PropertyKind.Gallery)
                {
                    Default = new JsonObject { ["image"] = null, ["from"] = "url", ["caption"] = null, ["alt"] = null },
                    ShowWhen = new("itemsFrom", ["data"]),
                    Help = "The field holding each picture (a URL, a File Storage name or a page file's name), and its caption."
                },
                new("columns", "Columns", Appearance, PropertyKind.Number) { Default = 3, Min = 1, Max = 6, Help = "Fewer on a phone." },
                new("shape", "Shape", Appearance, PropertyKind.Choice)
                {
                    Default = "square",
                    Options = [new("square", "Square"), new("4:3", "4:3"), new("16:9", "16:9"), new("original", "As they are")]
                },
                new("gap", "Gap", Appearance, PropertyKind.Choice)
                {
                    Default = "medium", Options = [new("none", "None"), new("small", "Small"), new("medium", "Medium"), new("large", "Large")]
                },
                new("captions", "Captions", Appearance, PropertyKind.Choice)
                {
                    Default = "below", Options = [new("below", "Below"), new("overlay", "Over"), new("hidden", "Hidden")]
                },
                new("radius", "Corners", Appearance, PropertyKind.Choice)
                {
                    Default = "theme", Options = [new("none", "Square"), new("theme", "The theme's"), new("large", "Large")]
                },
                new("clickAction", "On click", Interaction, PropertyKind.Choice) { Default = "lightbox", Options = ClickActions },
                new("emptyText", "Empty state", Appearance, PropertyKind.Text) { Default = "No pictures", MaxLength = 200, Bindable = true },
                Hidden(false),
                Margin()
            ],
            [
                new("imageClick", "Image click", "A picture is clicked (On click: Event); it becomes selectedImage."),
                new("load", "Load", "Its pictures are loaded."),
                new("error", "Error", "Its rows couldn't be loaded.")
            ],
            [
                new("refresh", "Refresh", "Loads its rows again.", []),
                new("setPage", "Set page", "Shows a page of pictures.", [new("page", "Page", PropertyKind.Number, true)]),
                new("show", "Show", "Shows the grid.", []),
                new("hide", "Hide", "Hides the grid.", [])
            ],
            []),

        new("pdfViewer", "PDF viewer", "file-type-pdf", "Presentation", "A PDF's pages, with zoom and download: kept with the page, from File Storage, or a URL.",
            ComponentPlacement.Content, "pdfViewer", 6, 60,
            [
                new("src", "PDF", Content, PropertyKind.Pdf) { Default = NoSource(), Help = SourceHelp },
                new("label", "Label", Content, PropertyKind.Text) { Default = "", MaxLength = 200, Bindable = true, Help = "What it is, for screen readers; the file name by default." },
                new("startPage", "Start on page", Content, PropertyKind.Number) { Default = 1, Min = 1, Max = 100_000 },
                new("zoom", "Zoom", Appearance, PropertyKind.Choice)
                {
                    Default = "width",
                    Options =
                    [
                        new("width", "Fit width"), new("page", "Fit page"), new("50", "50%"), new("75", "75%"), new("100", "100%"),
                        new("125", "125%"), new("150", "150%"), new("200", "200%")
                    ]
                },
                new("toolbar", "Toolbar", Interaction, PropertyKind.Boolean) { Default = true, Help = "Pages, zoom, download and open in a new tab." },
                new("download", "Download", Interaction, PropertyKind.Boolean) { Default = true, Help = "Download and open in a new tab, in the toolbar.", ShowWhen = new("toolbar", ["true"]) },
                Hidden(false),
                Margin()
            ],
            [
                new("load", "Load", "The PDF is loaded."),
                new("error", "Error", "The PDF couldn't be loaded."),
                new("pageChange", "Page change", "Another page is shown.")
            ],
            [
                new("setPage", "Set page", "Shows a page.", [new("page", "Page", PropertyKind.Number, true)]),
                new("download", "Download", "Downloads the PDF.", []),
                new("show", "Show", "Shows the viewer.", []),
                new("hide", "Hide", "Hides the viewer.", [])
            ],
            []),

        new("image", "Image", "photo", "Presentation", "A picture: kept with the page, from File Storage, or from a URL.",
            ComponentPlacement.Content, "image", 4, 24,
            [
                .. PictureProperties("Image"),
                new("fit", "Fit", Appearance, PropertyKind.Choice)
                {
                    Default = "cover",
                    Options = [new("cover", "Cover", "Fills its place, cropping the edges"), new("contain", "Contain", "Shows all of it"), new("fill", "Stretch")]
                },
                new("position", "Position", Appearance, PropertyKind.Choice)
                {
                    Default = "center",
                    Options = [new("center", "Center"), new("top", "Top"), new("bottom", "Bottom"), new("left", "Left"), new("right", "Right")],
                    ShowWhen = new("fit", ["cover", "contain"])
                },
                new("radius", "Corners", Appearance, PropertyKind.Choice)
                {
                    Default = "theme", Options = [new("none", "Square"), new("theme", "The theme's"), new("large", "Large")]
                },
                new("caption", "Caption", Appearance, PropertyKind.Text) { Default = "", MaxLength = 300, Bindable = true },
                Hidden(false),
                Margin()
            ],
            PictureEvents, ShowHide("image"), []),

        new("circularImage", "Circular image", "user-circle", "Presentation", "A picture in a circle, such as a person's photo, with initials when there's none.",
            ComponentPlacement.Content, "circularImage", 2, 12,
            [
                .. PictureProperties("Image"),
                new("size", "Size", Appearance, PropertyKind.Choice)
                {
                    Default = "fill",
                    Options = [new("fill", "Fit its place"), new("32", "Small", "32px"), new("48", "Medium", "48px"), new("64", "Large", "64px"), new("96", "Extra large", "96px")]
                },
                new("initials", "Initials", Appearance, PropertyKind.Text) { Default = "", MaxLength = 3, Bindable = true, Help = "Shown when there's no image, or it can't be loaded." },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "primary", Options = Colors, Help = "Behind the initials." },
                new("border", "Border", Appearance, PropertyKind.Boolean) { Default = false },
                Hidden(false),
                Margin()
            ],
            PictureEvents, ShowHide("image"), []),

        new("icon", "Icon", "icons", "Presentation", "Any Tabler icon, in the theme's colors.", ComponentPlacement.Content, "icon", 1, 5,
            [
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "star", Help = "Search every Tabler icon." },
                new("label", "Label", Content, PropertyKind.Text)
                {
                    Default = "", MaxLength = 200, Bindable = true, Help = "What it means, for screen readers and as a tooltip. Empty: it's decorative."
                },
                new("size", "Size", Appearance, PropertyKind.Number) { Default = 24, Min = 12, Max = 128, Unit = "px" },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "default", Options = Colors },
                new("align", "Alignment", Appearance, PropertyKind.Choice)
                {
                    Default = "center",
                    Options = [new("start", "Start", null, "align-left"), new("center", "Center", null, "align-center"), new("end", "End", null, "align-right")]
                },
                Hidden(false),
                Margin()
            ],
            [new("click", "Click", "It's clicked.")], ShowHide("icon"), []),

        new("html", "HTML", "code", "Presentation",
            "HTML and CSS of your own, cleaned of scripts, with values from the page. Its styles stay inside it.", ComponentPlacement.Content, "html", 6, 12,
            [
                new("html", "HTML", Content, PropertyKind.Html)
                {
                    Default = "<div class=\"card card-body\">\n  <h3>Hello</h3>\n  <p>Values go in with {{ }}.</p>\n  <button class=\"btn btn-primary\" data-action=\"hello\">Say hello</button>\n</div>",
                    MaxLength = PageRules.MaxHtml, Bindable = true,
                    Help = "No scripts, on… attributes, forms, iframes, objects or embeds; links and images are https or the app's own. A button with data-action=\"name\" reports click with that name."
                },
                new("css", "CSS", Content, PropertyKind.Css)
                {
                    Default = "", MaxLength = PageRules.MaxHtml,
                    Help = "Only for this component: it's drawn in its own shadow root. The theme's colors are its CSS variables (var(--tblr-primary))."
                },
                new("scroll", "Scroll", Appearance, PropertyKind.Boolean) { Default = true, Help = "When it's taller than its place: scrolls, or is cut off." },
                Hidden(false),
                Margin()
            ],
            [new("click", "Click", "Something in it is clicked; a handler can name the data-action it listens to.", HtmlActionSource)],
            ShowHide("HTML"),
            []),

        new("iframe", "Iframe", "world-www", "Presentation",
            "Another web page in a frame: an https address, or a path in the app. Many sites refuse to be framed.", ComponentPlacement.Content, "iframe", 6, 30,
            [
                new("url", "Address", Content, PropertyKind.Text)
                {
                    Default = "https://example.com", MaxLength = 2000, Bindable = true,
                    Help = "https://…, or a path in the app (/…). Sites that refuse to be framed show the browser's error instead."
                },
                new("title", "Title", Content, PropertyKind.Text) { Default = "Embedded page", MaxLength = 200, Bindable = true, Help = "What screen readers call it." },
                new("allowForms", "Forms", Interaction, PropertyKind.Boolean) { Default = false, Help = "Its forms can be sent." },
                new("allowPopups", "Popups", Interaction, PropertyKind.Boolean) { Default = false, Help = "It can open windows and new tabs." },
                new("allowDownloads", "Downloads", Interaction, PropertyKind.Boolean) { Default = false },
                new("allowSameOrigin", "Same origin", Interaction, PropertyKind.Boolean)
                {
                    Default = false,
                    Help = "It keeps its own site's cookies and storage. With a page of the app's own address, its scripts could leave the sandbox."
                },
                new("fullscreen", "Full screen", Interaction, PropertyKind.Boolean) { Default = false },
                new("camera", "Camera", Interaction, PropertyKind.Boolean) { Default = false },
                new("microphone", "Microphone", Interaction, PropertyKind.Boolean) { Default = false },
                new("clipboard", "Clipboard", Interaction, PropertyKind.Boolean) { Default = false, Help = "It can copy to the clipboard." },
                new("referrer", "Referrer", Interaction, PropertyKind.Choice)
                {
                    Default = "no-referrer",
                    Options = [new("no-referrer", "None"), new("origin", "The app's site"), new("strict-origin-when-cross-origin", "The browser's default")],
                    Help = "What it's told of the page it's on."
                },
                new("border", "Border", Appearance, PropertyKind.Boolean) { Default = true },
                Hidden(false),
                Margin()
            ],
            [new("load", "Load", "Its page has loaded.")],
            [
                new("reload", "Reload", "Loads its page again.", []),
                new("setUrl", "Set address", "Opens another address in it.", [new("url", "Address", PropertyKind.Text, true)]),
                .. ShowHide("iframe")
            ],
            []),

        new("divider", "Divider", "separator", "Presentation", "A line between parts of a page, with an optional label.", ComponentPlacement.Content, "divider", 12, 4,
            [
                new("label", "Label", Content, PropertyKind.Text) { Default = "", MaxLength = 100, Bindable = true },
                new("labelPosition", "Label position", Appearance, PropertyKind.Choice)
                {
                    Default = "center",
                    Options = [new("start", "Start", null, "align-left"), new("center", "Center", null, "align-center"), new("end", "End", null, "align-right")]
                },
                new("orientation", "Orientation", Appearance, PropertyKind.Choice)
                {
                    Default = "horizontal", Options = [new("horizontal", "Across"), new("vertical", "Upright")]
                },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "default", Options = Colors, Help = "Default: the border color." },
                new("lineStyle", "Style", Appearance, PropertyKind.Choice)
                {
                    Default = "solid", Options = [new("solid", "Solid"), new("dashed", "Dashed"), new("dotted", "Dotted")]
                },
                new("thickness", "Thickness", Appearance, PropertyKind.Number) { Default = 1, Min = 1, Max = 12, Unit = "px" },
                Hidden(false),
                Margin()
            ],
            [], ShowHide("divider"), []),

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
            []),

        new("buttonGroup", "Button group", "columns-3", "Buttons", "Buttons joined in a row or a column. Its click handlers name the button.", ComponentPlacement.Content,
            "buttonGroup", 4, 5,
            [
                new("buttons", "Buttons", Content, PropertyKind.ButtonItems)
                {
                    Default = new JsonArray(
                        new JsonObject { ["id"] = "one", ["label"] = "One" }, new JsonObject { ["id"] = "two", ["label"] = "Two" },
                        new JsonObject { ["id"] = "three", ["label"] = "Three" }),
                    Help = "Each a label and/or an icon, with a tooltip. Click handlers name the button by its id."
                },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true, Help = "All of its buttons." },
                new("variant", "Style", Appearance, PropertyKind.Choice) { Default = "outline", Options = Variants },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "primary", Options = ButtonColors },
                new("size", "Size", Appearance, PropertyKind.Choice) { Default = "md", Options = ButtonSizes },
                new("direction", "Direction", Appearance, PropertyKind.Choice) { Default = "across", Options = [new("across", "Across"), new("down", "Down")] },
                new("fullWidth", "Full width", Appearance, PropertyKind.Boolean) { Default = false, Help = "The buttons share its place's width." },
                Hidden(false)
            ],
            [new("click", "Click", "One of its buttons is clicked. The handler names the button.", "buttons")],
            ShowHide("button group"), []),

        new("splitButton", "Split button", "square-chevron-down", "Buttons", "A main action, with a menu of others beside it.", ComponentPlacement.Content,
            "splitButton", 3, 5,
            [
                new("label", "Label", Content, PropertyKind.Text) { Default = "Save", MaxLength = 100, Bindable = true },
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "" },
                new("items", "Menu", Content, PropertyKind.MenuItems)
                {
                    Default = new JsonArray(new JsonObject { ["id"] = "saveDraft", ["label"] = "Save as draft" }, new JsonObject { ["id"] = "saveClose", ["label"] = "Save and close" }),
                    Help = "The other actions: each a label and an icon, off or in the danger color; lines between them. Item click handlers name the item by its id."
                },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                new("variant", "Style", Appearance, PropertyKind.Choice) { Default = "solid", Options = Variants },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "primary", Options = ButtonColors },
                new("fullWidth", "Full width", Appearance, PropertyKind.Boolean) { Default = true, Help = "Fill its place on the grid." },
                Hidden(false)
            ],
            [new("click", "Click", "The main button is clicked."), new("itemClick", "Item click", "An item of its menu is chosen. The handler names the item.", "items")],
            [
                new("click", "Click", "Clicks the main button, running its click handlers.", []),
                new("show", "Show", "Shows the split button.", []),
                new("hide", "Hide", "Hides the split button.", [])
            ],
            []),

        new("link", "Link", "link", "Buttons", "Text that goes somewhere: a page of the app, a URL, or nowhere (running its click handlers).", ComponentPlacement.Content,
            "link", 3, 4,
            [
                new("text", "Text", Content, PropertyKind.Text) { Default = "Link", MaxLength = 200, Bindable = true },
                new("target", "Goes to", Content, PropertyKind.Link)
                {
                    Default = new JsonObject { ["to"] = "none" },
                    Help = "A page of the app (with values for its address), a URL (https, or a path on the app), or nowhere. Its click handlers run first."
                },
                new("icon", "Icon", Content, PropertyKind.Icon) { Default = "" },
                new("iconPosition", "Icon side", Content, PropertyKind.Choice) { Default = "start", Options = [new("start", "Before"), new("end", "After")] },
                new("disabled", "Disabled", Interaction, PropertyKind.Boolean) { Default = false, Bindable = true },
                new("look", "Shown as", Appearance, PropertyKind.Choice) { Default = "text", Options = [new("text", "Text"), new("button", "Button")] },
                new("underline", "Underline", Appearance, PropertyKind.Choice)
                {
                    Default = "hover", Options = [new("hover", "On hover"), new("always", "Always")], ShowWhen = new("look", ["text"])
                },
                new("color", "Color", Appearance, PropertyKind.Color) { Default = "primary", Options = ButtonColors },
                new("variant", "Style", Appearance, PropertyKind.Choice) { Default = "outline", Options = Variants, ShowWhen = new("look", ["button"]) },
                new("align", "Align", Appearance, PropertyKind.Choice)
                {
                    Default = "start",
                    Options = [new("start", "Start", null, "align-left"), new("center", "Center", null, "align-center"), new("end", "End", null, "align-right")]
                },
                Hidden(false)
            ],
            [new("click", "Click", "The link is clicked, before it goes where it goes.")],
            [
                new("click", "Click", "Clicks the link: its click handlers run, then it goes where it goes.", []),
                new("show", "Show", "Shows the link.", []),
                new("hide", "Hide", "Hides the link.", [])
            ],
            [])
    ]);

    /// <summary>The ready-made versions: Email and URL inputs, with their icons and built-in patterns.</summary>
    public static readonly IReadOnlyList<ComponentPreset> Presets =
    [
        new("emailInput", "textInput", "Email", "mail", "Text Inputs", "A text input for an email address, checked against the email pattern.", "emailInput",
            new Dictionary<string, JsonNode?>
            {
                ["label"] = "Email",
                ["icon"] = "mail",
                ["placeholder"] = "name@example.com",
                ["rules"] = new JsonArray(new JsonObject { ["id"] = "email", ["rule"] = "pattern", ["pattern"] = "email" })
            }),
        new("currencyInput", "numberInput", "Currency", "currency-dollar", "Number Inputs", "A number input for an amount of money: a $ sign, thousands separators and cents.", "amountInput",
            new Dictionary<string, JsonNode?>
            {
                ["label"] = "Amount",
                ["format"] = "currency",
                ["icon"] = "currency-dollar",
                ["decimals"] = 2,
                ["placeholder"] = "$0.00"
            }),
        new("percentInput", "numberInput", "Percent", "percentage", "Number Inputs", "A number input for a percentage from 0 to 100, with a % sign.", "percentInput",
            new Dictionary<string, JsonNode?>
            {
                ["label"] = "Percent",
                ["format"] = "percent",
                ["icon"] = "percentage",
                ["decimals"] = 1,
                ["min"] = 0,
                ["max"] = 100,
                ["placeholder"] = "0%"
            }),
        new("phoneInput", "textInput", "Phone number", "phone", "Number Inputs", "A text input for a phone number, masked as (000) 000-0000.", "phoneInput",
            new Dictionary<string, JsonNode?>
            {
                ["label"] = "Phone",
                ["icon"] = "phone",
                ["mask"] = "(000) 000-0000",
                ["placeholder"] = "(555) 123-4567"
            }),
        new("rangeSlider", "slider", "Range slider", "arrows-horizontal", "Number Inputs", "A slider with two handles, for a range from one number to another.", "rangeSlider",
            new Dictionary<string, JsonNode?> { ["label"] = "Range", ["range"] = true }),
        new("urlInput", "textInput", "URL", "link", "Text Inputs", "A text input for a web address, checked against the URL pattern.", "urlInput",
            new Dictionary<string, JsonNode?>
            {
                ["label"] = "Website",
                ["icon"] = "link",
                ["placeholder"] = "https://example.com",
                ["rules"] = new JsonArray(new JsonObject { ["id"] = "url", ["rule"] = "pattern", ["pattern"] = "url" })
            })
    ];

    private static readonly Dictionary<string, ComponentType> ByType = Types.ToDictionary(t => t.Type, StringComparer.Ordinal);

    /// <summary>
    /// How a component's slot lays out its children: the slot's layout, or its layout property's
    /// value; <see langword="null"/> when the component has no such slot (for a list's slots, an id
    /// that isn't in the list).
    /// </summary>
    public static SlotLayout? SlotLayoutOf(ComponentType type, IReadOnlyDictionary<string, JsonNode?> props, string slot)
    {
        foreach (var definition in type.Slots)
        {
            if (definition.ListProperty is { } list)
            {
                var items = props.GetValueOrDefault(list) ?? type.Property(list)?.Default;
                // An item is named by its id (a step) or its value (a tab).
                if (items is not JsonArray array || !array.Any(i => (i?["id"] ?? i?["value"]) is JsonValue id && id.TryGetValue<string>(out var text) && text == slot))
                    continue;
            }
            else if (definition.Name != slot)
            {
                continue;
            }
            if (definition.LayoutProperty is not { } key)
                return definition.Layout;
            var value = props.GetValueOrDefault(key) ?? type.Property(key)?.Default;
            return value is JsonValue v && v.TryGetValue<string>(out var layout) && layout == "stack" ? SlotLayout.Stack : SlotLayout.Grid;
        }
        return null;
    }

    /// <summary>A type by name; <see langword="null"/> when there's none.</summary>
    public static ComponentType? Find(string? type) => type is not null && ByType.TryGetValue(type, out var found) ? found : null;

    /// <summary>
    /// What a data item reports and what handlers can tell it to do: it's loaded (every component
    /// reading it has its rows, and its total when it's asked for) or couldn't be, and it refreshes
    /// (every component reading it loads again). It isn't placed, so it has no group or properties.
    /// </summary>
    public static readonly ComponentType DataItemType = new("dataItem", "Data item", "database", "", "Data a page's components read.", ComponentPlacement.Page,
        "data", 0, 0, [],
        [
            new("load", "Load", "Every component reading it has its rows (a Record item: its record)."),
            new("error", "Error", "A component reading it couldn't load its rows (a Record item: its record)."),
            new("notFound", "Not found", "A Record item: there's no record with that id (or no id, or no parent record).")
        ],
        [
            new("refresh", "Refresh", "Every component reading it loads again.", []),
            new("setRecord", "Set record",
                "A Record item (not a child): reads the record with this id (by its Found by field) instead of its Record id's, until its Record id's value changes "
                + "or another is set. An empty id reads none. Its children, and every component reading it, follow.",
                [new("id", "Id", PropertyKind.Text, true)])
        ],
        []);

    /// <summary>The catalog as the Studio gets it.</summary>
    public static ComponentCatalogDto Dto { get; } = new(Columns, RowHeight, Groups, Sections, ActionTypes, Types, Presets, DataItemType, VariableTypes, ParamTypes,
        new FooterCatalog([.. FooterRules.Types.Order(StringComparer.Ordinal)], [.. FooterRules.Props.Order(StringComparer.Ordinal)]));
}
