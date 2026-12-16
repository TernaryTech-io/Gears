using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The External Database node's settings.</summary>
public sealed class ExternalDatabaseSettings
{
    [Required, Picks(SettingPicks.DataSource, Kinds = "Database")]
    [Display(Name = "Database", Description = "A Database Data Source: another application's database.")]
    public string? Source { get; set; }

    [Picks(SettingPicks.SourceModels, Of = nameof(Source))]
    [Display(Name = "Tables", Description = "Its models (tables and views) to read. Each gets an output of its own, which its records leave by.")]
    public List<string> Models { get; set; } = [];

    [Picks(SettingPicks.Filters, Of = nameof(Models))]
    [Display(Name = "Filters", Description = "Which records of each to read, as the Query Builder filters them. All of them otherwise.")]
    public Dictionary<string, FilterGroup> Filters { get; set; } = [];
}

/// <summary>
/// Extract: reads the picked tables and views of a Database Data Source through its connection
/// (the environment's Vault holds its connection string), filtered as the Query Builder filters,
/// a page at a time, and sends a work item per record out of the output named for its model. A
/// model added to the Project Database has its records stored there first, as the source
/// records; otherwise an item points to the database's record.
/// </summary>
[NodeType("External Database", Key = "ExternalDatabase", Category = "Extract", Kind = NodeKind.App,
    Description = "Reads tables and views of another application's database: a work item per record, out of an output per model.")]
[OutputsFrom(nameof(ExternalDatabaseSettings.Models))]
public sealed class ExternalDatabaseNode(GearsDefinitions definitions, GearsModels models) : Node<ExternalDatabaseSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (definitions.DataSource(Settings.Source ?? string.Empty) is not { } source)
            return Task.FromResult(Failure($"There's no data source {Settings.Source} in this build."));
        if (source.Kind != DataSourceKind.Database)
            return Task.FromResult(Failure($"{source.Name} isn't a database: the Data Source node reads files."));
        var all = source.Models ?? [];
        var names = Settings.Models.Count > 0 ? Settings.Models : all.Count == 1 ? [all[0].Name] : [];
        if (names.Count == 0)
            return Task.FromResult(Failure($"Pick which of {source.Name}'s tables to read."));

        var read = new JsonObject();
        foreach (var name in names)
        {
            if (definitions.ModelOf(source, name) is not { } model || models.Find(model.Name) is not { } type)
                return Task.FromResult(Failure($"{source.Name} has no model {name} in this build."));
            try
            {
                // Registered only when the environment's Vault gives it a connection string.
                models.Provider(type);
            }
            catch (InvalidOperationException)
            {
                return Task.FromResult(Failure($"{source.Name} isn't connected in this environment: its Vault secret {source.Database?.Secret} has no connection string{(source.Database?.Connector is { } kind ? $" or {kind} settings, or its connector couldn't resolve one" : "")}."));
            }
            var filter = Settings.Filters.FirstOrDefault(f => string.Equals(f.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
            try
            {
                read[model.Name] = Extract(context, model, type, filter is { Children.Count: > 0 } ? filter : null);
            }
            catch (QueryException e)
            {
                return Task.FromResult(Failure($"{model.Name}'s filter doesn't fit it: {e.Message}"));
            }
        }
        context.State.Set("read", read);
        return Task.FromResult(Success());
    }

    private JsonObject Extract(NodeContext context, RecordModel model, GearsModel type, FilterGroup? filter)
    {
        var copy = SourceRecords.CopyOf(models, model);
        int count = 0, stored = 0;
        List<ReadRecord> batch = [];
        foreach (var record in models.Query(type, filter))
        {
            if (++count % 1000 == 0)
                context.Cancellation.ThrowIfCancellationRequested();
            var values = GearsModels.ToJson(type, record);
            var origin = record is IRecord { Id: { } id } && !id.IsNull ? new SourceRef(model.Name, id.ToString()) : null;
            batch.Add(new ReadRecord(values, origin));
            if (batch.Count == SourceRecords.SaveEvery)
                stored += SourceRecords.Send(context, models, model.Name, copy, batch);
        }
        stored += SourceRecords.Send(context, models, model.Name, copy, batch);
        return new JsonObject { ["records"] = count, ["stored"] = stored };
    }
}
