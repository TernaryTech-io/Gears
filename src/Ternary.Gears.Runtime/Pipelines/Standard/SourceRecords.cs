using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>A record an Extract node read: its values, and where it came from when it has a key there (a database's row).</summary>
public sealed record ReadRecord(JsonObject Values, SourceRef? Origin = null);

/// <summary>
/// What the Extract nodes do with the records they read: store them in the model's Project
/// Database copy, when it has one (Add to the Project Database), as the source records the items
/// point to, and send each on from the model's output.
/// </summary>
public static class SourceRecords
{
    /// <summary>How many records are stored at once.</summary>
    public const int SaveEvery = 500;

    /// <summary>
    /// Stores <paramref name="batch"/> in <paramref name="copy"/> (when there is one) and sends an
    /// item per record out of <paramref name="output"/>; clears the batch. A batch that fails is
    /// stored a record at a time, and a record that can't be stored goes on with a field result
    /// needing review. Returns how many were stored.
    /// </summary>
    public static int Send(NodeContext context, GearsModels models, string output, GearsModel? copy, List<ReadRecord> batch)
    {
        if (batch.Count == 0)
            return 0;
        var stored = 0;
        if (copy is null)
            foreach (var record in batch)
                context.Emit(WorkState.Of(record.Values), output, record.Origin);
        else
        {
            IReadOnlyList<IRecord>? saved = null;
            try
            {
                saved = models.Insert(copy, [.. batch.Select(r => (IRecord)models.New(copy, r.Values))]);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One bad record (too long for its column, say) fails the batch: store them one by one.
                context.Log.LogDebug(e, "Storing {Count} {Model} records together failed; storing them one at a time.", batch.Count, copy.Name);
            }
            for (var i = 0; i < batch.Count; i++)
            {
                var record = saved?[i];
                string? problem = null;
                if (record is null)
                    try
                    {
                        record = models.Insert(copy, [(IRecord)models.New(copy, batch[i].Values)])[0];
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        problem = e.GetBaseException().Message;
                    }
                var state = WorkState.Of(batch[i].Values);
                if (record is not null)
                {
                    stored++;
                    context.Emit(state, output, new SourceRef(copy.Name, record.Id.ToString()));
                }
                else
                {
                    state.SetField(copy.Name, FieldResult.NeedsReview($"It couldn't be stored in {copy.Name}: {problem}"));
                    context.Emit(state, output, batch[i].Origin);
                }
            }
        }
        batch.Clear();
        return stored;
    }

    /// <summary>The Project Database copy a data source's model was added as; null when it has none.</summary>
    /// <exception cref="InvalidOperationException">It has one that isn't in this build.</exception>
    public static GearsModel? CopyOf(GearsModels models, Modeling.RecordModel model)
        => model.ProjectModel is { Length: > 0 } name
            ? models.Find(name) ?? throw new InvalidOperationException($"{model.Name} was added to the Project Database as {name}, which isn't in this build.")
            : null;
}
