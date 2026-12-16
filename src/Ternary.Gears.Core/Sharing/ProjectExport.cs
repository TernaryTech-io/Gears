using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Files;
using Ternary.Gears.Connectors;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Querying;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Sharing;

/// <summary>
/// Makes a project's export (Project-Export-Plan step 1): its design at Development's head, as a
/// <see cref="GearsExport"/>. Nothing of an environment's goes: no secrets' values, no locations,
/// no records or files, no hand-written code; what's needed of them is named in its needs.
/// </summary>
public sealed class ProjectExport(ProjectWorkspace workspace, ModelService models, SavedQueryService queries, ProjectConnectors connectors,
    Hosting.NodeCatalogs catalogs)
{
    /// <summary>The files the model document holds already (read through <see cref="ModelService"/>), which don't go as files.</summary>
    public static readonly IReadOnlySet<string> InModel = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ProjectWorkspace.SpecPath, Datasets.Path, ExternalDataSources.Path, Shapes.Path, ModelFormSettings.Path
    };

    /// <summary>The logo's folder, and the page files'.</summary>
    public const string Assets = AppBuilderRules.AssetsFolder;

    /// <summary>The project, as Development's head has it.</summary>
    /// <exception cref="GearsException">Nothing has been saved in it yet.</exception>
    public async Task<GearsExport> ExportAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Validation, $"{project.Name} has nothing saved yet to export.");
        var head = await workspace.HeadAsync(project, token);
        var export = new GearsExport
        {
            Kind = ExportKind.Project,
            Name = project.Name,
            ExportedAt = DateTime.UtcNow,
            GearsVersion = LicenseService.GearsVersion,
            Provider = project.Provider.ToString()
        };

        // Which feed each node package came from (none for one pushed with the CLI).
        var sources = NodePackageSources.Parse(await workspace.ReadBytesAtAsync(project, head, NodePackageSources.Path, token)).Packages;
        foreach (var path in await workspace.PathsAtAsync(project, head, ".gears", token))
        {
            if (InModel.Contains(path) || string.Equals(path, NodePackageSources.Path, StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsAsset(path))
            {
                if (await workspace.ReadBytesAtAsync(project, head, path, token) is { } bytes)
                    export.Assets[path] = Convert.ToBase64String(bytes);
            }
            else if (path.StartsWith(NodePackageFile.Folder + "/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
            {
                if (await workspace.ReadBytesAtAsync(project, head, path, token) is { } bytes)
                {
                    var package = NodePackageFile.Read(bytes, project.RootNamespace);
                    var source = sources.FirstOrDefault(s => string.Equals(s.Id, package.Id, StringComparison.OrdinalIgnoreCase) && s.Version == package.Version);
                    export.Needs.NodePackages.Add(new NeededPackage(package.Id, package.Version, source?.Feed));
                }
            }
            else if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && await workspace.ReadBytesAtAsync(project, head, path, token) is { } json)
                export.Files[path] = JsonNode.Parse(Encoding.UTF8.GetString(json));
        }

        var model = (await models.ReadAsync(project, token, shapes: true)).Document;
        model.Interface = null;
        model.BaseCommit = null;
        // Each model's interface is its project's (read-only: a save sets it).
        foreach (var m in model.Models)
            m.Interface = null;
        export.Model = model;
        export.SavedQueries = [.. queries.ForPages(project).Select(q => new ExportedQuery(q.Id.ToString(), q.Name, q.Definition))];

        var kinds = connectors.StorageKinds(project, EnvironmentSlug.Development);
        Need(export, kind => kinds.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.OrdinalIgnoreCase)), NodeHost.Standard);
        return export;
    }

    /// <summary>
    /// What exporting <paramref name="items"/> of a project offers (Project-Export-Plan step 2): what
    /// they use, all the way down, each to tick or untick.
    /// </summary>
    /// <exception cref="GearsException">An item isn't in the project.</exception>
    public async Task<IReadOnlyList<ExportDependency>> DependenciesAsync(GearsProject project, IReadOnlyCollection<ItemRef> items, CancellationToken token = default)
    {
        var whole = await ExportAsync(project, token);
        return ExportDependencies.Of(whole, Present(whole, items), NodeHost.Standard);
    }

    /// <summary>
    /// A piece of a project: <paramref name="items"/> only (with whatever dependencies were left
    /// ticked among them), and what they need.
    /// </summary>
    /// <exception cref="GearsException">Nothing's chosen, or an item isn't in the project.</exception>
    public async Task<GearsExport> ExportPieceAsync(GearsProject project, IReadOnlyCollection<ItemRef> items, string? name = null, CancellationToken token = default)
    {
        if (items.Count == 0)
            throw new GearsException(GearsError.Validation, "Choose what to export.");
        var whole = await ExportAsync(project, token);
        var chosen = Present(whole, items);
        var kinds = connectors.StorageKinds(project, EnvironmentSlug.Development);
        var piece = ExportDependencies.Piece(whole, chosen, string.IsNullOrWhiteSpace(name) ? $"{project.Name}: {chosen.First().Name}" : name.Trim(),
            kind => kinds.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.OrdinalIgnoreCase)), NodeHost.Standard);
        if (piece.Needs.NodePackages.Count > 0)
        {
            // Only the packages its automations' nodes come from, as the palette knows them (all of them when it doesn't yet).
            var palette = await catalogs.PaletteAsync(project, EnvironmentSlug.Development, null, token);
            var used = ExportDependencies.NodeTypesOf(piece);
            var from = palette.NodeTypes.Where(t => t.Package is not null && used.Contains(t.Key)).Select(t => t.Package!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (palette.Complete)
                piece.Needs.NodePackages = [.. piece.Needs.NodePackages.Where(p => from.Contains(p.Id))];
        }
        return piece;
    }

    /// <summary>The items as the export names them; refuses one it hasn't.</summary>
    private static List<ItemRef> Present(GearsExport whole, IReadOnlyCollection<ItemRef> items)
    {
        var known = ProjectImport.ItemsOf(whole);
        List<ItemRef> found = [];
        foreach (var item in items)
            found.Add(known.FirstOrDefault(k => k.Kind == item.Kind && string.Equals(k.Name, item.Name, StringComparison.OrdinalIgnoreCase)) is { } k
                ? new ItemRef(k.Kind, k.Name)
                : throw new GearsException(GearsError.NotFound, $"There's no {item.Kind} {item.Name} in the project."));
        return found;
    }

    /// <summary>Whether a path is one of the binary files that go: the logo, or a page file.</summary>
    public static bool IsAsset(string path)
        => path.StartsWith(Assets + "/", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            && (path.StartsWith(Pages.PageFileService.Folder + "/", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileNameWithoutExtension(path).Equals("logo", StringComparison.OrdinalIgnoreCase) && path.Count(c => c == '/') == 2);

    /// <summary>
    /// Works out what <paramref name="export"/> needs from its files and model (its node packages
    /// are found as they're read): storages' credentials and settings, nodes' credentials and
    /// secrets, database data sources' connection secrets, email, and the groups pages are limited to.
    /// </summary>
    public static void Need(GearsExport export, Func<string, StorageKindInfo?> storageKind, NodeTypeRegistry nodeTypes)
    {
        var needs = export.Needs;
        Dictionary<string, (string? Shape, List<string> UsedBy)> credentials = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<string>> secrets = new(StringComparer.OrdinalIgnoreCase);
        void Credential(string? name, string? shape, string by)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains("{{"))
                return;
            var found = credentials.TryGetValue(name.Trim(), out var c) ? c : credentials[name.Trim()] = (shape, []);
            if (found.Shape is null && shape is not null)
                credentials[name.Trim()] = found = (shape, found.UsedBy);
            if (!found.UsedBy.Contains(by))
                found.UsedBy.Add(by);
        }
        void Secret(string? name, string by)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains("{{"))
                return;
            var list = secrets.TryGetValue(name.Trim(), out var l) ? l : secrets[name.Trim()] = [];
            if (!list.Contains(by))
                list.Add(by);
        }

        if (export.Files.GetValueOrDefault(StorageDefinitions.Path) is { } storageJson)
            foreach (var storage in StorageDefinitions.Parse(storageJson.ToJsonString()).Storages)
            {
                var kind = storageKind(storage.Kind);
                needs.Storages.Add(new NeededStorage(storage.Name, storage.Kind, [.. (kind?.Settings ?? []).Select(s => s.Name)]));
                Credential(storage.Credential, kind?.Credentials, $"Storage {storage.Name}");
            }

        foreach (var (path, node) in export.Files)
        {
            var folder = path.StartsWith(".gears/pipelines/", StringComparison.OrdinalIgnoreCase) ? "Pipeline"
                : path.StartsWith(".gears/workflows/", StringComparison.OrdinalIgnoreCase) ? "Workflow" : null;
            if (folder is null || node is null)
                continue;
            PipelineDefinition? definition;
            try
            {
                definition = node.Deserialize<PipelineDefinition>(GearsExport.Json);
            }
            catch (JsonException)
            {
                continue;
            }
            if (definition is null)
                continue;
            var by = $"{folder} {definition.Name}";
            foreach (var step in definition.Nodes)
            {
                var type = nodeTypes.Find(step.Type);
                if (type is null)
                    continue;
                if (type.Key == "Email")
                    needs.Mail = true;
                foreach (var field in type.Settings)
                {
                    var value = step.Settings[field.Name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
                    if (field.Picks == "credential")
                        Credential(value, field.Kinds?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), by);
                    else if (field.Picks == "secret")
                        Secret(value, by);
                }
            }
        }

        foreach (var source in export.Model?.DataSources ?? [])
            if (source.Database is { } database)
            {
                Secret(database.Secret, $"Data source {source.Name}");
                if (database.Credential is { Length: > 0 } credential)
                    Credential(credential, null, $"Data source {source.Name}");
            }

        if (export.Files.GetValueOrDefault(AppBuilderRules.NavigationPath) is { } navigationJson
            && navigationJson.Deserialize<AppNavigation>(GearsExport.Json) is { } navigation)
            needs.Groups = [.. navigation.Access.Values.SelectMany(g => g).Select(g => g.Trim()).Where(g => g.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

        needs.Credentials = [.. credentials.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => new NeededCredential(c.Key, c.Value.Shape, c.Value.UsedBy))];
        needs.Secrets = [.. secrets.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(s => new NeededSecret(s.Key, s.Value))];
    }
}
