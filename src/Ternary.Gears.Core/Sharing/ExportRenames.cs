using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Sharing;

/// <summary>
/// Keep both (Project-Export-Plan step 3b): an item of an import takes a new name, and what in
/// the import refers to it follows, so it's imported beside the project's own of the old name.
/// A model in relations, data items, components, node settings, file categories, storages'
/// rules, saved queries and the API's settings; a dataset in relations; a data source in models
/// and data items; a page in the menu and Go to links; a module where pages place it; a pipeline
/// or workflow where handlers and nodes run it; a storage in components and nodes; a converter in
/// properties; a file category in file types; a page file where pages show it; a query by name only.
/// </summary>
public static class ExportRenames
{
    /// <summary>The kinds an item of which can be kept beside the project's (the singletons and the logo can't).</summary>
    public static readonly IReadOnlySet<string> Renamable = new HashSet<string>(StringComparer.Ordinal)
    {
        "model", "fileType", "shape", "dataset", "dataSource", "page", "module", "view", "pipeline", "workflow", "storage", "converter", "fileCategory", "query", "pageFile"
    };

    /// <summary>A copy of <paramref name="export"/> with the <paramref name="kind"/> named <paramref name="from"/> named <paramref name="to"/>, and what refers to it.</summary>
    /// <exception cref="GearsException">The kind can't be renamed, there's no such item, or the new name isn't a name.</exception>
    public static GearsExport Rename(GearsExport export, string kind, string from, string to, NodeTypeRegistry nodeTypes)
    {
        to = to.Trim();
        if (!Renamable.Contains(kind))
            throw new GearsException(GearsError.Validation, $"The {kind} can only be skipped or replaced.");
        if (to.Length == 0 || to.Length > 200 || to.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new GearsException(GearsError.Validation, $"{to} isn't a name {from} can take.");
        var copy = ProjectImport.Read(export.ToJson());
        var item = ProjectImport.ItemsOf(copy).FirstOrDefault(i => i.Kind == kind && Same(i.Name, from))
            ?? throw new GearsException(GearsError.NotFound, $"The import has no {kind} {from}.");
        from = item.Name;

        switch (kind)
        {
            case "model" or "fileType" or "shape":
                RenameModel(copy, from, to, nodeTypes);
                break;
            case "dataset":
                foreach (var d in copy.Model?.Datasets.Where(d => Same(d.Name, from)) ?? [])
                    d.Name = to;
                foreach (var r in copy.Model?.Models.SelectMany(m => m.Relations).Where(r => Same(r.Target, from)) ?? [])
                    r.Target = to;
                break;
            case "dataSource":
                foreach (var s in copy.Model?.DataSources.Where(s => Same(s.Name, from)) ?? [])
                    s.Name = to;
                foreach (var m in copy.Model?.Models.Where(m => Same(m.Source, from)) ?? [])
                    m.Source = to;
                foreach (var page in Pages(copy))
                    foreach (var data in page["data"] as JsonArray ?? [])
                        Swap(data, "source", from, to);
                Nodes(copy, nodeTypes, ["dataSource"], from, to);
                break;
            case "page":
                Move(copy, ".gears/pages/", from, to);
                if (copy.Files.GetValueOrDefault(Views.AppBuilderRules.NavigationPath) is JsonObject navigation)
                {
                    foreach (var node in Walk(navigation["menu"]))
                        Swap(node, "name", from, to);
                    if (navigation["hidden"] is JsonArray hidden)
                        for (var i = 0; i < hidden.Count; i++)
                            if (Same(Text(hidden[i]), from))
                                hidden[i] = to;
                    if (navigation["access"] is JsonObject access && access.FirstOrDefault(a => Same(a.Key, from)) is { Key: not null } limited)
                    {
                        access.Remove(limited.Key);
                        access[to] = limited.Value?.DeepClone();
                    }
                }
                foreach (var page in Pages(copy))
                    foreach (var node in Walk(page))
                        if (node is JsonObject o && (Text(o["action"]) == "goTo" && o["params"] is JsonObject goTo ? goTo : o["to"] is JsonObject link ? link : null) is { } target)
                            Swap(target, "page", from, to);
                break;
            case "module":
                Move(copy, ".gears/modules/", from, to);
                foreach (var page in Pages(copy))
                    foreach (var node in Walk(page))
                        if (node is JsonObject o && Text(o["type"]) == "module")
                            Swap(o["props"], "module", from, to);
                break;
            case "view":
                Move(copy, ".gears/views/", from, to);
                break;
            case "pipeline" or "workflow":
                Move(copy, $".gears/{kind}s/", from, to);
                foreach (var page in Pages(copy))
                    foreach (var node in Walk(page))
                        if (node is JsonObject o && Text(o["action"]) == "runAutomation" && o["params"] is JsonObject run
                            && (Text(run["kind"]) ?? "workflow") == kind)
                            Swap(run, "name", from, to);
                if (kind == "pipeline")
                    Nodes(copy, nodeTypes, ["pipeline"], from, to);
                break;
            case "storage":
                Entry(copy, Files.StorageDefinitions.Path, "storages", from, to);
                foreach (var page in Pages(copy))
                    foreach (var node in Walk(page))
                        if (node is JsonObject o && o["props"] is JsonObject props)
                            Swap(props, "storage", from, to);
                Nodes(copy, nodeTypes, ["storage"], from, to);
                break;
            case "converter":
                Entry(copy, Converters.ConverterSettings.Path, "converters", from, to);
                foreach (var c in copy.Model?.Models.SelectMany(m => m.Properties).SelectMany(p => p.Conversions ?? []).Where(c => Same(c.Converter, from)) ?? [])
                    c.Converter = to;
                break;
            case "fileCategory":
                Entry(copy, Files.FileCategories.Path, "categories", from, to);
                foreach (var m in copy.Model?.Models.Where(m => Same(m.FileCategory, from)) ?? [])
                    m.FileCategory = to;
                break;
            case "query":
                foreach (var q in copy.SavedQueries.Where(q => Same(q.Name, from)).ToList())
                    copy.SavedQueries[copy.SavedQueries.IndexOf(q)] = q with { Name = to };
                break;
            case "pageFile":
                var path = $"{Ternary.Gears.Pages.PageFileService.Folder}/{from}";
                if (copy.Assets.Remove(path, out var bytes))
                    copy.Assets[$"{Ternary.Gears.Pages.PageFileService.Folder}/{to}"] = bytes;
                foreach (var page in Pages(copy))
                    foreach (var node in Walk(page))
                        if (node is JsonObject o && Text(o["from"]) == "page")
                            Swap(o, "name", from, to);
                break;
        }
        return copy;
    }

    private static void RenameModel(GearsExport copy, string from, string to, NodeTypeRegistry nodeTypes)
    {
        foreach (var m in copy.Model?.Models ?? [])
        {
            if (Same(m.Name, from))
                m.Name = to;
            foreach (var r in m.Relations.Where(r => Same(r.Target, from)))
                r.Target = to;
        }
        foreach (var page in Pages(copy))
        {
            foreach (var data in page["data"] as JsonArray ?? [])
                if (data?["source"] is null)
                    Swap(data, "model", from, to);
            foreach (var node in Walk(page))
                if (node is JsonObject o && o["props"] is JsonObject props)
                {
                    Swap(props, "model", from, to);
                    Swap(props, "fileType", from, to);
                    if (Text(props["fileTypes"]) is { } types)
                        props["fileTypes"] = string.Join(", ", types.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => Same(t, from) ? to : t));
                }
        }
        Nodes(copy, nodeTypes, ["model", "shape", "modelOrShape", "anyModel", "sourceModels"], from, to, fileTypes: true);
        foreach (var category in copy.Files.GetValueOrDefault(Files.FileCategories.Path)?["categories"] as JsonArray ?? [])
            if (category?["fileTypes"] is JsonArray types)
                for (var i = 0; i < types.Count; i++)
                    if (Same(Text(types[i]), from))
                        types[i] = to;
        foreach (var storage in copy.Files.GetValueOrDefault(Files.StorageDefinitions.Path)?["storages"] as JsonArray ?? [])
            foreach (var rule in storage?["rules"] as JsonArray ?? [])
                Swap(rule, "fileType", from, to);
        for (var i = 0; i < copy.SavedQueries.Count; i++)
            if (JsonNode.Parse(copy.SavedQueries[i].Definition) is JsonObject definition && Same(Text(definition["source"]), from))
            {
                definition["source"] = to;
                copy.SavedQueries[i] = copy.SavedQueries[i] with { Definition = definition.ToJsonString() };
            }
        // The API's settings and the models' group grants are kept by the model's name.
        foreach (var path in new[] { ".gears/api.json", ApiBuilder.ModelAccess.Path })
            if (copy.Files.GetValueOrDefault(path)?["models"] is JsonObject byModel && byModel.FirstOrDefault(m => Same(m.Key, from)) is { Key: not null } entry)
            {
                byModel.Remove(entry.Key);
                byModel[to] = entry.Value?.DeepClone();
            }
    }

    /// <summary>A file that's an item of its folder, moved to its new name (and named so inside).</summary>
    private static void Move(GearsExport copy, string folder, string from, string to)
    {
        var path = copy.Files.Keys.FirstOrDefault(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && Same(Path.GetFileNameWithoutExtension(p[folder.Length..]), from));
        if (path is null || !copy.Files.Remove(path, out var content))
            return;
        Swap(content, "name", from, to);
        copy.Files[$"{folder}{to}.json"] = content;
    }

    /// <summary>A list file's entry, renamed.</summary>
    private static void Entry(GearsExport copy, string path, string list, string from, string to)
    {
        foreach (var entry in copy.Files.GetValueOrDefault(path)?[list] as JsonArray ?? [])
            Swap(entry, "name", from, to);
    }

    /// <summary>Nodes' settings that pick one of <paramref name="picks"/>, renamed (and, for a model, a file type named in a setting that doesn't say).</summary>
    private static void Nodes(GearsExport copy, NodeTypeRegistry nodeTypes, string[] picks, string from, string to, bool fileTypes = false)
    {
        var isFileType = fileTypes && copy.Model?.Models.Any(m => m.FileType && Same(m.Name, to)) == true;
        foreach (var (path, content) in copy.Files)
        {
            if (!path.StartsWith(".gears/pipelines/", StringComparison.OrdinalIgnoreCase) && !path.StartsWith(".gears/workflows/", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var node in content?["nodes"] as JsonArray ?? [])
            {
                if (node?["settings"] is not JsonObject settings)
                    continue;
                var type = Text(node["type"]) is { } key ? nodeTypes.Find(key) : null;
                foreach (var name in settings.Select(s => s.Key).ToList())
                {
                    var picked = type?.Settings.FirstOrDefault(f => f.Name == name)?.Picks;
                    if (picked is not null && picks.Contains(picked))
                    {
                        if (settings[name] is JsonArray list)
                            for (var i = 0; i < list.Count; i++)
                                if (Same(Text(list[i]), from))
                                    list[i] = to;
                        Swap(settings, name, from, to);
                    }
                    else if (picked is null && isFileType)
                        Swap(settings, name, from, to);
                }
            }
        }
    }

    private static IEnumerable<JsonNode> Pages(GearsExport copy)
        => copy.Files.Where(f => f.Key.StartsWith(".gears/pages/", StringComparison.OrdinalIgnoreCase) || f.Key.StartsWith(".gears/modules/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(f.Key, ".gears/footer.json", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value).OfType<JsonNode>();

    private static void Swap(JsonNode? node, string key, string from, string to)
    {
        if (node is JsonObject o && Same(Text(o[key]), from))
            o[key] = to;
    }

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static IEnumerable<JsonNode> Walk(JsonNode? node)
    {
        if (node is null)
            yield break;
        yield return node;
        if (node is JsonObject o)
            foreach (var (_, child) in o.ToList())
                foreach (var each in Walk(child))
                    yield return each;
        else if (node is JsonArray a)
            foreach (var child in a.ToList())
                foreach (var each in Walk(child))
                    yield return each;
    }
}
