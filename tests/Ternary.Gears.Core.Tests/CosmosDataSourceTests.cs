using Microsoft.Azure.Cosmos;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// An Azure Cosmos DB Database Data Source, on a database of the test's own, deleted after: its
/// containers read into models by sampling, queried through them and by hand, and its connection
/// test. Needs <c>TERNARY_COSMOS</c>, an account's connection string (the emulator's will do:
/// <c>AccountEndpoint=http://localhost:8081/;AccountKey=…</c>), and is skipped without it.
/// </summary>
[Trait("Category", "Integration")]
public sealed class CosmosDataSourceTests : IAsyncLifetime
{
    private static readonly string? Account = Environment.GetEnvironmentVariable("TERNARY_COSMOS");
    private readonly string _database = $"gears_{Guid.NewGuid():N}"[..20];
    private readonly QueryRunner _runner = new();
    private CosmosClient? _client;

    /// <summary>The connection string as Gears keeps it: the account's, with the database.</summary>
    private string Connection => $"{Account!.TrimEnd(';')};Database={_database}";

    public async ValueTask InitializeAsync()
    {
        if (Account is null)
            return;
        _client = new CosmosClient(Account, new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway });
        var database = (await _client.CreateDatabaseAsync(_database)).Database;
        var orders = (await database.CreateContainerAsync("orders", "/id")).Container;
        var customers = (await database.CreateContainerAsync(new ContainerProperties("customers", "/id")
        {
            UniqueKeyPolicy = new UniqueKeyPolicy { UniqueKeys = { new UniqueKey { Paths = { "/email" } } } }
        })).Container;
        var events = (await database.CreateContainerAsync("events", "/customerId")).Container;
        foreach (var customer in new[]
        {
            new { id = "c1", name = "Ada Lovelace", email = "ada@example.com" },
            new { id = "c2", name = "Grace Hopper", email = "grace@example.com" }
        })
            await customers.CreateItemAsync(customer, new PartitionKey(customer.id));
        foreach (var order in new object[]
        {
            new { id = "o1", number = 1, total = 99.5, placed = "2026-11-26T10:00:00.0000000Z", customerId = "c1", shipTo = new { city = "London", zip = "N1" },
                lines = new[] { new { sku = "TEA", qty = 2 } }, tags = new[] { "gift" } },
            new { id = "o2", number = 2, total = 5.25, placed = "2026-11-27T09:30:00.0000000Z", customerId = "c1", shipTo = new { city = "Leeds", zip = "LS1" },
                lines = new[] { new { sku = "MUG", qty = 1 } }, tags = new[] { "rush", "gift" } },
            new { id = "o3", number = 3, total = 12.0, placed = "2026-12-01T12:00:00.0000000Z", customerId = "c2", shipTo = new { city = "York", zip = "YO1" },
                lines = new[] { new { sku = "TEA", qty = 4 } }, tags = Array.Empty<string>() }
        })
            await orders.CreateItemAsync(order);
        await events.CreateItemAsync(new { id = "e1", customerId = "c1", kind = "signup" }, new PartitionKey("c1"));
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is null)
            return;
        try
        {
            await _client.GetDatabase(_database).DeleteAsync();
        }
        catch (CosmosException)
        {
        }
        _client.Dispose();
    }

    private static void SkipWithoutAccount() => Assert.SkipWhen(Account is null, "Set TERNARY_COSMOS to an Azure Cosmos DB account's (or the emulator's) connection string.");

    [Fact]
    public async Task The_connection_test_reaches_the_database_its_string_names()
    {
        SkipWithoutAccount();
        var test = await _runner.TestConnectionAsync(DataSourceProvider.Cosmos, Connection);
        Assert.Equal(_database, test.Database);

        var missing = await Assert.ThrowsAsync<GearsException>(() => _runner.TestConnectionAsync(DataSourceProvider.Cosmos, $"{Account!.TrimEnd(';')};Database=nowhere"));
        Assert.StartsWith("Azure Cosmos DB: ", missing.Message);
        Assert.Contains("doesn't name a database",
            (await Assert.ThrowsAsync<GearsException>(() => _runner.TestConnectionAsync(DataSourceProvider.Cosmos, Account!))).Message);
    }

    [Fact]
    public async Task The_app_gives_the_whole_string_to_the_client_which_ignores_the_database()
    {
        SkipWithoutAccount();
        using var client = new CosmosClient(Connection, new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway });
        var read = await client.GetDatabase(_database).ReadAsync();
        Assert.Equal(_database, read.Resource.Id);
    }

    [Fact]
    public void Containers_become_models_keyed_by_their_id_with_their_documents_parts()
    {
        SkipWithoutAccount();
        var tables = DatabaseSchemaReader.Tables(DataSourceProvider.Cosmos, Connection);
        Assert.Equal(["customers", "events", "orders"], tables.Select(t => t.Name));
        Assert.All(tables, t => Assert.True(t.Keyed));

        var result = DatabaseSchemaReader.Models(DataSourceProvider.Cosmos, Connection, [new(null, "orders"), new(null, "customers"), new(null, "events")]);
        var order = result.Models.Single(m => m.Name == "Order");
        Assert.Equal("orders", order.StoredName);
        var key = order.Properties[0];
        Assert.Equal(("OrderId", "id", PropertyType.String, 0, KeyGenerated.None), (key.Name, key.StoredName, key.Type, key.Key, key.Generated));
        PropertyModel Property(string stored) => order.Properties.Single(p => p.StoredName == stored);
        Assert.Equal(PropertyType.Int, Property("number").Type);
        Assert.Equal(PropertyType.Double, Property("total").Type);
        Assert.Equal(PropertyType.DateTime, Property("placed").Type);
        Assert.Equal(PropertyType.String, Property("customerId").Type);
        Assert.True(Property("tags").Array);
        // Cosmos DB's own fields aren't the model's.
        Assert.DoesNotContain(order.Properties, p => p.StoredName!.StartsWith('_'));
        Assert.Equal([(RelationKind.EmbedsOne, "shipTo"), (RelationKind.EmbedsMany, "lines")], order.Relations.Select(r => (r.Kind, r.StoredName!)));
        Assert.Contains(result.Models, m => m.Embedded && m.Properties.Any(p => p.StoredName == "sku"));

        var email = result.Models.Single(m => m.Name == "Customer").Properties.Single(p => p.StoredName == "email");
        Assert.Equal((true, true), (email.Indexed, email.Unique));
        Assert.Contains(result.Warnings, w => w.Contains("events is partitioned on /customerId, not /id"));

        // Nothing has changed since.
        var check = DatabaseSchemaReader.Check(DataSourceProvider.Cosmos, Connection, result.Models);
        Assert.Empty(check.Changes);
    }

    private DataSourceOptions Shop()
    {
        var read = DatabaseSchemaReader.Models(DataSourceProvider.Cosmos, Connection, [new(null, "orders"), new(null, "customers")]);
        foreach (var model in read.Models)
            model.Source = "Shop";
        // A reference the app keeps, for the Query Builder to join along.
        read.Models.Single(m => m.Name == "Order").Relations.Add(new RelationModel
        {
            Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer", ForeignKey = read.Models.Single(m => m.Name == "Order").Properties.Single(p => p.StoredName == "customerId").Name,
            InverseRelation = InverseKind.SingleSided
        });
        return new DataSourceOptions("Shop", null, DataSourceKind.Database, null, null, null, Models: read.Models,
            Database: new DatabaseConnection { Provider = DataSourceProvider.Cosmos, ReadOnly = true, Secret = "Shop.ConnectionString" });
    }

    [Fact]
    public async Task A_container_is_queried_through_its_model_and_its_text_runs_by_hand()
    {
        SkipWithoutAccount();
        var source = Shop();
        var query = DatabaseReads.Translate(source, new QueryModel
        {
            Source = "Order", Columns = ["Number", "Total", "Placed"],
            Filter = new FilterGroup { Children = [new FilterCondition { Field = "Total", Operator = FilterOperator.GreaterThan, Value = "10" }] },
            Sort = [new QuerySort("Number", Descending: true)]
        });
        Assert.Contains("FROM orders c", query.Text);

        var result = await _runner.RunAsync(DataSourceProvider.Cosmos, Connection, query, container: "orders");
        Assert.Equal(2, result.Total);
        Assert.Equal([3L, 1L], result.Rows.Select(r => r[0]));
        Assert.Equal(99.5, result.Rows[1][1]);
        Assert.Equal("2026-11-26T10:00:00.0000000Z", result.Rows[1][2]);

        // The text shown runs as written, on the container it names.
        var raw = await _runner.RunRawAsync(DataSourceProvider.Cosmos, Connection, query.Text, allowWrites: false);
        Assert.Equal(2, raw.Rows.Count);
        var count = await _runner.RunRawAsync(DataSourceProvider.Cosmos, Connection, "SELECT VALUE COUNT(1) FROM customers c", allowWrites: false);
        Assert.Equal(2L, count.Rows[0][0]);
        Assert.Contains("name the container in FROM",
            (await Assert.ThrowsAsync<GearsException>(() => _runner.RunRawAsync(DataSourceProvider.Cosmos, Connection, "SELECT * FROM c", allowWrites: false))).Message);
    }

    [Fact]
    public async Task A_container_is_summarized_and_joined_in_memory()
    {
        SkipWithoutAccount();
        var source = Shop();
        var customer = source.Models!.Single(m => m.Name == "Order").Properties.Single(p => p.StoredName == "customerId").Name;
        var summary = DatabaseReads.Translate(source, new QueryModel
        {
            Source = "Order", GroupBy = [new QueryGroup(customer)], Aggregates = [new QueryAggregate(AggregateFunction.Count, null, "Orders")]
        });
        var grouped = await _runner.RunAsync(DataSourceProvider.Cosmos, Connection, summary, container: "orders");
        Assert.Equal(2, grouped.Total);
        Assert.Equal([("c1", 2L), ("c2", 1L)], grouped.Rows.Select(r => ((string)r[0]!, Convert.ToInt64(r[1]))).OrderBy(r => r.Item1));

        var joined = DatabaseReads.Translate(source, new QueryModel
        {
            Source = "Order", Columns = ["Number", "Customer.Name"], Joins = [new QueryJoin { Name = "Customer", Relation = "Customer" }],
            Sort = [new QuerySort("Number")]
        });
        Assert.NotNull(joined.Joined);
        var rows = await _runner.RunAsync(DataSourceProvider.Cosmos, Connection, joined);
        Assert.Equal(["Ada Lovelace", "Ada Lovelace", "Grace Hopper"], rows.Rows.Select(r => r[1]));
    }

    [Fact]
    public void A_field_gone_from_a_lists_documents_is_marked_missing()
    {
        SkipWithoutAccount();
        var models = DatabaseSchemaReader.Models(DataSourceProvider.Cosmos, Connection, [new(null, "orders")]).Models.ToList();
        // Looked for through each order's lines before it's called missing.
        var lines = models.Single(m => m.Embedded && m.Properties.Any(p => p.StoredName == "sku"));
        lines.Properties.Add(new PropertyModel { Name = "Colour", StoredName = "colour", Type = PropertyType.String, Nullable = true });

        var check = DatabaseSchemaReader.Check(DataSourceProvider.Cosmos, Connection, models);
        Assert.Contains(check.Changes, c => c.Description.Contains("colour"));
        Assert.True(check.Models.Single(m => m.Name == lines.Name).Properties.Single(p => p.Name == "Colour").Missing);
        Assert.False(check.Models.Single(m => m.Name == lines.Name).Properties.Single(p => p.StoredName == "sku").Missing);
    }
}
