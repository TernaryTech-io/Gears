using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.SqlLite;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>The states that reached a node, by the output they came by.</summary>
public sealed class KeptStates
{
    public ConcurrentQueue<(string Model, JsonObject Values, JsonObject? Fields, SourceRef? Source)> States { get; } = [];
}

public sealed class KeepSettings
{
    public string Model { get; set; } = string.Empty;
}

[NodeType("Keep states")]
public sealed class KeepStates(KeptStates kept) : Node<KeepSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        kept.States.Enqueue((Settings.Model, (JsonObject)context.State.Values.DeepClone(), context.State.Fields.Count == 0 ? null : JsonFields(context.State),
            context.Source));
        return Task.FromResult(Success());
    }

    private static JsonObject JsonFields(WorkState state)
        => new(state.Fields.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)JsonValue.Create($"{f.Value.Status}: {f.Value.Message}"))));
}

/// <summary>Files in memory, as an environment's File Storage would have them.</summary>
public sealed class MemoryFiles : IGearsFiles
{
    public Dictionary<GearsFile, byte[]> Files { get; } = [];

    public GearsFile Add(string name, byte[] content, string? source = null)
    {
        var file = new GearsFile(Guid.NewGuid().ToString("N"), name, content.Length, DateTime.UtcNow.AddSeconds(Files.Count), source);
        Files[file] = content;
        return file;
    }

    public GearsFile? DataSourceFile(string source) => Files.Keys.Where(f => f.DataSource == source).OrderByDescending(f => f.UploadedAt).FirstOrDefault();
    public GearsFile? Named(string name) => Files.Keys.Where(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();
    public Stream Open(GearsFile file) => new MemoryStream(Files[file]);
}

/// <summary>
/// Automation A4, step 2: the Data Source node. A CSV External Data Source's rows are read with
/// their model's Converters, stored in the model's Project Database copy, and sent on from the
/// output named for the model; a row with a value that won't read isn't stored, and carries a
/// field result needing review. A workbook's models each get an output; the checks know them.
/// </summary>
public sealed class DataSourceNodeTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gears_extract_{Guid.NewGuid():N}.db");
    private ServiceProvider _services = null!;
    private readonly MemoryFiles _files = new();
    private readonly KeptStates _kept = new();

    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(DataSourceNode).Assembly, typeof(KeepStates).Assembly);

    private static readonly GearsDefinitions Definitions = new()
    {
        DataSources =
        [
            new DataSourceOptions("Customer List", null, DataSourceKind.Csv, new CsvSettings { Separator = ";" }, "customers.csv", new RecordModel
            {
                Name = "CustomerRow", ProjectModel = nameof(TestCustomer),
                Properties =
                [
                    new PropertyModel { Name = "Name", Type = PropertyType.String, Column = 0, Required = true },
                    new PropertyModel { Name = "AccountNumber", Type = PropertyType.String, Column = 1 },
                    new PropertyModel { Name = "Balance", Type = PropertyType.Decimal, Column = 2, Nullable = true },
                    new PropertyModel { Name = "Since", Type = PropertyType.Date, Column = 3, Nullable = true }
                ]
            }),
            new DataSourceOptions("Branch Book", null, DataSourceKind.Xlsx, null, "branches.xlsx", null, Xlsx: new XlsxSettings(), Models:
            [
                new RecordModel { Name = "Branch", Sheet = "Branches", Properties = [new PropertyModel { Name = "City", Type = PropertyType.String, Column = 0 }, new PropertyModel { Name = "Staff", Type = PropertyType.Int, Column = 1 }] },
                new RecordModel { Name = "Note", Sheet = "Notes", Properties = [new PropertyModel { Name = "Text", Type = PropertyType.String, Column = 0 }] }
            ])
        ],
        Converters = new ConvertersFile
        {
            Converters = [new ConverterDefinition { Name = "German money", Output = PropertyType.Decimal, Culture = "de-DE" }],
            Uses = [new ConverterUse("CustomerRow", "Balance", [new PropertyConversion { Converter = "German money", Source = "Customer List" }])]
        }
    };

    public ValueTask InitializeAsync()
    {
        var settings = new DatabaseSettings { Provider = DataSourceProvider.SqlLite, ConnectionString = $"Data Source={_file}" };
        var services = new ServiceCollection().AddLogging();
        services.UseSqlLiteDataSource(typeof(ITestShop), settings);
        services.AddSingleton(Definitions).AddSingleton<IGearsFiles>(_files).AddSingleton(_kept);
        services.AddSingleton(sp => new GearsModels(sp, [typeof(ITestShop)], []));
        _services = services.BuildServiceProvider();
        var config = ITernaryData.GetDynamicConfiguraton(typeof(ITestShop), DataSourceProvider.SqlLite);
        Assert.True(((IDataSourceBuilder)_services.GetRequiredService(config.BuilderType!)).UpdateTables().IsSuccess);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_file + suffix); } catch (IOException) { }
    }

    private static PipelineDefinition Pipeline(string source, string[] models) => new()
    {
        Name = $"extract-{Guid.NewGuid():N}"[..20],
        Nodes =
        [
            new NodeDefinition { Id = "read", Type = "DataSource", Settings = new JsonObject { ["source"] = source, ["models"] = new JsonArray([.. models.Select(m => (JsonNode)m)]) } },
            .. models.Select(m => new NodeDefinition { Id = $"keep-{m}", Type = "KeepStates", Settings = new JsonObject { ["model"] = m } })
        ],
        Connections = [.. models.Select(m => new NodeConnection { From = "read", Output = m, To = $"keep-{m}" })]
    };

    private async Task<(WorkRun Run, IReadOnlyList<NodeCount> Counts)> RunAsync(PipelineDefinition pipeline, JsonObject? start = null)
    {
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], _services);
        var run = await runtime.StartAsync(pipeline.Name, [new WorkSeed(WorkState.Of(start ?? []), null)]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 100 });
        while (await worker.RunOnceAsync() > 0) { }
        return ((await runtime.Store.GetRunAsync(run.Id))!, await runtime.Store.GetNodeCountsAsync(run.Id));
    }

    [Fact]
    public async Task A_csv_files_rows_are_converted_stored_and_sent_on_by_their_model()
    {
        _files.Add("customers.csv", Encoding.UTF8.GetBytes("Name;Account;Balance;Since\nAda;A-1;1.234,50;2026-01-31\nBob;B-2;lots;\nCy;C-3;;\n"), "Customer List");
        var pipeline = Pipeline("Customer List", ["CustomerRow"]);
        Assert.Empty(PipelineChecks.Check(pipeline, Types));

        var (run, _) = await RunAsync(pipeline);
        Assert.Equal(RunStatus.Completed, run.Status);
        var states = _kept.States.OrderBy(s => (string?)s.Values["Name"]).ToList();
        Assert.Equal(["Ada", "Bob", "Cy"], states.Select(s => (string?)s.Values["Name"]));

        // Ada and Cy were stored in TestCustomer, and their items point there.
        var models = _services.GetRequiredService<GearsModels>();
        var customer = models.Get(nameof(TestCustomer));
        var ada = (TestCustomer)Assert.Single(models.FindBy(customer, "Name", "Ada"));
        Assert.Equal((1234.5m, new DateOnly(2026, 1, 31)), (ada.Balance, ada.Since));
        Assert.Equal(new SourceRef(nameof(TestCustomer), ada.Id.ToString()), states[0].Source);
        Assert.Equal(1234.5m, (decimal?)states[0].Values["Balance"]);
        Assert.Single(models.FindBy(customer, "Name", "Cy"));

        // Bob's balance didn't read: kept as it was, needing review, and not stored.
        Assert.Equal("lots", (string?)states[1].Values["Balance"]);
        Assert.StartsWith("NeedsReview: German money couldn't read it", (string?)states[1].Fields!["Balance"]);
        Assert.Null(states[1].Source);
        Assert.Empty(models.FindBy(customer, "Name", "Bob"));

        // A run can name another file; one that isn't there fails the run's first item.
        _files.Add("march.csv", Encoding.UTF8.GetBytes("Name;Account;Balance;Since\nDee;D-4;5;\n"));
        _kept.States.Clear();
        await RunAsync(pipeline, new JsonObject { ["file"] = "march.csv" });
        Assert.Equal(["Dee"], _kept.States.Select(s => (string?)s.Values["Name"]));
        var (_, counts) = await RunAsync(pipeline, new JsonObject { ["file"] = "april.csv" });
        Assert.Equal(1, counts.Where(c => c.NodeId == "read" && c.Status == WorkStatus.Failed).Sum(c => c.Count));
    }

    [Fact]
    public async Task A_workbooks_models_each_leave_by_their_own_output()
    {
        using (var workbook = new XLWorkbook())
        {
            var branches = workbook.AddWorksheet("Branches");
            branches.Cell(1, 1).Value = "City"; branches.Cell(1, 2).Value = "Staff";
            branches.Cell(2, 1).Value = "Austin"; branches.Cell(2, 2).Value = 12;
            branches.Cell(3, 1).Value = "Boise"; branches.Cell(3, 2).Value = 4;
            var notes = workbook.AddWorksheet("Notes");
            notes.Cell(1, 1).Value = "Text";
            notes.Cell(2, 1).Value = "Opened in 2026";
            using var content = new MemoryStream();
            workbook.SaveAs(content);
            _files.Add("branches.xlsx", content.ToArray(), "Branch Book");
        }
        var pipeline = Pipeline("Branch Book", ["Branch", "Note"]);
        Assert.Empty(PipelineChecks.Check(pipeline, Types));
        pipeline.Connections.Add(new NodeConnection { From = "read", Output = "Nope", To = "keep-Note" });
        Assert.Contains(PipelineChecks.Check(pipeline, Types), i => i.Code == "output" && i.Message.Contains("Nope"));
        pipeline.Connections.RemoveAt(pipeline.Connections.Count - 1);

        await RunAsync(pipeline);
        Assert.Equal([("Branch", "Austin", 12), ("Branch", "Boise", 4)], _kept.States.Where(s => s.Model == "Branch")
            .Select(s => (s.Model, (string?)s.Values["City"], (int)s.Values["Staff"]!)).OrderBy(s => s.Item2));
        Assert.Equal(["Opened in 2026"], _kept.States.Where(s => s.Model == "Note").Select(s => (string?)s.Values["Text"]));
        Assert.All(_kept.States, s => Assert.Null(s.Source)); // no Project Database copy: nothing stored
    }
}
