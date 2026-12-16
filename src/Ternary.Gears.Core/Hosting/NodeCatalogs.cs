using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Hosting;

/// <summary>A node type in a Worker's build: what the canvas's palette shows.</summary>
/// <remarks>
/// <c>OutputsFrom</c>: the setting whose values are outputs too (an output per model an Extract node reads).
/// <c>Kind</c>: its "Add a next step" list (<see cref="NodeKind"/>); null from a Worker built before kinds.
/// <c>Standard</c>: one of Gears' own (in Ternary.Gears.Core), which needs no Worker build to be offered.
/// <c>Package</c>: the node package it's from, in the palette.
/// <c>WorkerOnly</c>: it runs only in the Worker (the Code node): not in workflows, nor with Execute step.
/// </remarks>
/// <c>Connector</c>: the key of the connector it's part of; null for none.
public sealed record NodeTypeInfo(string Key, string Name, string? Category, string? Description, string Gather, bool ChangesShape,
    IReadOnlyList<string> Outputs, IReadOnlyList<NodeSettingField> Settings, string? Assembly, string? OutputsFrom = null,
    string? Kind = null, bool Standard = false, string? Package = null, bool WorkerOnly = false, string? Connector = null)
{
    /// <summary>For a trigger: an example of the item it sends (<see cref="NodeTypeAttribute.Sends"/>); null when it doesn't say, or from a Worker built before it.</summary>
    public System.Text.Json.Nodes.JsonObject? Sends { get; init; }

    /// <summary>What the catalog says of a node type found in code.</summary>
    public static NodeTypeInfo From(NodeTypeDescriptor t, bool standard = false)
        => new(t.Key, t.Name, t.Category, t.Description, t.Gather.ToString(), t.ChangesShape, t.Outputs, t.Settings,
            t.Type.Assembly.GetName().Name, t.OutputsFrom, t.Kind.ToString(), standard, WorkerOnly: t.WorkerOnly, Connector: t.Connector)
        {
            Sends = (System.Text.Json.Nodes.JsonObject?)t.Sends?.DeepClone()
        };
}

/// <summary>A node package in the palette: its node types' keys, and whether a Worker has been built with it to list them.</summary>
public sealed record PalettePackage(string Id, string? Version, IReadOnlyList<string> NodeTypes, bool Read);

/// <summary>
/// What the palette offers at a commit: Gears' own node types, the node packages', and a
/// Worker in the repository's; the packages; and the commit's catalog (its pipelines' checks).
/// </summary>
/// <remarks><c>Complete</c>: every node type the commit has is known (no package or Worker in the repository waits for a build to list its own).</remarks>
public sealed record NodePalette(string? Commit, IReadOnlyList<NodeTypeInfo> NodeTypes, IReadOnlyList<PalettePackage> Packages, NodeCatalog? Catalog, bool Complete = true);

/// <summary>A pipeline's checks against the node types it was built with.</summary>
public sealed record PipelineCheck(string Name, IReadOnlyList<PipelineIssue> Issues);

/// <summary>A pipeline file that isn't a pipeline.</summary>
public sealed record UnreadablePipeline(string File, string Error);

/// <summary>What a project's Worker was built with at a commit.</summary>
/// <remarks><c>Connectors</c>: the connectors among its node packages and projects (empty from a Worker built before them).</remarks>
public sealed record NodeCatalog(string Commit, DateTime Described, IReadOnlyList<NodeTypeInfo> NodeTypes,
    IReadOnlyList<PipelineCheck> Pipelines, IReadOnlyList<UnreadablePipeline> Unreadable)
{
    /// <summary>The connectors the Worker was built with.</summary>
    public IReadOnlyList<Connectors.ConnectorInfo> Connectors { get; init; } = [];

    /// <summary>Whether a pipeline can't run: it has an error, or a file isn't a pipeline.</summary>
    public bool HasErrors => Unreadable.Count > 0 || Pipelines.Any(p => p.Issues.Any(i => i.Severity == IssueSeverity.Error));

    /// <summary>Its problems, one per line, for a run's log.</summary>
    public IEnumerable<string> Problems()
        => Unreadable.Select(u => $"{u.File} isn't a pipeline: {u.Error}")
            .Concat(Pipelines.SelectMany(p => p.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => $"{p.Name}, {i.Path}: {i.Message}")));
}

/// <summary>
/// The node types each commit's Worker was built with (<see cref="GearsNodeCatalog"/>): read with
/// <c>gears-work describe</c> when Gears builds the Worker (to start it, to promote it, or when
/// asked to), so the Studio and promotion know what the code has without building it again.
/// </summary>
public sealed class NodeCatalogs(ProjectWorkspace workspace, BuildQueue queue, LicenseService licenses, IDataSourceProvider<IGearsRecord, Key> db)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// Gears' own node types (Data Source, Conversion, Map, Rule, Validate…), from Ternary.Gears.Core:
    /// the server knows them without a Worker, so the palette has them before anything's built.
    /// </summary>
    /// <remarks>The shipped connectors' node types are standard too (<see cref="Connectors.ShippedConnectors"/>).</remarks>
    public static IReadOnlyList<NodeTypeInfo> Standard => StandardTypes.Value;

    private static readonly Lazy<IReadOnlyList<NodeTypeInfo>> StandardTypes = new(() =>
        [.. NodeTypeRegistry.FromAssemblies([.. Connectors.ShippedConnectors.WithEngine]).Types.OrderBy(t => t.Key).Select(t => NodeTypeInfo.From(t, true))]);

    /// <summary>
    /// The node types a pipeline can use: the standard ones, then the Worker's own from its catalog
    /// (the Worker's copy of a standard one gives way to the server's, which is current).
    /// </summary>
    public static IReadOnlyList<NodeTypeInfo> WithStandard(NodeCatalog? catalog)
        => [.. Standard, .. (catalog?.NodeTypes ?? []).Where(t => !Standard.Any(s => string.Equals(s.Key, t.Key, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>
    /// Describes the Worker Gears generated and built in <paramref name="folder"/>
    /// (<see cref="ProjectWorkspace.BuildWorkerAsync"/>) at <paramref name="commit"/>, and keeps it.
    /// </summary>
    /// <exception cref="GearsException">The Worker couldn't describe itself (its output is the message).</exception>
    public async Task<NodeCatalog> DescribeGeneratedAsync(GearsProject project, string folder, string commit, CancellationToken token = default)
        => await KeepAsync(project, commit, DescribedLine(await workspace.DescribeGeneratedWorkerAsync(project, folder, token)), token);

    /// <summary>
    /// Describes the generated Worker in <paramref name="folder"/> without keeping it: what a
    /// change that isn't committed yet (a node package being pushed) would give.
    /// </summary>
    /// <exception cref="GearsException">The Worker couldn't describe itself (its output is the message).</exception>
    public async Task<(NodeCatalog Catalog, string Json)> TryDescribeGeneratedAsync(GearsProject project, string folder, CancellationToken token = default)
    {
        var line = DescribedLine(await workspace.DescribeGeneratedWorkerAsync(project, folder, token));
        return (Parse("", DateTime.UtcNow, line), line);
    }

    /// <summary>
    /// Keeps what a Worker described at <paramref name="commit"/>, replacing what was kept there,
    /// and each of the commit's node packages' node types (<see cref="GearsNodePackage"/>).
    /// </summary>
    public async Task<NodeCatalog> KeepAsync(GearsProject project, string commit, string line, CancellationToken token = default)
    {
        var catalog = Parse(commit, DateTime.UtcNow, line);
        var record = db.Find<GearsNodeCatalog>(q => q.ToList()).FirstOrDefault(c => c.ProjectId == project.Id && c.Commit == commit);
        if (record is null)
            db.Insert(new GearsNodeCatalog { ProjectId = project.Id, Commit = commit, Json = line, Described = catalog.Described });
        else
        {
            record.Json = line;
            record.Described = catalog.Described;
            db.Update(record);
        }
        await RememberPackagesAsync(project, commit, catalog, token);
        return catalog;
    }

    /// <summary>Records the node types of each node package at <paramref name="commit"/> that isn't recorded yet, from <paramref name="catalog"/>.</summary>
    private async Task RememberPackagesAsync(GearsProject project, string commit, NodeCatalog catalog, CancellationToken token)
    {
        var known = db.Find<GearsNodePackage>(q => q.ToList()).Where(p => p.ProjectId == project.Id).Select(p => p.Blob).ToHashSet(StringComparer.Ordinal);
        foreach (var (path, blob) in await workspace.NodePackagesAtAsync(project, commit, token))
        {
            if (known.Contains(blob) || await workspace.ReadBytesAtAsync(project, commit, path, token) is not { } bytes)
                continue;
            NodePackage package;
            try { package = NodePackageFile.Read(bytes, project.RootNamespace); }
            catch (GearsException) { continue; }
            var names = package.AssemblyNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var types = catalog.NodeTypes.Where(t => t.Assembly is { } a && names.Contains(a)).ToList();
            db.Insert(new GearsNodePackage
            {
                ProjectId = project.Id, Blob = blob, PackageId = package.Id, PackageVersion = package.Version,
                Json = JsonSerializer.Serialize(types, Json), Described = catalog.Described
            });
            known.Add(blob);
        }
    }

    /// <summary>
    /// What the palette offers at an environment's commit (Development's head), with no build:
    /// Gears' own node types, each node package's from when a Worker was built with it (by the
    /// package file's blob, so at any commit that has the same file), and a Worker in the
    /// repository's own from the commit's catalog (or the last one, on Development).
    /// </summary>
    public async Task<NodePalette> PaletteAsync(GearsProject project, EnvironmentSlug kind, string? applied, CancellationToken token = default)
    {
        var commit = kind.IsDevelopment && workspace.Exists(project) ? await workspace.HeadAsync(project, token) : applied;
        if (commit is null)
            return new NodePalette(null, Standard, [], null);
        var catalog = Get(project, commit) ?? (kind.IsDevelopment ? Latest(project) : null);
        var recorded = db.Find<GearsNodePackage>(q => q.ToList()).Where(p => p.ProjectId == project.Id).ToDictionary(p => p.Blob, StringComparer.Ordinal);
        List<PalettePackage> packages = [];
        List<NodeTypeInfo> types = [.. Standard];
        HashSet<string> packageAssemblies = new(StringComparer.OrdinalIgnoreCase);
        void Add(IEnumerable<NodeTypeInfo> more)
        {
            foreach (var type in more.Where(t => !types.Any(s => string.Equals(s.Key, t.Key, StringComparison.OrdinalIgnoreCase))))
                types.Add(type);
        }
        foreach (var (path, blob) in await workspace.NodePackagesAtAsync(project, commit, token))
        {
            if (recorded.TryGetValue(blob, out var record))
            {
                var own = JsonSerializer.Deserialize<List<NodeTypeInfo>>(record.Json, Json) ?? [];
                packages.Add(new PalettePackage(record.PackageId, record.PackageVersion, [.. own.Select(t => t.Key)], true));
                foreach (var assembly in own.Select(t => t.Assembly).OfType<string>())
                    packageAssemblies.Add(assembly);
                Add(own.Select(t => t with { Package = record.PackageId }));
                continue;
            }
            // In the commit, but no Worker has been built with it yet (committed with a code push, say).
            var name = Path.GetFileNameWithoutExtension(path);
            NodePackage? read = null;
            if (await workspace.ReadBytesAtAsync(project, commit, path, token) is { } bytes)
                try { read = NodePackageFile.Read(bytes, project.RootNamespace); } catch (GearsException) { }
            packages.Add(new PalettePackage(read?.Id ?? name, read?.Version, [], false));
            foreach (var assembly in read?.AssemblyNames ?? [])
                packageAssemblies.Add(assembly);
            // What the last Worker build listed of it, if it had this assembly then.
            Add((catalog?.NodeTypes ?? []).Where(t => t.Assembly is { } a && read is not null && read.AssemblyNames.Contains(a, StringComparer.OrdinalIgnoreCase))
                .Select(t => t with { Package = read!.Id }));
        }
        // The repository's own (the node projects the Worker references, and the Worker's): what the
        // catalog has from no package. (A Worker built before node types named their assembly lists them without one.)
        Add((catalog?.NodeTypes ?? []).Where(t => t.Assembly is null || !packageAssemblies.Contains(t.Assembly)));
        // Without a build, the types are all known when the commit has no node projects (every project
        // has its Worker in the code now, with Gears' own types; Project-Build-Plan step 4a) and every
        // package's are read. A Worker from before the move with node types of its own waits for a build.
        var worker = $"{project.RootNamespace}.Worker";
        var ownWorker = await workspace.ReadBytesAtAsync(project, commit, $"src/{worker}/{WorkerProject.TargetsFile}", token) is not { } targets
            ? await workspace.ReadBytesAtAsync(project, commit, $"src/{worker}/{worker}.csproj", token) is not null
            : !System.Text.Encoding.UTF8.GetString(targets).Contains(WorkerProject.LayoutMarker, StringComparison.Ordinal);
        var complete = catalog is not null
            || (!ownWorker && !await workspace.HasNodeProjectsAtAsync(project, commit, token) && packages.All(p => p.Read));
        return new NodePalette(commit, types, packages, catalog, complete);
    }

    /// <summary>What the checks need of a palette's node types; null while some aren't known (so types aren't checked).</summary>
    public static Func<string, NodeTypeShape?>? Lookup(NodePalette palette)
        => !palette.Complete ? null
            : key => palette.NodeTypes.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase)) is { } t
                ? new NodeTypeShape(t.Key, t.Name, t.Outputs) { OutputsFrom = t.OutputsFrom }
                : null;

    /// <summary>The JSON line a <c>gears-work describe</c> printed.</summary>
    /// <exception cref="GearsException">It failed, or printed none.</exception>
    private static string DescribedLine(ProcessResult result)
    {
        var line = result.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        if (!result.Succeeded || line is null)
            throw new GearsException(GearsError.Validation, $"The Worker couldn't list its node types: {result.Output.Trim()}");
        return line;
    }

    /// <summary>The catalog described at a commit, if it was.</summary>
    public NodeCatalog? Get(GearsProject project, string commit)
        => db.Find<GearsNodeCatalog>(q => q.ToList()).FirstOrDefault(c => c.ProjectId == project.Id && c.Commit == commit) is { } record
            ? Parse(record.Commit, record.Described, record.Json)
            : null;

    /// <summary>
    /// The catalog last described for the project, at any commit: what the canvas offers when the
    /// current commit hasn't been built (saving a pipeline commits without a build).
    /// </summary>
    public NodeCatalog? Latest(GearsProject project)
        => db.Find<GearsNodeCatalog>(q => q.ToList()).Where(c => c.ProjectId == project.Id).MaxBy(c => c.Described) is { } record
            ? Parse(record.Commit, record.Described, record.Json)
            : null;

    /// <summary>
    /// What the checks need of a catalog's node types, the standard ones included (null with no
    /// catalog: a Worker's own types aren't known, so the types aren't checked).
    /// </summary>
    public static Func<string, NodeTypeShape?>? Lookup(NodeCatalog? catalog)
        => catalog is null ? null : key => WithStandard(catalog).FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase)) is { } t
            ? new NodeTypeShape(t.Key, t.Name, t.Outputs) { OutputsFrom = t.OutputsFrom }
            : null;

    /// <summary>
    /// Starts a run that builds the Worker for the head of Development (the one Gears generates,
    /// with the node packages) and describes it, so the catalog is current without starting it.
    /// </summary>
    /// <exception cref="GearsException">The project has no repository, or a build is running.</exception>
    public async Task<BuildRun> RefreshAsync(GearsProject project, GearsUser user)
    {
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var projectLock = await queue.LockAsync(project);
        try
        {
            return queue.Start(project, user, "List the Worker's node types", projectLock, async context =>
            {
                var commit = await workspace.HeadAsync(project, context.Token);
                context.Log("Building the Worker.");
                var (build, folder, packages) = await workspace.BuildWorkerAsync(project, EnvironmentSlug.Development, workspace.Root(project), context.Log, context.Token);
                foreach (var problem in packages.Problems)
                    context.Log($"  {problem}");
                if (!build.Succeeded)
                {
                    context.Log("The build failed.");
                    return new BuildOutcome(BuildStatus.Failed);
                }
                var catalog = await DescribeGeneratedAsync(project, folder, commit, context.Token);
                context.Log($"  {catalog.NodeTypes.Count} node type{(catalog.NodeTypes.Count == 1 ? "" : "s")}: {string.Join(", ", catalog.NodeTypes.Select(t => t.Key))}.");
                return Report(catalog, context.Log) ? new BuildOutcome(BuildStatus.Warning, commit) : new BuildOutcome(BuildStatus.Succeeded, commit);
            });
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>Logs a catalog's problems; returns whether it has any.</summary>
    public static bool Report(NodeCatalog catalog, Action<string> log)
    {
        foreach (var problem in catalog.Problems())
            log($"  {problem}");
        return catalog.HasErrors;
    }

    private static NodeCatalog Parse(string commit, DateTime described, string json)
    {
        var document = JsonSerializer.Deserialize<Described>(Renamed(json), Json) ?? new Described([], [], [], []);
        return new NodeCatalog(commit, described, document.NodeTypes ?? [], document.Pipelines ?? [], document.Unreadable ?? [])
        {
            Connectors = document.Connectors ?? []
        };
    }

    /// <summary>Reads what a Worker described (<c>gears-work describe</c>'s JSON), for tests and tools.</summary>
    public static NodeCatalog Read(string commit, string json) => Parse(commit, DateTime.UtcNow, json);

    /// <summary>
    /// A catalog from before connectors were named so (kept, or described by a Worker built then)
    /// calls them integrations: <c>integrations</c>, and the <c>integration</c> each node type,
    /// credential shape and storage kind is from.
    /// </summary>
    private static string Renamed(string json)
    {
        if (!json.Contains("\"integration", StringComparison.Ordinal) || JsonNode.Parse(json) is not JsonObject document)
            return json;
        static void Rename(JsonObject o, string from, string to)
        {
            if (o.Remove(from, out var value) && !o.ContainsKey(to))
                o[to] = value;
        }
        static void RenameIn(JsonNode? items)
        {
            foreach (var item in (items as JsonArray ?? []).OfType<JsonObject>())
                Rename(item, "integration", "connector");
        }
        Rename(document, "integrations", "connectors");
        RenameIn(document["nodeTypes"]);
        foreach (var connector in (document["connectors"] as JsonArray ?? []).OfType<JsonObject>())
        {
            RenameIn(connector["credentials"]);
            RenameIn(connector["storages"]);
        }
        return document.ToJsonString();
    }

    private sealed record Described(List<NodeTypeInfo>? NodeTypes, List<PipelineCheck>? Pipelines, List<UnreadablePipeline>? Unreadable,
        List<Connectors.ConnectorInfo>? Connectors);
}
