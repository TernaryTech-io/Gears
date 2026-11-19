using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.SqlLite;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>A Project Database copy of <see cref="TestCustomer"/> (Add to the Project Database).</summary>
public class TestCustomerRecord : RecordBase, ITestShop
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public string? AccountNumber { get; set; }

    public decimal? Balance { get; set; }
}

/// <summary>
/// Automation A4, step 2b: the External Database node. A database's table (here the test shop's
/// customers stand in for another application's) is read a page at a time, filtered as the Query
/// Builder filters; its records go out of the output named for the model, pointing to the
/// database's records, or stored in the model's Project Database copy and pointing there.
/// </summary>
public sealed class ExternalDatabaseNodeTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gears_database_{Guid.NewGuid():N}.db");
    private ServiceProvider _services = null!;
    private readonly KeptStates _kept = new();

    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ExternalDatabaseNode).Assembly, typeof(KeepStates).Assembly);

    private static GearsDefinitions Definitions(string? copy) => new()
    {
        DataSources =
        [
            new DataSourceOptions("Shop Database", null, DataSourceKind.Database, null, null, null, Models:
            [
                new RecordModel { Name = nameof(TestCustomer), ProjectModel = copy, Properties = [new PropertyModel { Name = "Name" }, new PropertyModel { Name = "Balance", Type = PropertyType.Decimal }] }
            ], Database: new DatabaseConnection { Provider = DataSourceProvider.SqlLite, Secret = "Shop.ConnectionString", ReadOnly = true })
        ]
    };

    public ValueTask InitializeAsync()
    {
        var settings = new DatabaseSettings { Provider = DataSourceProvider.SqlLite, ConnectionString = $"Data Source={_file}" };
        var services = new ServiceCollection().AddLogging();
        services.UseSqlLiteDataSource(typeof(ITestShop), settings);
        services.AddSingleton(_kept).AddSingleton(sp => new GearsModels(sp, [typeof(ITestShop)], []));
        _services = services.BuildServiceProvider();
        var config = ITernaryData.GetDynamicConfiguraton(typeof(ITestShop), DataSourceProvider.SqlLite);
        Assert.True(((IDataSourceBuilder)_services.GetRequiredService(config.BuilderType!)).UpdateTables().IsSuccess);

        // The "other application's" rows: 2,500 customers, so the reads take several pages.
        var models = _services.GetRequiredService<GearsModels>();
        var customer = models.Get(nameof(TestCustomer));
        models.Insert(customer, [.. Enumerable.Range(1, 2500).Select(i => (IRecord)models.New(customer,
            new JsonObject { ["name"] = $"Customer {i:0000}", ["accountNumber"] = $"A-{i}", ["balance"] = i % 100 })) ]);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_file + suffix); } catch (IOException) { }
    }

    private async Task<IReadOnlyList<NodeCount>> RunAsync(GearsDefinitions definitions, JsonObject settings)
    {
        var pipeline = new PipelineDefinition
        {
            Name = $"db-{Guid.NewGuid():N}"[..16],
            Nodes =
            [
                new NodeDefinition { Id = "read", Type = "ExternalDatabase", Settings = settings },
                new NodeDefinition { Id = "keep", Type = "KeepStates", Settings = new JsonObject { ["model"] = nameof(TestCustomer) } }
            ],
            Connections = [new NodeConnection { From = "read", Output = nameof(TestCustomer), To = "keep" }]
        };
        Assert.Empty(PipelineChecks.Check(pipeline, Types));
        var scope = new ServiceCollection().AddSingleton(definitions).AddSingleton(_kept)
            .AddSingleton(_services.GetRequiredService<GearsModels>()).BuildServiceProvider();
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], scope);
        var run = await runtime.StartAsync(pipeline.Name, [new WorkSeed(WorkState.Of([]), null)]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 500 });
        while (await worker.RunOnceAsync() > 0) { }
        return await runtime.Store.GetNodeCountsAsync(run.Id);
    }

    private static JsonObject Filtered(string field, string op, string value) => new()
    {
        ["source"] = "Shop Database",
        ["models"] = new JsonArray(nameof(TestCustomer)),
        ["filters"] = new JsonObject
        {
            [nameof(TestCustomer)] = new JsonObject
            {
                ["kind"] = "group", ["logic"] = "And",
                ["children"] = new JsonArray(new JsonObject { ["kind"] = "condition", ["field"] = field, ["operator"] = op, ["value"] = value })
            }
        }
    };

    [Fact]
    public async Task A_tables_records_are_read_in_pages_filtered_and_point_to_the_database()
    {
        var counts = await RunAsync(Definitions(null), Filtered("Balance", "GreaterThanOrEqual", "90"));
        Assert.Equal(1, counts.Where(c => c.NodeId == "read" && c.Status == WorkStatus.Done).Sum(c => c.Count));
        var states = _kept.States.ToList();
        Assert.Equal(250, states.Count); // balances 90 to 99, 25 of each
        Assert.All(states, s => Assert.True((decimal)s.Values["Balance"]! >= 90));
        Assert.All(states, s => Assert.Equal(nameof(TestCustomer), s.Source!.Type));
        Assert.Equal(250, states.Select(s => s.Source!.Id).Distinct().Count());

        // Unfiltered: every record, across three pages.
        _kept.States.Clear();
        await RunAsync(Definitions(null), new JsonObject { ["source"] = "Shop Database", ["models"] = new JsonArray(nameof(TestCustomer)) });
        Assert.Equal(2500, _kept.States.Count);
    }

    [Fact]
    public async Task With_a_project_copy_the_records_are_stored_there_first()
    {
        await RunAsync(Definitions(nameof(TestCustomerRecord)), Filtered("Name", "StartsWith", "Customer 000"));
        var states = _kept.States.ToList();
        Assert.Equal(9, states.Count); // Customer 0001 to 0009
        var models = _services.GetRequiredService<GearsModels>();
        var copy = models.Get(nameof(TestCustomerRecord));
        Assert.All(states, s => Assert.Equal(nameof(TestCustomerRecord), s.Source!.Type));
        var stored = (TestCustomerRecord)Assert.Single(models.FindBy(copy, "Name", "Customer 0007"));
        Assert.Equal(("A-7", 7m), (stored.AccountNumber, stored.Balance));
        Assert.Equal(stored.Id.ToString(), states.Single(s => (string?)s.Values["Name"] == "Customer 0007").Source!.Id);
    }

    [Fact]
    public async Task A_filter_that_doesnt_fit_fails_the_run_at_the_node()
    {
        var counts = await RunAsync(Definitions(null), Filtered("Nowhere", "Equals", "x"));
        Assert.Equal(1, counts.Where(c => c.NodeId == "read" && c.Status == WorkStatus.Failed).Sum(c => c.Count));
        Assert.Empty(_kept.States);
    }
}
