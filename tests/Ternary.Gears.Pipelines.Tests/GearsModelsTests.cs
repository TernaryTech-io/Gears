using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.SqlLite;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Tests;

// A project's models as its Models library declares them: a category and its records, and a shape (a plain class).

public interface ITestShop : IRecord;

public class TestShopSqlLiteDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : SqlLiteDataSource<TestShopSqlLiteDb, ITestShop>(settings, options, logger);

public class TestShopSqlLiteProvider(ILogger<TestShopSqlLiteProvider> logger, SqlLiteDataSourceFactory factory)
    : SqlLiteProvider<TestShopSqlLiteDb, ITestShop>(logger, factory);

public class TestCustomer : RecordBase, ITestShop
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public string? AccountNumber { get; set; }

    public decimal? Balance { get; set; }

    public DateOnly? Since { get; set; }
}

// A dataset, as Gears generates one (its data value and display value), and a record picking one of its values.
public class TestTicketStatus : RecordBase, ITestShop
{
    [Required, MaxLength(255)]
    public string Value { get; set; } = string.Empty;

    [MaxLength(255)]
    public string? DisplayValue { get; set; }
}

public class TestTicket : RecordBase, ITestShop
{
    [Required, MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    public Key? StatusId { get; set; }

    [DbHasOne(InverseRelation = DbRelationType.SingleSided)]
    public TestTicketStatus? Status { get; set; }
}

public class TestStatement
{
    [Required, MaxLength(20)]
    public string PlanNumber { get; set; } = string.Empty;

    public List<string> Keywords { get; set; } = [];
}

public sealed class SourceSettings
{
    [Picks(SettingPicks.DataSource)]
    public string? Source { get; set; }

    [Picks(SettingPicks.ModelOrShape)]
    public string? Target { get; set; }

    [Picks(SettingPicks.Property, Of = nameof(Target))]
    public string? Key { get; set; }

    [Picks(SettingPicks.Expression)]
    public string? When { get; set; }
}

[NodeType("Uses pickers")]
public sealed class UsesPickers : Node<SourceSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>
/// Automation A4, step 1: what the built-in node types reach in a Worker. The project's models by
/// name, through their category's data source (insert, fetch, find by a property, update), and its
/// shapes, which have a class and no storage; the definitions copied beside the build; and settings
/// that pick a model, a property, a data source or an expression.
/// </summary>
public sealed class GearsModelsTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gears_models_{Guid.NewGuid():N}.db");
    private ServiceProvider _services = null!;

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

    [Fact]
    public void Models_are_reached_by_name_and_shapes_are_never_stored()
    {
        var models = new GearsModels(_services, [typeof(ITestShop)], [typeof(TestStatement)]);
        var customer = models.Get("testcustomer");
        Assert.Equal((typeof(TestCustomer), typeof(ITestShop), false), (customer.Type, customer.Category, customer.IsShape));
        Assert.Equal((true, 100), (customer.Property("name")!.Required, customer.Property("Name")!.MaxLength!.Value));
        Assert.Null(customer.Property("TimeStamp"));

        // Inserted from JSON values, in one save, with their keys.
        var records = new[]
        {
            (IRecord)models.New(customer, new JsonObject { ["name"] = "Ada", ["accountNumber"] = "A-1", ["balance"] = 12.5m, ["since"] = "2026-01-31" }),
            (IRecord)models.New(customer, new JsonObject { ["name"] = "Bob", ["accountNumber"] = "B-2" })
        };
        var saved = models.Insert(customer, records);
        Assert.All(saved, r => Assert.False(r.Id is null || r.Id.IsNull));

        var ada = Assert.Single(models.FindBy(customer, "AccountNumber", "A-1"));
        var values = GearsModels.ToJson(customer, ada);
        Assert.Equal(("Ada", 12.5m, "2026-01-31"), ((string?)values["Name"], (decimal?)values["Balance"], (string?)values["Since"]));
        Assert.Equal(ada.Id.ToString(), (string?)values["Id"]);
        Assert.Equal("Ada", ((TestCustomer)models.Fetch(customer, ada.Id)!).Name);

        GearsModels.Set(customer, ada, new JsonObject { ["balance"] = 20, ["id"] = "ignored" });
        models.Update(customer, [ada]);
        Assert.Equal(20m, ((TestCustomer)Assert.Single(models.FindBy(customer, "Name", "Ada"))).Balance);
        Assert.Empty(models.FindBy(customer, "AccountNumber", "nobody"));
        var wrong = Assert.Throws<System.Text.Json.JsonException>(() => models.New(customer, new JsonObject { ["balance"] = "lots" }));
        Assert.Contains("TestCustomer.Balance", wrong.Message);

        var statement = models.Get("TestStatement");
        Assert.True(statement.IsShape);
        var shaped = models.New(statement, new JsonObject { ["planNumber"] = "P-9", ["keywords"] = new JsonArray("a", "b") });
        Assert.Equal(["a", "b"], ((TestStatement)shaped).Keywords);
        Assert.Contains("isn't stored", Assert.Throws<InvalidOperationException>(() => models.Insert(statement, [])).Message);
        Assert.Null(models.Find("Nowhere"));
    }

    /// <summary>
    /// Related-Records-Plan step 6: record('Model', key) in a step's {{ }} fields reads the run's
    /// models by key, as JSON values; kept for the step; null for a key that isn't there or can't be
    /// one, a shape, a model there isn't, or another data source's. A step's reader reaches every
    /// expression its code works out, after awaits too, and goes with the step.
    /// </summary>
    [Fact]
    public async Task Record_reads_the_runs_models_by_key_in_a_steps_expressions()
    {
        var models = new GearsModels(_services, [typeof(ITestShop)], [typeof(TestStatement)]);
        var customer = models.Get("TestCustomer");
        var ada = models.Insert(customer, [(IRecord)models.New(customer, new JsonObject { ["name"] = "Ada", ["balance"] = 12.5m })])[0];
        var names = Ternary.Gears.Expressions.Expressions.NamesOf(new JsonObject { ["customerId"] = ada.Id.ToString() });
        var reader = GearsRecords.Reader(models);

        object? Run(string text) => Ternary.Gears.Expressions.Expressions.Evaluate(text, names, reader);
        Assert.Equal("Ada", Run("{{ record('TestCustomer', customerId).Name }}"));
        Assert.Equal(12.5, Run("{{ record('TestCustomer', customerId).Balance }}"));
        Assert.Equal("Hello Ada", Run("Hello {{ record('TestCustomer', customerId).Name }}"));
        Assert.Null(Run("{{ record('TestCustomer', '0123456789abcdef01234567') }}"));
        Assert.Null(Run("{{ record('TestCustomer', 'not a key') }}"));
        Assert.Null(Run("{{ record('TestStatement', customerId) }}"));
        Assert.Null(Run("{{ record('Nowhere', customerId) }}"));
        Assert.Null(Run("{{ record('TestCustomer', customerId, 'CRM') }}"));

        // A step's reader: every expression its code works out, after an await too; then gone.
        using (Ternary.Gears.Expressions.Expressions.UseRecords(GearsRecords.ReaderFor(new ServiceCollection().AddSingleton(models).BuildServiceProvider())))
        {
            await Task.Yield();
            Assert.Equal("Ada", Ternary.Gears.Pipelines.Standard.ValuePaths.Evaluate("{{ record('TestCustomer', customerId).Name }}", names)!.GetValue<string>());
        }
        Assert.Null(Ternary.Gears.Expressions.Expressions.Evaluate("{{ record('TestCustomer', customerId) }}", names));
        // Without the run's models (a check), there's no reader.
        Assert.Null(GearsRecords.ReaderFor(new ServiceCollection().BuildServiceProvider()));
    }

    [Fact]
    public void Definitions_beside_the_build_are_read_and_converters_ordered_for_a_source()
    {
        var folder = Directory.CreateTempSubdirectory("gears_definitions_").FullName;
        try
        {
            Assert.Empty(GearsDefinitions.Load(folder).Shapes); // none copied: none there
            File.WriteAllText(Path.Combine(folder, "shapes.json"), """[{ "name": "Statement", "properties": [{ "name": "PlanNumber", "type": "String", "required": true, "maxLength": 20 }] }]""");
            File.WriteAllText(Path.Combine(folder, "datasources.json"), """
                [{ "name": "Customer List", "kind": "Csv", "csv": { "separator": ";" }, "model": { "name": "CustomerRow", "properties": [{ "name": "Name", "type": "String", "column": 0 }] } }]
                """);
            File.WriteAllText(Path.Combine(folder, "converters.json"), """
                {
                  "converters": [{ "name": "German money", "output": "Decimal", "culture": "de-DE" }, { "name": "Plain money", "output": "Decimal" }],
                  "uses": [{ "model": "TestCustomer", "property": "Balance", "converters": [{ "converter": "Plain money" }, { "converter": "German money", "source": "Customer List" }, { "converter": "Gone" }] }]
                }
                """);
            var definitions = GearsDefinitions.Load(folder);
            Assert.Equal(("PlanNumber", true), (definitions.Shape("statement")!.Properties[0].Name, definitions.Shape("Statement")!.Properties[0].Required));
            var source = definitions.DataSource("customer list")!;
            Assert.Equal((DataSourceKind.Csv, ";", "CustomerRow"), (source.Kind, source.Csv!.Separator, definitions.ModelOf(source)!.Name));
            Assert.Equal(["German money", "Plain money"], definitions.ConvertersFor("TestCustomer", "Balance", "Customer List").Select(c => c.Name));
            Assert.Equal(["Plain money"], definitions.ConvertersFor("TestCustomer", "Balance", null).Select(c => c.Name));
            var german = new ConverterRunner(definitions.ConvertersFor("TestCustomer", "Balance", "Customer List")[0]);
            Assert.Equal(1234.5m, german.Run("1.234,50").Value);

            File.WriteAllText(Path.Combine(folder, "shapes.json"), "{ not json");
            Assert.Contains("shapes.json isn't valid", Assert.Throws<InvalidOperationException>(() => GearsDefinitions.Load(folder)).Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Settings_say_what_they_pick()
    {
        var fields = NodeTypeRegistry.FromAssemblies(typeof(UsesPickers).Assembly).Find("UsesPickers")!.Settings;
        Assert.Equal([("source", "dataSource", null), ("target", "modelOrShape", null), ("key", "property", "target"), ("when", "expression", null)],
            fields.Select(f => (f.Name, f.Picks, f.Of)));
    }
}
