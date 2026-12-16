using DuckDB.NET.Data;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>The query runner on a DuckDB file laid out the way Ternary.Data.DuckDb stores records.</summary>
public sealed class DuckDbQueryTests : IDisposable
{
    private static readonly byte[] TeaId = Convert.FromHexString("0102030405060708090a0b0c");
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ternary-gears-tests", "duckdb-query", Guid.NewGuid().ToString("N"))).FullName;
    private readonly QueryRunner _runner = new();

    private static readonly QuerySource Product = new("Product", "Product",
    [
        new QueryField("Id", "Id", QueryFieldType.Key, Nullable: false),
        new QueryField("Name", "Name", QueryFieldType.Text, Nullable: false),
        new QueryField("Price", "Price", QueryFieldType.Decimal, Nullable: false)
    ]);

    private string DuckDb()
    {
        var file = Path.Combine(_folder, "shop.duckdb");
        using var connection = new DuckDBConnection($"Data Source={file}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE "Product" ("Id" BLOB NOT NULL PRIMARY KEY, "Name" VARCHAR NOT NULL, "Price" DECIMAL(18,2) NOT NULL);
            INSERT INTO "Product" VALUES (from_hex('0102030405060708090a0b0c'), 'Green Tea', 12.50), (from_hex('0c0b0a090807060504030201'), 'Iced Tea', 9.00),
                (from_hex('aabbccddeeff001122334455'), 'Coffee', 4.25);
            """;
        command.ExecuteNonQuery();
        return $"Data Source={file}";
    }

    [Fact]
    public async Task DuckDb_runs_builder_queries_with_dollar_parameters()
    {
        var connection = DuckDb();
        var query = QueryTranslator.Translate(new QueryModel
        {
            Source = "Product",
            Columns = ["Id", "Name"],
            Filter = new FilterGroup
            {
                Logic = FilterLogic.Or,
                Children =
                [
                    new FilterCondition { Field = "Id", Operator = FilterOperator.Equals, Value = "0102030405060708090A0B0C" },
                    new FilterCondition { Field = "Price", Operator = FilterOperator.LessThan, Value = "5" }
                ]
            },
            Sort = [new QuerySort("Name")]
        }, Product, QueryDialect.DuckDb);

        var result = await _runner.RunAsync(DataSourceProvider.DuckDb, connection, query);

        Assert.Equal(QueryDialect.DuckDb, QuerySchema.DialectOf(DataSourceProvider.DuckDb));
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("Coffee", result.Rows[0][1]);
        Assert.Equal(["0102030405060708090a0b0c", "Green Tea"], result.Rows[1]);
        Assert.Equal(2, result.Total);
    }

    [Fact]
    public async Task DuckDb_connection_test_doesnt_create_a_missing_file()
    {
        var missing = Path.Combine(_folder, "missing.duckdb");

        await Assert.ThrowsAsync<GearsException>(() => _runner.TestConnectionAsync(DataSourceProvider.DuckDb, $"Data Source={missing}"));

        Assert.False(File.Exists(missing));
        var test = await _runner.TestConnectionAsync(DataSourceProvider.DuckDb, DuckDb());
        Assert.True(test.Milliseconds >= 0);
    }

    /// <summary>Another application's DuckDB file: a sequence key, a foreign key, a view.</summary>
    private string Crm()
    {
        var file = Path.Combine(_folder, "crm.duckdb");
        using (var connection = new DuckDBConnection($"Data Source={file}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE SEQUENCE customer_ids;
                CREATE TABLE customers (customer_id INTEGER PRIMARY KEY DEFAULT nextval('customer_ids'), full_name VARCHAR NOT NULL,
                    email VARCHAR(200) UNIQUE, joined TIMESTAMP, balance DECIMAL(10, 2));
                CREATE TABLE orders (order_no INTEGER PRIMARY KEY, customer_id INTEGER REFERENCES customers (customer_id), total DOUBLE NOT NULL);
                CREATE VIEW customer_names AS SELECT customer_id, full_name FROM customers;
                INSERT INTO customers (full_name, email, balance) VALUES ('Ada Lovelace', 'ada@example.com', 10.50), ('Grace Hopper', NULL, 0);
                INSERT INTO orders VALUES (1, 1, 99.5), (2, 1, 5), (3, 2, 12);
                """;
            command.ExecuteNonQuery();
        }
        return $"Data Source={file}";
    }

    [Fact]
    public void A_duckdb_files_tables_become_models_read_only()
    {
        var connection = Crm();
        var file = new FileInfo(Path.Combine(_folder, "crm.duckdb"));
        var written = file.LastWriteTimeUtc;

        var tables = DatabaseSchemaReader.Tables(DataSourceProvider.DuckDb, connection);
        Assert.Equal(["customers", "customer_names", "orders"], tables.Select(t => t.Name));
        Assert.True(tables.Single(t => t.Name == "customer_names").View);

        var result = DatabaseSchemaReader.Models(DataSourceProvider.DuckDb, connection, [new(null, "customers"), new(null, "orders")]);
        var customer = result.Models[0];
        Assert.Equal(["CustomerId", "FullName", "Email", "Joined", "Balance"], customer.Properties.Select(p => p.Name));
        Assert.Equal([PropertyType.Int, PropertyType.String, PropertyType.String, PropertyType.DateTime, PropertyType.Decimal], customer.Properties.Select(p => p.Type));
        Assert.Equal(0, customer.Properties[0].Key);
        Assert.Equal((false, true), (customer.Properties[1].Nullable, customer.Properties[2].Nullable));
        Assert.Equal((10, 2), (customer.Properties[4].Precision, customer.Properties[4].Scale));
        var relation = Assert.Single(result.Models[1].Relations);
        Assert.Equal((RelationKind.HasOne, "Customer", "CustomerId"), (relation.Kind, relation.Target, relation.ForeignKey));
        // Read only: nothing written.
        file.Refresh();
        Assert.Equal(written, file.LastWriteTimeUtc);
    }

    [Fact]
    public void A_missing_duckdb_file_isnt_made_by_reading_it()
    {
        var missing = Path.Combine(_folder, "missing.duckdb");
        Assert.Contains("doesn't exist", Assert.Throws<GearsException>(() => DatabaseSchemaReader.Tables(DataSourceProvider.DuckDb, $"Data Source={missing}")).Message);
        Assert.False(File.Exists(missing));
        Assert.Contains("in-memory", Assert.Throws<GearsException>(() => DatabaseSchemaReader.Tables(DataSourceProvider.DuckDb, "Data Source=:memory:")).Message);
    }

    [Fact]
    public async Task A_duckdb_data_source_is_queried_through_its_models_and_by_hand_read_only()
    {
        var connection = Crm();
        var read = DatabaseSchemaReader.Models(DataSourceProvider.DuckDb, connection, [new(null, "customers"), new(null, "orders")]);
        foreach (var model in read.Models)
            model.Source = "CRM";
        var source = new DataSourceOptions("CRM", null, DataSourceKind.Database, null, null, null, Models: read.Models,
            Database: new DatabaseConnection { Provider = DataSourceProvider.DuckDb, ReadOnly = true, Secret = "Crm.ConnectionString" });

        // Orders with their customer's name, along the foreign key, as the Query Builder joins them.
        var relation = read.Models.Single(m => m.Name == "Order").Relations.Single().Name;
        var query = DatabaseReads.Translate(source, new QueryModel
        {
            Source = "Order", Columns = ["OrderNo", "Total", "Customer.FullName"],
            Joins = [new QueryJoin { Name = "Customer", Relation = relation }],
            Filter = new FilterGroup { Children = [new FilterCondition { Field = "Total", Operator = FilterOperator.GreaterThan, Value = "10" }] },
            Sort = [new QuerySort("OrderNo")]
        });
        var result = await _runner.RunAsync(DataSourceProvider.DuckDb, connection, query);
        Assert.Equal(2, result.Total);
        Assert.Equal(["Ada Lovelace", "Grace Hopper"], result.Rows.Select(r => r[2]));

        var raw = await _runner.RunRawAsync(DataSourceProvider.DuckDb, connection, "SELECT count(*) AS n FROM customers", allowWrites: false);
        Assert.Equal(2L, Convert.ToInt64(raw.Rows[0][0]));
        await Assert.ThrowsAsync<GearsException>(() => _runner.RunRawAsync(DataSourceProvider.DuckDb, connection, "DELETE FROM orders", allowWrites: false));
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }
}
