using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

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

    /// <summary>The page's data items: the data its components choose from, by name.</summary>
    public List<DataItem> Data { get; set; } = [];

    /// <summary>Values kept while the page is open, set by event handlers (and read by expressions).</summary>
    public List<PageVariable> Variables { get; set; } = [];

    /// <summary>The values its address can carry (<c>?ticket=42</c>), read as <c>page.params.ticket</c> and set by Go to.</summary>
    public List<PageParam> Params { get; set; } = [];
}

/// <summary>A page variable: a value kept while the page is open, set by event handlers.</summary>
public sealed class PageVariable
{
    /// <summary>Stays the same when it's renamed; unique on the page.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Its name, unique with the components' and data items' names.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>One of <see cref="ComponentCatalog.VariableTypes"/>.</summary>
    public string Type { get; set; } = "text";

    /// <summary>Its value when the page opens.</summary>
    public JsonNode? Default { get; set; }

    /// <summary>In a module: an input, set by the page on each Module component (its default when it isn't).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Input { get; set; }

    /// <summary>An input the page must set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Required { get; set; }
}

/// <summary>A value a page's address can carry (<c>?ticket=42</c>).</summary>
public sealed class PageParam
{
    /// <summary>Its name in the address; unique on the page, ignoring case.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>One of <see cref="ComponentCatalog.ParamTypes"/>.</summary>
    public string Type { get; set; } = "text";

    /// <summary>Its value when the address doesn't carry it.</summary>
    public string? Default { get; set; }
}

/// <summary>
/// A data item: named data on a page, which its components choose (a table's <c>data</c> names it).
/// A model of the Project Database or of an External Data Source, with its filters and default
/// sort, or a shared saved query (whose filter and sort are its own). Each component reads its own
/// page, sort or totals from it, through the Gears server, which reads the item from the saved page.
/// </summary>
public sealed class DataItem
{
    /// <summary>Stays the same when it's renamed; unique on the page, with the components' ids.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The name components and (later) expressions know it by (<c>openTickets</c>); unique on the page, with the components' names.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The External Data Source; <see langword="null"/> for the Project Database.</summary>
    public string? Source { get; set; }

    /// <summary>The model, when it reads one.</summary>
    public string? Model { get; set; }

    /// <summary>The saved query's id, when it reads one instead.</summary>
    public string? Query { get; set; }

    /// <summary>With a model: conditions that must all hold; each fixed, or another component's value (skipped while it's empty).</summary>
    public List<DataFilter> Filters { get; set; } = [];

    /// <summary>With a model: the order its components start in.</summary>
    public DataSort? Sort { get; set; }

    /// <summary>What happens on its events (<see cref="ComponentCatalog.DataItemType"/>: <c>load</c>, <c>error</c>).</summary>
    public List<ComponentEventHandler> Events { get; set; } = [];

    /// <summary>
    /// A transformer: JavaScript, run in the page's sandbox, that reshapes the rows its components get
    /// (it's given <c>rows</c> and returns rows). <see langword="null"/> for none.
    /// </summary>
    public string? Transform { get; set; }

    /// <summary>
    /// It loads one record of its model (Page-Records-Plan step 2), the one whose
    /// <see cref="RecordField"/> is <see cref="RecordId"/>'s value, rather than rows for components:
    /// read as <c>{{ name.record.Field }}</c>, and <c>found</c>.
    /// </summary>
    public bool One { get; set; }

    /// <summary>For <see cref="One"/>: which record, an expression such as <c>{{ page.params.id }}</c>; none (or empty) loads none.</summary>
    public string? RecordId { get; set; }

    /// <summary>For <see cref="One"/>: the field the record is found by; none for <c>Id</c>.</summary>
    public string? RecordField { get; set; }

    /// <summary>For a page's own one-record item: the page's record, read anywhere on the page (its modules and footer too) as <c>{{ page.record.Field }}</c>. One per page.</summary>
    public bool PageRecord { get; set; }

    /// <summary>
    /// With a model: the relations (by name, <c>Client</c>) whose records each row carries next to
    /// its key, as <c>row.Client</c> (Related-Records-Plan). <see langword="null"/> for none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Include { get; set; }

    /// <summary>The field <see cref="One"/> finds its record by.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string KeyField => string.IsNullOrWhiteSpace(RecordField) ? "Id" : RecordField.Trim();

    /// <summary>Whether it names a model or a query.</summary>
    [JsonIgnore]
    public bool IsBound => !string.IsNullOrEmpty(Model) || !string.IsNullOrEmpty(Query);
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

    /// <summary>A container's or panel's data items, which only the components inside it can read.</summary>
    public List<DataItem> Data { get; set; } = [];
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

    /// <summary>Turned off: kept, but it doesn't run.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; set; }

    /// <summary>Only when: it runs only when this expression is true (until expressions, one value read: <c>{{ name.value }}</c> or <c>{{ !name.value }}</c>).</summary>
    public string? When { get; set; }

    /// <summary>For an event's handler: how many milliseconds of quiet it waits for, running once for the last of the events in that time.</summary>
    public int? Debounce { get; set; }

    /// <summary>The handlers to run after its action does what it does (Confirm's OK). They have no event of their own.</summary>
    public List<ComponentEventHandler> OnSuccess { get; set; } = [];

    /// <summary>The handlers to run when its action fails (Confirm's Cancel): one of <see cref="ActionDefinition.CanFail"/>.</summary>
    public List<ComponentEventHandler> OnFailure { get; set; } = [];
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

/// <summary>A button of a button group.</summary>
public sealed class GroupButton
{
    /// <summary>Unique in the group; click handlers name the button by it.</summary>
    public string Id { get; set; } = string.Empty;

    public string? Label { get; set; }

    public string? Icon { get; set; }

    /// <summary>Shown on hover; the name screen readers read for an icon alone.</summary>
    public string? Tooltip { get; set; }

    public bool Disabled { get; set; }
}

/// <summary>An item of a menu (a split button's): an action, or a line between them.</summary>
public sealed class MenuItem
{
    /// <summary>Unique in the menu; item click handlers name the item by it.</summary>
    public string Id { get; set; } = string.Empty;

    public string? Label { get; set; }

    public string? Icon { get; set; }

    public bool Disabled { get; set; }

    /// <summary>In the danger color, for an action that deletes or can't be undone.</summary>
    public bool Danger { get; set; }

    /// <summary>A line between items, with no label.</summary>
    public bool Divider { get; set; }
}

/// <summary>Where a link goes: <c>page</c> (with values for its address), <c>url</c>, or <c>none</c>.</summary>
public sealed class LinkTarget
{
    public string To { get; set; } = "none";

    public string? Page { get; set; }

    public Dictionary<string, JsonNode?>? Values { get; set; }

    /// <summary>https, or a path on the app; it can hold expressions.</summary>
    public string? Url { get; set; }

    public bool NewTab { get; set; }
}

/// <summary>An option of a select.</summary>
public sealed class SelectOption
{
    /// <summary>What the select holds when it's chosen; unique among its options.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>What's shown.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>A Tabler icon beside the label (a segment control's).</summary>
    public string? Icon { get; set; }

    /// <summary>In a checkbox tree: the value of the option it sits under; none at the top.</summary>
    public string? Parent { get; set; }
}

/// <summary>A rule an input's value must meet.</summary>
public sealed class ValidationRule
{
    /// <summary>Unique among the input's rules.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary><c>required</c>, <c>minLength</c>, <c>maxLength</c> or <c>pattern</c>.</summary>
    public string Rule { get; set; } = string.Empty;

    /// <summary>For <c>minLength</c> and <c>maxLength</c>: the number of characters.</summary>
    public int? Length { get; set; }

    /// <summary>For <c>pattern</c>: a built-in pattern (<c>email</c>, <c>url</c>), or <c>custom</c> for <see cref="Regex"/>.</summary>
    public string? Pattern { get; set; }

    /// <summary>For a custom pattern: the regular expression the whole value must match (JavaScript syntax).</summary>
    public string? Regex { get; set; }

    /// <summary>What's shown when it isn't met; empty for the rule's own message.</summary>
    public string? Message { get; set; }
}

/// <summary>
/// A column of a Columns component; its components are in the component's slot named by its id,
/// one under another. Its width on a desktop (<c>span</c>), a tablet (<c>tablet</c>, the desktop's
/// unless set) and a phone (<c>phone</c>, the full 12 unless set): twelfths (1 to 12),
/// <c>"auto"</c> (as wide as its content) or <c>"fill"</c> (the rest of the row).
/// </summary>
public sealed class PageColumn
{
    /// <summary>Unique among the component's columns; names its slot.</summary>
    public string Id { get; set; } = string.Empty;

    public JsonNode? Span { get; set; }

    public JsonNode? Tablet { get; set; }

    public JsonNode? Phone { get; set; }
}

/// <summary>A step of a stepped container; its components are in the container's slot named by its id.</summary>
public sealed class ContainerStep
{
    /// <summary>Unique among the container's steps; names its slot, and <c>setStep</c> takes it.</summary>
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;
}
