using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>
/// The file events' outbox (File-Storage-Plan S4 step 3): each environment's catalog keeps its
/// files' arrivals, content changes and Missing as pending <see cref="FileEvent"/>s, whoever wrote
/// them (the Studio, a data source upload, the app's API, a scan in the Worker). The server reads
/// them, starts the workflows whose File arrived, File changed or File missing trigger they match
/// (<see cref="AutomationEvents.FileEventAsync"/>), and marks them raised. So the Worker never
/// calls the server, and every route raises events the same way.
/// </summary>
/// <remarks>
/// The server drains every environment each <see cref="Every"/>, and at once after its own uploads
/// (<see cref="Nudge"/>). One drain runs at a time. An event is marked raised once its workflows
/// have been started, so one the server stopped in between starts them again (at least once). A
/// project whose lock is taken (a build, a database recreated) waits for the next drain, and a SQLite
/// file is let go after each drain, so the outbox never holds a database a recreate deletes.
/// </remarks>
public sealed class FileEventOutbox(EnvironmentCatalogs catalogs, EnvironmentService environments, BuildQueue queue, IDataSourceProvider<IGearsRecord, Key> db,
    AutomationEvents events, ILogger<FileEventOutbox> log)
{
    /// <summary>How often every environment's outbox is read.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);

    /// <summary>How many events one read takes.</summary>
    public const int Batch = 100;

    private readonly SemaphoreSlim _draining = new(1, 1);
    private readonly SemaphoreSlim _nudged = new(0, 1);

    /// <summary>Asks for a drain now (an upload through the server), rather than at the next <see cref="Every"/>.</summary>
    public void Nudge()
    {
        try { _nudged.Release(); }
        catch (SemaphoreFullException) { }
    }

    /// <summary>Waits for <see cref="Every"/>, or a <see cref="Nudge"/>.</summary>
    public async Task WaitAsync(CancellationToken token)
    {
        try { await _nudged.WaitAsync(Every, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
    }

    /// <summary>Raises every environment's pending file events. Returns how many.</summary>
    public async Task<int> DrainAsync(CancellationToken token = default)
    {
        await _draining.WaitAsync(token);
        try
        {
            var raised = 0;
            foreach (var project in db.Find<GearsProject>(q => q.ToList()).Where(p => !queue.IsBusy(p)))
                foreach (var info in environments.List(project))
                {
                    token.ThrowIfCancellationRequested();
                    if (!info.Slug.IsDevelopment && info.AppliedCommit is null)
                        continue;
                    try
                    {
                        raised += await DrainAsync(project, info.Slug, token);
                    }
                    finally
                    {
                        if (project.Provider == DataSourceProvider.SqlLite)
                            Data.SqlitePools.Release(environments.ConnectionString(project, info.Slug));
                    }
                }
            return raised;
        }
        finally
        {
            _draining.Release();
        }
    }

    private async Task<int> DrainAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token)
    {
        FileCatalog catalog;
        IReadOnlyList<PendingFileEvent> pending;
        try
        {
            catalog = catalogs.Records(project, slug);
            pending = await catalog.PendingEventsAsync(Batch, token);
        }
        catch (GearsException)
        {
            // No database (or file store) there yet.
            return 0;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "The file events of {Project} ({Environment}) couldn't be read.", project.Slug, slug.Value);
            return 0;
        }
        if (pending.Count == 0)
            return 0;
        var emails = db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => (string)u.Id, u => u.Email);
        var raised = 0;
        while (pending.Count > 0)
        {
            foreach (var item in pending)
                if (Describe(item, emails) is { } file)
                {
                    _ = events.FileEventAsync(project, slug, file);
                    raised++;
                }
            await catalog.MarkRaisedAsync([.. pending.Select(p => p.Event.Id)], token);
            pending = pending.Count < Batch ? [] : await catalog.PendingEventsAsync(Batch, token);
        }
        return raised;
    }

    /// <summary>The event as the triggers see it; null for a file that's been purged since, or an action that starts nothing.</summary>
    internal static FileEventInfo? Describe(PendingFileEvent pending, IReadOnlyDictionary<string, string> emails)
    {
        if (pending.File is not { } file || FileEventInfo.KindOf(pending.Event.Action) is not { } kind)
            return null;
        var by = pending.Event.By is { } id && emails.TryGetValue(id, out var email) ? email : pending.Event.By;
        return new FileEventInfo(kind, pending.Event.Action, file.Id.ToString(), file.FileName, file.Size, string.IsNullOrEmpty(file.Storage) ? null : file.Storage,
            file.Path, file.Metadata.TryGetValue(ProjectFiles.DataSourceMetadata, out var source) ? source : null, by,
            DateTime.SpecifyKind(pending.Event.At, DateTimeKind.Utc));
    }
}
