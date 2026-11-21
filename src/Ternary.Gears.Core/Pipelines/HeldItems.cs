using System.Text.Json.Nodes;

namespace Ternary.Gears.Pipelines;

/// <summary>What a person decides for a held item (decision 35).</summary>
public enum HeldDecision
{
    /// <summary>It goes on, by Success (or another of the node's outputs), with any corrections.</summary>
    Approve,
    /// <summary>It fails, by Failure, with the reason.</summary>
    Reject,
    /// <summary>Its values are corrected and the node runs it again (Validate and Rule check it again).</summary>
    Retry
}

/// <summary>
/// Decisions on held items (in Review): each becomes the completion a worker would save, with the
/// items it sends on. The item must be taken first (<see cref="IWorkStore.TakeHeldAsync"/>), so
/// two people deciding at once can't both act on it.
/// </summary>
public static class HeldItems
{
    /// <summary>The output a corrected item leaves its node by, as the node runs it again.</summary>
    public const string Corrected = "Corrected";

    /// <summary>
    /// The completion for <paramref name="item"/>, held at its node, as <paramref name="by"/>
    /// decided. <paramref name="input"/> and <paramref name="output"/> are its states as it
    /// arrived and as the node left it; <paramref name="corrections"/> are values to change
    /// (their field results become Ok, corrected by <paramref name="by"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The output isn't one the node has.</exception>
    public static WorkCompletion Decide(PipelineDefinition pipeline, WorkItem item, WorkState input, WorkState output, HeldDecision decision,
        string owner, string by, DateTime now, JsonObject? corrections = null, string? reason = null, string? approveBy = null)
    {
        var next = new List<WorkItem>();
        var states = new List<StateEntry>();
        void SendOn(string nodeId, WorkState state)
        {
            var child = new WorkItem
            {
                RunId = item.RunId, Pipeline = item.Pipeline, NodeId = nodeId, ParentId = item.Id, Depth = 0,
                SourceType = item.SourceType, SourceId = item.SourceId, Created = now
            };
            next.Add(child);
            states.Add(new StateEntry { ItemId = child.Id, Input = true, Kind = StateKind.Whole, Json = state.ToJson() });
        }

        item.Finished = now;
        item.LeaseOwner = null;
        item.LeaseUntil = null;
        switch (decision)
        {
            case HeldDecision.Approve:
            {
                var outputName = string.IsNullOrWhiteSpace(approveBy) ? NodeOutputs.Success : approveBy.Trim();
                if (string.Equals(outputName, NodeOutputs.Failure, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Approved items don't leave by Failure: reject them instead.", nameof(approveBy));
                var state = Correct(output, corrections, by);
                // Approving accepts the item: what still needed review is accepted too, so a later Validate doesn't hold it again.
                foreach (var (field, result) in state.Fields.Where(f => f.Value.Status == FieldStatus.NeedsReview).ToList())
                    state.SetField(field, new FieldResult(FieldStatus.Ok, result.Source, $"Approved by {by}"));
                item.Status = WorkStatus.Done;
                item.Output = outputName;
                item.Message = Say($"Approved by {by}", corrections, reason);
                foreach (var connection in pipeline.From(item.NodeId, outputName))
                    SendOn(connection.To, state);
                break;
            }
            case HeldDecision.Reject:
                item.Status = WorkStatus.Failed;
                item.Output = NodeOutputs.Failure;
                item.Message = Say($"Rejected by {by}", null, reason);
                foreach (var connection in pipeline.From(item.NodeId, NodeOutputs.Failure))
                    SendOn(connection.To, output);
                break;
            case HeldDecision.Retry:
                // It leaves the node as Corrected, and arrives there again with its values corrected.
                item.Status = WorkStatus.Done;
                item.Output = Corrected;
                item.Message = Say($"Corrected by {by}", corrections, reason);
                SendOn(item.NodeId, Correct(input, corrections, by));
                break;
        }
        return new WorkCompletion(owner, item, next, states);
    }

    /// <summary>A state with values corrected: each one set, and its field result Ok (or added as one).</summary>
    public static WorkState Correct(WorkState state, JsonObject? corrections, string by)
    {
        var corrected = state.Clone();
        if (corrections is null)
            return corrected;
        foreach (var (name, value) in corrections)
        {
            // The value's own name when it has one in another case.
            var key = corrected.Values.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Key ?? name;
            corrected.Values[key] = value?.DeepClone();
            var field = corrected.Fields.Keys.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)) ?? key;
            corrected.SetField(field, new FieldResult(FieldStatus.Ok, key, $"Corrected by {by}"));
        }
        return corrected;
    }

    private static string Say(string what, JsonObject? corrections, string? reason)
    {
        var text = what;
        if (corrections is { Count: > 0 })
            text += $", with {string.Join(", ", corrections.Select(c => c.Key))} corrected";
        return string.IsNullOrWhiteSpace(reason) ? text + "." : $"{text}: {reason.Trim()}";
    }
}
