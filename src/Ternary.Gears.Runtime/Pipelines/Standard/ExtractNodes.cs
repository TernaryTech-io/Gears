using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The Data Source node's settings.</summary>
public sealed class DataSourceSettings
{
    [Required, Picks(SettingPicks.DataSource, Kinds = "Csv,Xlsx")]
    [Display(Name = "Data source", Description = "An External Data Source: a CSV file or a workbook.")]
    public string? Source { get; set; }

    [Picks(SettingPicks.SourceModels, Of = nameof(Source))]
    [Display(Name = "Models", Description = "Each gets an output of its own, which its records leave by.")]
    public List<string> Models { get; set; } = [];

    [Picks(SettingPicks.File)]
    [Display(Name = "File", Description = "A file in the environment's File Storage, by name. Without one, the data source's own file there; a run can name one too (its start value file).")]
    public string? File { get; set; }
}

/// <summary>
/// Extract: reads an External Data Source's file (a CSV file or a workbook) from the environment's
/// File Storage, typed by its models and their Converters, and sends a work item per row out of the
/// output named for its model. A model added to the Project Database (Add to the Project Database)
/// has its rows stored there first, as the source records the items point to; a row with values
/// that couldn't be read isn't stored: its item carries the values as they were, with a field
/// result needing review for each.
/// </summary>
[NodeType("Data Source", Key = "DataSource", Category = "Extract",
    Description = "Reads a CSV file or a workbook from File Storage: a work item per row, out of an output per model.")]
[OutputsFrom(nameof(DataSourceSettings.Models))]
public sealed class DataSourceNode(GearsDefinitions definitions, GearsModels models, IGearsFiles files) : Node<DataSourceSettings>
{
    /// <summary>How many rows are stored at once.</summary>
    public const int SaveEvery = 500;

    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (definitions.DataSource(Settings.Source ?? string.Empty) is not { } source)
            return Task.FromResult(Failure($"There's no data source {Settings.Source} in this build."));
        if (source.Kind is not (DataSourceKind.Csv or DataSourceKind.Xlsx))
            return Task.FromResult(Failure($"{source.Name} isn't a file: the External Database node reads databases."));
        var all = source.Model is { } one ? [one] : source.Models ?? [];
        var names = Settings.Models.Count > 0 ? Settings.Models : all.Count == 1 ? [all[0].Name] : [];
        if (names.Count == 0)
            return Task.FromResult(Failure($"Pick which of {source.Name}'s models to read."));
        List<RecordModel> picked = [];
        foreach (var name in names)
        {
            if (definitions.ModelOf(source, name) is not { } model)
                return Task.FromResult(Failure($"{source.Name} has no model {name} in this build."));
            picked.Add(model);
        }

        var named = context.State.Get<string>("file") is { Length: > 0 } given ? given : Settings.File;
        var file = named is { Length: > 0 } ? files.Named(named) : files.DataSourceFile(source.Name);
        if (file is null)
            return Task.FromResult(Failure(named is { Length: > 0 }
                ? $"There's no file {named} in this environment's File Storage."
                : $"{source.Name} has no file in this environment's File Storage. Upload one on its External Data Sources page."));

        var read = new JsonObject { ["file"] = file.FileName };
        using var content = files.Open(file);
        try
        {
            if (source.Kind == DataSourceKind.Csv)
            {
                using var reader = new StreamReader(content, detectEncodingFromByteOrderMarks: true);
                var model = picked[0];
                read[model.Name] = Extract(context, source, model, properties => SourceRows.Csv(reader, source.Csv ?? new CsvSettings(), properties, context.Cancellation));
            }
            else
            {
                using var workbook = SourceRows.OpenWorkbook(content);
                foreach (var model in picked)
                {
                    if (model.Sheet is not { Length: > 0 } sheet || !workbook.TryGetWorksheet(sheet, out var worksheet))
                        return Task.FromResult(Failure($"{file.FileName} has no sheet named {model.Sheet}, which {model.Name} reads."));
                    var located = SourceRows.Locate(worksheet, source.Xlsx ?? new XlsxSettings());
                    read[model.Name] = Extract(context, source, model, properties => SourceRows.Sheet(located, properties, context.Cancellation));
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or IndexOutOfRangeException
            or Ternary.Data.Spreadsheet.SpreadsheetException)
        {
            return Task.FromResult(Failure($"{file.FileName} can't be read as {source.Name}: {e.Message}"));
        }
        context.State.Set("read", read);
        return Task.FromResult(Success());
    }

    /// <summary>Reads one model's rows and sends them on; returns its counts.</summary>
    private JsonObject Extract(NodeContext context, DataSourceOptions source, RecordModel model, Func<IReadOnlyList<SourceProperty>, IEnumerable<SourceRow>> rows)
    {
        var properties = SourceRows.Properties(model, p => definitions.ConvertersFor(model.Name, p.Name, source.Name));
        var copy = model.ProjectModel is { Length: > 0 } name
            ? models.Find(name) ?? throw new InvalidOperationException($"{model.Name} was added to the Project Database as {name}, which isn't in this build.")
            : null;
        int count = 0, stored = 0, problems = 0;
        List<JsonObject> batch = [];
        foreach (var row in rows(properties))
        {
            count++;
            var values = Values(properties, row);
            if (row.Problems.Count > 0)
            {
                problems++;
                var state = WorkState.Of(values);
                foreach (var problem in row.Problems)
                {
                    state.Values[problem.Property] = problem.Value;
                    state.SetField(problem.Property, FieldResult.NeedsReview(problem.Message, $"{source.Name}, line {problem.Line}"));
                }
                context.Emit(state, model.Name);
                continue;
            }
            batch.Add(values);
            if (batch.Count == SaveEvery)
                stored += Flush(context, model, copy, batch);
        }
        stored += Flush(context, model, copy, batch);
        return new JsonObject { ["rows"] = count, ["stored"] = stored, ["needReview"] = problems };
    }

    /// <summary>Stores a batch in the model's Project Database copy (when it has one) and sends its items on. Returns how many were stored.</summary>
    private int Flush(NodeContext context, RecordModel model, GearsModel? copy, List<JsonObject> batch)
    {
        if (batch.Count == 0)
            return 0;
        var stored = 0;
        if (copy is null)
            foreach (var values in batch)
                context.Emit(WorkState.Of(values), model.Name);
        else
        {
            IReadOnlyList<IRecord>? saved = null;
            try
            {
                saved = models.Insert(copy, [.. batch.Select(values => (IRecord)models.New(copy, values))]);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One bad row (too long for its column, say) fails the batch: store them one by one.
                context.Log.LogDebug(e, "Storing {Count} {Model} records together failed; storing them one at a time.", batch.Count, copy.Name);
            }
            for (var i = 0; i < batch.Count; i++)
            {
                var record = saved?[i];
                string? problem = null;
                if (record is null)
                    try
                    {
                        record = models.Insert(copy, [(IRecord)models.New(copy, batch[i])])[0];
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        problem = e.GetBaseException().Message;
                    }
                var state = WorkState.Of(batch[i]);
                if (record is not null)
                {
                    stored++;
                    context.Emit(state, model.Name, new SourceRef(copy.Name, record.Id.ToString()));
                }
                else
                {
                    state.SetField(copy.Name, FieldResult.NeedsReview($"It couldn't be stored in {copy.Name}: {problem}"));
                    context.Emit(state, model.Name);
                }
            }
        }
        batch.Clear();
        return stored;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static JsonObject Values(IReadOnlyList<SourceProperty> properties, SourceRow row)
    {
        var values = new JsonObject();
        for (var i = 0; i < properties.Count; i++)
            values[properties[i].Name] = row.Values[i] is { } value ? JsonSerializer.SerializeToNode(value, value.GetType(), Json) : null;
        return values;
    }
}

/// <summary>Extract from a REST API: a stub until API data sources come (Automation A6).</summary>
[NodeType("External API", Key = "ExternalApi", Category = "Extract",
    Description = "Reads records from a REST API. Coming with API data sources and connectors (A6).")]
public sealed class ExternalApiNode : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
        => Task.FromResult(Failure("API data sources aren't here yet: they come with connectors (Automation A6)."));
}
