using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>
/// A connected storage's Index pipeline (File-Storage-Plan S4 step 4): written to
/// <c>.gears/pipelines/index-{name}.json</c> when the storage is added, in the System group. A
/// Schedule trigger (hourly) and a Manual one (the Storages page's Scan now) start Scan storage,
/// then Read properties, then Record files. The Builder can change it like any pipeline; removing
/// the storage leaves it.
/// </summary>
public static class IndexPipelines
{
    /// <summary>The node the Storages page's Scan now starts at.</summary>
    public const string ManualNode = "scan-now";

    /// <summary>A storage's Index pipeline's name: <c>index-{name}</c>, in lower case.</summary>
    public static string NameOf(string storage) => $"index-{storage.ToLowerInvariant()}";

    /// <summary>The Index pipeline for a storage, as it's first written.</summary>
    public static PipelineDefinition For(string storage) => new()
    {
        Name = NameOf(storage),
        Description = $"Finds what's new, changed and gone in the storage {storage}, reads its files' properties, and keeps them in the catalog. Hourly, or Scan now on the Storages page.",
        Nodes =
        [
            new NodeDefinition
            {
                Id = "hourly", Type = "ScheduleTrigger", Name = "Every hour",
                Settings = new JsonObject { ["every"] = "hours", ["interval"] = 1 }
            },
            new NodeDefinition { Id = ManualNode, Type = "ManualTrigger", Name = "Scan now" },
            new NodeDefinition { Id = "scan", Type = "ScanStorage", Settings = new JsonObject { ["storage"] = storage } },
            new NodeDefinition { Id = "read", Type = "ReadProperties" },
            new NodeDefinition { Id = "record", Type = "RecordFiles" }
        ],
        Connections =
        [
            new NodeConnection { From = "hourly", To = "scan" },
            new NodeConnection { From = ManualNode, To = "scan" },
            new NodeConnection { From = "scan", Output = ScanStorageNode.FilesOutput, To = "read" },
            new NodeConnection { From = "read", To = "record" }
        ]
    };

    /// <summary>
    /// Writes a storage's Index pipeline into a working copy, in the System group, unless there's
    /// one by its name already (a storage removed and added again keeps the Builder's changes).
    /// Returns whether it wrote one.
    /// </summary>
    public static bool Write(string root, string storage)
    {
        var name = NameOf(storage);
        var folder = Path.Combine(root, WorkerProject.PipelinesFolder.Replace('/', Path.DirectorySeparatorChar));
        var file = Path.Combine(folder, $"{name}.json");
        if (File.Exists(file))
            return false;
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, For(storage).ToJson().ReplaceLineEndings("\n") + "\n");
        AutomationGroups.AddToSystem(root, Path.GetFileName(WorkerProject.PipelinesFolder), name);
        return true;
    }
}
