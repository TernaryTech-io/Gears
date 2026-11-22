using System.Collections.Concurrent;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>A commit, as promotion lists them.</summary>
/// <param name="Commit">The id.</param>
/// <param name="Author">Who made it.</param>
/// <param name="Date">When.</param>
/// <param name="Subject">Its message's first line.</param>
public sealed record CommitInfo(string Commit, string Author, DateTimeOffset Date, string Subject);

/// <summary>What promoting to an environment would do.</summary>
/// <param name="Target">The environment promoted to.</param>
/// <param name="Source">The environment promoted from.</param>
/// <param name="Commit">The commit that would move: the source's applied commit.</param>
/// <param name="Current">The target's applied commit, if any.</param>
/// <param name="Commits">The commits that would arrive, newest first.</param>
/// <param name="Migrations">
/// The migrations the target database would run, per category, with their SQL, once a preview
/// for <paramref name="Commit"/> has run; <see langword="null"/> until then.
/// </param>
/// <param name="Configured">Whether the target's database is configured.</param>
public sealed record PromotionPlan(
    EnvironmentSlug Target, EnvironmentSlug Source, string? Commit, string? Current, IReadOnlyList<CommitInfo> Commits,
    IReadOnlyList<DatabaseStep>? Migrations, bool Configured)
{
    /// <summary>Whether there's anything to promote.</summary>
    public bool UpToDate => Commit is null || Commit == Current;

    /// <summary>Whether the target's database would change.</summary>
    public bool ChangesDatabase => Migrations?.Any(m => m.Changed) == true;
}

/// <summary>
/// Moves an already-built commit to the next environment in the promote order (D4): Development,
/// then each environment the project adds (Testing, Production, Staging, …).
/// Each environment has its own checkout (<see cref="ProjectWorkspace.CheckoutAsync"/>) and database.
/// A preview builds the commit there and shows the migration script; promoting runs the same
/// migrations against the target database, then pins the commit.
/// </summary>
public sealed class PromotionService(ProjectWorkspace workspace, EnvironmentService environments, BuildQueue queue, LicenseService licenses,
    Vault.ProjectVault vault, Hosting.NodeCatalogs catalogs, Automation.ModelLibraries libraries)
{
    // The last preview per project and target: the commit it was for, and its migrations.
    private readonly ConcurrentDictionary<(Key Project, EnvironmentSlug Target), (string Commit, IReadOnlyList<DatabaseStep> Steps)> _previews = new();

    /// <summary>The environment <paramref name="target"/> is promoted from: the one before it in the promote order.</summary>
    /// <exception cref="GearsException">Development isn't promoted to (Studio saves and pushes land there), or there's no such environment.</exception>
    public EnvironmentSlug SourceOf(GearsProject project, EnvironmentSlug target)
        => environments.SourceOf(project, target)
            ?? throw new GearsException(GearsError.Validation, "Development isn't promoted to: saves and pushes land there.");

    // An environment's name, for messages and logs.
    private string Name(GearsProject project, EnvironmentSlug slug) => environments.Info(project, slug).Name;

    /// <summary>What promoting to <paramref name="target"/> would do now.</summary>
    public async Task<PromotionPlan> PlanAsync(GearsProject project, EnvironmentSlug target, CancellationToken token = default)
    {
        var source = SourceOf(project, target);
        var commit = environments.Info(project, source).AppliedCommit;
        var current = environments.Info(project, target).AppliedCommit;
        var configured = environments.ConnectionString(project, target) is not null;
        if (commit is null || !workspace.Exists(project))
            return new PromotionPlan(target, source, null, current, [], null, configured);

        var log = await workspace.LogAsync(project, current, commit, 50, token);
        var commits = log.Select(c => new CommitInfo(c.Commit, c.Author, c.Date, c.Subject)).ToList();
        var migrations = _previews.TryGetValue((project.Id, target), out var preview) && preview.Commit == commit ? preview.Steps : null;
        return new PromotionPlan(target, source, commit, current, commits, migrations, configured);
    }

    /// <summary>
    /// Starts a run that checks out and builds the commit for <paramref name="target"/> and works
    /// out the migrations its database would run. <see cref="PlanAsync"/> shows them afterwards.
    /// </summary>
    public async Task<BuildRun> PreviewAsync(GearsProject project, GearsUser user, EnvironmentSlug target, CancellationToken token = default)
    {
        var (commit, connection) = await ReadyAsync(project, target, token);
        return await StartAsync(project, user, $"Preview promotion to {Name(project, target)}", async context =>
        {
            var folder = await PrepareAsync(project, target, commit, context);
            if (folder is null)
                return new BuildOutcome(BuildStatus.Failed);
            var steps = await ScriptAsync(project, folder, connection, context);
            if (steps is null)
                return new BuildOutcome(BuildStatus.Failed);
            _previews[(project.Id, target)] = (commit, steps);
            return new BuildOutcome(BuildStatus.Succeeded, commit);
        });
    }

    /// <summary>
    /// Starts a run that promotes <paramref name="commit"/> to <paramref name="target"/>: builds it in
    /// the target's checkout, migrates the target's database, and pins the commit.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who promotes.</param>
    /// <param name="target">Testing or Production.</param>
    /// <param name="commit">The commit the caller reviewed; refused if the source has moved on since.</param>
    /// <param name="confirmed">Whether the caller saw the preview's migrations; needed when the database changes.</param>
    /// <param name="token">Cancels the checks before the run starts.</param>
    public async Task<BuildRun> PromoteAsync(GearsProject project, GearsUser user, EnvironmentSlug target, string commit, bool confirmed, CancellationToken token = default)
    {
        var (ready, connection) = await ReadyAsync(project, target, token);
        if (ready != commit)
            throw new GearsException(GearsError.Conflict, $"{Name(project, SourceOf(project, target))} has moved on since this was reviewed. Review the promotion again.");
        if (!_previews.TryGetValue((project.Id, target), out var preview) || preview.Commit != commit)
            throw new GearsException(GearsError.Conflict, "Preview the promotion first, to see what it changes in the database.");
        if (preview.Steps.Any(s => s.Changed) && !confirmed)
            throw new GearsException(GearsError.Conflict, $"Promoting changes the {Name(project, target)} database. Review the migrations, then confirm.");

        return await StartAsync(project, user, $"Promote to {Name(project, target)}", async context =>
        {
            var folder = await PrepareAsync(project, target, commit, context);
            if (folder is null)
                return new BuildOutcome(BuildStatus.Failed);
            context.Log($"Updating the {Name(project, target)} database.");
            var (result, _) = await workspace.DatabaseInAsync(project, folder, "migrate", connection, context.Log, context.Token);
            if (!result.Succeeded)
            {
                context.Log($"The {Name(project, target)} database couldn't be updated, so {Name(project, target)} stays on {Short(environments.Info(project, target).AppliedCommit)}.");
                return new BuildOutcome(BuildStatus.Failed);
            }
            // Datasets with Promote values get the promoted commit's values.
            var before = environments.Info(project, target).AppliedCommit is { } current ? await workspace.ReadDatasetsAtAsync(project, current, context.Token) : [];
            var values = Modeling.Datasets.Promote(before, workspace.ReadDatasetsIn(folder));
            if (values.Count > 0)
            {
                context.Log($"Writing the datasets' values to {Name(project, target)}.");
                var (written, steps) = await workspace.SyncDatasetsAsync(project, folder, values, connection, context.Log, context.Token);
                foreach (var step in steps.Where(s => s.Succeeded))
                    context.Log($"  {step.Category}: {step.Message}");
                if (written is { Succeeded: false })
                    context.Log("  The datasets' values couldn't all be written.");
            }
            environments.MarkApplied(project, target, commit, new ReleaseNote(user, $"Promote to {Name(project, target)}"));
            // Its workflows run on the server: their models compile now, not on the first web hook.
            libraries.WarmAt(project, target, commit);
            _previews.TryRemove((project.Id, target), out _);
            context.Log($"  {Name(project, target)} is on {Short(commit)}.");
            // The vault's names come along, without values: they're filled in on the target.
            var status = BuildStatus.Succeeded;
            try
            {
                var added = vault.CopyNames(project, SourceOf(project, target), target);
                if (added.Count > 0)
                    context.Log($"  Added {added.Count} {(added.Count == 1 ? "secret" : "secrets")} to the {Name(project, target)} vault, without values: {string.Join(", ", added)}. Set them on its Vault page.");
            }
            catch (Exception e)
            {
                context.Log($"  The vault's names couldn't be added to {Name(project, target)}: {e.GetBaseException().Message}");
                status = BuildStatus.Warning;
            }
            return new BuildOutcome(status, commit);
        });
    }

    /// <summary>The commit to promote and the target's connection, or why promoting can't start.</summary>
    private async Task<(string Commit, string Connection)> ReadyAsync(GearsProject project, EnvironmentSlug target, CancellationToken token)
    {
        licenses.EnsureWritable();
        var plan = await PlanAsync(project, target, token);
        if (plan.Commit is null)
            throw new GearsException(GearsError.Conflict, $"{plan.Source} has nothing to promote yet. Its database is updated when a change is saved (or applied, for Testing).");
        if (plan.UpToDate)
            throw new GearsException(GearsError.Conflict, $"{Name(project, target)} is already on {Short(plan.Commit)}.");
        var connection = environments.ConnectionString(project, target)
            ?? throw new GearsException(GearsError.Validation, $"The {Name(project, target)} database isn't configured. An owner can set its connection on the environment's Overview.");
        return (plan.Commit, connection);
    }

    private async Task<BuildRun> StartAsync(GearsProject project, GearsUser user, string title, Func<BuildContext, Task<BuildOutcome>> job)
    {
        var projectLock = await queue.LockAsync(project);
        try
        {
            return queue.Start(project, user, title, projectLock, job);
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>Checks the commit out in the target's folder and builds it there.</summary>
    private async Task<string?> PrepareAsync(GearsProject project, EnvironmentSlug target, string commit, BuildContext context)
    {
        context.Log($"Checking out {Short(commit)} for {Name(project, target)}.");
        var folder = await workspace.CheckoutAsync(project, target, commit, context.Log, context.Token);
        context.Log("Building.");
        var build = await workspace.BuildAsync(project, folder, context.Log, context.Token);
        if (!build.Succeeded)
        {
            context.Log("The build failed.");
            return null;
        }
        return await PipelinesRunAsync(project, target, folder, commit, context) ? folder : null;
    }

    /// <summary>
    /// Whether the commit's pipelines can run in the target: the checkout's Worker must build with
    /// its node projects (or, for a commit from before Project-Build-Plan step 4a, the Worker Gears
    /// generates for it, with its node packages), and the pipelines must pass their checks against
    /// its node types (a node type a node project no longer has, say). Logs why not. A
    /// commit with no pipelines needs no Worker.
    /// </summary>
    private async Task<bool> PipelinesRunAsync(GearsProject project, EnvironmentSlug target, string folder, string commit, BuildContext context)
    {
        var pipelines = Path.Combine(folder, WorkerProject.PipelinesFolder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(pipelines) || !Directory.EnumerateFiles(pipelines, "*.json").Any())
            return true;
        context.Log("Building the Worker and checking the pipelines against its node types.");
        Hosting.NodeCatalog catalog;
        try
        {
            var (build, generated, packages) = await workspace.BuildWorkerAsync(project, target, folder, context.Log, context.Token);
            foreach (var problem in packages.Problems)
                context.Log($"  {problem}");
            if (!build.Succeeded)
            {
                context.Log("The Worker didn't build, so the commit's pipelines couldn't run. It isn't promoted.");
                return false;
            }
            catalog = await catalogs.DescribeGeneratedAsync(project, generated, commit, context.Token);
        }
        catch (GearsException ex)
        {
            context.Log(ex.Message);
            return false;
        }
        if (Hosting.NodeCatalogs.Report(catalog, context.Log))
        {
            context.Log("A pipeline can't run with this commit's node types, so it isn't promoted. Fix the pipelines (or the code), then promote again.");
            return false;
        }
        context.Log($"  {catalog.Pipelines.Count} pipeline{(catalog.Pipelines.Count == 1 ? "" : "s")} and {catalog.NodeTypes.Count} node type{(catalog.NodeTypes.Count == 1 ? "" : "s")}: fine.");
        return true;
    }

    /// <summary>The migrations the database would run, logged with their SQL.</summary>
    private async Task<IReadOnlyList<DatabaseStep>?> ScriptAsync(GearsProject project, string folder, string connection, BuildContext context)
    {
        context.Log("Working out the migrations.");
        var (result, steps) = await workspace.DatabaseInAsync(project, folder, "script", connection, null, context.Token);
        if (!result.Succeeded || steps.Count == 0)
        {
            context.Log(result.Output.Trim());
            context.Log("The migrations couldn't be worked out. If the project is older than promotion, run Update database on Development (it brings GearsDb.cs up to date), then promote again.");
            return null;
        }
        foreach (var step in steps)
            context.Log(step.Changed
                ? $"  {step.Category}: {string.Join(", ", step.Pending ?? [])}"
                : $"  {step.Category}: no changes");
        return steps;
    }

    private static string Short(string? commit) => commit is null ? "nothing" : commit[..Math.Min(7, commit.Length)];
}
