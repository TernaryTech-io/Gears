using Ternary.Gears.Hosting;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// Work on an environment's database beyond what saves and promotions do: recreating it, empty,
/// with the schema of the commit the environment is on (its file store's files are kept); and
/// uploading a data source's file into it.
/// </summary>
public sealed class DatabaseService(
    ProjectWorkspace workspace,
    EnvironmentService environments,
    BuildQueue queue,
    AppHostManager apps,
    LicenseService licenses,
    DataSourceFiles files,
    Files.ProjectFiles stored,
    Vault.ProjectVault vault,
    Files.FileGrantService grants)
{
    /// <summary>
    /// Uploads <paramref name="content"/> as the data source's file in the environment: straight
    /// into its Project Database file store, whether or not the data source is saved there yet.
    /// No run is needed, so the run is always <see langword="null"/>.
    /// </summary>
    /// <exception cref="GearsException">The file isn't acceptable, or the file store couldn't be written.</exception>
    public Task<(DataSourceFileInfo File, BuildRun? Run)> UploadFileAsync(GearsProject project, GearsUser user, EnvironmentSlug slug,
        string source, string fileName, byte[] content, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        return Task.FromResult<(DataSourceFileInfo, BuildRun?)>((files.Store(project, user, slug, source, fileName, content), null));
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
        // The file store goes with the database: its files are kept aside, and written back after.
        var keptFolder = Path.Combine(Path.GetTempPath(), "gears-recreate", Guid.NewGuid().ToString("N"));
        var kept = stored.Keep(project, slug, keptFolder);
        if (kept.Count > 0)
            context.Log($"Keeping the {kept.Count} files in the {info.Name} file store aside.");
        // So does the vault: its secrets are kept (still encrypted) and written back, and the File Category grants beside them.
        var granted = grants.Keep(project, slug);
        var secrets = vault.Keep(project, slug);
        if (secrets.Count > 0)
            context.Log($"Keeping the {secrets.Count} secrets in the {info.Name} vault aside.");
        var outcome = await RecreateAsync(project, user, slug, info, folder, commit, connection, kept, secrets, granted, context);
        if (outcome.Status == BuildStatus.Succeeded || kept.Count == 0)
        {
            if (Directory.Exists(keptFolder))
                Directory.Delete(keptFolder, recursive: true);
        }
        else
            context.Log($"  The kept files are still in {keptFolder}.");
        return outcome;
    }

    private async Task<BuildOutcome> RecreateAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, EnvironmentInfo info, string folder, string commit,
        string connection, IReadOnlyList<(Ternary.Data.FileRecord Record, string Path)> kept, IReadOnlyList<Vault.VaultSecret> secrets, IReadOnlyList<Vault.FileGrant> granted, BuildContext context)
    {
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
        stored.Forget(project, slug);
        vault.Forget(project, slug);
        var status = BuildStatus.Succeeded;
        if (secrets.Count > 0)
        {
            try
            {
                context.Log($"  Wrote back {vault.PutBack(project, slug, secrets)} secrets to the vault.");
            }
            catch (Exception e)
            {
                context.Log($"  The vault's secrets couldn't all be written back: {e.GetBaseException().Message}");
                status = BuildStatus.Warning;
            }
        }
        if (granted.Count > 0)
        {
            try
            {
                context.Log($"  Wrote back {grants.PutBack(project, slug, granted)} File Category grants.");
            }
            catch (Exception e)
            {
                context.Log($"  The File Category grants couldn't all be written back: {e.GetBaseException().Message}");
                status = BuildStatus.Warning;
            }
        }
        if (kept.Count > 0)
        {
            try
            {
                context.Log($"  Wrote back {stored.PutBack(project, slug, kept)} files to the file store.");
            }
            catch (Exception e)
            {
                context.Log($"  The files couldn't all be written back: {e.GetBaseException().Message}");
                status = BuildStatus.Warning;
            }
        }
        // Starts the app again when it was running.
        environments.MarkApplied(project, slug, commit, new ReleaseNote(user, $"Recreate the {info.Name} database"));
        context.Log($"  The {info.Name} database is empty, on {commit[..Math.Min(7, commit.Length)]}.");
        return new BuildOutcome(status, commit);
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
            var refreshed = workspace.RefreshInfrastructure(project, log: context.Log);
            if (workspace.UpdatePackages(project) is { } packages)
            {
                context.Log(packages);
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
