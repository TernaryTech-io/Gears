using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Ternary.Gears.Views;

namespace Ternary.Gears.Pages;

/// <summary>A problem with a page.</summary>
/// <param name="Page">The page's name.</param>
/// <param name="Path">Where in it, such as <c>sidePanel1.width</c>; empty for the whole page.</param>
/// <param name="Message">What's wrong, for people.</param>
public sealed record PageIssue(string Page, string Path, string Message);

/// <summary>Reads, writes and checks Page Builder pages against <see cref="ComponentCatalog"/>.</summary>
public static partial class PageRules
{
    /// <summary>The file format's version.</summary>
    public const int Version = 1;

    /// <summary>The folder pages are stored in, relative to the repository.</summary>
    public const string Folder = ".gears/pages";

    /// <summary>The most components a page holds, frames included.</summary>
    public const int MaxComponents = 1000;

    /// <summary>How deep containers nest.</summary>
    public const int MaxDepth = 8;

    /// <summary>The most buttons in a panel's footer.</summary>
    public const int MaxFooterButtons = 6;

    /// <summary>The most rows a component spans.</summary>
    public const int MaxRows = 2000;

    /// <summary>Names kept for expressions (phase 2), so no component can take them.</summary>
    public static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "page", "app", "user", "query", "queries", "utils", "self", "event", "this", "true", "false", "null" };

    /// <summary>How page files are written: camelCase, indented, without empty values or empty lists.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipEmptyCollections } }
    };

    /// <summary>The file a page is stored in, relative to the repository.</summary>
    public static string PathOf(string name) => $"{Folder}/{name}.json";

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
            return page;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new GearsException(GearsError.Validation, $"{file} isn't a page: {e.Message}", e);
        }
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
                    foreach (var child in Walk(children, type?.Slots.FirstOrDefault(s => s.Name == slot)?.Layout ?? SlotLayout.Grid))
                        yield return child;
            }
        }
        return Walk(page.Components, SlotLayout.Grid).Concat(Walk(page.Frames, null));
    }

    #region Validation

    /// <summary>Everything wrong with <paramref name="page"/>; empty when it's fine.</summary>
    public static List<PageIssue> Validate(PageDocument page)
    {
        List<PageIssue> issues = [];
        void Add(string path, string message) => issues.Add(new(page.Name, path, message));

        if (!ViewRules.IsValidName(page.Name))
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
        CheckEvents(pageType, null, page.Events, "page", byName, Add);

        // The canvas, then the frames.
        CheckSlot(page.Components, SlotLayout.Grid, "canvas", 1, byName, Add);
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
        return issues;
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
            else if (child.Layout is { } at && (at.X != 0 || at.W != ComponentCatalog.Columns || at.Y != 0 || at.H is < 0 or > MaxRows))
            {
                add(child.Name, $"In {where} components stack full width; only a height (in rows) can be set.");
            }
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
        CheckEvents(type, component, component.Events, component.Name, byName, add);
        foreach (var (slot, children) in component.Slots)
        {
            if (type.Slots.FirstOrDefault(s => s.Name == slot) is not { } definition)
            {
                add(component.Name, type.Slots.Count == 0
                    ? $"A {type.Label.ToLowerInvariant()} doesn't hold components."
                    : $"A {type.Label.ToLowerInvariant()} has no {slot}.");
                continue;
            }
            CheckSlot(children, definition.Layout, component.Name, depth + 1, byName, add);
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
            if (CheckValue(property, value) is { } problem)
                add($"{owner}.{key}", $"{property.Label}: {problem}");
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
                return InRange(value.GetValue<double>(), property);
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
            default:
                return null;
        }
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

    private static void CheckEvents(ComponentType type, PageComponent? component, List<ComponentEventHandler> handlers, string owner,
        Dictionary<string, PageComponent> byName, Action<string, string> add)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            var where = $"{owner}.events";
            if (!ComponentId().IsMatch(handler.Id) || !ids.Add(handler.Id))
                add(where, "Each event handler needs an id of 1 to 40 letters, digits, - or _, used once.");
            if (type.Events.FirstOrDefault(e => e.Name == handler.Event) is not { } definition)
            {
                add(where, type.Events.Count == 0
                    ? $"A {type.Label.ToLowerInvariant()} has no events."
                    : $"A {type.Label.ToLowerInvariant()} has no event {handler.Event}. It has {string.Join(", ", type.Events.Select(e => e.Name))}.");
                continue;
            }
            if (definition.Source == "button")
            {
                var buttons = component?.Props.GetValueOrDefault("footerButtons") as JsonArray ?? [];
                if (!buttons.Any(b => AsString(b?["id"]) == handler.Source))
                    add(where, $"{handler.Event} needs a footer button to listen to; there's none with the id {handler.Source}.");
            }
            else if (handler.Source is not null)
            {
                add(where, $"{handler.Event} isn't from a part of the {type.Label.ToLowerInvariant()}, so it takes no source.");
            }
            if (handler.Action != ComponentCatalog.ControlComponent)
            {
                add(where, $"There's no action {handler.Action}. Phase 1 has {string.Join(", ", ComponentCatalog.Actions)}.");
                continue;
            }
            if (handler.Target is null || !byName.TryGetValue(handler.Target, out var target))
            {
                add(where, $"There's no component named {handler.Target} to control.");
                continue;
            }
            var targetType = ComponentCatalog.Find(target.Type);
            if (targetType?.Methods.FirstOrDefault(m => m.Name == handler.Method) is not { } method)
            {
                add(where, $"{target.Name} has no method {handler.Method}.");
                continue;
            }
            foreach (var parameter in method.Parameters.Where(p => p.Required && handler.Params.GetValueOrDefault(p.Name) is null))
                add(where, $"{target.Name}.{method.Name} needs {parameter.Label.ToLowerInvariant()}.");
            foreach (var name in handler.Params.Keys.Where(k => method.Parameters.All(p => p.Name != k)))
                add(where, $"{target.Name}.{method.Name} takes no {name}.");
        }
    }

    private static string? InRange(double number, PropertyDefinition property)
        => (property.Min is { } min && number < min) || (property.Max is { } max && number > max)
            ? $"it must be from {property.Min:0.##} to {property.Max:0.##}."
            : null;

    private static string? AsString(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static string? Text(Dictionary<string, JsonNode?> props, string key) => AsString(props.GetValueOrDefault(key));

    #endregion

    /// <summary>Leaves empty lists and dictionaries out of the files.</summary>
    private static void SkipEmptyCollections(JsonTypeInfo info)
    {
        foreach (var property in info.Properties)
        {
            if (property.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(property.PropertyType)
                && !typeof(JsonNode).IsAssignableFrom(property.PropertyType))
                property.ShouldSerialize = (_, value) => value is not ICollection { Count: 0 };
        }
    }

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
