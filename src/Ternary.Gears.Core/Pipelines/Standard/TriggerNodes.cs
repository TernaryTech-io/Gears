namespace Ternary.Gears.Pipelines.Standard;

/// <summary>
/// Timers &amp; Triggers: a run started by hand, from the Studio (Run, or Execute step) or the API.
/// The item it sends on holds the values the run was started with.
/// </summary>
[NodeType("Manual", Key = "ManualTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run by hand: from the Studio, or the API. The values it's started with go on.")]
public sealed class ManualTriggerNode : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}
