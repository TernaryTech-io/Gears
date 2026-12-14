using Microsoft.Azure.Cosmos;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// DuckDB, Snowflake and Azure Cosmos DB: Database Data Sources only, never the Gears database or
/// a Project Database; their dialects, Cosmos DB's connection strings, and their generated code.
/// </summary>
public class ExternalProvidersTests
{
    /// <summary>The emulator's well-known key: not a secret.</summary>
    private const string EmulatorKey = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==";

    public static TheoryData<DataSourceProvider> Providers => [DataSourceProvider.DuckDb, DataSourceProvider.Snowflake, DataSourceProvider.Cosmos];

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_new_provider_is_for_database_data_sources_only(DataSourceProvider provider)
    {
        Assert.Contains(provider, ExternalDataSources.DatabaseProviders);
        Assert.DoesNotContain(provider, ProjectService.ProjectProviders);
        Assert.DoesNotContain(provider, GearsDatabaseExtensions.SupportedProviders);

        var document = new ModelDocument
        {
            DataSources = [new DataSourceModel { Name = "Sales", Kind = DataSourceKind.Database, Database = new DatabaseConnection { Provider = provider, Secret = "Sales.ConnectionString" } }]
        };
        List<ModelIssue> issues = [];
        ExternalDataSources.Validate(document, [], issues);
        Assert.Empty(issues);
    }

    [Fact]
    public void Each_is_queried_in_its_own_dialect_and_cosmos_keeps_documents()
    {
        Assert.Equal(QueryDialect.DuckDb, QuerySchema.DialectOf(DataSourceProvider.DuckDb));
        Assert.Equal(QueryDialect.Snowflake, QuerySchema.DialectOf(DataSourceProvider.Snowflake));
        Assert.Equal(QueryDialect.Cosmos, QuerySchema.DialectOf(DataSourceProvider.Cosmos));
        Assert.True(ExternalDataSources.IsDocumentDatabase(DataSourceProvider.Cosmos));
        Assert.False(ExternalDataSources.IsDocumentDatabase(DataSourceProvider.Snowflake));
        Assert.Equal("id", ExternalDataSources.DocumentKey(DataSourceProvider.Cosmos));
        Assert.Equal("_id", ExternalDataSources.DocumentKey(DataSourceProvider.MongoDb));
        Assert.Equal(["DuckDB", "Snowflake", "Azure Cosmos DB"],
            new[] { DataSourceProvider.DuckDb, DataSourceProvider.Snowflake, DataSourceProvider.Cosmos }.Select(ExternalDataSources.ProviderName));
        Assert.EndsWith("LiteDB and Azure Cosmos DB", ExternalDataSources.ProviderNames);
    }

    [Fact]
    public void A_cosmos_connection_string_names_its_database_beside_the_accounts()
    {
        var connection = CosmosConnection.Parse($"AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey={EmulatorKey};Database=crm;");
        Assert.Equal("crm", connection.Database);
        Assert.Equal($"AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey={EmulatorKey}", connection.Account);

        // Anywhere in the string, any case, quoted.
        var first = CosmosConnection.Parse($"database = \"Sales Data\"; AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey={EmulatorKey}");
        Assert.Equal(("Sales Data", $"AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey={EmulatorKey}"), (first.Database, first.Account));

        Assert.Contains("doesn't name a database", Assert.Throws<GearsException>(() =>
            CosmosConnection.Parse($"AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey={EmulatorKey}")).Message);
        Assert.Contains("no AccountEndpoint", Assert.Throws<GearsException>(() => CosmosConnection.Parse("Database=crm")).Message);
    }

    [Fact]
    public void The_cosmos_client_takes_the_connection_string_with_its_database()
    {
        // What the app's data source is given: the whole string, Database too.
        using var client = new CosmosClient($"AccountEndpoint=https://localhost:8081/;AccountKey={EmulatorKey};Database=crm");
        Assert.Equal(new Uri("https://localhost:8081/"), client.Endpoint);
    }

    [Fact]
    public void Cosmos_paths_quote_names_sql_cant_write_bare()
    {
        Assert.Equal("c.city", CosmosConnection.Path("city"));
        Assert.Equal("c[\"ship to\"]", CosmosConnection.Path("ship to"));
    }

    private static DataSourceOptions Source(DataSourceProvider provider, RecordModel model)
        => new("Sales Data", null, DataSourceKind.Database, null, null, null, Models: [model],
            Database: new DatabaseConnection { Provider = provider, ReadOnly = false, Secret = "SalesData.ConnectionString" });

    [Fact]
    public void A_cosmos_container_becomes_records_keyed_by_their_id()
    {
        var order = new RecordModel
        {
            Name = "Order", StoredName = "orders", Source = "Sales Data",
            Properties =
            [
                new() { Name = "OrderId", StoredName = "id", Type = PropertyType.String, Key = 0, Generated = KeyGenerated.None, StoreType = "string" },
                new() { Name = "Total", StoredName = "total", Type = PropertyType.Double, Nullable = true, StoreType = "double" },
                new() { Name = "Tags", StoredName = "tags", Type = PropertyType.String, Array = true, StoreType = "array<string>" }
            ]
        };
        var source = Source(DataSourceProvider.Cosmos, order);
        var code = CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [source]), new CodeGenerationOptions { IncludeProject = false, IncludeScaffolds = false })
            .GetValueOrThrow();
        var record = code.Sources.Single(f => f.Path == "Order.g.cs").Content;
        Assert.Contains("[DbTable(\"orders\")]", record);
        Assert.Contains("[DbColumn(\"id\")]", record);
        Assert.Contains("[DbKey(Generated = KeyGeneration.None)]", record);
        // A document's store types are for people.
        Assert.DoesNotContain("TypeName", record);
        Assert.Contains("public class SalesDataDb : CosmosDataSource<SalesDataDb, ISalesData>", code.Sources.Single(f => f.Path == "SalesDataDb.g.cs").Content);

        var registration = DatabaseCode.Registration("Shop", [source]);
        Assert.Contains("using Ternary.Data.Cosmos;", registration);
        Assert.Contains("services.UseCosmosDataSource(typeof(ISalesData), salesData);", registration);
        Assert.Contains("services.UseCosmosDataSource(typeof(ISalesData), salesData);", DatabaseCode.WorkerRegistration("Shop", [source]));
        Assert.Equal([DataSourceProvider.Cosmos], DatabaseCode.ExtraProviders([source], DataSourceProvider.PgSql));
        Assert.Equal("Ternary.Data.Cosmos", DatabaseCode.Package(DataSourceProvider.Cosmos));
    }

    [Theory]
    [InlineData(DataSourceProvider.Snowflake, "SnowflakeDataSource", "Ternary.Data.Snowflake")]
    [InlineData(DataSourceProvider.DuckDb, "DuckDbDataSource", "Ternary.Data.DuckDb")]
    public void A_sql_table_becomes_records_on_its_own_provider(DataSourceProvider provider, string dataSource, string package)
    {
        var customer = new RecordModel
        {
            Name = "Customer", StoredName = "CUSTOMERS", Schema = "PUBLIC", Source = "Sales Data",
            Properties =
            [
                new() { Name = "CustomerId", StoredName = "CUSTOMER_ID", Type = PropertyType.Long, Key = 0, Generated = KeyGenerated.Database, StoreType = "NUMBER(38,0)" },
                new() { Name = "Name", StoredName = "NAME", Type = PropertyType.String, MaxLength = 100, StoreType = "VARCHAR(100)" }
            ]
        };
        var source = Source(provider, customer);
        var code = CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [source]), new CodeGenerationOptions { IncludeProject = false, IncludeScaffolds = false })
            .GetValueOrThrow();
        var record = code.Sources.Single(f => f.Path == "Customer.g.cs").Content;
        Assert.Contains("[DbTable(\"CUSTOMERS\", Schema = \"PUBLIC\")]", record);
        Assert.Contains("[DbColumn(\"CUSTOMER_ID\", TypeName = \"NUMBER(38,0)\")]", record);
        Assert.Contains($"public class SalesDataDb : {dataSource}<SalesDataDb, ISalesData>", code.Sources.Single(f => f.Path == "SalesDataDb.g.cs").Content);
        Assert.Contains($"services.Use{provider}DataSource(typeof(ISalesData), salesData);", DatabaseCode.Registration("Shop", [source]));
        Assert.Equal(package, DatabaseCode.Package(provider));
    }
}

/// <summary>
/// Snowflake without an account: its driver and design-time services load, and a server that
/// isn't there is a message, not a crash.
/// </summary>
public class SnowflakeUnreachableTests
{
    private const string Nowhere = "account=gears;host=127.0.0.1;port=9;scheme=http;user=GEARS;password=x;db=CRM;connection_timeout=5;retry_timeout=0;maxHttpRetries=0";

    [Fact]
    public async Task A_snowflake_account_that_isnt_there_is_a_message()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var test = await Assert.ThrowsAsync<GearsException>(() => new QueryRunner().TestConnectionAsync(DataSourceProvider.Snowflake, Nowhere));
        Assert.StartsWith("Snowflake: ", test.Message);
        var read = Assert.Throws<GearsException>(() => Ternary.Gears.Modeling.Import.DatabaseSchemaReader.Tables(DataSourceProvider.Snowflake, Nowhere));
        Assert.StartsWith("Snowflake: ", read.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), watch.Elapsed.ToString());
    }
}
