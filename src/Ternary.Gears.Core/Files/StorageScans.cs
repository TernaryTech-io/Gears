using Ternary.Gears.Automation;
using Ternary.Gears.Hosting;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>A storage's scans in an environment, for the Storages page.</summary>
/// <param name="Storage">The storage's name.</param>
/// <param name="Pipeline">The pipeline that scans it (its Index pipeline, or another with a Scan storage node for it and a Manual trigger); null when there's none.</param>
/// <param name="StartedAt">When its last scan started (UTC); null when it's never been scanned there.</param>
/// <param name="FinishedAt">When that scan finished; null while it runs, or when it failed.</param>
/// <param name="LastFinishedAt">When a scan last finished: what the catalog has is as of then.</param>
/// <param name="Seen">How many files and folders the last finished scan saw.</param>
/// <param name="Added">How many files it found new.</param>
/// <param name="Changed">How many had changed.</param>
/// <param name="Removed">How many files and folders had gone.</param>
/// <param name="Error">Why the last scan failed, if it did.</param>
/// <param name="Unavailable">Why its scans can't be read here (no location yet, can't be opened); null when they can.</param>
public sealed record StorageScanView(string Storage, string? Pipeline, DateTime? StartedAt, DateTime? FinishedAt, DateTime? LastFinishedAt,
    int Seen, int Added, int Changed, int Removed, string? Error, string? Unavailable);

/// <summary>A scan started with Scan now: the pipeline and its run.</summary>
public sealed record ScanStarted(string Pipeline, string RunId);

/// <summary>
/// The Storages page's scans (File-Storage-Plan S4 step 4): each connected storage's last scan in
/// an environment (the catalog's <c>StorageScan</c>), and Scan now, which starts its Index
/// pipeline at its Manual trigger in the environment's running Worker.
/// </summary>
public sealed class StorageScans(EnvironmentCatalogs catalogs, PipelineService pipelines, AppHostManager hosts, PipelineRuns runs)
{
    /// <summary>Each storage's last scan there, and the pipeline that scans it.</summary>
    public async Task<IReadOnlyList<StorageScanView>> ListAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token = default)
    {
        EnvironmentCatalog opened;
        try
        {
            opened = await catalogs.OpenAsync(project, slug, write: false, token);
        }
        catch (GearsException)
        {
            // No database there yet: nothing's been scanned.
            return [];
        }
        var definitions = await DefinitionsAsync(project, slug, token);
        List<StorageScanView> views = [];
        foreach (var storage in opened.Storages.Values.Where(s => !s.Managed))
        {
            var pipeline = IndexOf(definitions, storage.Name)?.Pipeline.Name;
            if (opened.Unavailable.TryGetValue(storage.Name, out var why))
            {
                views.Add(new StorageScanView(storage.Name, pipeline, null, null, null, 0, 0, 0, 0, null, why));
                continue;
            }
            var state = await opened.Catalog.ScanStateAsync(storage.Name, token);
            views.Add(new StorageScanView(storage.Name, pipeline, ProjectFiles.Utc(state?.StartedAt), ProjectFiles.Utc(state?.FinishedAt),
                ProjectFiles.Utc(state?.LastFinishedAt), state?.Seen ?? 0, state?.Added ?? 0, state?.Changed ?? 0, state?.Removed ?? 0, state?.Error, null));
        }
        return views;
    }

    /// <summary>Starts the storage's scan now: its Index pipeline, at its Manual trigger, in the environment's running Worker.</summary>
    /// <exception cref="GearsException">There's no pipeline that scans it, or the Worker isn't running or didn't start it.</exception>
    public async Task<ScanStarted> ScanNowAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, string storage, CancellationToken token = default)
    {
        var definitions = await DefinitionsAsync(project, slug, token);
        var (pipeline, manual) = IndexOf(definitions, storage)
            ?? throw new GearsException(GearsError.Conflict,
                $"No pipeline scans {storage} here: its Index pipeline, {IndexPipelines.NameOf(storage)}, needs a Scan storage node for it and a Manual trigger.");
        var started = await hosts.WorkerCommandAsync(project, slug,
            ["start", pipeline.Name, "--node", manual.Id, "--values", "{}", "--by", user.Id.ToString()], token);
        if (!started.TryGetProperty("runId", out var id) || !Guid.TryParse(id.GetString(), out var runId))
            throw new GearsException(GearsError.Conflict, started.TryGetProperty("error", out var e) ? e.GetString() ?? "The Worker didn't start the scan."
                : "The Worker didn't start the scan.");
        runs.Record(project, slug, runId, pipeline.Name, "Started", manual.Id, 1, "Scan now", user);
        return new ScanStarted(pipeline.Name, runId.ToString());
    }

    private async Task<IReadOnlyList<PipelineDefinition>> DefinitionsAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token)
    {
        try
        {
            return (await pipelines.DefinitionsAsync(project, slug, token)).Definitions;
        }
        catch (GearsException)
        {
            return [];
        }
    }

    /// <summary>The pipeline that scans a storage: its Index pipeline by name first, then any with a Scan storage node for it; with its Manual trigger.</summary>
    internal static (PipelineDefinition Pipeline, NodeDefinition Manual)? IndexOf(IReadOnlyList<PipelineDefinition> definitions, string storage)
    {
        static bool Scans(PipelineDefinition p, string storage) => p.Nodes.Any(n => string.Equals(n.Type, "ScanStorage", StringComparison.OrdinalIgnoreCase)
            && string.Equals(n.Settings["storage"]?.ToString()?.Trim(), storage, StringComparison.OrdinalIgnoreCase));
        var name = IndexPipelines.NameOf(storage);
        foreach (var pipeline in definitions.OrderBy(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            if (!Scans(pipeline, storage))
                continue;
            var manual = pipeline.Nodes.FirstOrDefault(n => n.Id == IndexPipelines.ManualNode && string.Equals(n.Type, "ManualTrigger", StringComparison.OrdinalIgnoreCase))
                ?? pipeline.Nodes.FirstOrDefault(n => string.Equals(n.Type, "ManualTrigger", StringComparison.OrdinalIgnoreCase));
            if (manual is not null)
                return (pipeline, manual);
        }
        return null;
    }
}
