using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>
/// Retries what moves to other storages left behind (File-Storage-Plan S8 step 2): each
/// environment's catalog keeps the originals it couldn't delete (<see cref="StorageCleanup"/>), and
/// the server tries them again as they fall due (<see cref="IFileCatalog.CleanUpAsync"/>), whether
/// or not a pipeline runs. Only environments with something due open their storages.
/// </summary>
/// <remarks>
/// A storage the server can't open (one that runs in the app) is left to the catalogs that can: its
/// rows aren't tried, or counted, here. A project whose lock is taken (a build) waits for the next
/// round, and a SQLite file is let go after each environment.
/// </remarks>
public sealed class StorageCleanups(EnvironmentCatalogs catalogs, EnvironmentService environments, BuildQueue queue, IDataSourceProvider<IGearsRecord, Key> db,
    ILogger<StorageCleanups> log)
{
    /// <summary>How often the environments are looked at.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>Retries what's due in every environment; how many originals were deleted.</summary>
    public async Task<int> RunAsync(CancellationToken token = default)
    {
        if (!await _running.WaitAsync(0, token))
            return 0;
        try
        {
            var deleted = 0;
            foreach (var project in db.Find<GearsProject>(q => q.ToList()).Where(p => !queue.IsBusy(p)))
                foreach (var info in environments.List(project))
                {
                    token.ThrowIfCancellationRequested();
                    if (!info.Slug.IsDevelopment && info.AppliedCommit is null)
                        continue;
                    try
                    {
                        deleted += await RunAsync(project, info.Slug, token);
                    }
                    finally
                    {
                        if (project.Provider == DataSourceProvider.SqlLite)
                            Data.SqlitePools.Release(environments.ConnectionString(project, info.Slug));
                    }
                }
            return deleted;
        }
        finally
        {
            _running.Release();
        }
    }

    private async Task<int> RunAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token)
    {
        try
        {
            if (await catalogs.Records(project, slug).CleanupsDueAsync(token) == 0)
                return 0;
            var opened = await catalogs.OpenAsync(project, slug, write: true, token);
            var deleted = await opened.Catalog.CleanUpAsync(token);
            if (deleted > 0)
                log.LogInformation("Deleted {Count} originals moves left in {Project} ({Environment}).", deleted, project.Slug, slug.Value);
            return deleted;
        }
        catch (GearsException)
        {
            // No database (or file store) there yet.
            return 0;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "What moves left in {Project} ({Environment}) couldn't be cleaned up.", project.Slug, slug.Value);
            return 0;
        }
    }
}
