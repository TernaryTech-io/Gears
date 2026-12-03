using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The Add to pipeline node's settings.</summary>
public sealed class AddToPipelineSettings
{
    [Required, Picks(SettingPicks.Pipeline)]
    [Display(Name = "Pipeline", Description = "The pipeline the item is added to.")]
    public string? Pipeline { get; set; }

    [Display(Name = "Start at", Description = "The node it starts at; the pipeline's first node when empty.")]
    public string? Node { get; set; }

    [Display(Name = "From", Description = "The value holding what to add, such as body for a web hook's; empty for the item's own values.")]
    public string? From { get; set; }

    [Display(Name = "Into", Description = "The value that says where it was added: the pipeline and its run.")]
    public string Into { get; set; } = "added";
}

/// <summary>
/// Core: adds the item to another pipeline's queue. It joins that pipeline's run of added items,
/// and the pipeline's workers take it with their next batch; this item goes on at once. In a
/// workflow, the environment's Worker must be running. An Execute step adds nothing.
/// </summary>
[NodeType("Add to pipeline", Key = "AddToPipeline", Category = "Pipelines", Kind = NodeKind.Core,
    Description = "Adds the item to another pipeline's queue, which takes it with its next batch.")]
public sealed class AddToPipelineNode(IGearsPipelines? pipelines = null, NodeRunOptions? options = null) : Node<AddToPipelineSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var pipeline = Settings.Pipeline?.Trim();
        if (string.IsNullOrEmpty(pipeline))
            return Failure("Pick the pipeline to add the item to.");
        if (pipelines is null)
            return Failure("Pipelines can't be reached from here.");

        JsonObject values;
        if (string.IsNullOrWhiteSpace(Settings.From))
            values = (JsonObject)context.State.Values.DeepClone();
        else if (ValuePaths.Get(context.State.Values, Settings.From.Trim()) is JsonObject found)
            values = (JsonObject)found.DeepClone();
        else
            return Failure($"The item has no values in {Settings.From.Trim()} to add.");

        var into = string.IsNullOrWhiteSpace(Settings.Into) ? "added" : Settings.Into.Trim();
        if (options?.DryRun == true)
        {
            ValuePaths.Set(context.State.Values, into, new JsonObject { ["pipeline"] = pipeline, ["run"] = null });
            return Success($"Not added: an Execute step adds nothing. A run adds this item to {pipeline}.");
        }
        try
        {
            var node = string.IsNullOrWhiteSpace(Settings.Node) ? null : Settings.Node.Trim();
            var added = await pipelines.AddAsync(pipeline, new WorkSeed(WorkState.Of(values), context.Source, node), context.Cancellation);
            ValuePaths.Set(context.State.Values, into, new JsonObject { ["pipeline"] = added.Pipeline, ["run"] = added.RunId.ToString() });
            return Success($"Added to {added.Pipeline}, run {added.RunId}.");
        }
        catch (InvalidOperationException e)
        {
            return Failure(e.Message);
        }
    }
}
