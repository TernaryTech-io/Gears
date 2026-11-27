using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Modeling;

/// <summary>A project's model as the designer reads it.</summary>
/// <param name="Document">The document, at <see cref="ModelDocument.BaseCommit"/>.</param>
/// <param name="Provider">The project's provider, and what it supports.</param>
public sealed record ProjectModel(ModelDocument Document, DataSourceProvider Provider);

/// <summary>What saving would do, or why it can't.</summary>
/// <param name="Issues">Problems in the document; when any, nothing is saved.</param>
/// <param name="Changes">The changes, most severe first.</param>
/// <param name="NeedsConfirmation">Whether a change is risky or destructive and must be confirmed.</param>
/// <param name="Run">The started run, when saving went ahead.</param>
public sealed record SaveResult(List<ModelIssue> Issues, List<ModelChange> Changes, bool NeedsConfirmation, BuildRun? Run = null);

/// <summary>
/// What a build of Development would do (Project-Build-Plan step 1): its built commit, the model
/// saves since (how many, from which commit), their changes, and whether any needs confirming.
/// </summary>
public sealed record BuildPreview(string? BuiltCommit, int Saves, string? Since, IReadOnlyList<ModelChange> Changes, bool NeedsConfirmation)
{
    /// <summary>The running parts a build would restart (Project-Build-Plan step 2), filled in by the server.</summary>
    public IReadOnlyList<Hosting.OutOfDatePart> Parts { get; init; } = [];

    /// <summary>Whether a build has anything to do: saves to build, or parts to restart.</summary>
    public bool Needed => Saves > 0 || Parts.Count > 0;
}

/// <summary>What a push did: why it was refused, or the run it started.</summary>
/// <param name="Ingest">The check of the pushed generated code.</param>
/// <param name="Run">The started run, when the push was accepted.</param>
/// <param name="NothingToPush">The bundle had no new commits.</param>
public sealed record PushResult(IngestResult Ingest, BuildRun? Run, bool NothingToPush = false);

/// <summary>
/// The model designer's operations: read the model, preview a change, and save it. Saving
/// regenerates the code, builds, adds a migration, commits, and updates the Development database.
/// </summary>
public sealed class ModelService(
    ProjectWorkspace workspace,
    BuildQueue queue,
    EnvironmentService environments,
    IDataSourceProvider<IGearsRecord, Key> db,
    LicenseService licenses,
    Automation.ModelLibraries libraries,
    Hosting.AppHostManager apps,
    IEnumerable<IDevelopmentBuilt> followers)
{
    /// <summary>
    /// The model at the head commit; an empty document before the first save. With
    /// <paramref name="shapes"/>, the shapes too (the Model Builder's view): left out otherwise, since
    /// what reads the models (pages, queries, the API) wants the stored ones.
    /// </summary>
    public async Task<ProjectModel> ReadAsync(GearsProject project, CancellationToken token = default, bool shapes = false)
    {
        if (!workspace.Exists(project))
            return new ProjectModel(new ModelDocument { Interface = BaseInterface(project) }, project.Provider);
        // As committed: read from git at the head, without the project's lock, so it never waits on a
        // build (one can take minutes). Saves commit at once, so the head is what's saved.
        try
        {
            return await ReadAtHeadAsync(project, shapes, token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // No model committed yet (a new repository): the working copy, under the lock.
        }
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var head = await workspace.HeadAsync(project, token);
            var document = ExternalDataSources.Split(Datasets.Split(ModelMapper.Read(workspace.ReadSpec(project), head), workspace.ReadDatasets(project)),
                workspace.ReadDataSources(project));
            if (shapes)
                Shapes.Split(document, workspace.ReadShapes(project));
            document.Interface = BaseInterface(project);
            ModelFormSettings.Apply(document.Models, ModelFormSettings.Read(workspace.Root(project)));
            Converters.ConverterUses.Apply(document.Models, Converters.ConverterSettings.Read(workspace.Root(project)).Uses);
            Files.FileCategories.Apply(document.Models, Files.FileCategories.Read(workspace.Root(project)));
            return new ProjectModel(document, project.Provider);
        }
    }

    /// <summary>The model as the head commit has it, read from git (no working copy, no lock).</summary>
    private async Task<ProjectModel> ReadAtHeadAsync(GearsProject project, bool shapes, CancellationToken token)
    {
        var head = await workspace.HeadAsync(project, token);
        var spec = await workspace.ReadSpecAtAsync(project, head, token);
        var document = ExternalDataSources.Split(Datasets.Split(ModelMapper.Read(spec, head), await workspace.ReadDatasetsAtAsync(project, head, token)),
            await workspace.ReadDataSourcesAtAsync(project, head, token));
        if (shapes)
            Shapes.Split(document, Shapes.Parse(await workspace.ReadBytesAtAsync(project, head, Shapes.Path, token) is { } shaped
                ? System.Text.Encoding.UTF8.GetString(shaped) : null));
        document.Interface = BaseInterface(project);
        ModelFormSettings.Apply(document.Models, await workspace.ReadBytesAtAsync(project, head, ModelFormSettings.Path, token) is { } forms
            ? ModelFormSettings.Parse(forms) : []);
        Converters.ConverterUses.Apply(document.Models, Converters.ConverterSettings.Parse(await workspace.ReadBytesAtAsync(project, head, Converters.ConverterSettings.Path, token)).Uses);
        Files.FileCategories.Apply(document.Models, Files.FileCategories.Parse(await workspace.ReadBytesAtAsync(project, head, Files.FileCategories.Path, token) is { } categorized
            ? System.Text.Encoding.UTF8.GetString(categorized) : null));
        return new ProjectModel(document, project.Provider);
    }

    /// <summary>The interface every model of <paramref name="project"/> implements, from its root namespace.</summary>
    public static string BaseInterface(GearsProject project) => ModelMapper.BaseInterfaceName(project.RootNamespace);

    /// <summary>What saving <paramref name="document"/> would change, without saving.</summary>
    public async Task<SaveResult> PreviewAsync(GearsProject project, ModelDocument document, CancellationToken token = default)
    {
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return (await CheckAsync(project, document, token)).Result;
    }

    /// <summary>
    /// Saves <paramref name="document"/>: checks it, then starts a run that writes the spec and
    /// code, builds, adds a migration, commits and updates the Development database. Risky or
    /// destructive changes need <paramref name="confirmed"/>. Without <paramref name="build"/>
    /// (the Studio's Save, Project-Build-Plan step 1) it only writes and commits: nothing is
    /// compiled and the database isn't touched until <see cref="BuildDevelopmentAsync"/>, which
    /// confirms the risky changes instead.
    /// </summary>
    /// <exception cref="GearsException">The project changed since the document was read (<see cref="GearsError.Conflict"/>), or a build is running.</exception>
    /// <param name="alsoWrite">
    /// Writes more files into the working copy (its root given), under the project's lock, before
    /// the save reads it (an import's pages, workflows and the like, Project-Export-Plan step 3), so
    /// they're committed with the model, as one commit. A save that's refused or waits for
    /// confirmation leaves the working copy as it was.
    /// </param>
    public async Task<SaveResult> SaveAsync(GearsProject project, GearsUser user, ModelDocument document, bool confirmed, string? message, CancellationToken token = default,
        bool build = true, Func<string, Task>? alsoWrite = null)
    {
        licenses.EnsureWritable();
        document.Interface = BaseInterface(project);
        Converters.ConverterUses.Remap(document);
        // An invalid document changes nothing, not even creating the repository.
        var issues = ModelMapper.Validate(document, project.Provider);
        if (issues.Count > 0)
            return new SaveResult(issues, [], false);

        var projectLock = await queue.LockAsync(project);
        try
        {
            var existed = workspace.Exists(project);
            await workspace.EnsureCreatedAsync(project, user, null, token);
            if (alsoWrite is not null)
                await alsoWrite(workspace.Root(project));
            var (result, spec) = await CheckAsync(project, document, token, requireBase: existed);
            if (result.Issues.Count > 0 || (result.NeedsConfirmation && !confirmed && build))
            {
                if (alsoWrite is not null)
                    await workspace.ResetAsync(project, null, token);
                projectLock.Dispose();
                return result;
            }
            // Without changes, a save still regenerates code an older Gears wrote differently.
            var datasets = Datasets.Options(document);
            var sources = ExternalDataSources.Options(document);
            var formSettings = ModelFormSettings.Options(document);
            var uses = Converters.ConverterUses.Options(document);
            var shapes = Shapes.Options(document);
            var categories = Files.FileCategories.Options(document, Files.FileCategories.Read(workspace.Root(project)));
            if (alsoWrite is null && result.Changes.Count == 0 && existed && CodeSpecJson.Serialize(spec!) == CodeSpecJson.Serialize(workspace.ReadSpec(project))
                && Datasets.Same(datasets, workspace.ReadDatasets(project)) && ExternalDataSources.Same(sources, workspace.ReadDataSources(project))
                && ModelFormSettings.Same(formSettings, ModelFormSettings.Read(workspace.Root(project)))
                && Converters.ConverterUses.Same(uses, Converters.ConverterSettings.Read(workspace.Root(project)).Uses)
                && workspace.DatabaseCodeIsCurrent(project, sources)
                && Shapes.Same(shapes, workspace.ReadShapes(project)) && workspace.ShapeCodeIsCurrent(project, shapes)
                && Files.FileCategories.Same(categories, Files.FileCategories.Read(workspace.Root(project))))
            {
                projectLock.Dispose();
                return result;
            }

            var title = string.IsNullOrWhiteSpace(message) ? Summary(result.Changes) : message.Trim();
            // The values to write: worked out against the options the save replaces.
            var syncs = Datasets.Sync(existed ? workspace.ReadDatasets(project) : [], document);
            var run = queue.Start(project, user, "Save model", projectLock,
                context => RunSaveAsync(project, user, spec!, title, result.Changes, context, datasets: datasets, syncs: syncs, sources: sources, formSettings: formSettings, uses: uses,
                    shapes: shapes, categories: categories, build: build,
                    // A shape has no table, pages or routes to follow its new name.
                    renames: document.Models.Where(m => !m.Shape && m.OriginalName is { Length: > 0 } && m.OriginalName != m.Name).ToDictionary(m => m.Name, m => m.OriginalName!)));
            return result with { Run = run };
        }
        catch
        {
            if (alsoWrite is not null && workspace.Exists(project))
                await workspace.ResetAsync(project, null, CancellationToken.None);
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// What pushing these generated files would change (<c>gears build</c>), checked against the
    /// head without touching the repository.
    /// </summary>
    public async Task<IngestResult> CheckCodeAsync(GearsProject project, IReadOnlyList<CodeSourceFile> sources, IReadOnlyList<CodeRename> renames, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model in the Studio first.");
        var head = await workspace.HeadAsync(project, token);
        return CodeIngest.Check(await workspace.ReadSpecAtAsync(project, head, token), sources, project.Provider, renames, BaseInterface(project));
    }

    /// <summary>
    /// Takes a pushed bundle (D1): it must build on the head (<paramref name="baseCommit"/>). The
    /// generated files are read back (D2); unsupported code or unconfirmed risky changes refuse
    /// the push. Otherwise a run regenerates, builds, migrates, commits and updates the
    /// Development database, and rolls the push back if any step fails.
    /// </summary>
    /// <exception cref="GearsException">The project moved on (pull first), the bundle doesn't apply, or a build is running.</exception>
    public async Task<PushResult> PushAsync(GearsProject project, GearsUser user, string bundleFile, string baseCommit,
        bool confirmed, IReadOnlyList<CodeRename> renames, string? message, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model in the Studio first.");
        var projectLock = await queue.LockAsync(project);
        string? head = null;
        var moved = false;
        try
        {
            head = await workspace.HeadAsync(project, token);
            if (baseCommit != head)
                throw new GearsException(GearsError.Conflict, "The project changed since you last pulled. Run gears pull, then push again.");
            var incoming = await workspace.FetchBundleAsync(project, bundleFile, token);
            if (incoming == head)
            {
                projectLock.Dispose();
                return new PushResult(new IngestResult([], [], [], false, null), null, NothingToPush: true);
            }
            if (!await workspace.IsAncestorAsync(project, head, incoming, token))
                throw new GearsException(GearsError.Conflict, "The pushed commits don't build on the project's head. Run gears pull, then push again.");

            await workspace.FastForwardAsync(project, incoming, token);
            moved = true;
            var result = CodeIngest.Check(await workspace.ReadSpecAtAsync(project, head, token), workspace.GeneratedSources(project), project.Provider, renames, BaseInterface(project));
            if (!result.CanSave || (result.NeedsConfirmation && !confirmed))
            {
                await workspace.ResetAsync(project, null, token, head);
                projectLock.Dispose();
                return new PushResult(result, null);
            }

            var title = string.IsNullOrWhiteSpace(message)
                ? result.Changes.Count == 0 ? "Regenerate after a push" : $"Regenerate after a push: {Summary(result.Changes)}"
                : message.Trim();
            var pushedFrom = head;
            var run = queue.Start(project, user, "Push", projectLock,
                context => RunSaveAsync(project, user, result.Spec!, title, result.Changes, context, "cli", pushedFrom));
            return new PushResult(result, run);
        }
        catch
        {
            if (moved && head is not null)
                await workspace.ResetAsync(project, null, CancellationToken.None, head);
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts a run that brings the Gears files and Ternary.Data packages up to date (committing
    /// them), builds the head and updates the Development database: a build
    /// (<see cref="BuildDevelopmentAsync"/>).
    /// </summary>
    /// <exception cref="GearsException">Saved changes that affect existing data aren't built yet: they're confirmed at Build, in Models.</exception>
    public async Task<BuildRun> UpdateDevelopmentAsync(GearsProject project, GearsUser user, CancellationToken token = default)
        => (await BuildDevelopmentAsync(project, user, confirmed: false, token, "Update Development database")).Run
            ?? throw new GearsException(GearsError.Conflict, "Saved model changes that affect existing data aren't built yet. Build them from Models, where you confirm them.");

    /// <summary>
    /// What a build of Development would do: the model saves not built yet, with their changes
    /// (risky ones need confirming).
    /// </summary>
    public BuildPreview PreviewBuild(GearsProject project)
    {
        var info = environments.Info(project, EnvironmentSlug.Development);
        var pending = environments.PendingBuild(project);
        var changes = pending is null ? [] : EnvironmentService.PendingChanges(pending).OrderByDescending(c => c.Risk).ToList();
        return new BuildPreview(info.AppliedCommit, pending?.Saves ?? 0, pending?.Since, changes, changes.Any(c => c.Risk != ChangeRisk.Safe));
    }

    /// <summary>
    /// Builds Development (Project-Build-Plan step 1): brings the Gears files and packages up to
    /// date, compiles, adds a migration for the model saves since the last build, commits what
    /// that wrote, updates the database and writes the saves' dataset values, in order. The head
    /// becomes Development's built (applied) commit, which promotion takes. A failed build leaves
    /// the saves in place. Risky changes need <paramref name="confirmed"/>.
    /// </summary>
    /// <exception cref="GearsException">A build is running.</exception>
    public async Task<SaveResult> BuildDevelopmentAsync(GearsProject project, GearsUser user, bool confirmed, CancellationToken token = default, string title = "Build")
    {
        licenses.EnsureWritable();
        var preview = PreviewBuild(project);
        if (preview.NeedsConfirmation && !confirmed)
            return new SaveResult([], [.. preview.Changes], true);
        var projectLock = await queue.LockAsync(project);
        try
        {
            await workspace.EnsureCreatedAsync(project, user, null, token);
            var run = queue.Start(project, user, title, projectLock, async context =>
            {
                var pending = environments.PendingBuild(project);
                // No model saves to build (and not asked to update the database): what's running restarts
                // on the head where it reads changed files, once this run ends (Project-Build-Plan step 2).
                if (pending is null && title == "Build")
                {
                    // A Worker to restart (its pipelines or node projects changed): the node projects' tests first.
                    if ((await apps.OutOfDateAsync(project, EnvironmentSlug.Development, context.Token)).Any(p => p.Part == Hosting.HostedPart.Worker)
                        && !await TestNodesAsync(project, context))
                        return new BuildOutcome(BuildStatus.Failed);
                    context.Log("No model changes to build: the database is up to date.");
                    var head = await workspace.HeadAsync(project, context.Token);
                    // The database is the head's model's: what follows a build (changed sample data) follows this one too.
                    if (environments.Info(project, EnvironmentSlug.Development).AppliedCommit is not null)
                        await FollowAsync(project, head, context);
                    context.Log("What's running restarts on the head where it reads changed files.");
                    environments.NotifyBuilt(project);
                    return new BuildOutcome(BuildStatus.Succeeded, head);
                }
                return await StoppedForBuildAsync(project, context, () => BuildSavesAsync(project, user, pending, title, context));
            });
            return new SaveResult([], [.. preview.Changes], preview.NeedsConfirmation, run);
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs a build with Development's running parts stopped (Project-Build-Plan step 3): the
    /// database changes while nothing uses it. A build that releases starts them on its commit
    /// (<see cref="EnvironmentService.Applied"/>); otherwise (it failed, or the database wasn't
    /// updated) their previous version starts again, as it was.
    /// </summary>
    private async Task<BuildOutcome> StoppedForBuildAsync(GearsProject project, BuildContext context, Func<Task<BuildOutcome>> build)
    {
        var stopped = apps.StopForBuild(project, EnvironmentSlug.Development, context.Log);
        BuildOutcome? outcome = null;
        try
        {
            outcome = await build();
            // What follows a build that updated Development (its sample data, AI-Studio-Plan step 5), while its parts are stopped.
            if (outcome is { Status: not BuildStatus.Failed, Commit: { } built } && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == built)
                await FollowAsync(project, built, context);
            return outcome;
        }
        finally
        {
            var released = outcome is { Status: not BuildStatus.Failed, Commit: { } commit }
                && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == commit;
            if (stopped.Count > 0 && !released && !context.Token.IsCancellationRequested)
                await apps.RestoreAsync(project, EnvironmentSlug.Development, stopped, context,
                    outcome is { Status: BuildStatus.Failed } ? "the build failed." : "the database wasn't updated.");
        }
    }

    /// <summary>What follows a build that updated Development; a failure is a warning in its log.</summary>
    private async Task FollowAsync(GearsProject project, string commit, BuildContext context)
    {
        foreach (var follower in followers)
        {
            try
            {
                await follower.BuiltAsync(project, commit, context);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                context.Log($"Warning: {e.Message}");
            }
        }
    }

    private async Task<BuildOutcome> BuildSavesAsync(GearsProject project, GearsUser user, GearsPendingBuild? pending, string title, BuildContext context)
    {
        if (pending is not null)
            context.Log($"Building {pending.Saves} model {(pending.Saves == 1 ? "save" : "saves")} since {pending.Since[..Math.Min(10, pending.Since.Length)]}.");
        // Older projects get the current Gears files here too, committed, so they can be promoted and hosted.
        var refreshed = workspace.RefreshInfrastructure(project, log: context.Log);
        if (refreshed)
            context.Log("Updated the Gears files (GearsDb.cs, GearsHost.cs, the vault, .gitattributes) to the current template.");
        if (workspace.UpdatePackages(project) is { } packages)
        {
            context.Log(packages);
            refreshed = true;
        }
        if (!await BuildAsync(project, context))
            return await FailBuildAsync(project, context, refreshed);
        if (!await TestNodesAsync(project, context))
            return await FailBuildAsync(project, context, refreshed);
        var migrated = false;
        if (pending is not null && project.Provider.SupportsMigrations())
        {
            var name = $"Gears{DateTime.UtcNow:yyyyMMddHHmmss}";
            context.Log($"Adding migration {name}.");
            var connection = environments.ConnectionString(project, EnvironmentSlug.Development) ?? PlaceholderConnection(project.Provider);
            var (result, steps) = await workspace.DatabaseAsync(project, "add-migration", connection, context.Log, context.Token, name);
            if (!result.Succeeded)
            {
                context.Log("Adding the migration failed.");
                return await FailBuildAsync(project, context, true);
            }
            migrated = steps.Any(s => s.Changed);
            if (migrated)
            {
                context.Log($"  Migrations added for: {string.Join(", ", steps.Where(s => s.Changed).Select(s => s.Category))}.");
                if (!await BuildAsync(project, context))
                    return await FailBuildAsync(project, context, true);
            }
            else
                context.Log("  No database changes.");
        }
        var head = refreshed || migrated
            ? await workspace.CommitAsync(project, user, migrated ? "Build: the database migration for the saved model" : "Update the Gears files and Ternary.Data to the current versions",
                context.Log, context.Token)
            : await workspace.HeadAsync(project, context.Token);
        return await ApplyBuiltAsync(project, head, context, new ReleaseNote(user, title), pending is null ? null : environments.PendingSyncs(project));
    }

    // A failed build leaves the saves as they are (they're committed); only what it wrote is undone.
    private async Task<BuildOutcome> FailBuildAsync(GearsProject project, BuildContext context, bool wrote)
    {
        if (wrote)
            await workspace.ResetAsync(project, null, CancellationToken.None, "HEAD");
        context.Log(environments.PendingBuild(project) is null
            ? "The build failed. Fix the problem above, then build again."
            : "The build failed; the saved changes are kept. Fix the problem above, then build again.");
        return new BuildOutcome(BuildStatus.Failed);
    }

    /// <summary>
    /// Validates, diffs and merges under the project lock (which the caller holds). When
    /// <paramref name="requireBase"/>, the document must have been read at the head commit.
    /// </summary>
    private async Task<(SaveResult Result, CodeAssembly? Spec)> CheckAsync(GearsProject project, ModelDocument document, CancellationToken token, bool requireBase = true)
    {
        var exists = workspace.Exists(project);
        var head = exists ? await workspace.HeadAsync(project, token) : null;
        if (exists && requireBase && document.BaseCommit != head)
            throw new GearsException(GearsError.Conflict, "The model changed since you opened it (someone saved or pushed). Reload it, then make your change again.");

        document.Interface = BaseInterface(project);
        Converters.ConverterUses.Remap(document);
        var issues = ModelMapper.Validate(document, project.Provider);
        if (issues.Count > 0)
            return (new SaveResult(issues, [], false), null);

        var baseSpec = exists ? workspace.ReadSpec(project) : CodeAssembly.Create(ProjectWorkspace.AssemblyName(project));
        // Datasets are records in the spec: compared and merged as models, their options compared on their own.
        // External data sources' models aren't in the spec: they're compared with their options.
        var expanded = Datasets.Expand(ExternalDataSources.Without(document).Document);
        var changes = ModelDiff.Compare(ModelMapper.Read(baseSpec), expanded);
        changes.AddRange(Datasets.CompareOptions(exists ? workspace.ReadDatasets(project) : [], document));
        changes.AddRange(ExternalDataSources.CompareOptions(exists ? workspace.ReadDataSources(project) : [], document));
        changes.AddRange(Shapes.CompareOptions(exists ? workspace.ReadShapes(project) : [], document));
        changes.AddRange(ModelFormSettings.CompareOptions(exists ? ModelFormSettings.Read(workspace.Root(project)) : [], document));
        var converters = exists ? Converters.ConverterSettings.Read(workspace.Root(project)) : new Converters.ConvertersFile();
        changes.AddRange(Converters.ConverterUses.CompareOptions(converters.Uses, document));
        issues.AddRange(Converters.ConverterUses.Validate(document, converters.Converters));
        var categories = exists ? Files.FileCategories.Read(workspace.Root(project)) : new Files.FileCategoriesFile();
        changes.AddRange(Files.FileCategories.CompareOptions(categories, document));
        issues.AddRange(Files.FileCategories.ValidateDocument(document, categories));
        var spec = ModelMapper.Merge(baseSpec, expanded, project.Provider);
        var validation = spec.Validate();
        if (!validation.Success)
            issues.AddRange(validation.Errors.Select(e => new ModelIssue(e.SpecPath ?? "", e.Message)));
        var needsConfirmation = changes.Any(c => c.Risk != ChangeRisk.Safe);
        return (new SaveResult(issues, changes, needsConfirmation), spec);
    }

    /// <summary>
    /// Writes the spec and code, builds, adds a migration, commits and updates the Development
    /// database. On failure the working copy goes back to <paramref name="resetTo"/>: the head for
    /// Studio saves, the commit before the push for pushes.
    /// </summary>
    private async Task<BuildOutcome> RunSaveAsync(GearsProject project, GearsUser user, CodeAssembly spec, string message, List<ModelChange> changes, BuildContext context,
        string origin = "studio", string resetTo = "HEAD",
        IReadOnlyList<DatasetOptions>? datasets = null, IReadOnlyList<DatasetSync>? syncs = null, IReadOnlyList<DataSourceOptions>? sources = null,
        IReadOnlyDictionary<string, string>? renames = null, IReadOnlyList<ModelFormEntry>? formSettings = null, IReadOnlyList<Converters.ConverterUse>? uses = null,
        IReadOnlyList<RecordModel>? shapes = null, Files.FileCategoriesFile? categories = null, bool build = true)
    {
        // A save that builds stops what runs on Development while the database changes (Project-Build-Plan step 3).
        return build ? await StoppedForBuildAsync(project, context, RunAsync) : await RunAsync();

        async Task<BuildOutcome> RunAsync()
        {
            try
            {
                // The models before the save, so the forms Gears makes are for the new ones only.
                var before = Pages.ModelForms.ModelsOf(workspace, project).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
                context.Log("Writing .gears/model.json and the generated code.");
                workspace.WriteSpec(project, spec);
                // Pushes bring their own options file; Studio saves write it.
                if (datasets is not null)
                    workspace.WriteDatasets(project, datasets);
                if (sources is not null)
                    workspace.WriteDataSources(project, sources);
                if (shapes is not null)
                    workspace.WriteShapes(project, shapes);
                if (formSettings is not null)
                    ModelFormSettings.Write(workspace.Root(project), formSettings);
                // The categories stay as they are; only which file types each holds is the model's.
                if (categories is not null)
                    Files.FileCategories.Write(workspace.Root(project), categories);
                if (uses is not null)
                {
                    // The Converters stay as they are; only the properties' uses are the model's.
                    var file = Converters.ConverterSettings.Read(workspace.Root(project));
                    file.Uses = [.. uses];
                    Converters.ConverterSettings.Write(workspace.Root(project), file);
                }
                var written = workspace.WriteCode(project, spec);
                context.Log($"  {written.Written.Count} written, {written.Deleted.Count} deleted, {written.Scaffolded.Count} new partial class files.");
                // The Gears files and packages are brought up to date by the build.
                if (build && workspace.RefreshInfrastructure(project, log: context.Log))
                {
                    context.Log("  Updated the Gears files (GearsDb.cs, GearsHost.cs, the vault, .gitattributes) to the current template.");
                    // They're written against the current Ternary.Data, so its packages move with them.
                    if (workspace.UpdatePackages(project) is { } packages)
                        context.Log($"  {packages}");
                }
                // The Database Data Sources' code, from the options file the save writes (or the push brought).
                var databases = workspace.WriteDatabaseCode(project, sources ?? workspace.ReadDataSources(project));
                if (databases.Written.Count + databases.Deleted.Count > 0)
                    context.Log($"  Database Data Sources: {databases.Written.Count} written, {databases.Deleted.Count} deleted.");
                // The shapes' classes, from the shapes file the save writes (or the push brought).
                var shaped = workspace.WriteShapeCode(project, shapes ?? workspace.ReadShapes(project));
                if (shaped.Written.Count + shaped.Deleted.Count > 0)
                    context.Log($"  Shapes: {shaped.Written.Count} written, {shaped.Deleted.Count} deleted.");
                if (build && !await BuildAsync(project, context))
                    return await FailAsync(project, context, null, resetTo);

                if (build && project.Provider.SupportsMigrations())
                {
                    var name = $"Gears{DateTime.UtcNow:yyyyMMddHHmmss}";
                    context.Log($"Adding migration {name}.");
                    var connection = environments.ConnectionString(project, EnvironmentSlug.Development) ?? PlaceholderConnection(project.Provider);
                    var (result, steps) = await workspace.DatabaseAsync(project, "add-migration", connection, context.Log, context.Token, name);
                    if (!result.Succeeded)
                        return await FailAsync(project, context, "Adding the migration failed.", resetTo);
                    if (steps.Any(s => s.Changed))
                    {
                        context.Log($"  Migrations added for: {string.Join(", ", steps.Where(s => s.Changed).Select(s => s.Category))}.");
                        if (!await BuildAsync(project, context))
                            return await FailAsync(project, context, null, resetTo);
                    }
                    else
                    {
                        context.Log("  No database changes.");
                    }
                }

                // The forms Gears made from the models follow them (and new models get theirs).
                var models = Pages.ModelForms.ModelsOf(workspace, project);
                foreach (var model in models)
                    if (renames?.GetValueOrDefault(model.Name) is { } was)
                        model.OriginalName = was;
                var application = Views.AppBuilderRules.ReadApplication(workspace.Root(project));
                var added = Pages.ModelForms.Enabled(application)
                    ? models.Where(m => !before.Contains(m.Name) && !(renames?.ContainsKey(m.Name) ?? false)).Select(m => m.Name).ToList()
                    : [];
                var forms = Pages.ModelForms.Sync(workspace.Root(project), models, added);
                if (forms.Count > 0)
                    context.Log($"  Forms: {string.Join("; ", forms)}.");
                // Renamed models keep their API Builder settings.
                if (ApiBuilder.ApiSettings.Rename(workspace.Root(project), renames))
                    context.Log("  The API Builder's settings follow the renamed models.");
                // And their group grants, so a rename doesn't open a limited model.
                if (ApiBuilder.ModelAccess.Rename(workspace.Root(project), renames))
                    context.Log("  The models' group access follows the renamed models.");

                context.Log("Committing.");
                var body = string.Join("\n", changes.Select(c => $"- [{c.Risk}] {c.Target}: {c.Description}").Concat(forms.Select(f => $"- {f}")));
                var commit = await workspace.CommitAsync(project, user, body.Length > 0 ? $"{message}\n\n{body}" : message, context.Log, context.Token);
                db.Insert(new ProjectSpec { ProjectId = project.Id, Commit = commit, Spec = CodeSpecJson.Serialize(spec), Origin = origin, AuthorId = user.Id, Message = message });
                context.Log($"  {commit[..Math.Min(10, commit.Length)]} {message}");
                if (!build)
                {
                    // Saved, not built: the build compiles it, migrates and writes the datasets' values.
                    environments.AddPendingBuild(project, commit, syncs ?? [], changes);
                    context.Log("Saved. It isn't built yet: Build compiles it and updates the Development database.");
                    return new BuildOutcome(BuildStatus.Succeeded, commit);
                }

                // Saves not built before this one are built with it: their values first, then its own.
                var applied = environments.PendingBuild(project) is null
                    ? await ApplyAsync(project, commit, context, new ReleaseNote(user, message), syncs)
                    : await ApplyBuiltAsync(project, commit, context, new ReleaseNote(user, message), [.. environments.PendingSyncs(project), syncs ?? []]);
                return applied with { Commit = commit };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log(ex.Message);
                return await FailAsync(project, context, null, resetTo);
            }
        }
    }

    // The node projects' tests, as build/build-script.ps1 runs them (Project-Build-Plan decision 10).
    private async Task<bool> TestNodesAsync(GearsProject project, BuildContext context)
    {
        var (projects, passed) = await workspace.TestNodeProjectsAsync(workspace.Root(project), context.Log, context.Token);
        if (projects > 0)
            context.Log(passed ? $"  The node projects' tests passed ({projects} {(projects == 1 ? "project" : "projects")})." : "The node projects' tests failed.");
        return passed;
    }

    private async Task<bool> BuildAsync(GearsProject project, BuildContext context)
    {
        context.Log("Building.");
        var result = await workspace.BuildAsync(project, context.Log, context.Token);
        if (!result.Succeeded)
            context.Log("The build failed.");
        return result.Succeeded;
    }

    /// <summary>
    /// Updates the Development database, if it's configured, then writes the datasets' values:
    /// <paramref name="syncs"/> (a save's changes), or every dataset's values as the options file has them.
    /// </summary>
    private async Task<BuildOutcome> ApplyAsync(GearsProject project, string commit, BuildContext context, ReleaseNote release, IReadOnlyList<DatasetSync>? syncs = null,
        IReadOnlyList<IReadOnlyList<DatasetSync>>? batches = null)
    {
        var connection = environments.ConnectionString(project, EnvironmentSlug.Development);
        if (connection is null)
        {
            context.Log("The Development database isn't configured, so it wasn't updated. Set its connection string in the project's settings.");
            return new BuildOutcome(BuildStatus.Succeeded, commit);
        }
        context.Log("Updating the Development database.");
        var (result, _) = await workspace.DatabaseAsync(project, "migrate", connection, context.Log, context.Token);
        if (!result.Succeeded)
        {
            context.Log("The Development database couldn't be updated; the change is committed. Fix the problem above, then update the database from the project's settings.");
            return new BuildOutcome(BuildStatus.Warning, commit);
        }
        context.Log("  Up to date.");
        // A build of several saves writes each one's values in order (a renamed value, then its next name).
        IReadOnlyList<IReadOnlyList<DatasetSync>> sets = batches is not null ? [.. batches.Where(b => b.Count > 0)]
            : [syncs ?? [.. workspace.ReadDatasets(project).Where(o => o.Values is { Count: > 0 }).Select(o => new DatasetSync(o.Name, o.Values!, [], []))]];
        var outcome = BuildStatus.Succeeded;
        foreach (var values in sets.Where(s => s.Count > 0))
        {
            context.Log("Writing the datasets' values.");
            var (written, steps) = await workspace.SyncDatasetsAsync(project, workspace.Root(project), values, connection, context.Log, context.Token);
            foreach (var step in steps.Where(s => s.Succeeded))
                context.Log($"  {step.Category}: {step.Message}");
            if (written is { Succeeded: false })
            {
                context.Log("The datasets' values couldn't all be written; the change is committed. Fix the problem above, then update the database from the Environment section.");
                outcome = BuildStatus.Warning;
                break;
            }
        }
        environments.MarkApplied(project, EnvironmentSlug.Development, commit, release);
        // The workflows' first run after a model change shouldn't wait for the compiler.
        libraries.Warm(project);
        return new BuildOutcome(outcome, commit);
    }

    /// <summary>
    /// Updates the database for a build and, once Development is on <paramref name="commit"/> (or
    /// has no database to update), forgets the saves it built, so other changes move its applied
    /// commit again.
    /// </summary>
    private async Task<BuildOutcome> ApplyBuiltAsync(GearsProject project, string commit, BuildContext context, ReleaseNote release,
        IReadOnlyList<IReadOnlyList<DatasetSync>>? batches)
    {
        var outcome = await ApplyAsync(project, commit, context, release, batches: batches);
        if (environments.Info(project, EnvironmentSlug.Development).AppliedCommit == commit || environments.ConnectionString(project, EnvironmentSlug.Development) is null)
            environments.ClearPendingBuild(project);
        return outcome;
    }

    private async Task<BuildOutcome> FailAsync(GearsProject project, BuildContext context, string? message = null, string resetTo = "HEAD")
    {
        if (message is not null)
            context.Log(message);
        context.Log(resetTo == "HEAD" ? "Nothing was committed; the working copy was reset." : "The push was rolled back; the project is as it was before it.");
        await workspace.ResetAsync(project, null, CancellationToken.None, resetTo);
        return new BuildOutcome(BuildStatus.Failed);
    }

    /// <summary>Scaffolding migrations doesn't connect, but the provider wants a well-formed connection string.</summary>
    private static string PlaceholderConnection(DataSourceProvider provider) => provider switch
    {
        DataSourceProvider.MsSql => "Server=localhost;Database=gears;Trusted_Connection=True;TrustServerCertificate=True",
        DataSourceProvider.MySql => "Server=localhost;Database=gears;User=gears;Password=gears",
        _ => "Host=localhost;Database=gears;Username=gears;Password=gears"
    };

    private static string Summary(List<ModelChange> changes)
        => changes.Count switch
        {
            0 => "Regenerate the model",
            1 => $"{changes[0].Target}: {changes[0].Description.TrimEnd('.')}",
            _ => $"Update the model ({changes.Count} changes)"
        };
}

/// <summary>What follows a build that updated Development's database (loading its sample data, say); its failure is a warning in the build's log, never the build's.</summary>
public interface IDevelopmentBuilt
{
    /// <summary>After the build, with Development's running parts still stopped.</summary>
    Task BuiltAsync(GearsProject project, string commit, Workspaces.BuildContext context);
}
