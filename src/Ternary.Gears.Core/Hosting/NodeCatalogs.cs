using System.Text.Json;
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
/// </remarks>
public sealed record NodeTypeInfo(string Key, string Name, string? Category, string? Description, string Gather, bool ChangesShape,
    IReadOnlyList<string> Outputs, IReadOnlyList<NodeSettingField> Settings, string? Assembly, string? OutputsFrom = null,
    string? Kind = null, bool Standard = false)
{
    /// <summary>What the catalog says of a node type found in code.</summary>
    public static NodeTypeInfo From(NodeTypeDescriptor t, bool standard = false)
        => new(t.Key, t.Name, t.Category, t.Description, t.Gather.ToString(), t.ChangesShape, t.Outputs, t.Settings,
            t.Type.Assembly.GetName().Name, t.OutputsFrom, t.Kind.ToString(), standard);
}

/// <summary>A pipeline's checks against the node types it was built with.</summary>
public sealed record PipelineCheck(string Name, IReadOnlyList<PipelineIssue> Issues);

/// <summary>A pipeline file that isn't a pipeline.</summary>
public sealed record UnreadablePipeline(string File, string Error);

/// <summary>What a project's Worker was built with at a commit.</summary>
public sealed record NodeCatalog(string Commit, DateTime Described, IReadOnlyList<NodeTypeInfo> NodeTypes,
    IReadOnlyList<PipelineCheck> Pipelines, IReadOnlyList<UnreadablePipeline> Unreadable)
{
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
    public static IReadOnlyList<NodeTypeInfo> Standard { get; } =
        [.. NodeTypeRegistry.FromAssemblies(typeof(PipelineRuntime).Assembly).Types.OrderBy(t => t.Key).Select(t => NodeTypeInfo.From(t, true))];

    /// <summary>
    /// The node types a pipeline can use: the standard ones, then the Worker's own from its catalog
    /// (the Worker's copy of a standard one gives way to the server's, which is current).
    /// </summary>
    public static IReadOnlyList<NodeTypeInfo> WithStandard(NodeCatalog? catalog)
        => [.. Standard, .. (catalog?.NodeTypes ?? []).Where(t => !Standard.Any(s => string.Equals(s.Key, t.Key, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>
    /// Describes the Worker built in <paramref name="folder"/> at <paramref name="commit"/>, and keeps
    /// it. Null when it has no Worker; throws when describing fails.
    /// </summary>
    /// <exception cref="GearsException">The Worker couldn't describe itself (its output is the message).</exception>
    public async Task<NodeCatalog?> DescribeAsync(GearsProject project, string folder, string commit, CancellationToken token = default)
    {
        if (!WorkerProject.Exists(folder, project.RootNamespace))
            return null;
        return Keep(project, commit, DescribedLine(await workspace.DescribeWorkerAsync(project, folder, token)));
    }

    /// <summary>
    /// Describes the Worker Gears generated and built in <paramref name="folder"/>
    /// (<see cref="ProjectWorkspace.BuildGeneratedWorkerAsync"/>) at <paramref name="commit"/>, and keeps it.
    /// </summary>
    /// <exception cref="GearsException">The Worker couldn't describe itself (its output is the message).</exception>
    public async Task<NodeCatalog> DescribeGeneratedAsync(GearsProject project, string folder, string commit, CancellationToken token = default)
        => Keep(project, commit, DescribedLine(await workspace.DescribeGeneratedWorkerAsync(project, folder, token)));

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

    /// <summary>Keeps what a Worker described at <paramref name="commit"/>, replacing what was kept there.</summary>
    public NodeCatalog Keep(GearsProject project, string commit, string line)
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
        return catalog;
    }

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
                var (build, folder, packages) = await workspace.BuildGeneratedWorkerAsync(project, EnvironmentSlug.Development, workspace.Root(project), context.Log, context.Token);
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
        var document = JsonSerializer.Deserialize<Described>(json, Json) ?? new Described([], [], []);
        return new NodeCatalog(commit, described, document.NodeTypes ?? [], document.Pipelines ?? [], document.Unreadable ?? []);
    }

    private sealed record Described(List<NodeTypeInfo>? NodeTypes, List<PipelineCheck>? Pipelines, List<UnreadablePipeline>? Unreadable);
}
