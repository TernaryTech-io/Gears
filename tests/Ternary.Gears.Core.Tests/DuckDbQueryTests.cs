using DuckDB.NET.Data;
using Ternary.Data;
using Ternary.Data.Query;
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

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }
}
