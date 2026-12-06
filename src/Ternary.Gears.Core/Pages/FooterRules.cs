namespace Ternary.Gears.Pages;

/// <summary>
/// The Application's footer (<c>.gears/footer.json</c>): one under every page while the theme turns
/// it on (<see cref="Views.AppTheme.Footer"/>), unless a page turns it off (its <c>footer</c>
/// property). It's built in the Page Builder as a page, in a file of its own so no page's name
/// clashes with it, and holds components only: text, pictures, links and containers for them, with
/// no data, variables, address values, frames or event handlers.
/// </summary>
public static class FooterRules
{
    /// <summary>Its file.</summary>
    public const string Path = ".gears/footer.json";

    /// <summary>The name it has as a page.</summary>
    public const string Name = "Footer";

    /// <summary>The page properties it has; a page's others (title, address, icon…) aren't its.</summary>
    public static readonly IReadOnlySet<string> Props = new HashSet<string>(StringComparer.Ordinal) { "padding" };

    /// <summary>The component types it can hold: those that show something without data or handlers.</summary>
    public static readonly IReadOnlySet<string> Types = new HashSet<string>(StringComparer.Ordinal)
    {
        ComponentCatalog.ColumnsType, "container", "collapsibleContainer", "tabbedContainer",
        "text", "textBlock", "image", "circularImage", "icon", "html", "iframe", "divider", "link"
    };

    /// <summary>Reads the footer's file.</summary>
    /// <exception cref="GearsException">It isn't a page.</exception>
    public static PageDocument Parse(string json)
    {
        var footer = PageRules.Parse(json, Path);
        footer.Name = Name;
        return footer;
    }

    /// <summary>
    /// What's wrong with a footer: what's wrong with it as a page, and anything a footer doesn't
    /// hold (a page's own properties, data, variables, address values, frames, handlers, or a
    /// component type that needs them).
    /// </summary>
    public static List<PageIssue> Validate(PageDocument footer)
    {
        footer.Name = Name;
        List<PageIssue> issues = PageRules.Validate(footer);
        void Add(string path, string message) => issues.Add(new(Name, path, message));
        foreach (var key in footer.Props.Keys.Where(k => !Props.Contains(k)))
            Add($"page.{key}", $"The footer has no {key}: it's a page's own.");
        if (footer.Data.Count > 0)
            Add("data", "The footer holds components only, not data items.");
        if (footer.Variables.Count > 0)
            Add("variables", "The footer holds components only, not variables.");
        if (footer.Params.Count > 0)
            Add("params", "The footer has no address, so no address values.");
        if (footer.Frames.Count > 0)
            Add("frames", "The footer holds components only, not side, modal or split panels.");
        if (footer.Events.Count > 0)
            Add("page.events", "The footer holds components only, not event handlers.");
        foreach (var (component, _) in PageRules.All(footer))
        {
            if (!Types.Contains(component.Type))
                Add(component.Name, $"A footer can't hold a {ComponentCatalog.Find(component.Type)?.Label.ToLowerInvariant() ?? component.Type}: only text, pictures, links and containers for them.");
            if (component.Events.Count > 0)
                Add($"{component.Name}.events", "The footer holds components only, not event handlers. A link goes to a page or a URL by itself.");
            if (component.Props.GetValueOrDefault("filters") is System.Text.Json.Nodes.JsonArray { Count: > 0 })
                Add($"{component.Name}.filters", "The footer reads no data, so its containers have no filters.");
        }
        return issues;
    }
}
