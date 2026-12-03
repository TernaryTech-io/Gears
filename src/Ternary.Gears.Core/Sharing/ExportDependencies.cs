using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Sharing;

/// <summary>An item of an export by its kind and name (as <see cref="ProjectImport.ItemsOf"/> names them).</summary>
public sealed record ItemRef(string Kind, string Name);

/// <summary>Something a piece uses, and the first thing found using it (a page, a workflow, a model).</summary>
public sealed record ExportDependency(string Kind, string Name, string UsedBy);

/// <summary>
/// What a piece of a project uses (Project-Export-Plan step 2), so exporting a workflow can offer
/// the models it reads, and exporting a page its modules, queries and page files: each found
/// through what the piece names, then what those name, and so on. Credentials, secrets, mail and
/// groups aren't items: they're the piece's needs.
/// </summary>
public static class ExportDependencies
{
    /// <summary>
    /// What <paramref name="chosen"/> use, all the way down, that's in <paramref name="whole"/> and
    /// isn't chosen already, in the order they were found.
    /// </summary>
    public static IReadOnlyList<ExportDependency> Of(GearsExport whole, IReadOnlyCollection<ItemRef> chosen, NodeTypeRegistry nodeTypes)
    {
        var known = Known(whole);
        var seen = new HashSet<(string, string)>(chosen.Select(Key));
        var queue = new Queue<ItemRef>(chosen.Select(c => known.GetValueOrDefault(Key(c)) ?? c));
        List<ExportDependency> found = [];
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            foreach (var used in Direct(whole, item, nodeTypes, known))
                if (known.TryGetValue(Key(used), out var real) && seen.Add(Key(real)))
                {
                    found.Add(new ExportDependency(real.Kind, real.Name, Describe(item)));
                    queue.Enqueue(real);
                }
        }
        return found;
    }

    /// <summary>
    /// A piece of <paramref name="whole"/>: only <paramref name="items"/> (a list file keeps only
    /// its chosen entries), with the needs of what's in it.
    /// </summary>
    public static GearsExport Piece(GearsExport whole, IReadOnlyCollection<ItemRef> items, string name, Func<string, Integrations.StorageKindInfo?> storageKind,
        NodeTypeRegistry nodeTypes)
    {
        bool Has(string kind, string itemName) => items.Any(i => i.Kind == kind && string.Equals(i.Name, itemName, StringComparison.OrdinalIgnoreCase));
        var piece = new GearsExport
        {
            Kind = ExportKind.Piece, Name = name, ExportedAt = DateTime.UtcNow, GearsVersion = whole.GearsVersion, Provider = whole.Provider
        };
        if (whole.Model is { } model)
        {
            var document = new Modeling.ModelDocument
            {
                Models = [.. model.Models.Where(m => Has(KindOf(m), m.Name))],
                Datasets = [.. model.Datasets.Where(d => Has("dataset", d.Name))],
                DataSources = [.. model.DataSources.Where(s => Has("dataSource", s.Name))]
            };
            if (document.Models.Count + document.Datasets.Count + document.DataSources.Count > 0)
                piece.Model = document;
        }
        foreach (var (path, content) in whole.Files)
        {
            if (ProjectImport.SingletonKind(path) is { } single)
            {
                if (Has(single, single))
                    piece.Files[path] = content?.DeepClone();
            }
            else if (ProjectImport.ListOf(path) is { } list)
            {
                var entries = (content?[list.List] as JsonArray ?? []).Where(e => e?["name"]?.GetValue<string>() is { } n && Has(list.Kind, n)).ToList();
                if (entries.Count == 0)
                    continue;
                var copy = (JsonObject)content!.DeepClone();
                copy[list.List] = new JsonArray([.. entries.Select(e => e!.DeepClone())]);
                piece.Files[path] = copy;
            }
            else if (ProjectImport.FolderItem(path) is { } folder && Has(folder.Kind, folder.Name))
                piece.Files[path] = content?.DeepClone();
        }
        foreach (var (path, data) in whole.Assets)
            if (ProjectImport.AssetItem(path) is var asset && Has(asset.Kind, asset.Name))
                piece.Assets[path] = data;
        piece.SavedQueries = [.. whole.SavedQueries.Where(q => Has("query", q.Name))];
        // Node packages go with automations (which node types come from which package is the Worker's to say).
        if (items.Any(i => i.Kind is "pipeline" or "workflow"))
            piece.Needs.NodePackages = [.. whole.Needs.NodePackages];
        ProjectExport.Need(piece, storageKind, nodeTypes);
        return piece;
    }

    /// <summary>The node types an export's pipelines and workflows use, by key (case aside).</summary>
    public static IReadOnlySet<string> NodeTypesOf(GearsExport export)
        => export.Files.Where(f => f.Key.StartsWith(".gears/pipelines/", StringComparison.OrdinalIgnoreCase) || f.Key.StartsWith(".gears/workflows/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => f.Value?["nodes"] as JsonArray ?? []).Select(n => Text(n?["type"])).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static (string, string) Key(ItemRef item) => (item.Kind, item.Name.ToLowerInvariant());

    private static string Describe(ItemRef item) => $"{char.ToUpperInvariant(item.Kind[0])}{item.Kind[1..]} {item.Name}";

    private static string KindOf(Modeling.RecordModel m) => m.Shape ? "shape" : m.FileType ? "fileType" : "model";

    /// <summary>The whole's items, by kind and name (case aside), with their names as written.</summary>
    private static Dictionary<(string, string), ItemRef> Known(GearsExport whole)
    {
        Dictionary<(string, string), ItemRef> known = [];
        foreach (var item in ProjectImport.ItemsOf(whole))
            known.TryAdd((item.Kind, item.Name.ToLowerInvariant()), new ItemRef(item.Kind, item.Name));
        return known;
    }

    /// <summary>A model, file type, shape or dataset named <paramref name="name"/>, as the item it is; null for none.</summary>
    private static ItemRef? ModelNamed(GearsExport whole, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || whole.Model is not { } model)
            return null;
        name = name.Trim();
        if (model.Models.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found)
            return new ItemRef(KindOf(found), found.Name);
        return model.Datasets.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) is { } dataset ? new ItemRef("dataset", dataset.Name) : null;
    }

    /// <summary>What one item names directly.</summary>
    private static IEnumerable<ItemRef> Direct(GearsExport whole, ItemRef item, NodeTypeRegistry nodeTypes, Dictionary<(string, string), ItemRef> known)
    {
        List<ItemRef?> used = [];
        switch (item.Kind)
        {
            case "model" or "fileType" or "shape":
                if (whole.Model?.Models.FirstOrDefault(m => string.Equals(m.Name, item.Name, StringComparison.OrdinalIgnoreCase)) is { } model)
                {
                    used.AddRange(model.Relations.Select(r => ModelNamed(whole, r.Target)));
                    if (model.Source is { } source)
                        used.Add(new ItemRef("dataSource", source));
                    if (model.FileCategory is { } category)
                        used.Add(new ItemRef("fileCategory", category));
                    used.AddRange(model.Properties.SelectMany(p => p.Conversions ?? []).Select(c => new ItemRef("converter", c.Converter)));
                }
                break;
            case "dataSource":
                used.AddRange((whole.Model?.Models ?? []).Where(m => string.Equals(m.Source, item.Name, StringComparison.OrdinalIgnoreCase)).Select(m => (ItemRef?)new ItemRef(KindOf(m), m.Name)));
                break;
            case "fileCategory":
                if (FileEntry(whole, ".gears/file-categories.json", "categories", item.Name)?["fileTypes"] is JsonArray types)
                    used.AddRange(types.Select(t => ModelNamed(whole, t?.GetValue<string>())));
                break;
            case "storage":
                if (FileEntry(whole, ".gears/storage.json", "storages", item.Name)?["rules"] is JsonArray rules)
                    used.AddRange(rules.Select(r => ModelNamed(whole, r?["fileType"]?.GetValue<string>())));
                break;
            case "query":
                if (whole.SavedQueries.FirstOrDefault(q => string.Equals(q.Name, item.Name, StringComparison.OrdinalIgnoreCase)) is { } query
                    && Parse(query.Definition) is { } definition)
                    used.Add(ModelNamed(whole, definition["source"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null));
                break;
            case "navigation":
                if (whole.Files.GetValueOrDefault(Views.AppBuilderRules.NavigationPath)?["menu"] is JsonArray menu)
                    used.AddRange(MenuPages(menu).Select(p => (ItemRef?)new ItemRef("page", p)));
                break;
            case "page" or "module" or "footer":
                var path = item.Kind == "footer" ? ".gears/footer.json" : $".gears/{item.Kind}s/{item.Name}.json";
                if (whole.Files.GetValueOrDefault(path) is { } page)
                    used.AddRange(PageUses(whole, page));
                break;
            case "pipeline" or "workflow":
                if (whole.Files.GetValueOrDefault($".gears/{item.Kind}s/{item.Name}.json") is { } automation)
                    used.AddRange(AutomationUses(whole, automation, nodeTypes, known));
                break;
        }
        return used.OfType<ItemRef>();
    }

    private static JsonNode? FileEntry(GearsExport whole, string path, string list, string name)
        => (whole.Files.GetValueOrDefault(path)?[list] as JsonArray ?? []).FirstOrDefault(e => e?["name"] is JsonValue n && n.TryGetValue<string>(out var s)
            && string.Equals(s, name, StringComparison.OrdinalIgnoreCase));

    private static JsonObject? Parse(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> MenuPages(JsonArray menu)
        => menu.OfType<JsonObject>().SelectMany(n => (n["name"] is JsonValue v && v.TryGetValue<string>(out var s) ? [s] : Array.Empty<string>())
            .Concat(n["children"] is JsonArray children ? MenuPages(children) : []));

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>
    /// What a page (or a module, or the footer) uses: its data items' models, data sources and saved
    /// queries; the modules it places; its components' models, storages and file types; the page
    /// files it shows; the automations its handlers run.
    /// </summary>
    private static IEnumerable<ItemRef?> PageUses(GearsExport whole, JsonNode page)
    {
        foreach (var data in page["data"] as JsonArray ?? [])
        {
            var source = Text(data?["source"]);
            if (source is not null)
                yield return new ItemRef("dataSource", source);
            else
                yield return ModelNamed(whole, Text(data?["model"]));
            if (Text(data?["query"]) is { } id && whole.SavedQueries.FirstOrDefault(q => q.Id == id) is { } query)
                yield return new ItemRef("query", query.Name);
        }
        foreach (var node in Walk(page))
        {
            if (node is not JsonObject o)
                continue;
            if (Text(o["type"]) == "module" && Text(o["props"]?["module"]) is { } module)
                yield return new ItemRef("module", module);
            if (Text(o["from"]) == "page" && Text(o["name"]) is { } file)
                yield return new ItemRef("pageFile", file);
            if (Text(o["action"]) == "runAutomation" && o["params"] is JsonObject run && Text(run["name"]) is { } automation)
                yield return new ItemRef(Text(run["kind"]) == "pipeline" ? "pipeline" : "workflow", automation);
            if (o["props"] is JsonObject props)
            {
                if (Text(props["storage"]) is { } storage)
                    yield return new ItemRef("storage", storage);
                if (Text(props["model"]) is { } model)
                    yield return ModelNamed(whole, model);
                if (Text(props["fileType"]) is { } fileType)
                    yield return ModelNamed(whole, fileType);
                foreach (var type in (Text(props["fileTypes"]) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    yield return ModelNamed(whole, type);
            }
        }
    }

    /// <summary>
    /// What a pipeline or workflow uses, by its nodes' settings: the models, shapes and data sources
    /// they pick, storages, other pipelines, and a file type named in any setting.
    /// </summary>
    private static IEnumerable<ItemRef?> AutomationUses(GearsExport whole, JsonNode automation, NodeTypeRegistry nodeTypes, Dictionary<(string, string), ItemRef> known)
    {
        foreach (var node in automation["nodes"] as JsonArray ?? [])
        {
            var settings = node?["settings"] as JsonObject;
            if (settings is null)
                continue;
            var type = Text(node?["type"]) is { } key ? nodeTypes.Find(key) : null;
            foreach (var (name, value) in settings)
            {
                var picks = type?.Settings.FirstOrDefault(f => f.Name == name)?.Picks;
                switch (picks)
                {
                    case "model" or "shape" or "modelOrShape" or "anyModel":
                        yield return ModelNamed(whole, Text(value));
                        break;
                    case "sourceModels":
                        foreach (var each in value as JsonArray ?? [])
                            yield return ModelNamed(whole, Text(each));
                        break;
                    case "dataSource":
                        if (Text(value) is { } source)
                            yield return new ItemRef("dataSource", source);
                        break;
                    case "storage":
                        if (Text(value) is { } storage)
                            yield return new ItemRef("storage", storage);
                        break;
                    case "pipeline":
                        if (Text(value) is { } pipeline)
                            yield return new ItemRef("pipeline", pipeline);
                        break;
                    default:
                        // A file type named in a setting that doesn't say what it picks (Set file type's Type).
                        if (Text(value) is { } text && known.TryGetValue(("fileType", text.ToLowerInvariant()), out var fileType))
                            yield return fileType;
                        break;
                }
            }
        }
    }

    private static IEnumerable<JsonNode> Walk(JsonNode? node)
    {
        if (node is null)
            yield break;
        yield return node;
        if (node is JsonObject o)
            foreach (var (_, child) in o)
                foreach (var each in Walk(child))
                    yield return each;
        else if (node is JsonArray a)
            foreach (var child in a)
                foreach (var each in Walk(child))
                    yield return each;
    }
}
