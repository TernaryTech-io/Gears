using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Pages;

/// <summary>
/// How a page looks, beyond whether it's right (AI-Build-Quality-Plan step 3): what makes a page look
/// unfinished, said so the AI fixes it. Warnings, never reasons to refuse a page:
/// <list type="bullet">
/// <item>a chart or table loose on a page of several, not in a container with a title;</item>
/// <item>a text made a heading (bold, or #) just above a chart or table, standing in for a container's title;</item>
/// <item>a relation's or dataset's key shown as it is (a table's column without a relation or tag format, a text reading it);</item>
/// <item>a record's page that doesn't place its model's details or form module;</item>
/// <item>a filter on a dataset's key with a value the dataset hasn't;</item>
/// <item>a table that shows every field (no columns chosen) of a model with keys;</item>
/// <item>a page of charts (three or more: a dashboard) with no stat or trend cards.</item>
/// </list>
/// </summary>
public static partial class PageDesign
{
    private static readonly HashSet<string> Tables = new(StringComparer.Ordinal) { "table", "advancedTable", "editableTable" };
    private static readonly HashSet<string> Cards = new(StringComparer.Ordinal) { "statCard", "trendCard" };

    /// <summary>What to change so <paramref name="page"/> looks finished, read against <paramref name="document"/>'s models and datasets.</summary>
    public static List<string> Warnings(PageDocument page, ModelDocument document)
    {
        List<string> warnings = [];
        // Every component with whether it's in a container (a card or tabs) and its siblings, the page's own included.
        List<(PageComponent Component, bool Contained, List<PageComponent> Siblings)> all = [];
        void Walk(List<PageComponent> components, bool contained)
        {
            foreach (var component in components)
            {
                all.Add((component, contained, components));
                var inside = contained || ComponentCatalog.Containers.Contains(component.Type) || component.Type == ComponentCatalog.Module;
                foreach (var children in component.Slots.Values)
                    Walk(children, inside);
            }
        }
        Walk(page.Components, false);
        Walk(page.Frames, true);
        bool IsChart(PageComponent c) => ComponentCatalog.Find(c.Type)?.Group == "Charts";
        bool IsData(PageComponent c) => IsChart(c) || Tables.Contains(c.Type);

        // Loose charts and tables, on a page of several.
        var data = all.Where(x => IsData(x.Component)).ToList();
        if (data.Count > 1)
            foreach (var (component, _, _) in data.Where(x => !x.Contained))
                warnings.Add($"{component.Name} is loose on the page: put it in a container with a title (in a row of columns), so it reads as a card.");

        // A text standing in for a title, just above a chart or table.
        foreach (var (text, _, siblings) in all.Where(x => x.Component.Type == "text"))
        {
            var value = Text(text, "value");
            if (value is null || !HeadingLike().IsMatch(value) || text.Layout is not { } at)
                continue;
            var below = siblings.FirstOrDefault(s => IsData(s) && s.Layout is { } l && l.Y == at.Y + at.H && l.X < at.X + at.W && at.X < l.X + l.W);
            if (below is not null)
                warnings.Add($"{text.Name} is a heading over {below.Name}: put {below.Name} in a container titled \"{Plain(value)}\" instead.");
        }

        // Keys shown as they are.
        var keys = KeysOf(page, document);
        foreach (var (component, _, _) in all)
        {
            if (Tables.Contains(component.Type) && component.Props.GetValueOrDefault("columns") is not JsonArray { Count: > 0 } && keys.Count > 0
                && component.Props.GetValueOrDefault("data")?["item"]?.GetValue<string>() is { } read
                && page.Data.FirstOrDefault(d => d.Name == read)?.Model is { } shown
                && document.Models.FirstOrDefault(m => m.Name == shown && m.Source is null) is { } shownModel
                && ModelMapper.ForeignKeysOf(document, shownModel).Select(k => k.Name).ToList() is { Count: > 0 } shownKeys)
                warnings.Add($"{component.Name} shows every field, ids included: choose its columns, labelled, with \"format\": \"relation\" (or \"tag\") for {string.Join(", ", shownKeys)}.");
            if (Tables.Contains(component.Type) && component.Props.GetValueOrDefault("columns") is JsonArray columns)
                foreach (var column in columns.OfType<JsonObject>())
                    if (column["field"]?.GetValue<string>() is { } field && keys.Contains(field) && column["hidden"]?.GetValue<bool>() != true
                        && column["format"]?.GetValue<string>() is not ("relation" or "tag"))
                        warnings.Add($"{component.Name} shows {field} as an id: give its column \"format\": \"relation\" (or \"tag\" for a status).");
            foreach (var prop in new[] { "value", "label", "title" })
                if (Text(component, prop) is { } text)
                    foreach (Match match in KeyRead().Matches(text))
                        if (keys.Contains(match.Groups[1].Value))
                            warnings.Add($"{component.Name} shows {match.Groups[1].Value}, an id: show the record in a table column with \"format\": \"relation\", or the model's details module.");
        }

        // A record's page without its model's modules.
        if (page.Data.FirstOrDefault(d => d.IsRecord && !d.IsChild && !string.IsNullOrEmpty(d.Model)) is { } record)
        {
            var modules = all.Where(x => x.Component.Type == ComponentCatalog.Module).Select(x => Text(x.Component, "module")).OfType<string>().ToList();
            var own = new[] { ModelForms.NameOf(record.Model!, ModelForms.Details), ModelForms.NameOf(record.Model!, ModelForms.Form) };
            if (!modules.Any(m => own.Contains(m, StringComparer.OrdinalIgnoreCase)))
                warnings.Add($"{page.Name} is {record.Model}'s page but doesn't place \"{own[0]}\" (or \"{own[1]}\"): show the record with it, in the first tab, rather than with fields of its own.");
        }

        // Components' dataset filters with values the dataset hasn't.
        foreach (var (component, _, binding) in PageRules.Bindings(page))
        {
            if (page.Data.FirstOrDefault(d => d.Name == binding.Item)?.Model is not { } read
                || document.Models.FirstOrDefault(m => m.Name == read && m.Source is null) is not { } model)
                continue;
            var datasetKeys = ModelMapper.ForeignKeysOf(document, model).Where(k => document.Datasets.Any(d => d.Name == k.Target)).ToDictionary(k => k.Name, k => k.Target);
            foreach (var filter in binding.Filters.Where(f => datasetKeys.ContainsKey(f.Field) && string.IsNullOrEmpty(f.Component) && string.IsNullOrEmpty(f.Expression)))
            {
                var dataset = document.Datasets.First(d => d.Name == datasetKeys[filter.Field]);
                var known = dataset.Values.SelectMany(v => new[] { v.Value, v.Display }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var value in new[] { filter.Value }.Concat(filter.Values ?? []).OfType<string>().Where(v => v.Length > 0 && !known.Contains(v.Trim()) && !Hex().IsMatch(v)))
                    warnings.Add($"{component.Name} filters {filter.Field} on \"{value}\", which isn't one of {dataset.Name}'s values ({string.Join(", ", dataset.Values.Select(v => v.Value))}): it matches nothing.");
            }
        }

        // A dashboard (three charts or more) with no cards.
        if (all.Count(x => IsChart(x.Component)) >= 3 && !all.Any(x => Cards.Contains(x.Component.Type)))
            warnings.Add($"{page.Name} has charts but no cards: start it with a row of 3 or 4 stat or trend cards (the totals that matter most).");

        return [.. warnings.Distinct()];
    }

    /// <summary>The page's models' keys to other records and datasets, by name (CustomerId, StatusId).</summary>
    private static HashSet<string> KeysOf(PageDocument page, ModelDocument document)
    {
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (var name in page.Data.Select(d => d.Model).OfType<string>().Distinct())
            if (document.Models.FirstOrDefault(m => m.Name == name && m.Source is null) is { } model)
                foreach (var key in ModelMapper.ForeignKeysOf(document, model))
                    keys.Add(key.Name);
        return keys;
    }

    private static string? Text(PageComponent component, string prop)
        => component.Props.GetValueOrDefault(prop) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string Plain(string heading) => heading.Trim().TrimStart('#').Replace("**", "").Trim();

    /// <summary>A heading: one short line, bold all through or starting with #.</summary>
    [GeneratedRegex(@"^\s*(#{1,6}\s+[^\n]{1,80}|\*\*[^*\n]{1,80}\*\*)\s*$")]
    private static partial Regex HeadingLike();

    /// <summary>A key read in an expression: {{ job.record.StatusId }}, {{ item.CustomerId }}.</summary>
    [GeneratedRegex(@"\{\{[^}]*?\.([A-Z][A-Za-z0-9]*Id)\b[^}]*\}\}")]
    private static partial Regex KeyRead();

    /// <summary>A record id (24 hex digits): filters may still hold one.</summary>
    [GeneratedRegex("^[0-9a-fA-F]{24}$")]
    private static partial Regex Hex();
}
