using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>How often an Index pipeline scans its storage on its own; it can always be started by Scan now.</summary>
public enum IndexSchedule
{
    /// <summary>Every hour.</summary>
    Hourly,

    /// <summary>Each day, at a time.</summary>
    Daily,

    /// <summary>Never on its own: only Scan now (or a run started by hand) scans it.</summary>
    Manual
}

/// <summary>How a storage's Index pipeline is made: how often it scans, and when in the day for a daily one.</summary>
/// <param name="Schedule">How often.</param>
/// <param name="At">The time of day for <see cref="IndexSchedule.Daily"/> (<c>02:00</c>); 02:00 when it's empty.</param>
public sealed record IndexPipelineOptions(IndexSchedule Schedule = IndexSchedule.Hourly, string? At = null)
{
    /// <summary>The options a schedule's name gives (<c>hourly</c>, <c>daily</c>, <c>manual</c>, case aside); null for <c>none</c> or an empty one.</summary>
    /// <exception cref="GearsException">It isn't one of them.</exception>
    public static IndexPipelineOptions? Parse(string? schedule, string? at)
    {
        var text = schedule?.Trim() ?? "";
        if (text.Length == 0 || text.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!Enum.TryParse<IndexSchedule>(text, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed) || int.TryParse(text, out _))
            throw new GearsException(GearsError.Validation, $"'{text}' isn't a scan schedule: hourly, daily, manual or none.");
        var time = string.IsNullOrWhiteSpace(at) ? null : at.Trim();
        if (parsed == IndexSchedule.Daily && time is not null
            && !TimeOnly.TryParseExact(time, ["H:mm", "HH:mm"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            throw new GearsException(GearsError.Validation, $"{time} isn't a time of day: as 02:00.");
        return new IndexPipelineOptions(parsed, time);
    }
}

/// <summary>
/// A connected storage's Index pipeline (File-Storage-Plan S4 step 4): written to
/// <c>.gears/pipelines/index-{name}.json</c>, in the System group, when the storage is added (or
/// when its editor asks for one), and made by the Index a storage template. A Schedule trigger
/// (hourly or daily; none for a manual one) and a Manual one (the Storages page's Scan now) start
/// Scan storage, then Read properties, then Record files. The Builder can change it like any
/// pipeline; removing the storage leaves it.
/// </summary>
public static class IndexPipelines
{
    /// <summary>The node the Storages page's Scan now starts at.</summary>
    public const string ManualNode = "scan-now";

    /// <summary>A storage's Index pipeline's name: <c>index-{name}</c>, in lower case.</summary>
    public static string NameOf(string storage) => $"index-{storage.ToLowerInvariant()}";

    /// <summary>The Index pipeline for a storage, as it's first written.</summary>
    public static PipelineDefinition For(string storage, IndexPipelineOptions? options = null)
    {
        options ??= new();
        var at = string.IsNullOrWhiteSpace(options.At) ? "02:00" : options.At.Trim();
        var when = options.Schedule switch
        {
            IndexSchedule.Daily => $"Each day at {at}",
            IndexSchedule.Manual => "When Scan now is pressed on the Storages page (or in the File Explorer)",
            _ => "Hourly, or Scan now on the Storages page"
        };
        List<NodeDefinition> nodes = [];
        List<NodeConnection> connections = [];
        switch (options.Schedule)
        {
            case IndexSchedule.Hourly:
                nodes.Add(Node("hourly", "ScheduleTrigger", "Every hour", 0, 0, new JsonObject { ["every"] = "hours", ["interval"] = 1 }));
                connections.Add(new NodeConnection { From = "hourly", To = "scan" });
                break;
            case IndexSchedule.Daily:
                nodes.Add(Node("daily", "ScheduleTrigger", "Each day", 0, 0, new JsonObject { ["every"] = "day", ["at"] = at }));
                connections.Add(new NodeConnection { From = "daily", To = "scan" });
                break;
        }
        nodes.AddRange(
        [
            Node(ManualNode, "ManualTrigger", "Scan now", 0, 1),
            Node("scan", "ScanStorage", null, 1, 0, new JsonObject { ["storage"] = storage }),
            Node("read", "ReadProperties", null, 2, 0),
            Node("record", "RecordFiles", null, 3, 0)
        ]);
        connections.AddRange(
        [
            new NodeConnection { From = ManualNode, To = "scan" },
            new NodeConnection { From = "scan", Output = ScanStorageNode.FilesOutput, To = "read" },
            new NodeConnection { From = "read", To = "record" }
        ]);
        return new PipelineDefinition
        {
            Name = NameOf(storage),
            Description = $"Finds what's new, changed and gone in the storage {storage}, reads its files' properties, and keeps them in the catalog. {when}.",
            Nodes = nodes,
            Connections = connections
        };
    }

    private static NodeDefinition Node(string id, string type, string? name, int column, int row, JsonObject? settings = null)
        => new() { Id = id, Type = type, Name = name, Settings = settings ?? [], Position = new NodePosition(24 + column * 260, 64 + row * 140) };

    /// <summary>
    /// Writes a storage's Index pipeline into a working copy, in the System group, unless a pipeline
    /// there scans it already (its own, kept when a storage is removed and added again, or one the
    /// Builder made). Returns whether it wrote one.
    /// </summary>
    public static bool Write(string root, string storage, IndexPipelineOptions? options = null)
    {
        var name = NameOf(storage);
        var folder = Path.Combine(root, WorkerProject.PipelinesFolder.Replace('/', Path.DirectorySeparatorChar));
        var file = Path.Combine(folder, $"{name}.json");
        if (File.Exists(file) || Of(root, storage) is not null)
            return false;
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, For(storage, options).ToJson().ReplaceLineEndings("\n") + "\n");
        AutomationGroups.AddToSystem(root, Path.GetFileName(WorkerProject.PipelinesFolder), name);
        return true;
    }

    /// <summary>The pipelines in a working copy that scan each storage (a Scan storage node for it), by storage name (case aside): its Index pipeline first.</summary>
    public static IReadOnlyDictionary<string, string> All(string root)
    {
        var folder = Path.Combine(root, WorkerProject.PipelinesFolder.Replace('/', Path.DirectorySeparatorChar));
        Dictionary<string, string> scanned = new(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder))
            return scanned;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            PipelineDefinition pipeline;
            try
            {
                pipeline = PipelineDefinition.Parse(File.ReadAllText(file));
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or IOException or GearsException or InvalidOperationException)
            {
                continue;
            }
            foreach (var node in pipeline.Nodes.Where(n => string.Equals(n.Type, "ScanStorage", StringComparison.OrdinalIgnoreCase)))
            {
                if (node.Settings["storage"]?.ToString()?.Trim() is not { Length: > 0 } storage)
                    continue;
                // Its own Index pipeline wins over another that scans it too.
                if (!scanned.ContainsKey(storage) || string.Equals(pipeline.Name, NameOf(storage), StringComparison.OrdinalIgnoreCase))
                    scanned[storage] = pipeline.Name;
            }
        }
        return scanned;
    }

    /// <summary>The pipeline in a working copy that scans a storage; null when none does.</summary>
    public static string? Of(string root, string storage) => All(root).GetValueOrDefault(storage);
}
