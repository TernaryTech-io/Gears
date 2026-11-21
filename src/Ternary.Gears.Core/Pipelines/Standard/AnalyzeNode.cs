using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The Analyze node's settings.</summary>
public sealed class AnalyzeSettings
{
    [Picks(SettingPicks.ModelOrShape)]
    [Display(Name = "Target", Description = "The shape or model the values must end up fitting. Each property's values that won't fit it are counted: too long, the wrong type, missing where required. Empty profiles the values only.")]
    public string? Target { get; set; }

    [Display(Name = "From", Description = "The value holding the values to profile, such as body for a web hook's; empty for the item's own values.")]
    public string? From { get; set; }
}

/// <summary>
/// Extract &amp; Analyze: profiles each item's values as it passes (decision 38), per property:
/// how often it's there, empty or null; its common values and formats; its range and lengths;
/// and, with a target, the values that won't fit it (decision 39). The workers add the counts to
/// the run's profile; the item goes on unchanged.
/// </summary>
[NodeType("Analyze", Key = "Analyze", Category = "Extract", Kind = NodeKind.Core,
    Description = "Profiles the values that pass, per property, and counts those that won't fit the target.")]
public sealed class AnalyzeNode(GearsModels models) : Node<AnalyzeSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        ProfileTarget? target = null;
        if (!string.IsNullOrWhiteSpace(Settings.Target))
        {
            if (models.Find(Settings.Target) is not { } model)
                return Task.FromResult(Failure($"There's no shape or model {Settings.Target} in this build."));
            target = model.ProfileTarget();
        }
        JsonObject values;
        if (string.IsNullOrWhiteSpace(Settings.From))
            values = context.State.Values;
        else if (ValuePaths.Get(context.State.Values, Settings.From) is JsonObject found)
            values = found;
        else
            return Task.FromResult(Failure($"The item has no values in {Settings.From.Trim()} to profile."));

        foreach (var (property, kind, key) in ValueProfiler.Profile(values, target, ProfileLimits.For(context.RunId, context.NodeId)))
            context.AddToProfile(property, kind, key);
        return Task.FromResult(Success());
    }
}
