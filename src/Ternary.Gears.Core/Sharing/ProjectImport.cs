using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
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

/// <summary>What to do with an item that clashes: leave the project's (the default), take the import's in its place, or keep both.</summary>
public enum ImportChoice { Skip, Replace, KeepBoth }

/// <summary>The answer for one clashing item; Keep both takes <paramref name="NewName"/> for the import's (and what in it refers to it).</summary>
public sealed record ImportAnswer(string Kind, string Name, ImportChoice Choice, string? NewName = null);

/// <summary>An import's outcome: the model save's (its issues, the changes needing confirmation, the run that commits), and the project.</summary>
public sealed record ImportResult(SaveResult Save, GearsProject Project);

/// <summary>An item of an import's plan, and whether it's new, the same, or clashes.</summary>
public sealed record ImportPlanItem(string Kind, string Name, ImportItemStatus Status);

/// <summary>
/// What importing an export would do (Project-Export-Plan step 1), before anything is written: each
/// item and whether it clashes, what it needs, and warnings (a provider it wasn't designed on).
/// </summary>
public sealed record ImportPlan(string Name, string? Provider, IReadOnlyList<ImportPlanItem> Items, ExportNeeds Needs, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads an export, checks it, plans importing it into a project (writing nothing), and imports
/// it (Project-Export-Plan step 3): into a project, by the answer for each clash, or as a new
/// project. What it needs (credentials, locations, groups) is the wizard's to ask for.
/// </summary>
public sealed class ProjectImport(ProjectExport exports, ModelService models, ProjectService projects, IDataSourceProvider<IGearsRecord, Key> db, PackageFeeds feeds)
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
            else if (path.StartsWith(Workspaces.NodePackageFile.Folder + "/", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{path} is a node package's: packages go by id, fetched from a feed.");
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
        // A page names a saved query by its id, which differs between projects: compared, the import's are the target's of the same name.
        var queryIds = target is null ? new Dictionary<string, string>() : incoming.SavedQueries
            .Select(q => (q.Id, Here: target.SavedQueries.FirstOrDefault(t => string.Equals(t.Name, q.Name, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Here is not null).ToDictionary(x => x.Id, x => x.Here!.Id);
        JsonNode? Compared(ExportItem i) => i.Kind is "page" or "module" or "footer" ? Requery(i.Content, queryIds) : i.Content;
        var items = ItemsOf(incoming).Select(i => new ImportPlanItem(i.Kind, i.Name,
            !theirs.TryGetValue((i.Kind, i.Name.ToLowerInvariant()), out var existing) ? ImportItemStatus.New
                : JsonNode.DeepEquals(Compared(i), existing.Content) ? ImportItemStatus.Same : ImportItemStatus.Clash)).ToList();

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

    /// <summary>
    /// Imports <paramref name="incoming"/> into <paramref name="project"/> as one commit: each item
    /// new to it is added, the same is left, and a clashing one is left or replaced as its answer
    /// says (left when there's none). The model goes through the model's save (so it's built for the
    /// project's provider), the other files with it; shared saved queries are added (or replaced)
    /// and the pages' data items name them by their ids here. With <paramref name="build"/>,
    /// Development is built too; otherwise it's saved, for Build.
    /// </summary>
    /// <exception cref="GearsException">A Keep both has no new name, or one that's taken; a package no feed has; or the project is busy.</exception>
    public async Task<ImportResult> ApplyAsync(GearsProject project, GearsUser user, GearsExport incoming, IReadOnlyList<ImportAnswer> answers, bool build, bool confirmed,
        CancellationToken token = default)
    {
        GearsExport? theirs = null;
        try
        {
            theirs = await exports.ExportAsync(project, token);
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            // Nothing saved yet: everything is new.
        }
        // Keep both (step 3b): the import's item takes its new name, free here and in the import, and what refers to it follows.
        var ours = theirs is null ? [] : ItemsOf(theirs);
        foreach (var both in answers.Where(a => a.Choice == ImportChoice.KeepBoth))
        {
            if (string.IsNullOrWhiteSpace(both.NewName))
                throw new GearsException(GearsError.Validation, $"Name the imported {both.Kind} {both.Name} to keep both.");
            var name = both.NewName.Trim();
            if (ours.Any(i => i.Kind == both.Kind && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))
                || ItemsOf(incoming).Any(i => i.Kind == both.Kind && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new GearsException(GearsError.Conflict, $"There's a {both.Kind} named {name} already: choose another name for {both.Name}.");
            incoming = ExportRenames.Rename(incoming, both.Kind, both.Name, name, Automation.NodeHost.Standard);
        }
        var plan = Plan(incoming, theirs, project.Provider.ToString());
        // The node packages it needs that the project hasn't (at that version), fetched first: one no feed has stops it before anything's written.
        List<FetchedPackage> packages = [];
        foreach (var needed in incoming.Needs.NodePackages.Where(p => !(theirs?.Needs.NodePackages ?? [])
            .Any(h => string.Equals(h.Id, p.Id, StringComparison.OrdinalIgnoreCase) && h.Version == p.Version)))
            packages.Add(await feeds.FetchAsync(needed.Id, needed.Version, needed.Feed, project.RootNamespace, token));
        bool Takes(string kind, string name)
        {
            var item = plan.Items.FirstOrDefault(i => i.Kind == kind && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            return item?.Status switch
            {
                ImportItemStatus.New => true,
                ImportItemStatus.Clash => answers.FirstOrDefault(a => a.Kind == kind && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))?.Choice == ImportChoice.Replace,
                _ => false
            };
        }

        var document = (await models.ReadAsync(project, token, shapes: true)).Document;
        Merge(document, incoming.Model, Takes);

        List<SavedQuery> added = [];
        Dictionary<string, string> queryIds = new(StringComparer.Ordinal);
        async Task WriteAsync(string root)
        {
            foreach (var package in packages)
                NodePackageSources.Write(root, package);
            var shared = db.Find<SavedQuery>(q => q.ToList()).Where(q => q.ProjectId == project.Id && q.Shared && q.Mode == SavedQueryMode.Builder).ToList();
            foreach (var query in incoming.SavedQueries)
            {
                var existing = shared.FirstOrDefault(q => string.Equals(q.Name, query.Name, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    queryIds[query.Id] = existing.Id.ToString();
                    if (Takes("query", query.Name))
                    {
                        existing.Definition = query.Definition;
                        existing.Updated = DateTime.UtcNow;
                        db.Update(existing);
                    }
                }
                else if (Takes("query", query.Name))
                {
                    var record = db.Insert(new SavedQuery
                    {
                        ProjectId = project.Id, OwnerId = user.Id, Name = query.Name.Trim(), Shared = true, Mode = SavedQueryMode.Builder,
                        Definition = query.Definition, Updated = DateTime.UtcNow
                    });
                    added.Add(record);
                    queryIds[query.Id] = record.Id.ToString();
                }
            }

            foreach (var (path, content) in incoming.Files)
            {
                var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                if (SingletonKind(path) is { } single)
                {
                    if (Takes(single, single))
                        Write(file, single == "footer" ? Requery(content, queryIds) : content);
                }
                else if (ListOf(path) is { } list)
                {
                    var target = File.Exists(file) ? JsonNode.Parse(await File.ReadAllTextAsync(file, token)) as JsonObject ?? [] : [];
                    var entries = target[list.List] as JsonArray ?? [];
                    target[list.List] = entries;
                    var changed = false;
                    foreach (var entry in content?[list.List] as JsonArray ?? [])
                    {
                        if (entry?["name"] is not JsonValue n || !n.TryGetValue<string>(out var name) || !Takes(list.Kind, name))
                            continue;
                        var at = -1;
                        for (var i = 0; i < entries.Count && at < 0; i++)
                            if (entries[i]?["name"] is JsonValue m && m.TryGetValue<string>(out var other) && string.Equals(other, name, StringComparison.OrdinalIgnoreCase))
                                at = i;
                        if (at >= 0)
                            entries[at] = entry.DeepClone();
                        else
                            entries.Add(entry.DeepClone());
                        changed = true;
                    }
                    if (changed)
                        Write(file, target);
                }
                else if (FolderItem(path) is { } item)
                {
                    if (Takes(item.Kind, item.Name))
                        Write(file, item.Kind is "page" or "module" ? Requery(content, queryIds) : content);
                }
                else if (Takes("file", path))
                    Write(file, content);
            }
            foreach (var (path, data) in incoming.Assets)
            {
                var asset = AssetItem(path);
                if (!Takes(asset.Kind, asset.Name))
                    continue;
                var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                var folder = Path.GetDirectoryName(file)!;
                Directory.CreateDirectory(folder);
                // One logo: a new one in another format takes the old one's place.
                if (asset.Kind == "logo")
                    foreach (var old in Directory.GetFiles(folder, "logo.*"))
                        File.Delete(old);
                await File.WriteAllBytesAsync(file, Convert.FromBase64String(data), token);
            }
        }

        try
        {
            var saved = await models.SaveAsync(project, user, document, confirmed, $"Import {incoming.Name}", token, build, WriteAsync);
            if (saved.Run is null)
                Forget(added);
            return new ImportResult(saved, project);
        }
        catch
        {
            Forget(added);
            throw;
        }
    }

    /// <summary>
    /// Makes a new project from <paramref name="incoming"/> (everything in it, its Development on
    /// <paramref name="provider"/>), with <paramref name="user"/> its Owner, and imports it.
    /// </summary>
    public async Task<ImportResult> CreateAsync(GearsUser user, GearsExport incoming, string? name, DataSourceProvider provider, string? connectionString, bool build,
        CancellationToken token = default)
    {
        var project = projects.Create(user, string.IsNullOrWhiteSpace(name) ? incoming.Name : name.Trim(), null, provider, connectionString);
        return await ApplyAsync(project, user, incoming, [], build, confirmed: true, token);
    }

    private void Forget(List<SavedQuery> added)
    {
        foreach (var query in added)
            db.Delete(query);
        added.Clear();
    }

    /// <summary>
    /// Takes the incoming models, datasets and data sources the import takes into the project's
    /// document: a new one added, a replaced one in the place of the project's (keeping its table
    /// and columns where the names match). What the names were in the exporting project means
    /// nothing here, so the rest start as new.
    /// </summary>
    public static void Merge(ModelDocument document, ModelDocument? incoming, Func<string, string, bool> takes)
    {
        if (incoming is null)
            return;
        foreach (var model in incoming.Models)
        {
            if (!takes(model.Shape ? "shape" : model.FileType ? "fileType" : "model", model.Name))
                continue;
            var copy = Copy(model);
            copy.Interface = null;
            var at = document.Models.FindIndex(m => string.Equals(m.Name, model.Name, StringComparison.OrdinalIgnoreCase));
            var existing = at >= 0 ? document.Models[at] : null;
            copy.OriginalName = existing is null ? null : existing.OriginalName ?? existing.Name;
            foreach (var property in copy.Properties)
                property.OriginalName = existing?.Properties.FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase)) is { } was
                    ? was.OriginalName ?? was.Name : null;
            foreach (var relation in copy.Relations)
                relation.OriginalName = existing?.Relations.FirstOrDefault(r => string.Equals(r.Name, relation.Name, StringComparison.OrdinalIgnoreCase)) is { } was
                    ? was.OriginalName ?? was.Name : null;
            if (at >= 0)
                document.Models[at] = copy;
            else
                document.Models.Add(copy);
        }
        foreach (var dataset in incoming.Datasets.Where(d => takes("dataset", d.Name)))
        {
            var copy = Copy(dataset);
            var at = document.Datasets.FindIndex(d => string.Equals(d.Name, dataset.Name, StringComparison.OrdinalIgnoreCase));
            copy.OriginalName = at >= 0 ? document.Datasets[at].OriginalName ?? document.Datasets[at].Name : null;
            if (at >= 0)
                document.Datasets[at] = copy;
            else
                document.Datasets.Add(copy);
        }
        foreach (var source in incoming.DataSources.Where(s => takes("dataSource", s.Name)))
        {
            var copy = Copy(source);
            var at = document.DataSources.FindIndex(d => string.Equals(d.Name, source.Name, StringComparison.OrdinalIgnoreCase));
            copy.OriginalName = at >= 0 ? document.DataSources[at].OriginalName ?? document.DataSources[at].Name : null;
            if (at >= 0)
                document.DataSources[at] = copy;
            else
                document.DataSources.Add(copy);
        }
    }

    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, GearsExport.Json), GearsExport.Json)!;

    /// <summary>A page's (or module's, or the footer's) JSON with its data items naming the saved queries by their ids here.</summary>
    public static JsonNode? Requery(JsonNode? page, IReadOnlyDictionary<string, string> ids)
    {
        var copy = page?.DeepClone();
        foreach (var item in copy?["data"] as JsonArray ?? [])
            if (item?["query"] is JsonValue v && v.TryGetValue<string>(out var id) && ids.TryGetValue(id, out var here))
                item["query"] = here;
        return copy;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static void Write(string file, JsonNode? content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, (content?.ToJsonString(Indented) ?? "null") + "\n");
    }
}
