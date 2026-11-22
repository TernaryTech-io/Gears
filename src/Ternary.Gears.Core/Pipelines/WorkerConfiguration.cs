using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ternary.Gears.Pipelines;

/// <summary>Who starts a Worker (Project-Build-Plan step 5).</summary>
public enum WorkerRunBy
{
    /// <summary>The Gears server starts it, and starts it again on a new build or commit.</summary>
    Gears,
    /// <summary>It runs elsewhere (another machine, Azure), started with its id; Gears shows it once it reports in.</summary>
    Elsewhere
}

/// <summary>How a Worker runs one pool (a node's <c>Worker</c> setting): whether, how many items at once, and how many it claims at once.</summary>
public sealed record PoolSettings(bool Enabled = true, int Concurrency = 4, int BatchSize = 2000)
{
    /// <summary>The most items at once.</summary>
    public const int MaxConcurrency = 64;

    /// <summary>The most items claimed at once.</summary>
    public const int MaxBatchSize = 100_000;
}

/// <summary>
/// One of an environment's Workers (Project-Build-Plan step 5), kept in its database: a Worker
/// process started with <c>--worker-id</c> reads it, and runs the pools it lists (every pool its
/// pipelines name when it lists none) with their settings (the defaults for a pool without).
/// </summary>
/// <param name="Id">Its id: lower case letters, digits and dashes.</param>
/// <param name="RunBy">Whether Gears starts it.</param>
/// <param name="Enabled">Whether it runs at all.</param>
/// <param name="Pools">The pools it runs; empty for every pool.</param>
/// <param name="Settings">Its settings per pool.</param>
public sealed partial record WorkerConfiguration(string Id, WorkerRunBy RunBy, bool Enabled, IReadOnlyList<string> Pools,
    IReadOnlyDictionary<string, PoolSettings> Settings)
{
    /// <summary>The Worker every environment starts with, run by Gears, with every pool.</summary>
    public const string MainId = "main";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>An environment's first Worker: <see cref="MainId"/>, run by Gears, every pool, with <paramref name="settings"/>.</summary>
    public static WorkerConfiguration Main(IReadOnlyDictionary<string, PoolSettings>? settings = null)
        => new(MainId, WorkerRunBy.Gears, true, [], settings ?? new Dictionary<string, PoolSettings>(StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="id"/> can be a Worker's id.</summary>
    public static bool IsValidId(string? id) => id is { Length: > 0 and <= 50 } && IdPattern().IsMatch(id);

    /// <summary>Whether it runs <paramref name="pool"/>.</summary>
    public bool Runs(string pool) => Pools.Count == 0 || Pools.Contains(pool, StringComparer.OrdinalIgnoreCase);

    /// <summary>Its settings for <paramref name="pool"/> (the defaults when it has none).</summary>
    public PoolSettings For(string pool)
        => Settings.FirstOrDefault(s => s.Key.Equals(pool, StringComparison.OrdinalIgnoreCase)).Value ?? new PoolSettings();

    /// <summary>
    /// What it runs of the pools the pipelines name: each pool it runs and hasn't turned off, with
    /// its settings, for the host's workers. Nothing when it isn't enabled.
    /// </summary>
    public IReadOnlyList<WorkerSettings> Resolve(IEnumerable<string> pools)
        => !Enabled ? []
            : [.. pools.Distinct(StringComparer.OrdinalIgnoreCase).Where(Runs).Select(pool => (Pool: pool, Settings: For(pool))).Where(p => p.Settings.Enabled)
                .Select(p => new WorkerSettings { Name = p.Pool, Concurrency = p.Settings.Concurrency, BatchSize = p.Settings.BatchSize, WorkerId = Id })];

    /// <summary>Its problems (an id that can't be one, a setting out of range), for a save to refuse.</summary>
    public IEnumerable<string> Problems()
    {
        if (!IsValidId(Id))
            yield return $"'{Id}' can't be a Worker's id: use lower case letters, digits and dashes (main, west-2), up to 50.";
        foreach (var (pool, settings) in Settings)
        {
            if (settings.Concurrency is < 1 or > PoolSettings.MaxConcurrency)
                yield return $"{pool}: run 1 to {PoolSettings.MaxConcurrency} items at once.";
            if (settings.BatchSize is < 1 or > PoolSettings.MaxBatchSize)
                yield return $"{pool}: claim 1 to {PoolSettings.MaxBatchSize} items at once.";
        }
    }

    /// <summary>Its pools as the record keeps them (JSON).</summary>
    public string PoolsJson() => JsonSerializer.Serialize(Pools, Json);

    /// <summary>Its settings as the record keeps them (JSON).</summary>
    public string SettingsJson() => JsonSerializer.Serialize(Settings, Json);

    /// <summary>One read back from the record's columns.</summary>
    public static WorkerConfiguration FromColumns(string id, string runBy, bool enabled, string? pools, string? settings)
        => new(id, Enum.TryParse<WorkerRunBy>(runBy, ignoreCase: true, out var by) ? by : WorkerRunBy.Gears, enabled,
            string.IsNullOrWhiteSpace(pools) ? [] : JsonSerializer.Deserialize<List<string>>(pools, Json) ?? [],
            new Dictionary<string, PoolSettings>(string.IsNullOrWhiteSpace(settings) ? [] : JsonSerializer.Deserialize<Dictionary<string, PoolSettings>>(settings, Json) ?? [],
                StringComparer.OrdinalIgnoreCase));

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex IdPattern();
}
