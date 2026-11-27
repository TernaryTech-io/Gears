using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;

namespace Ternary.Gears.Sharing;

/// <summary>Whether an item of an import is new to the project, the same as the project's, or clashes with one of the same name.</summary>
public enum ImportItemStatus { New, Same, Clash }

/// <summary>
/// One thing an export holds, as an import shows it: a model, a page, a workflow, a storage, the
/// theme. <paramref name="Kind"/> and <paramref name="Name"/> say which (names matched case aside);
/// <paramref name="Content"/> is what's compared with the project's.
/// </summary>
public sealed record ExportItem(string Kind, string Name, JsonNode? Content);

/// <summary>An item of an import's plan, and whether it's new, the same, or clashes.</summary>
public sealed record ImportPlanItem(string Kind, string Name, ImportItemStatus Status);

/// <summary>
/// What importing an export would do (Project-Export-Plan step 1), before anything is written: each
/// item and whether it clashes, what it needs, and warnings (a provider it wasn't designed on).
/// </summary>
public sealed record ImportPlan(string Name, string? Provider, IReadOnlyList<ImportPlanItem> Items, ExportNeeds Needs, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads an export, checks it, and plans importing it into a project, writing nothing. Writing it
/// (each clash's choice, the database, what it needs) is later steps'.
/// </summary>
public sealed class ProjectImport(ProjectExport exports)
{
    /// <summary>The largest export read: the logo and page files are in it, each at most <see cref="Pages.PageFileService.MaxBytes"/>.</summary>
    public const int MaxBytes = 100 * 1024 * 1024;

    /// <summary>The singletons' kinds, by their file.</summary>
    private static readonly Dictionary<string, string> Singletons = new(StringComparer.OrdinalIgnoreCase)
    {
        [".gears/theme.json"] = "theme", [".gears/navigation.json"] = "navigation", [".gears/footer.json"] = "footer",
        [".gears/api.json"] = "api", [".gears/application.json"] = "application", [".gears/model-access.json"] = "modelAccess",
        [".gears/groups.json"] = "automationGroups"
    };

    /// <summary>The files that hold several named things, each its own item: the list's property and the item's kind.</summary>
    private static readonly Dictionary<string, (string List, string Kind)> Lists = new(StringComparer.OrdinalIgnoreCase)
    {
        [".gears/storage.json"] = ("storages", "storage"),
        [".gears/converters.json"] = ("converters", "converter"),
        [".gears/file-categories.json"] = ("categories", "fileCategory")
    };

    /// <summary>The folders whose files are each an item, and the kind.</summary>
    private static readonly (string Folder, string Kind)[] Folders =
        [(".gears/pages/", "page"), (".gears/modules/", "module"), (".gears/views/", "view"), (".gears/pipelines/", "pipeline"), (".gears/workflows/", "workflow")];

    /// <summary>
    /// An export from its JSON, checked: its format, its files' paths (each a <c>.gears</c> JSON
    /// file, none of those the model holds), its assets (the logo and page files, valid base64,
    /// each within the page files' limit).
    /// </summary>
    /// <exception cref="GearsException">It isn't an export, or something in it is wrong (each problem, one per line).</exception>
    public static GearsExport Read(string json)
    {
        GearsExport? export;
        string? format;
        try
        {
            // The format must be written in it, not the default a missing one would read as.
            format = JsonNode.Parse(json) is JsonObject o && o["format"] is JsonValue f && f.TryGetValue<string>(out var given) ? given : null;
            export = JsonSerializer.Deserialize<GearsExport>(json, GearsExport.Json);
        }
        catch (JsonException e)
        {
            throw new GearsException(GearsError.Validation, $"It isn't a Gears export: {e.Message}");
        }
        if (export is null || format is null || !format.StartsWith("gears-export/", StringComparison.Ordinal))
            throw new GearsException(GearsError.Validation, "It isn't a Gears export (it has no gears-export format).");
        if (export.Format != GearsExport.CurrentFormat)
            throw new GearsException(GearsError.Validation, $"It's a {export.Format} export; this Gears reads {GearsExport.CurrentFormat}.");

        List<string> problems = [];
        foreach (var path in export.Files.Keys)
        {
            if (!SafePath(path) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{path} isn't a .gears JSON file.");
            else if (ProjectExport.InModel.Contains(path))
                problems.Add($"{path} is the model's: it goes in the export's model, not as a file.");
        }
        foreach (var (path, data) in export.Assets)
        {
            if (!SafePath(path) || !ProjectExport.IsAsset(path))
                problems.Add($"{path} isn't the logo or a page file.");
            else if (Base64Length(data) is not { } length)
                problems.Add($"{path} isn't base64.");
            else if (length > Pages.PageFileService.MaxBytes)
                problems.Add($"{path} is over {Pages.PageFileService.MaxBytes / 1024 / 1024} MB.");
        }
        foreach (var query in export.SavedQueries)
            if (string.IsNullOrWhiteSpace(query.Id) || string.IsNullOrWhiteSpace(query.Name))
                problems.Add("A saved query has no id or name.");
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join('\n', problems));
        return export;
    }

    /// <summary>A path inside <c>.gears</c>, with forward slashes and no step out of it.</summary>
    private static bool SafePath(string path)
        => path.StartsWith(".gears/", StringComparison.Ordinal) && !path.Contains('\\') && !path.Contains(':')
            && path.Split('/').All(s => s.Length > 0 && s != "." && s != "..");

    private static int? Base64Length(string data)
    {
        var buffer = new byte[data.Length];
        return Convert.TryFromBase64String(data, buffer, out var written) ? written : null;
    }

    /// <summary>The kind of a file that's one thing (the theme, the menu); null for any other.</summary>
    public static string? SingletonKind(string path) => Singletons.GetValueOrDefault(path);

    /// <summary>A file that holds several named things (storages, converters, file categories): their list's property and kind; null for any other.</summary>
    public static (string List, string Kind)? ListOf(string path) => Lists.TryGetValue(path, out var list) ? list : null;

    /// <summary>A file that's an item of its folder (a page, a module, a workflow): its kind and name; null for any other.</summary>
    public static (string Kind, string Name)? FolderItem(string path)
        => Folders.FirstOrDefault(f => path.StartsWith(f.Folder, StringComparison.OrdinalIgnoreCase)) is { Folder: not null } folder
            ? (folder.Kind, Path.GetFileNameWithoutExtension(path[folder.Folder.Length..]))
            : null;

    /// <summary>An asset as an item: a page file by its name in the page files' folder, or the logo.</summary>
    public static (string Kind, string Name) AssetItem(string path)
        => path.StartsWith(Pages.PageFileService.Folder + "/", StringComparison.OrdinalIgnoreCase)
            ? ("pageFile", path[(Pages.PageFileService.Folder.Length + 1)..])
            : ("logo", "logo");

    /// <summary>What an export holds, item by item, in a steady order (by kind, then name).</summary>
    public static IReadOnlyList<ExportItem> ItemsOf(GearsExport export)
    {
        List<ExportItem> items = [];
        if (export.Model is { } model)
        {
            foreach (var m in model.Models)
                items.Add(new(m.Shape ? "shape" : m.FileType ? "fileType" : "model", m.Name, JsonSerializer.SerializeToNode(m, GearsExport.Json)));
            foreach (var d in model.Datasets)
                items.Add(new("dataset", d.Name, JsonSerializer.SerializeToNode(d, GearsExport.Json)));
            foreach (var s in model.DataSources)
                items.Add(new("dataSource", s.Name, JsonSerializer.SerializeToNode(s, GearsExport.Json)));
        }
        foreach (var (path, content) in export.Files)
        {
            if (SingletonKind(path) is { } single)
                items.Add(new(single, single, content));
            else if (ListOf(path) is { } list)
            {
                foreach (var entry in content?[list.List] as JsonArray ?? [])
                    if (entry?["name"] is JsonValue name && name.TryGetValue<string>(out var text))
                        items.Add(new(list.Kind, text, entry));
            }
            else if (FolderItem(path) is { } folder)
                items.Add(new(folder.Kind, folder.Name, content));
            else
                items.Add(new("file", path, content));
        }
        foreach (var (path, data) in export.Assets)
        {
            var asset = AssetItem(path);
            items.Add(new(asset.Kind, asset.Name, JsonValue.Create(data)));
        }
        foreach (var q in export.SavedQueries)
            items.Add(new("query", q.Name, JsonNode.Parse(JsonSerializer.Serialize(new { q.Name, q.Definition }, GearsExport.Json))));
        return [.. items.OrderBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// What importing <paramref name="incoming"/> into a project that has <paramref name="target"/>
    /// (none for a new project) would do: each item new, the same, or clashing by name; and, when
    /// <paramref name="provider"/> isn't the one it was designed on, what may need changing.
    /// </summary>
    public static ImportPlan Plan(GearsExport incoming, GearsExport? target, string? provider)
    {
        var theirs = target is null ? [] : ItemsOf(target).GroupBy(i => (i.Kind, i.Name.ToLowerInvariant())).ToDictionary(g => g.Key, g => g.First());
        var items = ItemsOf(incoming).Select(i => new ImportPlanItem(i.Kind, i.Name,
            !theirs.TryGetValue((i.Kind, i.Name.ToLowerInvariant()), out var existing) ? ImportItemStatus.New
                : JsonNode.DeepEquals(i.Content, existing.Content) ? ImportItemStatus.Same : ImportItemStatus.Clash)).ToList();

        List<string> warnings = [];
        provider ??= target?.Provider;
        if (provider is not null && incoming.Provider is not null && !string.Equals(provider, incoming.Provider, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"It was designed on {incoming.Provider}, and goes on {provider}: its models are built again for {provider}, so check what's specific to {incoming.Provider}.");
            foreach (var m in incoming.Model?.Models.Where(m => m.Source is null && !m.Shape) ?? [])
            {
                if (m.View)
                    warnings.Add($"{m.Name} reads a view, whose SQL is {incoming.Provider}'s.");
                if (!string.IsNullOrWhiteSpace(m.Schema))
                    warnings.Add($"{m.Name} is in the {m.Schema} schema, which {provider} may not have.");
            }
        }
        return new ImportPlan(incoming.Name, incoming.Provider, items, incoming.Needs, warnings);
    }

    /// <summary>
    /// <see cref="Plan(GearsExport, GearsExport?, string?)"/> against a project as Development's
    /// head has it (none for a new project, on <paramref name="provider"/>).
    /// </summary>
    public async Task<ImportPlan> PlanAsync(GearsExport incoming, GearsProject? target, string? provider = null, CancellationToken token = default)
    {
        GearsExport? theirs = null;
        if (target is not null)
        {
            try
            {
                theirs = await exports.ExportAsync(target, token);
            }
            catch (GearsException e) when (e.Error == GearsError.Validation)
            {
                // Nothing saved yet: everything is new.
            }
            provider ??= target.Provider.ToString();
        }
        return Plan(incoming, theirs, provider);
    }
}
