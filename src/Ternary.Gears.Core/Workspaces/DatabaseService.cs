using Ternary.Gears.Hosting;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// Work on an environment's database beyond what saves and promotions do. For now: recreating
/// it, empty, with the schema of the commit the environment is on.
/// </summary>
public sealed class DatabaseService(
    ProjectWorkspace workspace,
    EnvironmentService environments,
    BuildQueue queue,
    AppHostManager apps,
    LicenseService licenses)
{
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
        // The current GearsDb.cs has the recreate command: Development commits it, as an update
        // does; other environments get it in their checkout only, so their commit stays as promoted.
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
                return new BuildOutcome(BuildStatus.Failed);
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
                context.Log($"Run Update database on Development, promote to {info.Name}, then recreate it.");
                return new BuildOutcome(BuildStatus.Failed);
            }
        }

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
        // Starts the app again when it was running.
        environments.MarkApplied(project, slug, commit);
        context.Log($"  The {info.Name} database is empty, on {commit[..Math.Min(7, commit.Length)]}.");
        return new BuildOutcome(BuildStatus.Succeeded, commit);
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
