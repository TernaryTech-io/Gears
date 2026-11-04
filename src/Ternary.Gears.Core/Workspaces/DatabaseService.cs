using Ternary.Gears.Hosting;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// Work on an environment's database beyond what saves and promotions do: recreating it, empty,
/// with the schema of the commit the environment is on; and writing an uploaded data source file
/// into it.
/// </summary>
public sealed class DatabaseService(
    ProjectWorkspace workspace,
    EnvironmentService environments,
    BuildQueue queue,
    AppHostManager apps,
    LicenseService licenses,
    DataSourceFiles files)
{
    /// <summary>
    /// Keeps <paramref name="content"/> as the data source's file in the environment. When the data
    /// source is saved there and the database is configured, a run writes it into the Project
    /// Database straight away; otherwise it waits for the save (Development) or promotion that
    /// brings the data source there.
    /// </summary>
    /// <exception cref="GearsException">The file isn't acceptable, or a build is running.</exception>
    public async Task<(DataSourceFileInfo File, BuildRun? Run)> UploadFileAsync(GearsProject project, GearsUser user, EnvironmentSlug slug,
        string source, string fileName, byte[] content, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var info = environments.Info(project, slug);
        var stored = files.Store(project, user, slug, source, fileName, content);
        var connection = environments.ConnectionString(project, slug);
        var commit = slug.IsDevelopment ? workspace.Exists(project) ? await workspace.HeadAsync(project, token) : null : info.AppliedCommit;
        if (connection is null || commit is null)
            return (stored, null);
        var saved = slug.IsDevelopment ? workspace.ReadDataSources(project) : await workspace.ReadDataSourcesAtAsync(project, commit, token);
        if (!saved.Any(s => s.Name == stored.Source))
            return (stored, null);

        var projectLock = await queue.LockAsync(project);
        try
        {
            return (stored, queue.Start(project, user, $"Write {stored.FileName} to the {info.Name} database", projectLock, async context =>
            {
                var (folder, built) = await PrepareAsync(project, user, slug, info, context);
                if (folder is null)
                    return new BuildOutcome(BuildStatus.Failed);
                var written = await files.WriteAsync(project, slug, folder, connection, context);
                return new BuildOutcome(written ? BuildStatus.Succeeded : BuildStatus.Failed, built);
            }));
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts a run that drops the environment's database (when it exists) and creates it again
    /// with the schema of its commit: the head for Development, else the commit promoted to it.
    /// Its app is stopped while it runs, and started again after when it was running.
    /// </summary>
    /// <exception cref="GearsException">The database isn't configured, there's no schema yet, or a build is running.</exception>
    public async Task<BuildRun> RecreateAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var info = environments.Info(project, slug);
        var connection = environments.ConnectionString(project, slug)
            ?? throw new GearsException(GearsError.Validation, $"The {info.Name} database isn't configured. Set its connection string first.");
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "There's no schema yet. Save a model first; that creates the Development database too.");
        if (!slug.IsDevelopment && info.AppliedCommit is null)
            throw new GearsException(GearsError.Conflict, $"{info.Name} has nothing deployed yet. Promoting to it creates its database.");

        var projectLock = await queue.LockAsync(project);
        try
        {
            return queue.Start(project, user, $"Recreate the {info.Name} database", projectLock,
                context => RunAsync(project, user, slug, info, connection, context));
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    private async Task<BuildOutcome> RunAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, EnvironmentInfo info, string connection, BuildContext context)
    {
        var (folder, commit) = await PrepareAsync(project, user, slug, info, context);
        if (folder is null || commit is null)
            return new BuildOutcome(BuildStatus.Failed);

        // The app runs from its own copy, so builds don't disturb it; its connections would.
        apps.Pause(project, slug, "Stopped while the database is recreated.");
        context.Log($"Recreating the {info.Name} database.");
        var (result, steps) = await workspace.DatabaseInAsync(project, folder, "recreate", connection, context.Log, context.Token);
        foreach (var step in steps.Where(s => s.Succeeded && s.Message is not null))
            context.Log($"  {step.Message}");
        if (!result.Succeeded)
        {
            context.Log($"The {info.Name} database couldn't be recreated. Check the connection string and that the database server is reachable.");
            return new BuildOutcome(BuildStatus.Failed, commit);
        }
        // The datasets' values: all of them on Development, those promoted elsewhere.
        var datasets = workspace.ReadDatasetsIn(folder).Where(o => o.Values is { Count: > 0 } && (slug.IsDevelopment || o.PromoteValues))
            .Select(o => new Modeling.DatasetSync(o.Name, o.Values!, [], [])).ToList();
        if (datasets.Count > 0)
        {
            context.Log("Writing the datasets' values.");
            var (written, valueSteps) = await workspace.SyncDatasetsAsync(project, folder, datasets, connection, context.Log, context.Token);
            foreach (var step in valueSteps.Where(s => s.Succeeded))
                context.Log($"  {step.Category}: {step.Message}");
            if (written is { Succeeded: false })
                context.Log("  The datasets' values couldn't all be written.");
        }
        // The data sources' files went with the database: Gears has their copies.
        await files.WriteAsync(project, slug, folder, connection, context, all: true);
        // Starts the app again when it was running.
        environments.MarkApplied(project, slug, commit);
        context.Log($"  The {info.Name} database is empty, on {commit[..Math.Min(7, commit.Length)]}.");
        return new BuildOutcome(BuildStatus.Succeeded, commit);
    }

    /// <summary>
    /// Builds the environment's commit, with the current Gears files (so the newest <c>gears-db</c>
    /// commands are there): Development commits them, as an update does; other environments get
    /// them in their checkout only, so their commit stays as promoted. Returns the folder and the
    /// commit, or nulls when the build failed.
    /// </summary>
    private async Task<(string? Folder, string? Commit)> PrepareAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, EnvironmentInfo info, BuildContext context)
    {
        string folder;
        string commit;
        if (slug.IsDevelopment)
        {
            folder = workspace.Root(project);
            var refreshed = workspace.RefreshInfrastructure(project);
            if (workspace.UpdatePackages(project) is { } version)
            {
                context.Log($"Updated Ternary.Data to {version}.");
                refreshed = true;
            }
            if (!await BuildAsync(project, folder, context))
            {
                if (refreshed)
                    await workspace.ResetAsync(project, null, CancellationToken.None);
                return (null, null);
            }
            commit = refreshed
                ? await workspace.CommitAsync(project, user, "Update the Gears files and Ternary.Data to the current versions", context.Log, context.Token)
                : await workspace.HeadAsync(project, context.Token);
        }
        else
        {
            commit = info.AppliedCommit!;
            context.Log($"Checking out {commit[..Math.Min(7, commit.Length)]} for {info.Name}.");
            folder = await workspace.CheckoutAsync(project, slug, commit, context.Log, context.Token);
            workspace.RefreshInfrastructure(project, folder);
            workspace.UpdatePackages(project, folder);
            if (!await BuildAsync(project, folder, context))
            {
                context.Log($"Run Update database on Development, promote to {info.Name}, then try again.");
                return (null, null);
            }
        }
        return (folder, commit);
    }

    private async Task<bool> BuildAsync(GearsProject project, string folder, BuildContext context)
    {
        context.Log("Building.");
        var result = await workspace.BuildAsync(project, folder, context.Log, context.Token);
        if (!result.Succeeded)
            context.Log("The build failed.");
        return result.Succeeded;
    }
}
