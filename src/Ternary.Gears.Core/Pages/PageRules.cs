using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Ternary.Gears.Pages;

/// <summary>A problem with a page.</summary>
/// <param name="Page">The page's name.</param>
/// <param name="Path">Where in it, such as <c>sidePanel1.width</c>; empty for the whole page.</param>
/// <param name="Message">What's wrong, for people.</param>
public sealed record PageIssue(string Page, string Path, string Message);

/// <summary>Reads, writes and checks Page Builder pages against <see cref="ComponentCatalog"/>.</summary>
public static partial class PageRules
{
    /// <summary>
    /// The file format's version. 2: a component that holds others has a Height (Fit content or
    /// Fixed) instead of "Expand content to fit" (<see cref="Upgrade"/>). 3: the page, its split
    /// panels and a module are stacks (components one under another, Columns side by side) rather
    /// than grids (<see cref="Restack"/>). 4: data items are the page's only, each a Model, Record or
    /// Query item (page-data-plan.md); components filter, sort and transform them. Older pages' data
    /// items aren't brought over: they need setting up again.
    /// </summary>
    public const int Version = 4;

    /// <summary>The most columns a Columns component has.</summary>
    public const int MaxColumnSpans = 12;

    /// <summary>Brings a page saved in an older format to this one, in place.</summary>
    public static void Upgrade(PageDocument page)
    {
        if (page.Version >= Version)
            return;
        Upgrade(page.Version, [.. page.Components, .. page.Frames]);
        if (page.Version < 3)
        {
            var names = new HashSet<string>(All(page).Select(c => c.Component.Name), StringComparer.OrdinalIgnoreCase);
            page.Components = Restack(page.Components, names);
            foreach (var split in page.Frames.Where(f => f.Type == "splitPanel" && f.Slots.ContainsKey("body")))
                split.Slots["body"] = Restack(split.Slots["body"], names);
        }
        page.Version = Version;
    }

    /// <summary>
    /// Format 3: a grid's components as a stack. Going down the grid, components whose rows overlap
    /// are a band: one alone stays as it is (its width kept); several go into a Columns component,
    /// those that share columns in the same column, one under another, with an empty column for a
    /// gap between. The order is the grid's, top to bottom, left to right; empty rows between bands
    /// are gone. <paramref name="names"/> are the names taken, which the new Columns join.
    /// </summary>
    public static List<PageComponent> Restack(List<PageComponent> grid, HashSet<string> names)
    {
        var placed = grid.Where(c => c.Layout is not null).OrderBy(c => c.Layout!.Y).ThenBy(c => c.Layout!.X).ToList();
        List<PageComponent> stack = [];
        for (var i = 0; i < placed.Count;)
        {
            var top = placed[i].Layout!.Y;
            var bottom = top + placed[i].Layout!.H;
            var band = new List<PageComponent> { placed[i++] };
            while (i < placed.Count && placed[i].Layout!.Y < bottom)
            {
                bottom = Math.Max(bottom, placed[i].Layout!.Y + placed[i].Layout!.H);
                band.Add(placed[i++]);
            }

            // Columns: the components whose columns overlap, left to right.
            List<(int From, int To, List<PageComponent> Items)> columns = [];
            foreach (var component in band.OrderBy(c => c.Layout!.X))
            {
                var at = component.Layout!;
                var index = columns.FindIndex(c => at.X < c.To && c.From < at.X + at.W);
                if (index < 0)
                    columns.Add((at.X, at.X + at.W, [component]));
                else
                {
                    var (from, to, items) = columns[index];
                    items.Add(component);
                    columns[index] = (Math.Min(from, at.X), Math.Max(to, at.X + at.W), items);
                }
            }
            for (var c = 1; c < columns.Count;)
                if (columns[c].From < columns[c - 1].To)
                {
                    columns[c - 1] = (columns[c - 1].From, Math.Max(columns[c - 1].To, columns[c].To), [.. columns[c - 1].Items, .. columns[c].Items]);
                    columns.RemoveAt(c);
                }
                else
                    c++;

            if (columns.Count == 1)
            {
                // One column (one component, or several one under another): as they are, at their widths.
                foreach (var component in columns[0].Items.OrderBy(c => c.Layout!.Y))
                {
                    component.Layout = new GridLayout { W = component.Layout!.W, H = component.Layout.H };
                    stack.Add(component);
                }
                continue;
            }

            var name = Enumerable.Range(1, int.MaxValue).Select(n => $"columns{n}").First(n => !names.Contains(n));
            names.Add(name);
            var section = new PageComponent { Id = name, Type = ComponentCatalog.ColumnsType, Name = name, Layout = new GridLayout { W = ComponentCatalog.Columns, H = bottom - top } };
            var spans = new JsonArray();
            var at12 = 0;
            var number = 0;
            foreach (var (from, to, items) in columns)
            {
                // An empty column keeps a gap between them.
                if (from > at12)
                    spans.Add(new JsonObject { ["id"] = $"column{++number}", ["span"] = from - at12 });
                var id = $"column{++number}";
                spans.Add(new JsonObject { ["id"] = id, ["span"] = to - from });
                section.Slots[id] = [.. items.OrderBy(c => c.Layout!.Y).Select(c =>
                {
                    c.Layout = new GridLayout { W = Math.Clamp((int)Math.Round(c.Layout!.W * 12.0 / (to - from)), 1, ComponentCatalog.Columns), H = c.Layout.H };
                    return c;
                })];
                at12 = to;
            }
            section.Props["columns"] = spans;
            stack.Add(section);
        }
        // One without a place on the grid (it had to have one) goes at the end.
        stack.AddRange(grid.Where(c => c.Layout is null));
        return stack;
    }

    /// <summary>
    /// Brings components saved in an older page format to this one, in place. Format 2: a
    /// component's "Expand content to fit" (expandToFit) is gone; off becomes Height Fixed, and on
    /// is Fit content, now the default. Panels keep theirs.
    /// </summary>
    public static void Upgrade(int version, IEnumerable<PageComponent> components)
    {
        if (version >= 2)
            return;
        foreach (var component in components)
        {
            if (ComponentCatalog.Find(component.Type) is { Placement: ComponentPlacement.Content }
                && component.Props.Remove("expandToFit", out var expand)
                && expand is JsonValue value && value.TryGetValue<bool>(out var on) && !on)
                component.Props.TryAdd("height", "fixed");
            foreach (var slot in component.Slots.Values)
                Upgrade(version, slot);
        }
    }

    /// <summary>The folder pages are stored in, relative to the repository.</summary>
    public const string Folder = ".gears/pages";

    /// <summary>The most components a page holds, frames included.</summary>
    public const int MaxComponents = 1000;

    /// <summary>The most data items a page has.</summary>
    public const int MaxDataItems = 50;

    /// <summary>The most filters a component has on its data.</summary>
    public const int MaxFilters = 10;

    /// <summary>How deep containers nest.</summary>
    public const int MaxDepth = 8;

    /// <summary>The most buttons in a panel's footer.</summary>
    public const int MaxFooterButtons = 6;

    /// <summary>The most rows a component spans.</summary>
    public const int MaxRows = 2000;

    /// <summary>Names kept for expressions (phase 2), so no component can take them.</summary>
    public static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "page", "app", "user", "query", "queries", "utils", "self", "event", "this", "true", "false", "null", "item", "index" };

    /// <summary>How page files are written: camelCase, indented, without empty values or empty lists.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipEmptyCollections } }
    };

    /// <summary>The file a page is stored in, relative to the repository.</summary>
    public static string PathOf(string name) => $"{Folder}/{name}.json";

    /// <summary>Whether <paramref name="name"/> can name a page: a letter or digit, then letters, digits, spaces, '-' and '_', at most 80.</summary>
    public static bool IsValidPageName(string name) => PageName().IsMatch(name);

    /// <summary>Whether <paramref name="name"/> can name a component: a letter or <c>_</c>, then letters, digits or <c>_</c>, at most 64.</summary>
    public static bool IsValidComponentName(string name) => ComponentName().IsMatch(name) && !ReservedNames.Contains(name);

    /// <summary>Reads a page file.</summary>
    /// <exception cref="GearsException">It isn't a page.</exception>
    public static PageDocument Parse(string json, string file)
    {
        try
        {
            var page = JsonSerializer.Deserialize<PageDocument>(json, Json) ?? throw new JsonException("Empty.");
            if (page.Version > Version)
                throw new GearsException(GearsError.Validation, $"{file} is from a newer Gears (page format {page.Version}).");
            Upgrade(page);
            return page;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new GearsException(GearsError.Validation, $"{file} isn't a page: {e.Message}", e);
        }
    }

    /// <summary>
    /// A page's Module components against the modules there are: each names one, sets only its
    /// inputs, and sets those it requires.
    /// </summary>
    public static List<PageIssue> CheckModules(PageDocument page, IReadOnlyCollection<ModuleDocument> modules)
    {
        List<PageIssue> issues = [];
        foreach (var (component, _) in All(page).Where(c => c.Component.Type == ComponentCatalog.Module))
        {
            var name = Text(component.Props, "module");
            if (string.IsNullOrEmpty(name))
            {
                issues.Add(new(page.Name, $"{component.Name}.module", "Choose the module it shows."));
                continue;
            }
            if (modules.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } module)
            {
                issues.Add(new(page.Name, $"{component.Name}.module", $"There's no module named {name}."));
                continue;
            }
            var given = component.Props.GetValueOrDefault("inputs") as JsonObject ?? [];
            foreach (var unknown in given.Select(g => g.Key).Where(k => module.Inputs.All(i => i.Name != k)))
                issues.Add(new(page.Name, $"{component.Name}.inputs", $"{module.Name} has no input {unknown}."));
            foreach (var input in module.Inputs.Where(i => i.Required && (given[i.Name] is null || AsString(given[i.Name]) is "")))
                issues.Add(new(page.Name, $"{component.Name}.inputs", $"{module.Name} needs its input {input.Name}."));
            // Its data inputs: each given one of the page's items, of the input's kind and model (and data source).
            var mapped = component.Props.GetValueOrDefault("dataInputs") as JsonObject ?? [];
            foreach (var (inputName, value) in mapped)
            {
                var path = $"{component.Name}.dataInputs";
                if (module.DataInputs.FirstOrDefault(i => i.Name == inputName) is not { } input)
                {
                    issues.Add(new(page.Name, path, $"{module.Name} has no data input {inputName}."));
                    continue;
                }
                if (AsString(value) is not { Length: > 0 } itemName)
                    continue;
                if (page.Data.FirstOrDefault(i => i.Name == itemName) is not { } item)
                    issues.Add(new(page.Name, path, $"Its data input {inputName} reads {itemName}, but the page has no data item {itemName}."));
                else if (item.Kind != input.Kind || item.Model != input.Model || (item.Source ?? "") != (input.Source ?? ""))
                    issues.Add(new(page.Name, path, $"Its data input {inputName} is {InputLabel(input)}: {itemName} is {InputLabel(item)}."));
            }
        }
        return issues;
    }

    /// <summary>Whether a page (or a module as one) has a script: a Run script handler, or a component's transformer.</summary>
    public static bool HasScripts(PageDocument page)
        => Flatten(page.Events).Concat(All(page).SelectMany(c => Flatten(c.Component.Events))).Concat(page.Data.SelectMany(i => Flatten(i.Events)))
            .Any(h => h.Action == ComponentCatalog.RunScript)
           || Bindings(page).Any(b => !string.IsNullOrWhiteSpace(b.Binding.Transform));

    /// <summary>Every component's data bindings: the component, its data property, and the binding.</summary>
    public static IEnumerable<(PageComponent Component, string Property, DataBinding Binding)> Bindings(PageDocument page)
        => All(page).SelectMany(c => ComponentCatalog.Find(c.Component.Type)?.Properties.Where(p => p.Kind == PropertyKind.Data)
            .Select(p => (c.Component, p.Key, Binding: PageDataService.BindingOf(c.Component.Props.GetValueOrDefault(p.Key))))
            .Where(b => b.Binding is not null).Select(b => (b.Component, b.Key, b.Binding!)) ?? []);

    /// <summary>The components inside a Form (at any depth), with the Form.</summary>
    public static Dictionary<PageComponent, PageComponent> FormsOf(PageDocument page)
    {
        Dictionary<PageComponent, PageComponent> found = [];
        void Walk(IEnumerable<PageComponent> components, PageComponent? form)
        {
            foreach (var component in components)
            {
                if (form is not null)
                    found.TryAdd(component, form);
                var inner = form ?? (component.Type == ComponentCatalog.Form ? component : null);
                foreach (var children in component.Slots.Values)
                    Walk(children, inner);
            }
        }
        Walk(page.Components, null);
        Walk(page.Frames, null);
        return found;
    }

    /// <summary>The components in a List view's template (at any depth), with the List view: theirs is its row.</summary>
    public static Dictionary<PageComponent, PageComponent> RowsOf(PageDocument page)
    {
        Dictionary<PageComponent, PageComponent> rows = [];
        void Walk(IEnumerable<PageComponent> components, PageComponent? list)
        {
            foreach (var component in components)
            {
                if (list is not null)
                    rows.TryAdd(component, list);
                var inner = list ?? (ComponentCatalog.IsRepeating(component.Type) ? component : null);
                foreach (var children in component.Slots.Values)
                    Walk(children, inner);
            }
        }
        Walk(page.Components, null);
        Walk(page.Frames, null);
        return rows;
    }

    /// <summary>A page as its file's text.</summary>
    public static string Serialize(PageDocument page) => JsonSerializer.Serialize(page, Json) + "\n";

    /// <summary>Every component on a page, frames and nested ones included, with the slot layout each sits in (<see langword="null"/> for frames).</summary>
    public static IEnumerable<(PageComponent Component, SlotLayout? Layout)> All(PageDocument page)
    {
        static IEnumerable<(PageComponent, SlotLayout?)> Walk(IEnumerable<PageComponent> components, SlotLayout? layout)
        {
            foreach (var component in components)
            {
                yield return (component, layout);
                var type = ComponentCatalog.Find(component.Type);
                foreach (var (slot, children) in component.Slots)
                    foreach (var child in Walk(children, (type is null ? null : ComponentCatalog.SlotLayoutOf(type, component.Props, slot)) ?? SlotLayout.Grid))
                        yield return child;
            }
        }
        return Walk(page.Components, SlotLayout.Stack).Concat(Walk(page.Frames, null));
    }

    #region Validation

    /// <summary>Everything wrong with <paramref name="page"/>; empty when it's fine.</summary>
    public static List<PageIssue> Validate(PageDocument page)
    {
        List<PageIssue> issues = [];
        void Add(string path, string message) => issues.Add(new(page.Name, path, message));

        if (!IsValidPageName(page.Name))
            Add("name", "Name the page with letters, digits, spaces, - or _ (at most 80).");
        if (page.Version is < 1 or > Version)
            Add("version", $"The page format must be {Version}.");

        var all = All(page).Select(c => c.Component).ToList();
        if (all.Count > MaxComponents)
        {
            Add("", $"A page holds at most {MaxComponents:N0} components.");
            return issues;
        }

        // Names and ids, across the whole page.
        var byName = new Dictionary<string, PageComponent>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var component in all)
        {
            var label = string.IsNullOrEmpty(component.Name) ? component.Type : component.Name;
            if (!IsValidComponentName(component.Name))
                Add(label, ReservedNames.Contains(component.Name)
                    ? $"{component.Name} is kept for Gears. Choose another name."
                    : "Name it with a letter or _, then letters, digits or _ (at most 64), such as sidePanel1.");
            else if (!byName.TryAdd(component.Name, component))
                Add(label, $"There's already a component named {component.Name}.");
            if (!ComponentId().IsMatch(component.Id))
                Add(label, "Its id must be 1 to 40 letters, digits, - or _.");
            else if (!ids.Add(component.Id))
                Add(label, $"Its id {component.Id} is used twice.");
        }

        // The page's own properties and events.
        var pageType = ComponentCatalog.Find(ComponentCatalog.PageType)!;
        CheckProps(pageType, page.Props, "page", Add);
        // The List view each component's row comes from (its template's components, at any depth).
        var rows = RowsOf(page);
        ExpressionScope ScopeOf(PageComponent? row = null) => new(byName, page.Data, page.Variables, page.Params, row);
        CheckEvents(pageType, null, page.Events, "page", ScopeOf(), Add);

        // The canvas, then the frames.
        CheckSlot(page.Components, SlotLayout.Stack, "the page", 1, byName, Add);
        foreach (var frame in page.Frames)
        {
            if (ComponentCatalog.Find(frame.Type) is not { } type)
            {
                Add(frame.Name, $"There's no component type {frame.Type}.");
                continue;
            }
            if (type.Placement != ComponentPlacement.Frame)
            {
                Add(frame.Name, $"A {type.Label.ToLowerInvariant()} goes on the canvas or in a container, not among the frames.");
                continue;
            }
            if (frame.Layout is not null)
                Add(frame.Name, "A frame has no place on the grid.");
            CheckComponent(frame, type, 1, byName, Add);
        }
        foreach (var side in page.Frames.Where(f => f.Type == "splitPanel").GroupBy(f => Text(f.Props, "position") ?? "right").Where(g => g.Count() > 1))
            Add(side.Skip(1).First().Name, $"There's already a split panel on the {side.Key}. A page has at most one on each side.");

        // Page variables: names shared with the components' and data items', a type, a starting value.
        if (page.Variables.Count > MaxVariables)
            Add("variables", $"A page has at most {MaxVariables} variables.");
        var variableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in page.Variables)
        {
            var label = $"variables.{(string.IsNullOrEmpty(variable.Name) ? variable.Id : variable.Name)}";
            if (!IsValidComponentName(variable.Name))
                Add(label, ReservedNames.Contains(variable.Name)
                    ? $"{variable.Name} is kept for Gears. Choose another name."
                    : "Name it with a letter or _, then letters, digits or _ (at most 64), such as selectedTicket.");
            else if (byName.ContainsKey(variable.Name))
                Add(label, $"There's already a component named {variable.Name}. A variable needs a name of its own.");
            else if (page.Data.Any(i => string.Equals(i.Name, variable.Name, StringComparison.OrdinalIgnoreCase)))
                Add(label, $"There's already a data item named {variable.Name}. A variable needs a name of its own.");
            else if (!variableNames.Add(variable.Name))
                Add(label, $"There's already a variable named {variable.Name}.");
            if (!ComponentId().IsMatch(variable.Id))
                Add(label, "Its id must be 1 to 40 letters, digits, - or _.");
            else if (!ids.Add(variable.Id))
                Add(label, $"Its id {variable.Id} is used twice.");
            if (!ComponentCatalog.VariableTypes.Contains(variable.Type))
                Add(label, $"Its type must be {string.Join(", ", ComponentCatalog.VariableTypes)}.");
            else if (variable.Default is { } start && VariableProblem(variable.Type, start) is { } problem)
                Add(label, $"Its starting value {problem}");
        }

        // The page's address values: names, types and defaults.
        if (page.Params.Count > MaxParams)
            Add("params", $"A page's address carries at most {MaxParams} values.");
        var paramNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in page.Params)
        {
            var label = $"params.{param.Name}";
            if (!ParamName().IsMatch(param.Name))
                Add(label, "Name it with a letter or _, then letters, digits, - or _ (at most 64), such as ticket.");
            else if (!paramNames.Add(param.Name))
                Add(label, $"The address already has a value named {param.Name}.");
            if (!ComponentCatalog.ParamTypes.Contains(param.Type))
                Add(label, $"Its type must be {string.Join(", ", ComponentCatalog.ParamTypes)}.");
            else if (param.Default is { Length: > 0 } fallback && ParamProblem(param.Type, fallback) is { } problem)
                Add(label, $"Its default {problem}");
        }

        // The data items, the page's only (format 4): names and ids shared with the components', what
        // each kind reads, and a child's parent.
        if (page.Data.Count > MaxDataItems)
            Add("data", $"A page has at most {MaxDataItems} data items.");
        CheckItems();

        // Event handlers: a component's, and a data item's, call methods of components or of the page's data items.
        foreach (var (component, _) in All(page))
            if (ComponentCatalog.Find(component.Type) is { } handlerType)
                CheckEvents(handlerType, component, component.Events, component.Name,
                    ScopeOf(rows.GetValueOrDefault(component) ?? (ComponentCatalog.IsRepeating(component.Type) ? component : null)), Add);
        foreach (var item in page.Data)
            CheckEvents(ComponentCatalog.DataItemType, null, item.Events, $"data.{item.Name}", ScopeOf(), Add);

        // A Record item's Record id: it reads, and what it names is there.
        foreach (var item in page.Data.Where(i => i.IsRecord && !i.IsChild && PageExpressions.Has(i.RecordId)))
            if (PageExpressions.Check(item.RecordId!, ScopeOf(), true) is { } recordProblem)
                Add($"data.{item.Name}.recordId", $"Its Record id: {recordProblem}");

        // Expressions in bindable properties: they read, and what they name is there.
        CheckBound(pageType, page.Props, "page", ScopeOf(), Add);
        foreach (var (component, _) in All(page))
            if (ComponentCatalog.Find(component.Type) is { } boundType)
                CheckBound(boundType, component.Props, component.Name, ScopeOf(rows.GetValueOrDefault(component)), Add);

        // A form's inputs: each edits a field of its model once; an input outside a form has no field.
        var forms = FormsOf(page);
        foreach (var (component, _) in All(page))
        {
            var field = Text(component.Props, "field");
            if (forms.GetValueOrDefault(component) is { } form)
            {
                if (component.Type == ComponentCatalog.Form)
                    Add(component.Name, $"A form can't go inside another ({form.Name}).");
            }
            else if (field is { Length: > 0 })
                Add($"{component.Name}.field", "Field is for an input in a form: it names the property of the form's model it edits.");
        }
        foreach (var group in forms.Where(f => ComponentCatalog.IsInput(f.Key.Type) && Text(f.Key.Props, "field") is { Length: > 0 })
            .GroupBy(f => (f.Value, Text(f.Key.Props, "field")!)).Where(g => g.Count() > 1))
            Add($"{group.Skip(1).First().Key.Name}.field", $"{group.First().Key.Name} already edits {group.Key.Item2} in {group.Key.Value.Name}. Each field has one input.");

        // A List view's template shows its rows: no inputs (a row is changed through a form), and no
        // lists inside it, yet.
        foreach (var (inner, list) in rows)
            if (ComponentCatalog.IsRepeating(inner.Type))
                Add(inner.Name, $"A {ComponentCatalog.Find(inner.Type)!.Label.ToLowerInvariant()} can't go inside {list.Name}'s template (lists inside lists come later).");
            else if (ComponentCatalog.IsInput(inner.Type))
                Add(inner.Name, $"{list.Name}'s template shows its rows: inputs aren't allowed in it. A row is changed through a form (a button can open one).");

        // Each component's data is one of the page's data items, of a kind it takes; its filters'
        // components are on the page, and their expressions read where the component is.
        foreach (var (component, property, binding) in Bindings(page))
        {
            var path = $"{component.Name}.{property}";
            if (binding.IsBound)
            {
                if (page.Data.FirstOrDefault(i => i.Name == binding.Item) is not { } read)
                    Add(path, $"There's no data item {binding.Item} on the page.");
                else if (!ComponentCatalog.KindsFor(component.Type).Contains(read.Kind))
                    Add(path, component.Type == ComponentCatalog.Form
                        ? $"A form edits one record: choose a Record item, not {read.Name} (a {KindLabel(read.Kind)} item)."
                        : $"{read.Name} is a Record item, one record: a {ComponentCatalog.Find(component.Type)?.Label.ToLowerInvariant()} shows rows, from a Model or Query item.");
            }
            for (var f = 0; f < binding.Filters.Count; f++)
            {
                var filter = binding.Filters[f];
                if (filter.Component is { Length: > 0 } from && (!byName.TryGetValue(from, out var found) || found == component) && page.Variables.All(v => !v.Input || v.Name != from))
                    Add(path, $"Its filter takes {from}'s value, but there's no other component named {from} on the page.");
                if (filter.Expression is { Length: > 0 } expression && PageExpressions.Has(expression)
                    && PageExpressions.Check(expression, ScopeOf(rows.GetValueOrDefault(component)), true) is { } filterProblem)
                    Add($"{path}.filters[{f}]", $"Its filter's expression: {filterProblem}");
            }
        }
        // A container's filters: their components are on the page, and their expressions read where the container is.
        foreach (var (container, _) in All(page).Where(c => ComponentCatalog.Containers.Contains(c.Component.Type)))
        {
            var filters = ContainerFilter.Of(container.Props.GetValueOrDefault("filters"));
            for (var f = 0; f < filters.Count; f++)
            {
                var filter = filters[f].Filter;
                if (filter.Component is { Length: > 0 } from && !byName.ContainsKey(from) && page.Variables.All(v => !v.Input || v.Name != from))
                    Add($"{container.Name}.filters[{f}]", $"It takes {from}'s value, but there's no component named {from} on the page.");
                if (filter.Expression is { Length: > 0 } expression && PageExpressions.Has(expression)
                    && PageExpressions.Check(expression, ScopeOf(rows.GetValueOrDefault(container)), true) is { } problem)
                    Add($"{container.Name}.filters[{f}]", $"Its expression: {problem}");
            }
        }
        return issues;

        void CheckItems()
        {
            var itemNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var byId = page.Data.Where(i => !string.IsNullOrEmpty(i.Id)).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (var item in page.Data)
            {
                var label = $"data.{(string.IsNullOrEmpty(item.Name) ? item.Id : item.Name)}";
                if (!IsValidComponentName(item.Name))
                    Add(label, ReservedNames.Contains(item.Name)
                        ? $"{item.Name} is kept for Gears. Choose another name."
                        : "Name it with a letter or _, then letters, digits or _ (at most 64), such as openTickets.");
                else if (byName.ContainsKey(item.Name))
                    Add(label, $"There's already a component named {item.Name}. A data item needs a name of its own.");
                else if (!itemNames.Add(item.Name))
                    Add(label, $"There's already a data item named {item.Name}.");
                if (!ComponentId().IsMatch(item.Id))
                    Add(label, "Its id must be 1 to 40 letters, digits, - or _.");
                else if (!ids.Add(item.Id))
                    Add(label, $"Its id {item.Id} is used twice.");
                foreach (var (key, text) in new[] { ("source", item.Source), ("model", item.Model), ("query", item.Query), ("relation", item.Relation), ("recordField", item.RecordField) })
                    if (text is { Length: > 200 })
                        Add(label, $"Its {key} must be a name, at most 200 characters.");
                foreach (var key in item.Unknown?.Keys ?? Enumerable.Empty<string>())
                    Add(label, key switch
                    {
                        "filters" or "filter" or "sort" or "transform" =>
                            $"A data item has no {key}: it reads its model whole, and each component that reads it filters, sorts or transforms its own rows.",
                        "one" or "pageRecord" => $"A data item has no {key}: one record is a Record item (kind record), read in expressions as {item.Name}.record.",
                        _ => $"A data item has no setting {key}."
                    });
                if (!DataItemKinds.All.Contains(item.Kind))
                {
                    Add(label, $"Its kind must be {string.Join(", ", DataItemKinds.All)}.");
                    continue;
                }
                if (item.RefreshSeconds != 0 && item.RefreshSeconds is < MinRefreshSeconds or > MaxRefreshSeconds)
                    Add(label, $"It refreshes every {MinRefreshSeconds} to {MaxRefreshSeconds:N0} seconds, or never (0).");

                // A module's data input: a record or a model's rows the page gives it, as it reads them.
                if (item.Input)
                {
                    if (!page.IsModule)
                        Add(label, "Only a module's data items are inputs: a page's items are its own.");
                    else if (item.IsQuery)
                        Add(label, "A data input is a Record or Model item: a record, or a model's rows, that the page gives the module.");
                    else if (string.IsNullOrEmpty(item.Model))
                        Add(label, "Say which model the page gives it: a Record of Customer, or Customer rows.");
                    if (item.IsChild || !string.IsNullOrEmpty(item.Relation))
                        Add(label, "A data input isn't a child item: the page gives it.");
                    if (!string.IsNullOrEmpty(item.RecordId) || !string.IsNullOrEmpty(item.RecordField))
                        Add(label, "A data input has no Record id or Found by: it's the page item's record.");
                    if (item.Include is { Count: > 0 } || item.RefreshSeconds != 0 || item.Events.Count > 0)
                        Add(label, "A data input reads as the page's item: what it includes, how often it refreshes and its events are that item's.");
                    continue;
                }

                // What each kind reads.
                if (item.IsQuery)
                {
                    if (!string.IsNullOrEmpty(item.Model) || item.IsChild || !string.IsNullOrEmpty(item.Relation))
                        Add(label, "A Query item reads a saved query: it has no model, and isn't a child item.");
                    if (item.Include is { Count: > 0 })
                        Add(label, "A Query item includes no relations: its query's joins add the related fields.");
                }
                else if (!string.IsNullOrEmpty(item.Query))
                    Add(label, $"A {KindLabel(item.Kind)} item reads a model, not a saved query.");
                if (item.Kind != DataItemKinds.Model && item.Include is { Count: > 0 })
                    Add(label, item.IsRecord
                        ? "A Record item doesn't include relations: its related records are child items."
                        : "Only a Model item includes relations.");
                // A Record item's Record id is optional: without one, it reads none until a handler sets its record (setRecord).
                if (item.IsRecord && !item.IsChild)
                {
                    if (item.RecordId is { } recordId && recordId.Length > PageExpressions.MaxLength)
                        Add(label, $"Its Record id can be at most {PageExpressions.MaxLength} characters.");
                }
                else if (!string.IsNullOrEmpty(item.RecordId) || !string.IsNullOrEmpty(item.RecordField))
                    Add(label, item.IsChild
                        ? "A child item's record comes from its parent's: it has no Record id or Found by."
                        : "Only a Record item has a Record id and Found by.");

                // A child item: its parent is a Record item of the page, through a relation, without going round.
                if (item.IsChild)
                {
                    if (item.IsQuery)
                        continue;
                    if (string.IsNullOrEmpty(item.Relation))
                        Add(label, "Say which of its parent's relations it reads.");
                    if (!byId.TryGetValue(item.Parent!, out var parent) || parent == item)
                        Add(label, $"Its parent {item.Parent} isn't one of the page's other data items.");
                    else if (!parent.IsRecord)
                        Add(label, $"Its parent {parent.Name} is a {KindLabel(parent.Kind)} item: a child item's parent is a Record item, one record.");
                    else
                    {
                        HashSet<string> seen = [item.Id];
                        for (var up = parent; up is not null; up = up.IsChild && byId.TryGetValue(up.Parent!, out var next) ? next : null)
                            if (!seen.Add(up.Id))
                            {
                                Add(label, "Its parents go round in a circle: one of them is its own parent's child.");
                                break;
                            }
                    }
                }
                else if (!string.IsNullOrEmpty(item.Relation))
                    Add(label, "Only a child item reads a relation: say its parent too.");
            }
        }
    }

    /// <summary>What a data input (or the item given it) reads, as the Page Builder says it: a Record of Customer, Customer rows.</summary>
    public static string InputLabel(DataItem item)
        => (item.IsRecord ? $"a Record of {item.Model}" : item.IsQuery ? "a saved query's rows" : $"{item.Model} rows")
           + (string.IsNullOrEmpty(item.Source) ? "" : $" from {item.Source}");

    /// <summary>A kind as the Page Builder names it (Model, Record, Query).</summary>
    private static string KindLabel(string kind) => kind.Length == 0 ? kind : char.ToUpperInvariant(kind[0]) + kind[1..];

    /// <summary>The shortest refresh interval a data item has, in seconds.</summary>
    public const int MinRefreshSeconds = 5;

    /// <summary>The longest refresh interval a data item has, in seconds: a day.</summary>
    public const int MaxRefreshSeconds = 86_400;

    /// <summary>The most variables a page has.</summary>
    public const int MaxVariables = 50;

    /// <summary>The most buttons a button group has, and items a menu has.</summary>
    public const int MaxGroupButtons = 10, MaxMenuItems = 30;

    /// <summary>The most event handlers a component (or the page, or a data item) has, with those after an action.</summary>
    public const int MaxHandlers = 100;

    /// <summary>How deep handlers go: an event's, those after its action, and those after theirs.</summary>
    public const int MaxHandlerDepth = 3;

    /// <summary>The longest Debounce, in milliseconds.</summary>
    public const int MaxDebounce = 10000;

    /// <summary>The longest Only when.</summary>
    public const int MaxWhen = 1000;

    /// <summary>Event handlers with those after their actions (Then, If it fails), each before its own.</summary>
    public static IEnumerable<ComponentEventHandler> Flatten(IEnumerable<ComponentEventHandler> handlers)
        => handlers.SelectMany(h => Flatten(h.OnSuccess).Concat(Flatten(h.OnFailure)).Prepend(h));

    /// <summary>The most values a page's address carries.</summary>
    public const int MaxParams = 20;

    /// <summary>The longest a variable's value is, as JSON.</summary>
    public const int MaxVariableValue = 10000;

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex ParamName();

    /// <summary>What's wrong with a value for a variable of <paramref name="type"/> (to follow "its value"); <see langword="null"/> when it fits.</summary>
    public static string? VariableProblem(string type, JsonNode value)
    {
        if (value.ToJsonString().Length > MaxVariableValue)
            return $"must be at most {MaxVariableValue:N0} characters as JSON.";
        return type switch
        {
            "text" => AsString(value) is not null ? null : "must be text.",
            "number" => value.GetValueKind() == JsonValueKind.Number ? null : "must be a number.",
            "boolean" => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? null : "must be true or false.",
            "list" => value is JsonArray ? null : "must be a list.",
            "object" => value is JsonObject ? null : "must be an object.",
            _ => null
        };
    }

    /// <summary>What's wrong with an address value's text for <paramref name="type"/> (to follow "its default"); <see langword="null"/> when it fits.</summary>
    public static string? ParamProblem(string type, string text)
    {
        if (text.Length > 200)
            return "must be at most 200 characters.";
        return type switch
        {
            "number" => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? null : "must be a number, such as 42 or 1.5.",
            "boolean" => text is "true" or "false" ? null : "must be true or false.",
            "date" => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "must be a date, as YYYY-MM-DD.",
            _ => null
        };
    }

    /// <summary>
    /// What's wrong with a page's Go to handlers against the project's pages: a page that doesn't
    /// exist, or an address value it doesn't take. <paramref name="pages"/> are the others (the page
    /// itself is checked against its own address values).
    /// </summary>
    public static List<PageIssue> CheckLinks(PageDocument page, IReadOnlyList<PageDocument> pages)
    {
        List<PageIssue> issues = [];
        var handlers = Flatten(page.Events).Select(h => ("page", h))
            .Concat(All(page).SelectMany(c => Flatten(c.Component.Events).Select(h => (c.Component.Name, h))))
            .Concat(page.Data.SelectMany(i => Flatten(i.Events).Select(h => ($"data.{i.Name}", h))));
        // A link component going to a page is checked as Go to is.
        var links = All(page).Where(c => c.Component.Type == "link" && c.Component.Props.GetValueOrDefault("target") is JsonObject t && AsString(t["to"]) == "page")
            .Select(c => (c.Component.Name, new ComponentEventHandler
            {
                Action = ComponentCatalog.GoTo,
                Params = ((JsonObject)c.Component.Props["target"]!).Where(p => p.Key is "page" or "values").ToDictionary(p => p.Key, p => p.Value?.DeepClone())
            }));
        foreach (var (owner, handler) in handlers.Concat(links).Where(h => h.Item2.Action == ComponentCatalog.GoTo))
        {
            if (AsString(handler.Params.GetValueOrDefault("page")) is not { Length: > 0 } name)
                continue;
            var target = string.Equals(name, page.Name, StringComparison.OrdinalIgnoreCase)
                ? page
                : pages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                issues.Add(new(page.Name, $"{owner}.events", $"There's no page named {name} to go to."));
                continue;
            }
            if (handler.Params.GetValueOrDefault("values") is JsonObject values)
                foreach (var key in values.Select(v => v.Key).Where(k => target.Params.All(p => !string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase))))
                    issues.Add(new(page.Name, $"{owner}.events", $"{target.Name}'s address takes no value {key}."));
        }
        return issues;
    }

    /// <summary>What's wrong with a data item's filter (to follow "Its filter"); <see langword="null"/> when it's fine.</summary>
    private static string? FilterProblem(DataFilter filter)
    {
        if (filter.Field is not { Length: > 0 and <= 200 })
            return "needs a field.";
        if (filter.Value is { Length: > 1000 })
            return "value must be at most 1,000 characters.";
        if (filter.Values is { } values && (values.Count > 100 || values.Any(v => v is null || v.Length > 1000)))
            return "values must be a list of at most 100 texts.";
        if (filter.Component is { Length: > 0 } name && !IsValidComponentName(name))
            return "component must be a component's name.";
        if (filter.Expression is { Length: > 0 } expression)
        {
            if (filter.Component is { Length: > 0 })
                return "takes a component's value or an expression's, not both.";
            if (expression.Length > PageExpressions.MaxLength)
                return $"expression can be at most {PageExpressions.MaxLength} characters.";
            if (!PageExpressions.Has(expression))
                return "expression needs {{ }}: {{ job.record.Id }}, say.";
        }
        if (filter.WhenEmpty is not null && string.IsNullOrEmpty(filter.Component) && string.IsNullOrEmpty(filter.Expression))
            return "says what happens when its value is empty, but takes a fixed value.";
        return null;
    }

    private static void CheckSlot(List<PageComponent> children, SlotLayout layout, string where, int depth,
        Dictionary<string, PageComponent> byName, Action<string, string> add)
    {
        List<PageComponent> placed = [];
        foreach (var child in children)
        {
            if (ComponentCatalog.Find(child.Type) is not { } type)
            {
                add(child.Name, $"There's no component type {child.Type}.");
                continue;
            }
            if (type.Placement != ComponentPlacement.Content)
            {
                add(child.Name, type.Placement == ComponentPlacement.Frame
                    ? $"A {type.Label.ToLowerInvariant()} belongs to the page, not to {where}."
                    : "A page can't hold a page.");
                continue;
            }
            if (layout == SlotLayout.Grid)
            {
                if (child.Layout is not { } at)
                    add(child.Name, $"Give it a place on {where}'s grid.");
                else if (at.X < 0 || at.W < 1 || at.X + at.W > ComponentCatalog.Columns || at.Y < 0 || at.H < 1 || at.H > MaxRows)
                    add(child.Name, $"Its place on {where}'s grid is outside it: columns 0 to {ComponentCatalog.Columns}, at least 1 row, at most {MaxRows:N0}.");
                else
                {
                    if (placed.FirstOrDefault(p => Overlaps(p.Layout!, at)) is { } other)
                        add(child.Name, $"It overlaps {other.Name} on {where}'s grid.");
                    placed.Add(child);
                }
            }
            else if (child.Layout is { } at && (at.W < 1 || at.W > ComponentCatalog.Columns || at.H is < 0 or > MaxRows || at.X < 0 || at.Y < 0))
            {
                // In a stack, order is the list's; only the width (in columns of 12) and height count.
                add(child.Name, $"In {where}'s stack a component is 1 to {ComponentCatalog.Columns} columns wide and 0 to {MaxRows:N0} rows high.");
            }
            // A hero is always the whole width.
            if (type.WholeWidth && child.Layout is { } whole && (whole.W != ComponentCatalog.Columns || whole.X != 0))
                add(child.Name, $"A {type.Label.ToLowerInvariant()} is the whole width: {ComponentCatalog.Columns} columns, from the first.");
            if (depth > MaxDepth)
            {
                add(child.Name, $"Containers nest at most {MaxDepth} deep.");
                continue;
            }
            CheckComponent(child, type, depth, byName, add);
        }
    }

    private static void CheckComponent(PageComponent component, ComponentType type, int depth, Dictionary<string, PageComponent> byName, Action<string, string> add)
    {
        CheckProps(type, component.Props, component.Name, add);
        foreach (var (slot, children) in component.Slots)
        {
            if (ComponentCatalog.SlotLayoutOf(type, component.Props, slot) is not { } layout)
            {
                add(component.Name, type.Slots.Count == 0
                    ? $"A {type.Label.ToLowerInvariant()} doesn't hold components."
                    : type.Slots.Any(s => s.ListProperty is not null)
                        ? $"{component.Name} has no {type.Slots.First(s => s.ListProperty is not null).ListProperty switch { "tabs" => "tab", "columns" => "column", "slides" => "slide", _ => "step" }} {slot}."
                        : $"A {type.Label.ToLowerInvariant()} has no {slot}.");
                continue;
            }
            CheckSlot(children, layout, component.Name, depth + 1, byName, add);
        }
    }

    private static bool Overlaps(GridLayout a, GridLayout b)
        => a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    private static void CheckProps(ComponentType type, Dictionary<string, JsonNode?> props, string owner, Action<string, string> add)
    {
        foreach (var (key, value) in props)
        {
            if (type.Property(key) is not { } property)
            {
                add(owner, $"A {type.Label.ToLowerInvariant()} has no property {key}.");
                continue;
            }
            if (value is null)
                continue;
            if (type.Type == "iframe" && key == "url" && AsString(value) is { } address && IframeProblem(address) is { } frameProblem)
                add($"{owner}.{key}", $"{property.Label}: {frameProblem}");
            if (PageExpressions.Has(value))
            {
                // Checked with what they can read (CheckBound); a property that isn't bindable takes none.
                if (!property.Bindable)
                    add($"{owner}.{key}", $"{property.Label} doesn't take expressions ({{{{ }}}}).");
                // HTML's markup is checked around its values.
                if (property.Kind != PropertyKind.Html)
                    continue;
            }
            if (CheckValue(property, value) is { } problem)
                add($"{owner}.{key}", $"{property.Label}: {problem}");
        }
    }

    /// <summary>The expressions in a component's (or the page's) bindable properties: text and Markdown can mix them with text; the others are one expression.</summary>
    private static void CheckBound(ComponentType type, Dictionary<string, JsonNode?> props, string owner, ExpressionScope scope, Action<string, string> add)
    {
        foreach (var (key, value) in props)
        {
            if (type.Property(key) is { Bindable: true } property && PageExpressions.Has(value)
                && PageExpressions.Check(AsString(value)!, scope, property.Kind is not (PropertyKind.Text or PropertyKind.Markdown or PropertyKind.Html)) is { } problem)
                add($"{owner}.{key}", $"{property.Label}: {problem}");
            // A Module component's inputs' values can hold expressions.
            if (type.Property(key) is { Kind: PropertyKind.ModuleInputs } inputs && value is JsonObject given)
                foreach (var (name, text) in given.Where(g => PageExpressions.Has(g.Value)).Select(g => (g.Key, AsString(g.Value)!)))
                    if (PageExpressions.Check(text, scope, false) is { } wrong)
                        add($"{owner}.{key}", $"{inputs.Label} {name}: {wrong}");
            // A picture's or a PDF's URL can hold expressions: {{ item.url }} in a List view's template.
            if (type.Property(key) is { Kind: PropertyKind.Image or PropertyKind.Pdf } media && value is JsonObject source
                && AsString(source["from"]) == "url" && PageExpressions.Has(source["url"])
                && PageExpressions.Check(AsString(source["url"])!, scope, false) is { } unreadable)
                add($"{owner}.{key}", $"{media.Label}: {unreadable}");
            // A link's URL and address values can hold expressions.
            if (type.Property(key) is { Kind: PropertyKind.Link } link && value is JsonObject target)
            {
                var texts = new[] { target["url"] }.Concat(target["values"] is JsonObject values ? values.Select(v => v.Value) : []);
                foreach (var text in texts.Where(PageExpressions.Has).Select(AsString))
                    if (PageExpressions.Check(text!, scope, false) is { } wrong)
                        add($"{owner}.{key}", $"{link.Label}: {wrong}");
            }
        }
    }

    /// <summary>What's wrong with a property's value; <see langword="null"/> when it fits.</summary>
    public static string? CheckValue(PropertyDefinition property, JsonNode value)
    {
        switch (property.Kind)
        {
            case PropertyKind.Text or PropertyKind.Markdown or PropertyKind.Icon:
                if (AsString(value) is not { } text)
                    return "it must be text.";
                if (property.MaxLength is { } max && text.Length > max)
                    return $"it can be at most {max:N0} characters.";
                if (property.Kind == PropertyKind.Icon && text.Length > 0 && !IconName().IsMatch(text))
                    return "it must be a Tabler icon's name, such as check.";
                return null;
            case PropertyKind.Boolean:
                return value.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? null : "it must be true or false.";
            case PropertyKind.Number:
                if (value.GetValueKind() != JsonValueKind.Number)
                    return "it must be a number.";
                return InRange(double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture), property);
            case PropertyKind.Choice:
                return AsString(value) is { } choice && property.Options!.Any(o => o.Value == choice)
                    ? null
                    : $"it must be one of {string.Join(", ", property.Options!.Select(o => o.Value))}.";
            case PropertyKind.Color:
                return AsString(value) is { } color && (property.Options!.Any(o => o.Value == color) || HexColor().IsMatch(color))
                    ? null
                    : $"it must be one of {string.Join(", ", property.Options!.Select(o => o.Value))}, or a color as #rrggbb.";
            case PropertyKind.Size:
                if (AsString(value) is not { } size)
                    return "it must be text, such as 400px.";
                if (property.Options!.Any(o => o.Value == size))
                    return null;
                var units = property.Units ?? [];
                var match = CustomSize().Match(size);
                if (units.Count == 0 || !match.Success || !units.Contains(match.Groups[2].Value))
                    return units.Count == 0
                        ? $"it must be one of {string.Join(", ", property.Options!.Select(o => o.Value))}."
                        : $"it must be one of {string.Join(", ", property.Options!.Select(o => o.Value))}, or a size in {string.Join(" or ", units)} such as 400px.";
                var number = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                return match.Groups[2].Value == "%"
                    ? number is > 0 and <= 100 ? null : "a percentage must be more than 0 and at most 100."
                    : InRange(number, property);
            case PropertyKind.Buttons:
                return CheckButtons(value);
            case PropertyKind.Steps:
                return CheckSteps(value);
            case PropertyKind.Slides:
                return CheckSlides(value);
            case PropertyKind.ColumnSpans:
                return CheckColumnSpans(value);
            case PropertyKind.ButtonItems:
                return CheckGroupButtons(value);
            case PropertyKind.MenuItems:
                return CheckMenuItems(value);
            case PropertyKind.Link:
                return CheckLink(value);
            case PropertyKind.Rules:
                return CheckRules(value);
            case PropertyKind.Options:
                return CheckOptions(value, tree: false);
            case PropertyKind.TreeOptions:
                return CheckOptions(value, tree: true);
            case PropertyKind.Date:
                return IsDate(value) ? null : "it must be a date, as YYYY-MM-DD.";
            case PropertyKind.Html or PropertyKind.Css:
                if (AsString(value) is not { } code)
                    return "it must be text.";
                if (property.MaxLength is { } longest && code.Length > longest)
                    return $"it can be at most {longest:N0} characters.";
                return property.Kind == PropertyKind.Html ? HtmlProblem(code) : CssProblem(code);
            case PropertyKind.ModuleInputs:
                return value is JsonObject given && given.Count <= ModuleRules.MaxInputs
                    && given.All(g => IsValidComponentName(g.Key) && (g.Value is null || g.Value.GetValueKind() is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number
                        || AsString(g.Value) is { Length: <= 1000 }))
                    ? null
                    : $"it must be at most {ModuleRules.MaxInputs} inputs' values, each text (at most 1,000 characters), a number, or yes or no.";
            case PropertyKind.ContainerFilters:
                return CheckContainerFilters(value);
            case PropertyKind.ModuleDataInputs:
                return value is JsonObject mapped && mapped.Count <= ModuleRules.MaxInputs
                    && mapped.All(g => IsValidComponentName(g.Key) && (g.Value is null || AsString(g.Value) is { } item && (item.Length == 0 || IsValidComponentName(item))))
                    ? null
                    : $"it must be at most {ModuleRules.MaxInputs} data inputs, each given a data item's name.";
            case PropertyKind.FormField:
                return AsString(value) is { } formField && (formField.Length == 0 || FieldName().IsMatch(formField)) ? null : "it must be a field's name.";
            case PropertyKind.Fields:
                return value is JsonArray fields && fields.Count <= MaxFields && fields.All(f => AsString(f) is { } name && FieldName().IsMatch(name))
                    && fields.Select(AsString).Distinct().Count() == fields.Count
                    ? null
                    : $"it must be a list of at most {MaxFields} fields, each once.";
            case PropertyKind.Time:
                return IsTime(value) ? null : "it must be a time of day, 24-hour, as HH:mm or HH:mm:ss.";
            case PropertyKind.DateTime:
                return IsDateTime(value) ? null : "it must be a date and time in UTC, as YYYY-MM-DDTHH:mm:ssZ.";
            case PropertyKind.Dates:
                return value is JsonArray dates && dates.Count <= MaxTags && dates.All(d => d is not null && IsDate(d))
                    ? null
                    : $"it must be a list of at most {MaxTags} dates, each YYYY-MM-DD.";
            case PropertyKind.Data:
                return CheckData(value);
            case PropertyKind.Columns:
                return CheckColumns(value);
            case PropertyKind.Chart:
                return CheckChart(value);
            case PropertyKind.Image or PropertyKind.Pdf:
                return CheckSource(value);
            case PropertyKind.Total:
                return CheckTotal(value);
            case PropertyKind.Images:
                return CheckImages(value);
            case PropertyKind.Gallery:
                return CheckGallery(value);
            case PropertyKind.Json:
                return value is JsonObject && value.ToJsonString().Length <= MaxJson ? null : $"it must be a JSON object, at most {MaxJson / 1000} KB.";
            case PropertyKind.Tags:
                return value is JsonArray tags && tags.Count <= MaxTags && tags.All(t => AsString(t) is { Length: > 0 and <= 200 })
                    ? null
                    : $"it must be a list of at most {MaxTags} words, each at most 200 characters.";
            default:
                return null;
        }
    }

    /// <summary>The most columns a data component lists.</summary>
    public const int MaxColumns = 200;

    /// <summary>A container's filters: each a model's, with a field, a comparison and a value (as a component's filter).</summary>
    private static string? CheckContainerFilters(JsonNode value)
    {
        if (value is not JsonArray filters || filters.Count > MaxFilters)
            return $"it must be a list of at most {MaxFilters} filters.";
        foreach (var node in filters)
        {
            if (node is not JsonObject filter || AsString(filter["model"]) is not { Length: > 0 and <= 200 })
                return "each filter names the model it's on: its components reading a Model item of that model take it.";
            if (filter["source"] is { } source && AsString(source) is not { Length: <= 200 })
                return "a filter's source is an External Data Source's name, or none for the Project Database.";
            if (!Enum.TryParse<Ternary.Data.Query.FilterOperator>(AsString(filter["operator"]), out _))
                return "each filter needs a field and a comparison Gears knows.";
            string[] keys = ["model", "source", "field", "operator", "value", "values", "component", "expression", "whenEmpty"];
            if (filter.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
                return $"a filter has no setting {unknown}.";
        }
        var read = ContainerFilter.Of(value);
        if (read.Count != filters.Count)
            return "a filter's settings must be a model, a field, a comparison, and a value, values, component or expression (text).";
        foreach (var filter in read)
            if (FilterProblem(filter.Filter) is { } problem)
                return $"a filter {problem}";
        return null;
    }

    private static string? CheckData(JsonNode value)
    {
        if (value is not JsonObject data)
            return "it must name one of the page's data items.";
        if (data.ContainsKey("source") || data.ContainsKey("model") || data.ContainsKey("query"))
            return "it chooses one of the page's data items, not a model or saved query of its own. Choose one in Content › Data.";
        string[] keys = ["item", "pageSize", "filters", "sort", "transform"];
        if (data.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
            return unknown == "filter" ? "its filters are a list now (filters), each a field, a comparison and a value." : $"it has no setting {unknown}.";
        if (data["item"] is { } item && !(AsString(item) is { } itemName && (itemName.Length == 0 || IsValidComponentName(itemName))))
            return "its data item must be a data item's name.";
        if (data["pageSize"] is { } size && !(size is JsonValue v && v.TryGetValue<int>(out var rows) && ComponentCatalog.PageSizes.Contains(rows)))
            return $"rows per page must be one of {string.Join(", ", ComponentCatalog.PageSizes.Where(s => s > 0))}, or 0 for no pages.";
        if (data["filters"] is { } filtersNode)
        {
            if (filtersNode is not JsonArray filters || filters.Count > MaxFilters)
                return $"its filters must be a list of at most {MaxFilters}.";
            foreach (var filterNode in filters)
            {
                if (filterNode is not JsonObject || !Enum.TryParse<Ternary.Data.Query.FilterOperator>(AsString(filterNode["operator"]), out _))
                    return "each of its filters needs a field and a comparison Gears knows.";
                DataFilter? filter;
                try
                {
                    filter = filterNode.Deserialize<DataFilter>(PageDataService.Json);
                }
                catch (JsonException)
                {
                    filter = null;
                }
                if (filter is null)
                    return "a filter's settings must be a field, a comparison, and a value, values, component or expression (text).";
                if (FilterProblem(filter) is { } problem)
                    return $"a filter {problem}";
            }
        }
        if (data["sort"] is { } sortNode && (sortNode is not JsonObject sort || AsString(sort["field"]) is not { Length: > 0 and <= 200 }
            || sort["descending"] is { } descending && !(descending is JsonValue d && d.TryGetValue<bool>(out _))))
            return "its sort needs a field, and whether it's descending.";
        if (data["transform"] is { } transform && AsString(transform) is not { Length: <= ComponentCatalog.MaxScript })
            return $"its transformer must be text, at most {ComponentCatalog.MaxScript:N0} characters.";
        return null;
    }

    /// <summary>The most pictures an image grid lists.</summary>
    public const int MaxImages = 100;

    private static string? CheckImages(JsonNode value)
    {
        if (value is not JsonArray images || images.Count > MaxImages)
            return $"it must be a list of at most {MaxImages} pictures.";
        string[] keys = ["src", "alt", "caption"];
        foreach (var node in images)
        {
            if (node is not JsonObject image || image["src"] is not { } src)
                return "each picture says where it comes from.";
            if (image.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
                return $"a picture has no setting {unknown}.";
            if (CheckSource(src) is { } problem)
                return $"a picture: {problem}";
            foreach (var key in new[] { "alt", "caption" })
                if (image[key] is { } text && AsString(text) is not { Length: <= 300 })
                    return $"a picture's {key} must be at most 300 characters.";
        }
        return null;
    }

    private static string? CheckGallery(JsonNode value)
    {
        if (value is not JsonObject gallery)
            return "it must name the image field.";
        string[] keys = ["image", "from", "caption", "alt"];
        if (gallery.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
            return $"it has no setting {unknown}.";
        foreach (var key in new[] { "image", "caption", "alt" })
            if (gallery[key] is { } field && AsString(field) is not { Length: <= 200 })
                return $"its {key} must be a field's name.";
        return AsString(gallery["from"]) is "url" or "storage" or "page" ? null : "its images are URLs (url), File Storage names (storage) or page files (page).";
    }

    /// <summary>A card's total: an aggregate, its field, and recent periods by a date field (a sparkline's).</summary>
    private static string? CheckTotal(JsonNode value)
    {
        if (value is not JsonObject total)
            return "it must be a total: a count, sum, average, minimum or maximum.";
        string[] keys = ["aggregate", "field", "trend"];
        if (total.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
            return $"it has no setting {unknown}.";
        if (AsString(total["aggregate"]) is not ("Count" or "Sum" or "Average" or "Minimum" or "Maximum") || AsString(total["aggregate"]) is not { } aggregate)
            return "its total must be Count, Sum, Average, Minimum or Maximum.";
        if (total["field"] is { } field && AsString(field) is not { Length: <= 200 })
            return "its field must be a field's name.";
        if (aggregate != "Count" && AsString(total["field"]) is not { Length: > 0 })
            return $"its {aggregate} needs a field.";
        if (total["trend"] is { } trendNode)
        {
            if (trendNode is not JsonObject trend || AsString(trend["field"]) is not { Length: > 0 and <= 200 })
                return "its periods need a date field.";
            if (AsString(trend["bucket"]) is not ("Year" or "Month" or "Day"))
                return "its periods are years, months or days.";
            if (trend["periods"] is { } periods && !(periods is JsonValue p && p.TryGetValue<int>(out var count) && count is >= 2 and <= 60))
                return "it shows 2 to 60 periods.";
        }
        return null;
    }

    /// <summary>An image's or PDF's source: <c>from</c> page (a file kept with the pages), storage (File Storage, by name) or url.</summary>
    private static string? CheckSource(JsonNode value)
    {
        if (value is not JsonObject source)
            return "it must say where the file comes from.";
        string[] keys = ["from", "name", "url"];
        if (source.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
            return $"it has no setting {unknown}.";
        switch (AsString(source["from"]))
        {
            case "page" or "storage":
                return source["name"] is null || AsString(source["name"]) is { Length: <= 200 } name && !name.Contains('/') && !name.Contains('\\')
                    ? null
                    : "its file's name must be a name (no folders), at most 200 characters.";
            case "url":
                if (source["url"] is null || AsString(source["url"]) is "")
                    return null;
                // One with expressions ({{ item.url }}) is checked with what it reads (CheckBound), and its address where it's shown.
                if (PageExpressions.Has(source["url"]))
                    return AsString(source["url"])!.Length <= 2000 ? null : "its URL must be at most 2,000 characters.";
                return AsString(source["url"]) is { Length: <= 2000 } url
                    && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal)))
                    ? null
                    : "its URL must start with https:// (or http://, or / for a path on this site), at most 2,000 characters.";
            default:
                return "it comes from the page's files (page), File Storage (storage) or a URL (url).";
        }
    }

    /// <summary>The largest JSON property (a custom chart's options), in characters.</summary>
    public const int MaxJson = 100_000;

    /// <summary>The most series a chart has.</summary>
    public const int MaxSeries = 20;

    /// <summary>A chart series' totals: the aggregates, and <c>None</c> for a summarizing query's own column.</summary>
    public static readonly IReadOnlySet<string> ChartAggregates = new HashSet<string> { "Count", "Sum", "Average", "Minimum", "Maximum", "None" };

    private static string? CheckChart(JsonNode value)
    {
        if (value is not JsonObject chart)
            return "it must be a chart's fields and series.";
        string[] keys = ["x", "y", "size", "splitBy", "series", "limit", "order", "descending"];
        if (chart.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
            return $"it has no setting {unknown}.";
        if (chart["x"] is { } xNode)
        {
            if (xNode is not JsonObject x || AsString(x["field"]) is not { Length: > 0 and <= 200 })
                return "its X axis needs a field.";
            if (x["bucket"] is { } bucket && AsString(bucket) is not ("Year" or "Month" or "Day"))
                return "its X axis groups dates by Year, Month or Day.";
        }
        foreach (var key in new[] { "y", "size", "splitBy" })
            if (chart[key] is { } field && AsString(field) is not { Length: <= 200 })
                return $"its {key} must be a field's name.";
        if (chart["series"] is { } seriesNode)
        {
            if (seriesNode is not JsonArray series || series.Count > MaxSeries)
                return $"its series must be a list of at most {MaxSeries}.";
            foreach (var node in series)
            {
                if (node is not JsonObject s)
                    return "each series is a field and its total.";
                if (s["field"] is { } field && AsString(field) is not { Length: <= 200 })
                    return "a series' field must be a field's name.";
                if (!(AsString(s["aggregate"]) is { } aggregate && ChartAggregates.Contains(aggregate)))
                    return "a series' total must be Count, Sum, Average, Minimum, Maximum or None.";
                if (AsString(s["aggregate"]) is "Sum" or "Average" or "Minimum" or "Maximum" or "None" && AsString(s["field"]) is not { Length: > 0 })
                    return $"a series' {AsString(s["aggregate"])} needs a field.";
                if (s["label"] is { } label && AsString(label) is not { Length: <= 200 })
                    return "a series' label must be at most 200 characters.";
                if (s["type"] is { } type && AsString(type) is not ("bar" or "line" or "area"))
                    return "a series is drawn as a bar, line or area.";
                if (s["color"] is { } color && AsString(color) is not { Length: <= 30 })
                    return "a series' color must be a theme color or #rrggbb.";
            }
        }
        if (chart["limit"] is { } limit && !(limit is JsonValue l && l.TryGetValue<int>(out var most) && most is >= 0 and <= 1000))
            return "its limit must be 0 to 1,000 (0 for all, up to 1,000).";
        if (chart["order"] is { } order && AsString(order) is not ("x" or "value"))
            return "it's ordered by its X axis or its value.";
        if (chart["descending"] is { } descending && !(descending is JsonValue d && d.TryGetValue<bool>(out _)))
            return "descending must be on or off.";
        return null;
    }

    /// <summary>How a table's column shows its values; <c>auto</c> goes by the field's type.</summary>
    public static readonly IReadOnlySet<string> ColumnFormats = new HashSet<string>
    {
        "auto", "text", "number", "currency", "percent", "date", "dateTime", "time", "boolean", "tag", "link", "email", "relation"
    };

    /// <summary>The colors a tag can be (Tabler's).</summary>
    public static readonly IReadOnlySet<string> TagColors = new HashSet<string>
    {
        "blue", "azure", "indigo", "purple", "pink", "red", "orange", "yellow", "lime", "green", "teal", "cyan", "secondary"
    };

    /// <summary>How a date column writes its dates (as the date inputs' Format).</summary>
    public static readonly IReadOnlySet<string> DateFormats = new HashSet<string> { "locale", "MM/DD/YYYY", "DD/MM/YYYY", "DD.MM.YYYY", "iso" };

    /// <summary>A JSON number's value, however it was written; <see langword="null"/> when it isn't one.</summary>
    private static double? NumberOf(JsonNode node)
        => node.GetValueKind() == JsonValueKind.Number ? double.Parse(node.ToJsonString(), CultureInfo.InvariantCulture) : null;

    private static string? CheckColumns(JsonNode value)
    {
        if (value is not JsonArray columns || columns.Count > MaxColumns)
            return $"it must be a list of at most {MaxColumns} columns.";
        string[] keys = ["field", "label", "hidden", "editable", "format", "width", "align", "decimals", "currency", "dateFormat", "tagColors"];
        HashSet<string> fields = new(StringComparer.Ordinal);
        foreach (var node in columns)
        {
            if (node is not JsonObject column || AsString(column["field"]) is not { Length: > 0 and <= 200 } field)
                return "each column names a field.";
            if (!fields.Add(field))
                return $"{field} is listed twice.";
            if (column.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
                return $"{field}'s column has no setting {unknown}.";
            if (column["label"] is { } label && AsString(label) is not { Length: <= 200 })
                return $"{field}'s label must be at most 200 characters.";
            if (column["hidden"] is { } hidden && !(hidden is JsonValue h && h.TryGetValue<bool>(out _)))
                return $"{field}'s hidden must be on or off.";
            if (column["editable"] is { } editable && !(editable is JsonValue e && e.TryGetValue<bool>(out _)))
                return $"{field}'s editable must be on or off.";
            if (column["format"] is { } format && !(AsString(format) is { } f && ColumnFormats.Contains(f)))
                return $"{field}'s format isn't one Gears knows.";
            if (column["width"] is { } width && NumberOf(width) is not >= 30 and <= 2000)
                return $"{field}'s width must be 30 to 2,000 pixels.";
            if (column["align"] is { } align && AsString(align) is not ("auto" or "left" or "center" or "right"))
                return $"{field}'s alignment must be auto, left, center or right.";
            if (column["decimals"] is { } decimals && !(NumberOf(decimals) is >= 0 and <= 10 and var places && places == Math.Floor(places)))
                return $"{field}'s decimals must be 0 to 10.";
            if (column["currency"] is { } currency && !(AsString(currency) is { Length: 3 } code && code.All(char.IsAsciiLetterUpper)))
                return $"{field}'s currency must be a three-letter code, such as USD.";
            if (column["dateFormat"] is { } dateFormat && !(AsString(dateFormat) is { } df && DateFormats.Contains(df)))
                return $"{field}'s date format isn't one Gears knows.";
            if (column["tagColors"] is { } tagColors && !(tagColors is JsonObject colors && colors.Count <= 100
                && colors.All(c => c.Key.Length <= 200 && AsString(c.Value) is { } color && TagColors.Contains(color))))
                return $"{field}'s tag colors must be at most 100 values, each with one of Tabler's colors.";
        }
        return null;
    }

    private static string? CheckButtons(JsonNode value)
    {
        if (value is not JsonArray array)
            return "it must be a list of buttons.";
        if (array.Count > MaxFooterButtons)
            return $"a footer holds at most {MaxFooterButtons} buttons.";
        HashSet<string> ids = new(StringComparer.Ordinal);
        string[] variants = ["solid", "outline", "ghost"], colors = ["primary", "secondary", "success", "warning", "danger", "info"];
        foreach (var item in array)
        {
            FooterButton? button;
            try
            {
                button = item?.Deserialize<FooterButton>(Json);
            }
            catch (JsonException)
            {
                button = null;
            }
            if (button is null)
                return "each button needs an id and a label.";
            if (!ComponentId().IsMatch(button.Id))
                return "each button's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(button.Id))
                return $"the id {button.Id} is used twice.";
            if (string.IsNullOrWhiteSpace(button.Label) || button.Label.Length > 100)
                return "each button needs a label of at most 100 characters.";
            if (!variants.Contains(button.Variant))
                return $"a button's style must be one of {string.Join(", ", variants)}.";
            if (!colors.Contains(button.Color))
                return $"a button's color must be one of {string.Join(", ", colors)}.";
        }
        return null;
    }

    private static T? Read<T>(JsonNode? node) where T : class
    {
        try
        {
            return node?.Deserialize<T>(Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? CheckGroupButtons(JsonNode value)
    {
        if (value is not JsonArray array)
            return "it must be a list of buttons.";
        if (array.Count is 0 or > MaxGroupButtons)
            return $"a button group has 1 to {MaxGroupButtons} buttons.";
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var item in array)
        {
            if (Read<GroupButton>(item) is not { } button)
                return "each button needs an id, and a label or an icon.";
            if (!ComponentId().IsMatch(button.Id))
                return "each button's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(button.Id))
                return $"the id {button.Id} is used twice.";
            if (string.IsNullOrWhiteSpace(button.Label) && string.IsNullOrEmpty(button.Icon))
                return "each button needs a label or an icon.";
            if (button.Label is { Length: > 100 })
                return "a button's label is at most 100 characters.";
            if (button.Icon is { Length: > 0 } icon && !IconName().IsMatch(icon))
                return "a button's icon must be a Tabler icon's name, such as check.";
            if (button.Tooltip is { Length: > 200 })
                return "a button's tooltip is at most 200 characters.";
        }
        return null;
    }

    private static string? CheckMenuItems(JsonNode value)
    {
        if (value is not JsonArray array)
            return "it must be a list of menu items.";
        if (array.Count > MaxMenuItems)
            return $"a menu has at most {MaxMenuItems} items.";
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var node in array)
        {
            if (Read<MenuItem>(node) is not { } item)
                return "each item needs an id and a label.";
            if (!ComponentId().IsMatch(item.Id))
                return "each item's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(item.Id))
                return $"the id {item.Id} is used twice.";
            if (item.Divider)
                continue;
            if (string.IsNullOrWhiteSpace(item.Label) || item.Label.Length > 100)
                return "each item needs a label of at most 100 characters.";
            if (item.Icon is { Length: > 0 } icon && !IconName().IsMatch(icon))
                return "an item's icon must be a Tabler icon's name, such as check.";
        }
        return null;
    }

    private static string? CheckLink(JsonNode value)
    {
        if (value is not JsonObject || Read<LinkTarget>(value) is not { } link)
            return "it must say where the link goes: a page, a URL, or nowhere.";
        switch (link.To)
        {
            case "none":
                return null;
            case "page":
                if (link.Page is not { Length: > 0 } page || !IsValidPageName(page))
                    return "choose the page it goes to.";
                if (link.Values is { } values && !(values.Count <= MaxParams && values.Values.All(v => v is JsonValue && v.ToJsonString().Length <= 500)))
                    return $"its address values are at most {MaxParams} names and values.";
                return null;
            case "url":
                if (link.Url is not { Length: > 0 } url || url.Length > 2000)
                    return "give the URL it goes to, at most 2,000 characters.";
                return url.Contains("{{", StringComparison.Ordinal) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal)
                    ? null
                    : "the URL must start with https://, or be a path on the app (/…).";
            default:
                return "it goes to a page, a URL, or nowhere.";
        }
    }

    /// <summary>The rules an input can have, and the built-in patterns.</summary>
    public static readonly IReadOnlySet<string> RuleKinds = new HashSet<string> { "required", "minLength", "maxLength", "pattern" };

    /// <inheritdoc cref="RuleKinds"/>
    public static readonly IReadOnlySet<string> Patterns = new HashSet<string> { "email", "url", "custom" };

    /// <summary>The most rules an input has.</summary>
    public const int MaxRules = 10;

    private static string? CheckRules(JsonNode value)
    {
        if (value is not JsonArray array)
            return "it must be a list of rules.";
        if (array.Count > MaxRules)
            return $"an input has at most {MaxRules} rules.";
        HashSet<string> ids = new(StringComparer.Ordinal), once = new(StringComparer.Ordinal);
        int? min = null, max = null;
        foreach (var item in array)
        {
            ValidationRule? rule;
            try
            {
                rule = item?.Deserialize<ValidationRule>(Json);
            }
            catch (JsonException)
            {
                rule = null;
            }
            if (rule is null || !ComponentId().IsMatch(rule.Id))
                return "each rule's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(rule.Id))
                return $"the id {rule.Id} is used twice.";
            if (!RuleKinds.Contains(rule.Rule))
                return $"a rule must be one of {string.Join(", ", RuleKinds)}.";
            if (rule.Rule != "pattern" && !once.Add(rule.Rule))
                return $"{rule.Rule} is there twice.";
            if (rule.Message is { Length: > 200 })
                return "a rule's message can be at most 200 characters.";
            switch (rule.Rule)
            {
                case "minLength" or "maxLength":
                    if (rule.Length is not (>= 0 and <= 100_000))
                        return $"{rule.Rule} needs a length from 0 to 100,000.";
                    if (rule.Rule == "minLength") min = rule.Length; else max = rule.Length;
                    break;
                case "pattern":
                    if (rule.Pattern is null || !Patterns.Contains(rule.Pattern))
                        return $"a pattern must be one of {string.Join(", ", Patterns)}.";
                    if (rule.Pattern == "custom")
                    {
                        if (string.IsNullOrEmpty(rule.Regex) || rule.Regex.Length > 500)
                            return "a custom pattern needs a regular expression of at most 500 characters.";
                        try
                        {
                            _ = new Regex(rule.Regex, RegexOptions.None, TimeSpan.FromMilliseconds(100));
                        }
                        catch (ArgumentException e)
                        {
                            return $"the pattern {rule.Regex} isn't a regular expression: {e.Message}";
                        }
                    }
                    break;
            }
        }
        return min is { } least && max is { } most && least > most ? "the minimum length is more than the maximum." : null;
    }

    /// <summary>The most options a select has, and the most tags.</summary>
    public const int MaxOptions = 500, MaxTags = 100;

    /// <summary>How deep a checkbox tree goes.</summary>
    public const int MaxTreeDepth = 5;

    private static string? CheckOptions(JsonNode value, bool tree)
    {
        if (value is not JsonArray array)
            return "it must be a list of options.";
        if (array.Count > MaxOptions)
            return $"a select has at most {MaxOptions} options.";
        HashSet<string> values = new(StringComparer.Ordinal);
        Dictionary<string, string?> parents = new(StringComparer.Ordinal);
        foreach (var item in array)
        {
            SelectOption? option;
            try
            {
                option = item?.Deserialize<SelectOption>(Json);
            }
            catch (JsonException)
            {
                option = null;
            }
            if (option is null || option.Value.Length is 0 or > 200 || option.Label.Length > 200)
                return "each option needs a value (at most 200 characters) and a label (at most 200).";
            if (!values.Add(option.Value))
                return $"the value {option.Value} is there twice.";
            if (option.Icon is { Length: > 0 } icon && !IconName().IsMatch(icon))
                return $"{option.Label}'s icon must be a Tabler icon's name, such as check.";
            if (option.Parent is not null && !tree)
                return "options here have no parents.";
            parents[option.Value] = option.Parent;
        }
        // A tree's parents are options in it, and it doesn't loop or go too deep.
        foreach (var (option, parent) in parents.Where(p => p.Value is not null))
        {
            if (!parents.ContainsKey(parent!))
                return $"{option} sits under {parent}, which isn't an option.";
            var depth = 1;
            for (var at = parent; at is not null; at = parents.GetValueOrDefault(at))
            {
                if (at == option || ++depth > MaxTreeDepth)
                    return at == option ? $"{option} sits under itself." : $"a tree goes at most {MaxTreeDepth} deep.";
            }
        }
        return null;
    }

    /// <summary>The most steps a stepped container has.</summary>
    public const int MaxSteps = 12;

    /// <summary>A Columns component's columns (<see cref="PageColumn"/>): 1 to 12, ids unique, widths 1 to 12, auto or fill.</summary>
    private static string? CheckColumnSpans(JsonNode value)
    {
        if (value is not JsonArray array || array.Count == 0)
            return "it must be a list of at least one column.";
        if (array.Count > MaxColumnSpans)
            return $"a Columns component has at most {MaxColumnSpans} columns.";
        static bool IsWidth(JsonNode? width) => width is null
            || (width is JsonValue v && ((v.TryGetValue<int>(out var n) && n is >= 1 and <= 12) || (v.TryGetValue<string>(out var s) && s is "auto" or "fill")));
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var item in array)
        {
            if (item is not JsonObject column || column.Any(p => p.Key is not ("id" or "span" or "tablet" or "phone")))
                return "each column has an id, and its widths: span, tablet and phone.";
            if (AsString(column["id"]) is not { } id || !ComponentId().IsMatch(id))
                return "each column's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(id))
                return $"the id {id} is used twice.";
            if (column["span"] is null || !IsWidth(column["span"]) || !IsWidth(column["tablet"]) || !IsWidth(column["phone"]))
                return "a column's width is 1 to 12 twelfths, auto (as wide as its content) or fill (the rest).";
        }
        return null;
    }

    /// <summary>A hero's slides: at least one, each with its own id and a label, and a background that fits.</summary>
    private static string? CheckSlides(JsonNode value)
    {
        if (value is not JsonArray array || array.Count == 0)
            return "it must be a list of at least one slide.";
        if (array.Count > ComponentCatalog.MaxSlides)
            return $"a hero has at most {ComponentCatalog.MaxSlides} slides.";
        string[] keys = ["id", "label", "background", "color", "image", "fit", "fade", "fadeColor"];
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var item in array)
        {
            if (item is not JsonObject node)
                return "each slide must be an object with an id and a label.";
            if (node.Select(p => p.Key).FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
                return $"a slide has no setting {unknown}.";
            HeroSlide? slide;
            try
            {
                slide = node.Deserialize<HeroSlide>(Json);
            }
            catch (JsonException)
            {
                slide = null;
            }
            if (slide is null || !ComponentId().IsMatch(slide.Id))
                return "each slide's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(slide.Id))
                return $"the id {slide.Id} is used twice.";
            if (string.IsNullOrWhiteSpace(slide.Label) || slide.Label.Length > 100)
                return "each slide needs a label of at most 100 characters.";
            if (slide.Background is not ("none" or "color" or "image"))
                return $"{slide.Label}'s background is none, color or image.";
            if (slide.Color is { } color && !IsColor(color))
                return $"{slide.Label}'s color is one of the theme's ({string.Join(", ", ComponentCatalog.Colors.Select(o => o.Value))}) or #rrggbb.";
            if (slide.FadeColor is { } fadeColor && !IsColor(fadeColor))
                return $"{slide.Label}'s fade color is one of the theme's or #rrggbb.";
            if (slide.Fit is not (null or "cover" or "contain"))
                return $"{slide.Label}'s picture fits as cover or contain.";
            if (slide.Fade is not (null or "none" or "bottom" or "top" or "left" or "right"))
                return $"{slide.Label}'s fade is none, bottom, top, left or right.";
            if (node["image"] is { } image)
            {
                // Its URL is fixed: a slide's settings aren't worked out as expressions.
                if (image is JsonObject source && PageExpressions.Has(source["url"]))
                    return $"{slide.Label}'s picture URL is a fixed address, without {{{{ }}}}.";
                if (CheckSource(image) is { } problem)
                    return $"{slide.Label}'s picture: {problem}";
            }
        }
        return null;
    }

    private static bool IsColor(string color) => ComponentCatalog.Colors.Any(o => o.Value == color) || HexColor().IsMatch(color);

    private static string? CheckSteps(JsonNode value)
    {
        if (value is not JsonArray array || array.Count == 0)
            return "it must be a list of at least one step.";
        if (array.Count > MaxSteps)
            return $"a stepped container has at most {MaxSteps} steps.";
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var item in array)
        {
            ContainerStep? step;
            try
            {
                step = item?.Deserialize<ContainerStep>(Json);
            }
            catch (JsonException)
            {
                step = null;
            }
            if (step is null || !ComponentId().IsMatch(step.Id))
                return "each step's id must be 1 to 40 letters, digits, - or _.";
            if (!ids.Add(step.Id))
                return $"the id {step.Id} is used twice.";
            if (string.IsNullOrWhiteSpace(step.Label) || step.Label.Length > 100)
                return "each step needs a label of at most 100 characters.";
        }
        return null;
    }

    /// <summary>A handler's values that are as they are, never expressions.</summary>
    private static readonly HashSet<string> StaticParams = ["page", "look", "icon", "color", "duration", "newTab", "src", "script", "result"];

    private static void CheckEvents(ComponentType type, PageComponent? component, List<ComponentEventHandler> handlers, string owner,
        ExpressionScope scope, Action<string, string> add)
    {
        var byName = scope.Components;
        var items = scope.Items;
        var variables = scope.Variables;
        HashSet<string> ids = new(StringComparer.Ordinal);
        var where = $"{owner}.events";
        if (Flatten(handlers).Count() > MaxHandlers)
        {
            add(where, $"There are at most {MaxHandlers} event handlers here, with those after an action.");
            return;
        }
        foreach (var handler in handlers)
            CheckHandler(handler, 0);

        void CheckHandler(ComponentEventHandler handler, int level)
        {
            if (!ComponentId().IsMatch(handler.Id) || !ids.Add(handler.Id))
                add(where, "Each event handler needs an id of 1 to 40 letters, digits, - or _, used once.");
            if (level > 0)
            {
                // After an action: no event of its own, and it runs straight away.
                if (handler.Event.Length > 0 || handler.Source is not null)
                    add(where, "A handler after an action has no event of its own.");
                if (handler.Debounce is not null)
                    add(where, "A handler after an action runs straight away, so it has no Debounce.");
            }
            else if (type.Events.FirstOrDefault(e => e.Name == handler.Event) is not { } definition)
            {
                add(where, type.Events.Count == 0
                    ? $"A {type.Label.ToLowerInvariant()} has no events."
                    : $"A {type.Label.ToLowerInvariant()} has no event {handler.Event}. It has {string.Join(", ", type.Events.Select(e => e.Name))}.");
                return;
            }
            else if (definition.Source == ComponentCatalog.HtmlActionSource)
            {
                // Any data-action's name, or none for every click.
                if (handler.Source is not null && !ActionName().IsMatch(handler.Source))
                    add(where, $"{handler.Event}'s data-action is a name of letters, digits, - and _ (at most 50).");
            }
            else if (definition.Source is { } list)
            {
                var parts = component?.Props.GetValueOrDefault(list) as JsonArray
                    ?? ComponentCatalog.Find(component?.Type ?? "")?.Property(list)?.Default as JsonArray ?? [];
                var part = list switch { "footerButtons" => "footer button", "buttons" => "button", "slides" => "slide", _ => "menu item" };
                // A hero's click can be any slide's (no source).
                if (!(list == "slides" && handler.Source is null) && !parts.Any(b => AsString(b?["id"]) == handler.Source && b?["divider"]?.GetValue<bool>() != true))
                    add(where, $"{handler.Event} needs a {part} to listen to; there's none with the id {handler.Source}.");
            }
            else if (handler.Source is not null)
            {
                add(where, $"{handler.Event} isn't from a part of the {type.Label.ToLowerInvariant()}, so it takes no source.");
            }
            if (handler.Debounce is { } wait && (wait < 0 || wait > MaxDebounce))
                add(where, $"Debounce is 0 to {MaxDebounce:N0} milliseconds.");
            if (handler.When is { Length: > 0 } when && PageExpressions.Check(when, scope, true) is { } whenProblem)
                add(where, $"Only when: {whenProblem}");
            // Values with expressions: they read, with what the handler can read. Set variable's
            // value for a variable that isn't text is one expression.
            foreach (var (key, value) in handler.Params.Where(p => !StaticParams.Contains(p.Key)))
            {
                var whole = handler.Action == ComponentCatalog.SetVariable && key == "value"
                    && variables.FirstOrDefault(v => v.Name == handler.Target) is { Type: not "text" };
                var texts = value is JsonObject map ? map.Select(v => v.Value) : [value];
                foreach (var text in texts.Where(PageExpressions.Has).Select(AsString))
                    if (PageExpressions.Check(text!, scope, whole) is { } problem)
                        add(where, $"Its {key}: {problem}");
            }
            var action = ComponentCatalog.ActionTypes.FirstOrDefault(a => a.Name == handler.Action);
            if (handler.OnSuccess.Count + handler.OnFailure.Count > 0)
            {
                if (level >= MaxHandlerDepth - 1)
                    add(where, $"Handlers after an action go at most {MaxHandlerDepth - 1} deep.");
                else
                {
                    if (handler.OnFailure.Count > 0 && action is { CanFail: false })
                        add(where, $"{action.Label} can't fail, so it has no handlers for when it does.");
                    foreach (var next in handler.OnSuccess.Concat(handler.OnFailure))
                        CheckHandler(next, level + 1);
                }
            }
            if (action is null)
            {
                add(where, $"There's no action {handler.Action}. Gears has {string.Join(", ", ComponentCatalog.Actions)}.");
                return;
            }
            if (action.Name != ComponentCatalog.ControlComponent)
            {
                CheckAction(action, handler, where, items, variables, add);
                return;
            }
            // A component by name, or a data item it can read.
            string targetName;
            ComponentType? targetType;
            if (handler.Target is not null && byName.TryGetValue(handler.Target, out var target))
                (targetName, targetType) = (target.Name, ComponentCatalog.Find(target.Type));
            else if (handler.Target is not null && items.FirstOrDefault(i => i.Name == handler.Target) is { } item)
                (targetName, targetType) = (item.Name, ComponentCatalog.DataItemType);
            else
            {
                add(where, $"There's no component or data item named {handler.Target} to control here.");
                return;
            }
            if (targetType?.Methods.FirstOrDefault(m => m.Name == handler.Method) is not { } method)
            {
                add(where, $"{targetName} has no method {handler.Method}.");
                return;
            }
            if (method.Name == SetRecord && items.FirstOrDefault(i => i.Name == targetName) is { } set && !(set.IsRecord && !set.IsChild))
            {
                add(where, set.IsChild
                    ? $"{targetName} is a child item: its record is its parent's to choose. Set the parent's record."
                    : $"{targetName} is a {KindLabel(set.Kind)} item: only a Record item has a record to set.");
                return;
            }
            foreach (var parameter in method.Parameters.Where(p => p.Required && handler.Params.GetValueOrDefault(p.Name) is null))
                add(where, $"{targetName}.{method.Name} needs {parameter.Label.ToLowerInvariant()}.");
            foreach (var name in handler.Params.Keys.Where(k => method.Parameters.All(p => p.Name != k)))
                add(where, $"{targetName}.{method.Name} takes no {name}.");
        }
    }

    /// <summary>A Record item's method choosing the record it reads.</summary>
    public const string SetRecord = "setRecord";

    /// <summary>An action's target and values (Control component's are its method's).</summary>
    private static void CheckAction(ActionDefinition action, ComponentEventHandler handler, string where, IReadOnlyList<DataItem> items,
        IReadOnlyList<PageVariable> variables, Action<string, string> add)
    {
        if (action.Target is null && handler.Target is not null)
            add(where, $"{action.Label} has no target.");
        if (handler.Method is not null)
            add(where, $"{action.Label} calls no method.");
        foreach (var parameter in action.Parameters.Where(p => p.Required && handler.Params.GetValueOrDefault(p.Name) is null))
            add(where, $"{action.Label} needs {parameter.Label.ToLowerInvariant()}.");
        foreach (var name in handler.Params.Keys.Where(k => action.Parameters.All(p => p.Name != k)))
            add(where, $"{action.Label} takes no {name}.");
        string? Text(string key) => AsString(handler.Params.GetValueOrDefault(key));
        void Within(string key, int most)
        {
            if (handler.Params.GetValueOrDefault(key) is { } value && AsString(value) is not { } text)
                add(where, $"{action.Label}'s {key} must be text.");
            else if (Text(key) is { } t && t.Length > most)
                add(where, $"{action.Label}'s {key} must be at most {most:N0} characters.");
        }
        switch (action.Name)
        {
            case ComponentCatalog.RefreshData:
                if (handler.Target is null || items.All(i => i.Name != handler.Target))
                    add(where, $"There's no data item named {handler.Target} to refresh here.");
                break;
            case ComponentCatalog.SetVariable:
                if (variables.FirstOrDefault(v => v.Name == handler.Target) is not { } variable)
                    add(where, $"There's no page variable named {handler.Target}.");
                else if (handler.Params.GetValueOrDefault("value") is { } value && !PageExpressions.Has(value) && VariableProblem(variable.Type, value) is { } problem)
                    add(where, $"{variable.Name}'s value {problem}");
                break;
            case ComponentCatalog.RunScript:
                // Blank (a missing one is reported as any value an action needs is).
                if (Text("script") is { } script && string.IsNullOrWhiteSpace(script))
                    add(where, "Run script needs script.");
                Within("script", ComponentCatalog.MaxScript);
                if (Text("result") is { Length: > 0 } into && variables.All(v => v.Name != into || v.Input))
                    add(where, $"Run script's result goes in a variable; there's no variable named {into}.");
                break;
            case ComponentCatalog.RunAutomation:
                if (Text("kind") is { } automationKind && automationKind is not ("pipeline" or "workflow"))
                    add(where, "Run automation runs a pipeline or a workflow.");
                if (Text("name") is { } automation && (string.IsNullOrWhiteSpace(automation) || automation.Length > 64))
                    add(where, "Run automation needs the automation's name.");
                if (Text("result") is { Length: > 0 } resultInto)
                {
                    if (variables.All(v => v.Name != resultInto || v.Input))
                        add(where, $"Run automation's result goes in a variable; there's no variable named {resultInto}.");
                    if (Text("kind") == "pipeline")
                        add(where, "A pipeline gives no result: it starts, and its items go on in the Worker.");
                }
                Within("model", 200);
                break;
            case ComponentCatalog.GoTo:
                var page = Text("page");
                var url = Text("url");
                if (string.IsNullOrEmpty(page) == string.IsNullOrEmpty(url))
                    add(where, "Go to opens a page of the app or a URL: one of them.");
                if (page is { Length: > 0 } && !IsValidPageName(page))
                    add(where, $"{page} isn't a page's name.");
                if (url is { Length: > 0 } && !url.Contains("{{", StringComparison.Ordinal) && !(url.Length <= 2000 && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal))))
                    add(where, "Go to's URL must start with https://, or be a path on the app (/…).");
                if (handler.Params.GetValueOrDefault("newTab") is { } newTab && !(newTab is JsonValue t && t.TryGetValue<bool>(out _)))
                    add(where, "Go to's new tab is on or off.");
                if (handler.Params.GetValueOrDefault("values") is { } values
                    && !(values is JsonObject map && map.Count <= MaxParams && map.All(v => v.Value is JsonValue && v.Value.ToJsonString().Length <= 500)))
                    add(where, $"Go to's address values must be at most {MaxParams} names and values.");
                if (handler.Params.ContainsKey("values") && string.IsNullOrEmpty(page))
                    add(where, "Address values go with a page of the app.");
                break;
            case ComponentCatalog.ShowNotification:
                Within("title", 200);
                Within("message", 1000);
                if (string.IsNullOrWhiteSpace(Text("title")) && string.IsNullOrWhiteSpace(Text("message")))
                    add(where, "Show notification needs a title or a message.");
                var notificationLook = handler.Params.GetValueOrDefault("look") is { } look ? AsString(look) ?? "" : "neutral";
                if (!ComponentCatalog.NotificationLooks.Contains(notificationLook))
                    add(where, $"A notification looks {string.Join(", ", ComponentCatalog.NotificationLooks)}.");
                if (notificationLook != "custom" && (handler.Params.ContainsKey("icon") || handler.Params.ContainsKey("color")))
                    add(where, "Only a custom notification has its own icon and color.");
                if (handler.Params.GetValueOrDefault("icon") is { } icon && !(AsString(icon) is { } iconName && IconName().IsMatch(iconName)))
                    add(where, "A notification's icon must be a Tabler icon's name, such as check.");
                if (handler.Params.GetValueOrDefault("color") is { } color
                    && !(AsString(color) is { } colorName && (ComponentCatalog.Colors.Any(o => o.Value == colorName) || HexColor().IsMatch(colorName))))
                    add(where, $"A notification's color is one of {string.Join(", ", ComponentCatalog.Colors.Select(o => o.Value))}, or #rrggbb.");
                if (handler.Params.GetValueOrDefault("duration") is { } duration
                    && !(duration is JsonValue d && d.TryGetValue<int>(out var seconds) && ComponentCatalog.NotificationDurations.Contains(seconds)))
                    add(where, "A notification stays 3, 5 or 10 seconds, or 0 (until it's closed).");
                break;
            case ComponentCatalog.Confirm:
                Within("title", 200);
                Within("message", 1000);
                Within("okLabel", 50);
                Within("cancelLabel", 50);
                break;
            case ComponentCatalog.CopyToClipboard:
                Within("text", 5000);
                break;
            case ComponentCatalog.Download:
                if (handler.Params.GetValueOrDefault("src") is { } src && CheckSource(src) is { } wrong)
                    add(where, $"Download's file: {wrong}");
                Within("fileName", 200);
                break;
        }
    }

    /// <summary>Whether a value is a real date written YYYY-MM-DD.</summary>
    private static bool IsDate(JsonNode value)
        => AsString(value) is { Length: 10 } text && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    // ---- HTML, CSS and iframes ----

    /// <summary>The most fields a List or Grid view offers as filters, or as sort choices.</summary>
    public const int MaxFields = 10;

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,99}$")]
    private static partial Regex FieldName();

    /// <summary>The most characters an HTML component's HTML (or CSS) has.</summary>
    public const int MaxHtml = 50_000;

    private static readonly string[] RefusedTags = ["script", "form", "iframe", "frame", "frameset", "object", "embed", "applet", "base", "meta", "link", "input", "select", "textarea", "noscript"];
    private static readonly string[] UrlAttributes = ["href", "src", "srcset", "action", "formaction", "xlink:href", "poster", "background", "data"];

    /// <summary>
    /// What an HTML component's HTML has that the app would drop (it's cleaned before it's drawn, so
    /// a page doesn't keep what won't show): scripts, forms, frames, objects and embeds, <c>on…</c>
    /// attributes, and addresses that aren't https, a path on the app, #… or mailto:. Values from
    /// expressions are checked when they're drawn. <see langword="null"/> when it's fine.
    /// </summary>
    public static string? HtmlProblem(string html)
    {
        // Expressions aside: their values are escaped when they're drawn, and an address that starts
        // with one is checked then.
        var text = Expression().Replace(html, "");
        foreach (Match tag in HtmlTag().Matches(text))
        {
            var name = tag.Groups[1].Value.ToLowerInvariant();
            if (name == "style")
                return "its styles go in CSS, not <style>.";
            if (RefusedTags.Contains(name))
                return $"it can't have <{name}>: no scripts, forms, frames, objects or embeds.";
            var attributes = HtmlAttribute().Matches(tag.Groups[2].Value).Select(a => (Key: a.Groups[1].Value.ToLowerInvariant(),
                Value: System.Net.WebUtility.HtmlDecode(a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Success ? a.Groups[4].Value : a.Groups[5].Value).Trim())).ToList();
            if (attributes.FirstOrDefault(a => a.Key.StartsWith("on", StringComparison.Ordinal)).Key is { } handler)
                return $"<{name}> can't have {handler}: scripts come with custom components. A button can name what it does with data-action.";
            foreach (var (key, value) in attributes)
            {
                if (UrlAttributes.Contains(key) && value.Length > 0 && value[0] != '' && !SafeAddress(value) && !(key == "srcset" && value.Split(',').All(s => SafeAddress(s.Trim().Split(' ')[0]))))
                    return $"<{name}>'s {key} must be an https address, a path on the app (/…), #… or mailto: ({Shorten(value)} isn't).";
                if (key == "style" && CssProblem(value) is { } style)
                    return $"<{name}>'s style: {style}";
            }
        }
        return null;
    }

    /// <summary>What CSS has that isn't allowed: @import, and addresses that aren't https or the app's own.</summary>
    public static string? CssProblem(string css)
    {
        if (css.Contains("@import", StringComparison.OrdinalIgnoreCase))
            return "it can't @import other style sheets.";
        if (css.Contains("expression(", StringComparison.OrdinalIgnoreCase) || css.Contains("javascript:", StringComparison.OrdinalIgnoreCase))
            return "it can't run scripts.";
        foreach (Match url in CssUrl().Matches(css))
        {
            var address = url.Groups[1].Value.Trim().Trim('"', '\'').Trim();
            if (!SafeAddress(address) || address.StartsWith('#') || address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                return $"url() must be an https address or a path on the app ({Shorten(address)} isn't).";
        }
        return null;
    }

    private static bool SafeAddress(string value)
        => value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal))
           || value.StartsWith('#') || value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    private static string Shorten(string value) => value.Length > 40 ? value[..40] + "…" : value;

    /// <summary>Whether an iframe's address is https or a path on the app (an expression's value is checked when it's shown).</summary>
    private static string? IframeProblem(string url)
        => url.Contains("{{", StringComparison.Ordinal) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal))
            ? null
            : "it must start with https://, or be a path on the app (/…).";

    /// <summary>
    /// A page's iframes against the project's allowed domains (<see cref="Ternary.Gears.Views.AppApplication.FrameDomains"/>;
    /// <see langword="null"/>: any). A path on the app is always allowed; a site must be a domain on
    /// the list or under one, and can't come from an expression.
    /// </summary>
    public static List<PageIssue> CheckFrameDomains(PageDocument page, IReadOnlyCollection<string>? domains)
    {
        List<PageIssue> issues = [];
        if (domains is null)
            return issues;
        foreach (var (frame, _) in All(page).Where(c => c.Component.Type == "iframe"))
        {
            var url = AsString(frame.Props.GetValueOrDefault("url")) ?? AsString(ComponentCatalog.Find("iframe")!.Property("url")!.Default) ?? "";
            if (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal))
                continue;
            var host = HostOf(url);
            if (host is null)
                issues.Add(new(page.Name, $"{frame.Name}.url", "With allowed domains on (the project's settings), an iframe's site is written out, not from an expression."));
            else if (!domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal)))
                issues.Add(new(page.Name, $"{frame.Name}.url", $"{host} isn't one of the sites iframes may show (the project's settings: {string.Join(", ", domains)})."));
        }
        return issues;
    }

    /// <summary>An https address's host, lower case; <see langword="null"/> when it isn't written out before any expression.</summary>
    public static string? HostOf(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = url[8..];
        var end = rest.IndexOfAny(['/', '?', '#']);
        var host = (end < 0 ? rest : rest[..end]).Split(':')[0].ToLowerInvariant();
        return host.Length == 0 || host.Contains("{{", StringComparison.Ordinal) || host.Contains('@') ? null : host;
    }

    /// <summary>Whether a domain is written as an allowed-domains list takes it: example.com, maps.example.org.</summary>
    public static bool IsDomain(string domain) => Domain().IsMatch(domain);

    [GeneratedRegex(@"\{\{.*?\}\}", RegexOptions.Singleline)]
    private static partial Regex Expression();

    [GeneratedRegex(@"<\s*([A-Za-z][A-Za-z0-9:-]*)((?:[^>""']|""[^""]*""|'[^']*')*)>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"([^\s=/>""']+)(?:\s*=\s*(?:""()([^""]*)""|'([^']*)'|([^\s>]+)))?")]
    private static partial Regex HtmlAttribute();

    [GeneratedRegex(@"url\(\s*([^)]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,50}$")]
    private static partial Regex ActionName();

    [GeneratedRegex(@"^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex Domain();

    /// <summary>Whether a value is a time of day, 24-hour: HH:mm or HH:mm:ss.</summary>
    private static bool IsTime(JsonNode value)
        => AsString(value) is { } text && TimeOfDay().IsMatch(text);

    /// <summary>Whether a value is a real moment in UTC: YYYY-MM-DDTHH:mm(:ss(.fff))Z.</summary>
    private static bool IsDateTime(JsonNode value)
        => AsString(value) is { Length: >= 17 and <= 24 } text
           && System.DateTime.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFF'Z'"],
               CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _);

    [GeneratedRegex(@"^([01]\d|2[0-3]):[0-5]\d(:[0-5]\d)?$")]
    private static partial Regex TimeOfDay();

    private static string? InRange(double number, PropertyDefinition property)
        => (property.Min is { } min && number < min) || (property.Max is { } max && number > max)
            ? $"it must be from {property.Min:0.##} to {property.Max:0.##}."
            : null;

    private static string? AsString(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    /// <summary>A property's value as text; <see langword="null"/> when it isn't text.</summary>
    public static string? Text(Dictionary<string, JsonNode?> props, string key) => AsString(props.GetValueOrDefault(key));

    #endregion

    /// <summary>Leaves empty lists and dictionaries out of the files.</summary>
    private static void SkipEmptyCollections(JsonTypeInfo info)
    {
        foreach (var property in info.Properties)
        {
            // Setting ShouldSerialize replaces the ignore-when-null check, so null is skipped here too.
            if (property.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(property.PropertyType)
                && !typeof(JsonNode).IsAssignableFrom(property.PropertyType))
                property.ShouldSerialize = (_, value) => value is not (null or ICollection { Count: 0 });
        }
    }

    [GeneratedRegex(@"^[\p{L}\p{Nd}][\p{L}\p{Nd} _-]{0,79}$")]
    private static partial Regex PageName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,63}$")]
    private static partial Regex ComponentName();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex ComponentId();


    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex IconName();

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();

    [GeneratedRegex(@"^(\d{1,5}(?:\.\d{1,2})?)(px|%)$")]
    private static partial Regex CustomSize();
}
