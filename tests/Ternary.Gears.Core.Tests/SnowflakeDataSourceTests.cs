using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// A Snowflake Database Data Source, on a schema of the test's own in the database
/// <c>TERNARY_SNOWFLAKE</c> connects to (a role that can create schemas), dropped after: its tables
/// read into models, and queried through them. Skipped without it.
/// </summary>
[Trait("Category", "Integration")]
public sealed class SnowflakeDataSourceTests : IAsyncLifetime
{
    private static readonly string? Account = Environment.GetEnvironmentVariable("TERNARY_SNOWFLAKE");
    private readonly string _schema = $"GEARS_{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    private string Connection => $"{Account!.TrimEnd(';')};schema={_schema}";

    public async ValueTask InitializeAsync()
    {
        if (Account is null)
            return;
        await ExecuteAsync(Account,
            $"CREATE SCHEMA {_schema}",
            $"CREATE TABLE {_schema}.CUSTOMERS (CUSTOMER_ID NUMBER(38,0) NOT NULL PRIMARY KEY, FULL_NAME VARCHAR(100) NOT NULL, BALANCE NUMBER(10,2))",
            $"CREATE TABLE {_schema}.ORDERS (ORDER_NO NUMBER(38,0) NOT NULL PRIMARY KEY, CUSTOMER_ID NUMBER(38,0) REFERENCES {_schema}.CUSTOMERS (CUSTOMER_ID), TOTAL FLOAT NOT NULL)",
            $"INSERT INTO {_schema}.CUSTOMERS VALUES (1, 'Ada Lovelace', 10.50), (2, 'Grace Hopper', 0)",
            $"INSERT INTO {_schema}.ORDERS VALUES (1, 1, 99.5), (2, 1, 5), (3, 2, 12)");
    }

    public async ValueTask DisposeAsync()
    {
        if (Account is not null)
            await ExecuteAsync(Account, $"DROP SCHEMA IF EXISTS {_schema} CASCADE");
    }

    private static async Task ExecuteAsync(string connectionString, params string[] statements)
    {
        await using var connection = Snowflake.Data.Client.SnowflakeDbFactory.Instance.CreateConnection()!;
        connection.ConnectionString = connectionString;
        await connection.OpenAsync();
        foreach (var statement in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task A_snowflake_schemas_tables_become_models_queried_with_colon_parameters()
    {
        Assert.SkipWhen(Account is null, "Set TERNARY_SNOWFLAKE to a Snowflake connection string whose role can create schemas.");
        var test = await new QueryRunner().TestConnectionAsync(DataSourceProvider.Snowflake, Connection);
        Assert.False(string.IsNullOrEmpty(test.ServerVersion));

        var tables = DatabaseSchemaReader.Tables(DataSourceProvider.Snowflake, Connection).Where(t => t.Schema == _schema).ToList();
        Assert.Equal(["CUSTOMERS", "ORDERS"], tables.Select(t => t.Name));
        var read = DatabaseSchemaReader.Models(DataSourceProvider.Snowflake, Connection, [new(_schema, "CUSTOMERS"), new(_schema, "ORDERS")]);
        var customer = read.Models[0];
        Assert.Equal(0, customer.Properties[0].Key);
        Assert.Equal(PropertyType.Decimal, customer.Properties.Single(p => p.StoredName == "BALANCE").Type);
        foreach (var model in read.Models)
            model.Source = "CRM";
        var source = new DataSourceOptions("CRM", null, DataSourceKind.Database, null, null, null, Models: read.Models,
            Database: new DatabaseConnection { Provider = DataSourceProvider.Snowflake, ReadOnly = true, Secret = "Crm.ConnectionString" });

        var query = DatabaseReads.Translate(source, new QueryModel
        {
            Source = read.Models[1].Name, Columns = [read.Models[1].Properties[0].Name],
            Filter = new FilterGroup { Children = [new FilterCondition { Field = read.Models[1].Properties.Single(p => p.StoredName == "TOTAL").Name, Operator = FilterOperator.GreaterThan, Value = "10" }] }
        });
        Assert.Contains(":p0", query.Command!.Select);
        var result = await new QueryRunner().RunAsync(DataSourceProvider.Snowflake, Connection, query);
        Assert.Equal(2, result.Total);

        await Assert.ThrowsAsync<GearsException>(() => new QueryRunner().RunRawAsync(DataSourceProvider.Snowflake, Connection, $"DELETE FROM {_schema}.ORDERS", allowWrites: false));
    }
}
