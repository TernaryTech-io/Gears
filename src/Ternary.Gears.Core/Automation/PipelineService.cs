using System.Text.Json;
using Ternary.Gears.Hosting;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>A pipeline in a list: its name, what it's for and its size.</summary>
public sealed record PipelineSummary(string Name, string? Description, int Nodes, int Connections, IReadOnlyList<string> Workers);

/// <summary>The pipelines at a commit, and the files there that aren't pipelines.</summary>
public sealed record PipelineSet(string? Commit, IReadOnlyList<PipelineSummary> Pipelines, IReadOnlyList<UnreadablePipeline> Unreadable);

/// <summary>A pipeline at a commit, with its checks against the node types the canvas offers.</summary>
public sealed record PipelineState(string? Commit, PipelineDefinition Pipeline, IReadOnlyList<PipelineIssue> Issues);

/// <summary>
/// The pipelines in <c>.gears/pipelines/{name}.json</c>, which the canvas edits. Like pages and
/// the API Builder's settings, a save commits to Development without a build (Development stays
/// applied), and other environments get it when promoted; their pipelines are read at their
/// commits.
/// </summary>
/// <remarks>
/// A save is checked against the node types the Worker was last built with (the catalog). One
/// that's broken as a file (a duplicate node, a connection to nowhere, a name that can't be a
/// file) is refused; one whose node types the catalog doesn't have yet is saved and its issues
/// returned, since the catalog may be older than the code. Promotion refuses a pipeline that
/// can't run.
/// </remarks>
public sealed class PipelineService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, NodeCatalogs catalogs,
    ModelLibraries libraries)
    : AutomationFiles(WorkerProject.PipelinesFolder, "pipeline", workspace, queue, environments, licenses, catalogs)
{
    /// <summary>
    /// The Code nodes' C#, compiled with the project's models as the server has them, so a mistake
    /// shows on its node (with its line) before the Worker is built. Models that don't compile here
    /// leave the code unchecked, with a warning.
    /// </summary>
    protected override async Task<IReadOnlyList<PipelineIssue>> MoreIssuesAsync(GearsProject project, EnvironmentSlug environment, string? commit,
        PipelineDefinition pipeline, CancellationToken token)
    {
        var code = Pipelines.Standard.CodeNodes.Of(pipeline).ToList();
        if (code.Count == 0)
            return [];
        try
        {
            var models = environment.IsDevelopment || commit is null
                ? await libraries.GetAsync(project, token)
                : await libraries.GetAtAsync(project, environment, commit, token);
            return Pipelines.Standard.CodeNodes.Check(models.Compilation, project.RootNamespace, pipeline);
        }
        catch (GearsException e)
        {
            return [.. code.Select(c => new PipelineIssue(IssueSeverity.Warning, $"nodes[{c.Node.Id}].settings.code",
                $"The code wasn't checked: {e.Message}") { Code = "code" })];
        }
    }
}

/// <summary>
/// The workflows in <c>.gears/workflows/{name}.json</c>: the same format and canvas as pipelines,
/// saved and promoted the same way. The Gears server runs them (<see cref="WorkflowRunner"/>).
/// </summary>
public sealed class WorkflowService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, NodeCatalogs catalogs,
    ModelLibraries libraries)
    : AutomationFiles(WorkflowsFolder, "workflow", workspace, queue, environments, licenses, catalogs)
{
    /// <summary>Where workflows are kept in the repository.</summary>
    public const string WorkflowsFolder = ".gears/workflows";

    /// <summary>A saved workflow's first run shouldn't wait for the models to compile.</summary>
    protected override void Saved(GearsProject project) => libraries.Warm(project);

    /// <summary>The server runs workflows, so a node type that runs only in the Worker (Code) can't be in one.</summary>
    protected override Task<IReadOnlyList<PipelineIssue>> MoreIssuesAsync(GearsProject project, EnvironmentSlug environment, string? commit,
        PipelineDefinition pipeline, CancellationToken token)
        => Task.FromResult<IReadOnlyList<PipelineIssue>>([.. pipeline.Nodes
            .Where(n => NodeHost.Standard.Find(n.Type) is { WorkerOnly: true })
            .Select(n => new PipelineIssue(IssueSeverity.Error, $"nodes[{n.Id}]",
                $"{NodeHost.Standard.Find(n.Type)!.Name} runs only in pipelines, in the Worker: in a workflow, use Script.") { Code = "node-type" })]);
}

/// <summary>
/// Pipelines' and workflows' files (one format): read at an environment's commit, or saved and
/// deleted on Development, each a commit. <paramref name="noun"/> is what messages call one.
/// </summary>
public abstract class AutomationFiles(string repositoryFolder, string noun, ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments,
    LicenseService licenses, NodeCatalogs catalogs)
{
    /// <summary>The pipelines in an environment: at the head of Development, or at another's commit.</summary>
    public async Task<PipelineSet> ListAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        var (commit, files) = await FilesAsync(project, environment, token);
        var (pipelines, unreadable) = Parse(files);
        return new PipelineSet(commit, [.. pipelines.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new PipelineSummary(
            p.Name, p.Description, p.Nodes.Count, p.Connections.Count,
            [.. p.Nodes.Select(n => n.Worker).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]))], unreadable);
    }

    /// <summary>The definitions in an environment (at the head of Development, or at another's commit), and that commit.</summary>
    public async Task<(string? Commit, IReadOnlyList<PipelineDefinition> Definitions)> DefinitionsAsync(GearsProject project, EnvironmentSlug environment,
        CancellationToken token = default)
    {
        var (commit, files) = await FilesAsync(project, environment, token);
        return (commit, Parse(files).Pipelines);
    }

    /// <summary>One pipeline in an environment, with its checks.</summary>
    /// <exception cref="GearsException">There's no such pipeline there.</exception>
    public async Task<PipelineState> GetAsync(GearsProject project, EnvironmentSlug environment, string name, CancellationToken token = default)
    {
        var (commit, files) = await FilesAsync(project, environment, token);
        var pipeline = Parse(files).Pipelines.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"There's no {noun} {name}{(environment.IsDevelopment ? "" : $" in {environments.Info(project, environment).Name}")}.");
        return new PipelineState(commit, pipeline, await CheckAsync(project, environment, commit, pipeline, token));
    }

    /// <summary>
    /// Saves a pipeline and commits it to Development: a new one when <paramref name="originalName"/>
    /// is null, otherwise that one (renamed when the names differ).
    /// </summary>
    /// <exception cref="GearsException">It's broken as a file, its name is taken, or the original doesn't exist.</exception>
    public async Task<PipelineState> SaveAsync(GearsProject project, GearsUser user, PipelineDefinition pipeline, string? originalName, CancellationToken token = default)
    {
        pipeline.Name = pipeline.Name?.Trim() ?? string.Empty;
        var issues = await CheckAsync(project, EnvironmentSlug.Development, null, pipeline, token);
        var broken = issues.Where(i => i.Severity == IssueSeverity.Error && IsStructural(i)).ToList();
        if (broken.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join(" ", broken.Select(i => i.Message)));
        var commit = await ChangeAsync(project, user, root =>
        {
            var existing = originalName is null ? null : FileOf(root, originalName)
                ?? throw new GearsException(GearsError.NotFound, $"There's no {noun} {originalName}.");
            var renamed = existing is not null && !string.Equals(Path.GetFileNameWithoutExtension(existing), pipeline.Name, StringComparison.Ordinal);
            if ((existing is null || renamed) && FileOf(root, pipeline.Name) is { } other && other != existing)
                throw new GearsException(GearsError.Conflict, $"There's already a {noun} {pipeline.Name}.");
            if (existing is not null)
                File.Delete(existing);
            var folder = Folder(root);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"{pipeline.Name}.json"), pipeline.ToJson().ReplaceLineEndings("\n") + "\n");
            // A renamed one keeps its place in its group.
            if (renamed)
                AutomationGroups.Rename(root, GroupsKind, Path.GetFileNameWithoutExtension(existing)!, pipeline.Name);
            return renamed ? $"Rename the {noun} {Path.GetFileNameWithoutExtension(existing)} to {pipeline.Name}"
                : existing is null ? $"Add the {noun} {pipeline.Name}" : $"Save the {noun} {pipeline.Name}";
        }, token);
        Saved(project);
        return new PipelineState(commit, pipeline, issues);
    }

    /// <summary>After a save.</summary>
    protected virtual void Saved(GearsProject project) { }

    /// <summary>Checks of their own, after the node types' (a pipeline's Code nodes, say).</summary>
    protected virtual Task<IReadOnlyList<PipelineIssue>> MoreIssuesAsync(GearsProject project, EnvironmentSlug environment, string? commit,
        PipelineDefinition pipeline, CancellationToken token) => Task.FromResult<IReadOnlyList<PipelineIssue>>([]);

    /// <summary>Deletes a pipeline (from Development; environments keep theirs until promoted).</summary>
    /// <exception cref="GearsException">There's no such pipeline.</exception>
    public Task<string> DeleteAsync(GearsProject project, GearsUser user, string name, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var file = FileOf(root, name) ?? throw new GearsException(GearsError.NotFound, $"There's no {noun} {name}.");
            File.Delete(file);
            AutomationGroups.Remove(root, GroupsKind, Path.GetFileNameWithoutExtension(file));
            return $"Delete the {noun} {Path.GetFileNameWithoutExtension(file)}";
        }, token);

    /// <summary>Which list of the groups file is theirs: <c>pipelines</c> or <c>workflows</c>.</summary>
    private string GroupsKind => Path.GetFileName(repositoryFolder);

    /// <summary>
    /// Their groups in an environment (<see cref="AutomationGroups"/>): as last saved on
    /// Development, at its commit elsewhere; System first, and only items there are.
    /// </summary>
    public async Task<IReadOnlyList<AutomationGroup>> GroupsAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        var names = (await ListAsync(project, environment, token)).Pipelines.Select(p => p.Name).ToList();
        AutomationGroupsFile file;
        if (!workspace.Exists(project))
            file = new AutomationGroupsFile();
        else if (environment.IsDevelopment)
            file = AutomationGroups.Read(workspace.Root(project));
        else
        {
            var commit = environments.Info(project, environment).AppliedCommit;
            var bytes = commit is null ? null : await workspace.ReadBytesAtAsync(project, commit, AutomationGroups.Path, token);
            file = AutomationGroups.Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes));
        }
        return AutomationGroups.Arrange(AutomationGroups.Of(file, GroupsKind), names);
    }

    /// <summary>
    /// Saves their groups as arranged (their order, and each one's items in order), committed to
    /// Development at once: organizing them needs no build.
    /// </summary>
    /// <exception cref="GearsException">The arrangement has problems (<see cref="AutomationGroups.Problems"/>).</exception>
    public async Task<IReadOnlyList<AutomationGroup>> SaveGroupsAsync(GearsProject project, GearsUser user, IReadOnlyList<AutomationGroupEntry> groups,
        CancellationToken token = default)
    {
        var names = (await ListAsync(project, EnvironmentSlug.Development, token)).Pipelines.Select(p => p.Name).ToList();
        var before = await GroupsAsync(project, EnvironmentSlug.Development, token);
        var cleaned = groups.Select(g => new AutomationGroupEntry { Name = g.Name?.Trim() ?? string.Empty, Items = [.. g.Items ?? []] }).ToList();
        if (AutomationGroups.Problems(cleaned, before, names).FirstOrDefault() is { } problem)
            throw new GearsException(GearsError.Validation, problem);
        await ChangeAsync(project, user, root =>
        {
            var file = AutomationGroups.Read(root);
            var list = AutomationGroups.Of(file, GroupsKind);
            list.Clear();
            list.AddRange(cleaned);
            AutomationGroups.Write(root, file);
            return $"Arrange the {noun}s' groups";
        }, token);
        return await GroupsAsync(project, EnvironmentSlug.Development, token);
    }

    /// <summary>
    /// A pipeline's checks: against the palette at its environment's commit (Gears' own node
    /// types and its node packages'), with no build.
    /// </summary>
    public async Task<IReadOnlyList<PipelineIssue>> CheckAsync(GearsProject project, EnvironmentSlug environment, string? commit, PipelineDefinition pipeline,
        CancellationToken token = default)
    {
        var issues = PipelineChecks.Check(pipeline, NodeCatalogs.Lookup(await catalogs.PaletteAsync(project, environment, commit, token)));
        // A file that's broken as a file isn't checked further.
        if (issues.Any(i => i.Severity == IssueSeverity.Error && IsStructural(i)))
            return issues;
        return [.. issues, .. await MoreIssuesAsync(project, environment, commit, pipeline, token)];
    }

    // Broken as a file, whatever the node types are.
    private static bool IsStructural(PipelineIssue issue) => issue.Code is null;

    /// <summary>
    /// The definitions as committed in an environment (Development's head), read from git without
    /// the project's lock: for what runs often in the background (the scheduler, page actions), so
    /// it never holds up a build or a Worker's start. Saves commit at once, so it's what's saved.
    /// </summary>
    public async Task<IReadOnlyList<PipelineDefinition>> CommittedDefinitionsAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return [];
        var commit = environment.IsDevelopment ? await workspace.HeadAsync(project, token) : environments.Info(project, environment).AppliedCommit;
        return commit is null ? [] : Parse(await workspace.ReadFilesAtAsync(project, commit, repositoryFolder, token)).Pipelines;
    }

    private async Task<(string? Commit, IReadOnlyList<(string Path, string Text)> Files)> FilesAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
    {
        if (!workspace.Exists(project))
            return (null, []);
        if (!environment.IsDevelopment)
        {
            var commit = environments.Info(project, environment).AppliedCommit;
            return commit is null ? (null, []) : (commit, await workspace.ReadFilesAtAsync(project, commit, repositoryFolder, token));
        }
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var folder = Folder(root);
            IReadOnlyList<(string, string)> files = Directory.Exists(folder)
                ? [.. Directory.EnumerateFiles(folder, "*.json").Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))]
                : [];
            return (await workspace.HeadAsync(project, token), files);
        }
    }

    private static (List<PipelineDefinition> Pipelines, List<UnreadablePipeline> Unreadable) Parse(IEnumerable<(string Path, string Text)> files)
    {
        List<PipelineDefinition> pipelines = [];
        List<UnreadablePipeline> unreadable = [];
        foreach (var (path, text) in files.Where(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            try { pipelines.Add(PipelineDefinition.Parse(text)); }
            catch (JsonException ex) { unreadable.Add(new UnreadablePipeline(Path.GetFileName(path), ex.Message)); }
        }
        return (pipelines, unreadable);
    }

    private async Task<string> ChangeAsync(GearsProject project, GearsUser user, Func<string, string> change, CancellationToken token)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var before = await workspace.HeadAsync(project, token);
            var root = workspace.Root(project);
            var message = change(root);
            // The Worker's Code node classes go with the pipelines that have them, so a clone builds as it is.
            if (Workspaces.WorkerProject.IsCurrent(root, project.RootNamespace))
                Workspaces.WorkerProject.WriteCodeNodes(root, Workspaces.WorkerProject.Folder(root, project.RootNamespace), project.RootNamespace);
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // A pipeline or workflow needs no build or database change, so Development stays applied if it was.
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return commit;
        }
    }

    private string Folder(string root) => Path.Combine(root, repositoryFolder.Replace('/', Path.DirectorySeparatorChar));

    // A pipeline's file, by name in any case.
    private string? FileOf(string root, string name)
    {
        var folder = Folder(root);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json").FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase))
            : null;
    }
}
