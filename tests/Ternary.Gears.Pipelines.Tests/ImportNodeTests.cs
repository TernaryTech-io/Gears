using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.SqlLite;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Automation A7, step 5: the Import node (brought forward from A4 step 5, without lineage). It
/// saves an item's values as a record, creating it or changing the one its key finds; the saved
/// record goes in a value, and the item points to it. An Execute step writes nothing.
/// </summary>
public sealed class ImportNodeTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gears_import_{Guid.NewGuid():N}.db");
    private ServiceProvider _services = null!;

    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ImportNode).Assembly, typeof(KeepStates).Assembly);

    public ValueTask InitializeAsync()
    {
        var settings = new DatabaseSettings { Provider = DataSourceProvider.SqlLite, ConnectionString = $"Data Source={_file}" };
        var services = new ServiceCollection().AddLogging();
        services.UseSqlLiteDataSource(typeof(ITestShop), settings);
        _services = services.BuildServiceProvider();
        var config = ITernaryData.GetDynamicConfiguraton(typeof(ITestShop), DataSourceProvider.SqlLite);
        var built = ((IDataSourceBuilder)_services.GetRequiredService(config.BuilderType!)).UpdateTables();
        Assert.True(built.IsSuccess, built.Message);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_file + suffix); } catch (IOException) { }
    }

    private GearsModels Models(bool dryRun = false) => new(_services, [typeof(ITestShop)], [typeof(TestStatement)]) { DryRun = dryRun };

    private sealed record Ran(IReadOnlyList<WorkItem> Items, List<(string Model, JsonObject Values, JsonObject? Fields, SourceRef? Source)> Kept)
    {
        public (string Model, JsonObject Values, JsonObject? Fields, SourceRef? Source) At(string output) => Assert.Single(Kept, k => k.Model == output);
        public string? Message => Assert.Single(Items, i => i.NodeId == "import").Message;
    }

    private static Task<Ran> RunAsync(GearsModels models, JsonObject settings, params JsonObject[] rows)
        => RunAsync(models, settings, new InMemoryWorkStore(), [.. rows.Select(r => new WorkSeed(WorkState.Of(r), null))]);

    // One item at a time: SQLite refuses a write while another holds the file.
    private static async Task<Ran> RunAsync(GearsModels models, JsonObject settings, IWorkStore store, WorkSeed[] seeds, int batch = 10)
    {
        string[] outputs = ["Success", "Failure"];
        var pipeline = new PipelineDefinition
        {
            Name = $"import-{Guid.NewGuid():N}"[..16],
            Nodes = [new NodeDefinition { Id = "import", Type = "Import", Settings = settings },
                .. outputs.Select(o => new NodeDefinition { Id = $"to-{o}", Type = "KeepStates", Settings = new JsonObject { ["model"] = o } })],
            Connections = [.. outputs.Select(o => new NodeConnection { From = "import", Output = o, To = $"to-{o}" })]
        };
        var kept = new KeptStates();
        var services = new ServiceCollection().AddSingleton(new GearsDefinitions()).AddSingleton(kept).AddSingleton(models).BuildServiceProvider();
        var runtime = new PipelineRuntime(store, Types, [pipeline], services);
        var run = await runtime.StartAsync(pipeline.Name, seeds);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = batch });
        while (await worker.RunOnceAsync() > 0) { }
        return new Ran(await runtime.Store.GetRunItemsAsync(run.Id), [.. kept.States]);
    }

    [Fact]
    public async Task A_dataset_key_given_by_its_value_is_saved_as_its_records_key()
    {
        // AI-Build-Quality-Plan step 1, for workflows: StatusId "Approved" (a workflow's Set values) is the status's record.
        var models = Models();
        var statuses = models.Get("TestTicketStatus");
        var saved = models.Insert(statuses, [(IRecord)models.New(statuses, new JsonObject { ["Value"] = "open", ["DisplayValue"] = "Open" }),
            (IRecord)models.New(statuses, new JsonObject { ["Value"] = "approved", ["DisplayValue"] = "Approved" })]);
        var approved = saved[1].Id;

        var ran = await RunAsync(models, new JsonObject { ["model"] = "TestTicket" },
            new JsonObject { ["Title"] = "Leak", ["StatusId"] = "Approved" }, new JsonObject { ["Title"] = "Draught", ["StatusId"] = "OPEN" });
        Assert.True(ran.Kept.All(k => k.Model == "Success"), string.Join(" ", ran.Items.Select(i => i.Message)));
        var tickets = models.Query(models.Get("TestTicket")).Cast<TestTicket>().ToDictionary(t => t.Title);
        Assert.Equal(approved, tickets["Leak"].StatusId);
        Assert.Equal(saved[0].Id, tickets["Draught"].StatusId);

        // A key stays a key; a value the dataset hasn't fails, saying which it has.
        var keyed = await RunAsync(models, new JsonObject { ["model"] = "TestTicket" }, new JsonObject { ["Title"] = "Tap", ["StatusId"] = approved.ToString() });
        Assert.Equal("Success", Assert.Single(keyed.Kept).Model);
        var wrong = await RunAsync(models, new JsonObject { ["model"] = "TestTicket" }, new JsonObject { ["Title"] = "Roof", ["StatusId"] = "Rejected" });
        Assert.Equal("Failure", Assert.Single(wrong.Kept).Model);
        Assert.Contains("\"Rejected\" isn't one of TestTicketStatus's values (open, approved)", wrong.Message);
    }

    [Fact]
    public async Task Import_creates_a_record_from_a_value_and_the_item_points_to_it()
    {
        var models = Models();
        var ran = await RunAsync(models, new JsonObject { ["model"] = "TestCustomer", ["from"] = "body" },
            new JsonObject { ["body"] = new JsonObject { ["name"] = "Ada", ["accountNumber"] = "A-1", ["balance"] = 12.5 } });

        var customer = models.Get("TestCustomer");
        var ada = (TestCustomer)Assert.Single(models.FindBy(customer, "AccountNumber", "A-1"));
        Assert.Equal(("Ada", 12.5m), (ada.Name, ada.Balance));
        var (_, values, _, source) = ran.At("Success");
        Assert.Equal((ada.Id.ToString(), "Ada"), ((string?)values["record"]!["Id"], (string?)values["record"]!["Name"]));
        Assert.Equal(new SourceRef("TestCustomer", ada.Id.ToString()), source);
        Assert.Equal($"Created TestCustomer {ada.Id}.", ran.Message);
    }

    [Fact]
    public async Task Update_and_upsert_find_the_record_by_its_key()
    {
        var models = Models();
        var customer = models.Get("TestCustomer");
        models.Insert(customer, [(IRecord)models.New(customer, new JsonObject { ["name"] = "Ada", ["accountNumber"] = "A-1", ["balance"] = 1 })]);

        await RunAsync(models, new JsonObject { ["model"] = "TestCustomer", ["mode"] = "update", ["key"] = "AccountNumber" },
            new JsonObject { ["accountNumber"] = "A-1", ["balance"] = 50 });
        Assert.Equal(("Ada", 50m), (((TestCustomer)Assert.Single(models.FindBy(customer, "Name", "Ada"))).Name, ((TestCustomer)models.FindBy(customer, "Name", "Ada")[0]).Balance));

        var missing = await RunAsync(models, new JsonObject { ["model"] = "TestCustomer", ["mode"] = "update", ["key"] = "AccountNumber" },
            new JsonObject { ["accountNumber"] = "B-2", ["name"] = "Bob" });
        Assert.Equal("No TestCustomer has AccountNumber B-2.", missing.Message);
        Assert.Empty(models.FindBy(customer, "Name", "Bob"));

        var upsert = new JsonObject { ["model"] = "TestCustomer", ["mode"] = "upsert", ["key"] = "AccountNumber" };
        var upserted = await RunAsync(models, upsert, new JsonObject { ["accountNumber"] = "B-2", ["name"] = "Bob" }, new JsonObject { ["accountNumber"] = "A-1", ["name"] = "Ada L." });
        // Both saved (a failure says why: SQLite refuses a write while another holds the file).
        Assert.True(upserted.Kept.All(k => k.Model == "Success"), string.Join(" ", upserted.Items.Where(i => i.NodeId == "import").Select(i => i.Message)));
        Assert.Single(models.FindBy(customer, "Name", "Bob"));
        Assert.Equal("Ada L.", ((TestCustomer)Assert.Single(models.FindBy(customer, "AccountNumber", "A-1"))).Name);
    }

    [Fact]
    public async Task Find_by_lineage_updates_what_a_source_record_was_saved_as_in_an_earlier_run()
    {
        var models = Models();
        var customer = models.Get("TestCustomer");
        var store = new InMemoryWorkStore();
        WorkSeed Row(string id, string name) => new(WorkState.Of(new JsonObject { ["name"] = name, ["accountNumber"] = $"R-{id}" }), new SourceRef("Row", id));
        var upsert = new JsonObject { ["model"] = "TestCustomer", ["mode"] = "upsert", ["match"] = "lineage" };

        // First run: nothing saved before, so both are created, and lineage says where each went.
        var first = await RunAsync(models, upsert, store, [Row("1", "Ada"), Row("2", "Bob")], batch: 1);
        Assert.True(first.Kept.All(k => k.Model == "Success"), string.Join(" ", first.Items.Select(i => i.Message)));
        var ada = (TestCustomer)Assert.Single(models.FindBy(customer, "Name", "Ada"));
        Assert.Contains(await store.GetLineageAsync("Row", "1"), l => l.Kind == LineageKind.Import && l.TargetType == "TestCustomer" && l.TargetId == ada.Id.ToString());

        // A rerun updates Ada's record (even with a new account number, which a key couldn't follow) and creates Cyd's.
        var second = await RunAsync(models, upsert, store, [Row("1", "Ada L."), Row("3", "Cyd")], batch: 1);
        Assert.True(second.Kept.All(k => k.Model == "Success"), string.Join(" ", second.Items.Select(i => i.Message)));
        Assert.Equal($"Updated TestCustomer {ada.Id}.", second.Items.Single(i => i.NodeId == "import" && i.SourceId == "1").Message);
        Assert.Equal("Ada L.", ((TestCustomer)models.Fetch(customer, ada.Id)!).Name);
        Assert.Equal(3, models.Query(customer).Count());

        // Update by lineage: a source record never saved, and an item with no source record, fail and say why.
        var update = new JsonObject { ["model"] = "TestCustomer", ["mode"] = "update", ["match"] = "lineage" };
        Assert.Equal("Row 9 hasn't been saved as a TestCustomer before.", (await RunAsync(models, update, store, [Row("9", "Dee")])).Message);
        Assert.Equal("The item has no source record, so lineage can't find the TestCustomer it was saved as.",
            (await RunAsync(models, update, new JsonObject { ["name"] = "Eve" })).Message);
        Assert.Equal(3, models.Query(customer).Count());
    }

    [Theory]
    [InlineData("""{ "model": "Nowhere" }""", """{}""", "There's no model Nowhere in this build.")]
    [InlineData("""{ "model": "TestStatement" }""", """{}""", "TestStatement is a shape")]
    [InlineData("""{ "model": "TestCustomer", "from": "body" }""", """{ "name": "Ada" }""", "The item has no values in body to save.")]
    [InlineData("""{ "model": "TestCustomer", "mode": "upsert" }""", """{ "name": "Ada" }""", "Upsert needs a key")]
    [InlineData("""{ "model": "TestCustomer", "mode": "upsert", "key": "AccountNumber" }""", """{ "name": "Ada" }""", "The item has no AccountNumber")]
    [InlineData("""{ "model": "TestCustomer" }""", """{ "name": "Ada", "balance": "lots" }""", "TestCustomer.Balance can't hold")]
    public async Task An_import_that_cant_be_saved_fails_and_says_why(string settings, string values, string reason)
    {
        var ran = await RunAsync(Models(), (JsonObject)JsonNode.Parse(settings)!, (JsonObject)JsonNode.Parse(values)!);
        Assert.Contains(reason, ran.Message);
        Assert.Single(ran.Kept, k => k.Model == "Failure");
    }

    [Fact]
    public async Task An_execute_step_writes_nothing()
    {
        var models = Models(dryRun: true);
        var ran = await RunAsync(models, new JsonObject { ["model"] = "TestCustomer" }, new JsonObject { ["name"] = "Ada", ["accountNumber"] = "A-9" });
        Assert.Equal("Not saved: an Execute step writes nothing. A run creates this TestCustomer.", ran.Message);
        Assert.NotNull((string?)ran.At("Success").Values["record"]!["Id"]);
        Assert.Equal((1, 0), models.Writes["TestCustomer"]);
        Assert.Empty(Models().FindBy(models.Get("TestCustomer"), "AccountNumber", "A-9"));
    }
}
