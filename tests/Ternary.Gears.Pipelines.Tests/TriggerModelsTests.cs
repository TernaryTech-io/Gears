using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Trigger-Models-Plan step 2: Manual and Page action name the model their values are (any model, a
/// file type or a shape); Record changed's may be a file type. The Explorer action takes files or
/// folders, and one file type. Flows saved before (Either, a list of types) still read: as Files and
/// the first type, and their checks say so.
/// </summary>
public sealed class TriggerModelsTests
{
    private static NodeTypeDescriptor Type(string key) => NodeHost.Standard.Find(key)!;
    private static NodeSettingField Field(string key, string name) => Type(key).Settings.Single(f => f.Name == name);

    [Fact]
    public void Manual_and_page_action_pick_any_model_and_record_changed_a_stored_one()
    {
        Assert.Equal(("anyModel", false), (Field("ManualTrigger", "model").Picks, Field("ManualTrigger", "model").Required));
        Assert.Equal("anyModel", Field("PageActionTrigger", "model").Picks);
        Assert.Equal(("model", true), (Field("RecordChangedTrigger", "model").Picks, Field("RecordChangedTrigger", "model").Required));
        // Schedule has none: its runs send when they were due.
        Assert.DoesNotContain(Type("ScheduleTrigger").Settings, f => f.Name == "model");
    }

    [Fact]
    public void The_explorer_action_takes_files_or_folders_and_one_file_type()
    {
        Assert.Equal(["files", "folders"], Field("ExplorerActionTrigger", "takes").Options);
        var type = Field("ExplorerActionTrigger", "fileType");
        Assert.Equal(("fileType", "takes", "files"), (type.Picks, type.When!.Setting, Assert.Single(type.When.Values)));
        // The old list is read, not offered.
        Assert.DoesNotContain(Type("ExplorerActionTrigger").Settings, f => f.Name == "fileTypes");

        var current = (ExplorerActionSettings)NodeTypeRegistry.ReadSettings(Type("ExplorerActionTrigger"), new JsonObject { ["takes"] = "files", ["fileType"] = "Contract" });
        Assert.Equal((ExplorerActionTakes.Files, "Contract"), (current.Taking, current.Type));
        Assert.Null(ExplorerActionSettings.Legacy(new JsonObject { ["takes"] = "files", ["fileType"] = "Contract" }));
        var folders = (ExplorerActionSettings)NodeTypeRegistry.ReadSettings(Type("ExplorerActionTrigger"), new JsonObject { ["takes"] = "folders", ["fileType"] = "Contract" });
        Assert.Equal((ExplorerActionTakes.Folders, null), (folders.Taking, folders.Type));
    }

    [Fact]
    public void A_flow_saved_with_either_and_a_list_of_types_reads_as_files_of_the_first_and_its_check_says_so()
    {
        var saved = new JsonObject { ["label"] = "Review", ["takes"] = "either", ["fileTypes"] = new JsonArray("Contract", "Invoice") };
        var settings = (ExplorerActionSettings)NodeTypeRegistry.ReadSettings(Type("ExplorerActionTrigger"), saved);
        Assert.Equal((ExplorerActionTakes.Files, "Contract"), (settings.Taking, settings.Type));

        var pipeline = new PipelineDefinition
        {
            Name = "review",
            Nodes = [new NodeDefinition { Id = "picked", Type = "ExplorerActionTrigger", Settings = saved }]
        };
        var warning = Assert.Single(PipelineChecks.Check(pipeline, NodeHost.Standard), i => i.Path == "nodes[picked]");
        Assert.Equal(IssueSeverity.Warning, warning.Severity);
        Assert.Contains("now takes files: choose Folders for folders", warning.Message);
        Assert.Contains("It took Contract, Invoice files, and now takes Contract files only: choose its file type", warning.Message);

        // One type from the list reads as it did: nothing to say.
        var one = new JsonObject { ["takes"] = "files", ["fileTypes"] = new JsonArray("Contract") };
        Assert.Null(ExplorerActionSettings.Legacy(one));
        Assert.Equal("Contract", ((ExplorerActionSettings)NodeTypeRegistry.ReadSettings(Type("ExplorerActionTrigger"), one)).Type);
    }
}
