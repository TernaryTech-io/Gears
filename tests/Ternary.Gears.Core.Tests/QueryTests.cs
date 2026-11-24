using LiteDB;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The query runner on real SQLite and LiteDB files laid out the way EF Core and Ternary.Data
/// store records, and the rules for raw queries.
/// </summary>
public sealed class QueryTests : IDisposable
{
    private static readonly byte[] TeaId = Convert.FromHexString("0102030405060708090a0b0c");
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ternary-gears-tests", "query", Guid.NewGuid().ToString("N"))).FullName;
    private readonly QueryRunner _runner = new();

    private static QuerySource Product(string idName) => new("Product", "Product",
    [
        new QueryField("Id", idName, QueryFieldType.Key, Nullable: false),
        new QueryField("Name", "Name", QueryFieldType.Text, Nullable: false),
        new QueryField("Price", "Price", QueryFieldType.Decimal, Nullable: false),
        new QueryField("InStock", "InStock", QueryFieldType.Boolean)
    ]);

    /// <summary>Cheap or tea-ish products, priciest first, then by name: nested groups and two sort keys.</summary>
    private static QueryModel CheapOrTea() => new()
    {
        Source = "Product",
        Columns = ["Name", "Price", "InStock"],
        Filter = new FilterGroup
        {
            Logic = FilterLogic.Or,
            Children =
            [
                new FilterCondition { Field = "Price", Operator = FilterOperator.LessThan, Value = "5" },
                new FilterGroup
                {
                    Children =
                    [
                        new FilterCondition { Field = "Name", Operator = FilterOperator.Contains, Value = "TEA" },
                        new FilterCondition { Field = "InStock", Operator = FilterOperator.Equals, Value = "true" }
                    ]
                }
            ]
        },
        Sort = [new QuerySort("Price", Descending: true), new QuerySort("Name")],
        Take = 2
    };

    private string Sqlite()
    {
        var file = Path.Combine(_folder, "shop.db");
        using var connection = new SqliteConnection($"Data Source={file}");
        connection.Open();
        using var command = connection.CreateCommand();
        // As EF Core creates and fills it: keys as bytes, decimals as text, booleans as integers.
        command.CommandText = """
            CREATE TABLE "Product" ("Id" varbinary(12) NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "Price" TEXT NOT NULL, "InStock" INTEGER NULL);
            INSERT INTO "Product" VALUES ($tea, 'Green Tea', '12.50', 1), (randomblob(12), 'Iced Tea', '9.00', 0),
                (randomblob(12), 'Coffee', '4.25', 1), (randomblob(12), 'Mug', '15.00', 1);
            """;
        command.Parameters.AddWithValue("$tea", TeaId);
        command.ExecuteNonQuery();
        return $"Data Source={file};Foreign Keys=True";
    }

    [Fact]
    public async Task Sqlite_runs_builder_queries_comparing_text_decimals_as_numbers()
    {
        var connection = Sqlite();
        var query = QueryTranslator.Translate(CheapOrTea(), Product("Id"), QueryDialect.Sqlite);

        var result = await _runner.RunAsync(DataSourceProvider.SqlLite, connection, query);

        // Green Tea (12.50) sorts above Iced Tea (9.00), which "9.00" > "12.50" as text would get wrong.
        Assert.Equal(["Name", "Price", "InStock"], result.Columns.Select(c => c.Name));
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(["Green Tea", "12.50", true], result.Rows[0]);
        Assert.Equal("Coffee", result.Rows[1][0]);
        Assert.Equal(2, result.Total);
    }

    [Fact]
    public async Task Sqlite_finds_by_key_and_shows_keys_as_hex()
    {
        var connection = Sqlite();
        var query = QueryTranslator.Translate(new QueryModel
        {
            Source = "Product",
            Columns = ["Id", "Name"],
            Filter = new FilterGroup { Children = [new FilterCondition { Field = "Id", Operator = FilterOperator.Equals, Value = "0102030405060708090A0B0C" }] }
        }, Product("Id"), QueryDialect.Sqlite);

        var result = await _runner.RunAsync(DataSourceProvider.SqlLite, connection, query);

        Assert.Equal(["0102030405060708090a0b0c", "Green Tea"], Assert.Single(result.Rows));
    }

    [Theory]
    [InlineData("DELETE FROM \"Product\"", "DELETE")]
    [InlineData("SELECT 1; DELETE FROM \"Product\"", null)]
    [InlineData("UPDATE \"Product\" SET \"Price\" = '0'", "UPDATE")]
    [InlineData("CREATE TABLE x (a INTEGER)", "CREATE")]
    public async Task Raw_sql_that_writes_is_refused_without_write_access(string sql, string? keyword)
    {
        var connection = Sqlite();

        var error = await Assert.ThrowsAsync<GearsException>(() => _runner.RunRawAsync(DataSourceProvider.SqlLite, connection, sql, allowWrites: false));

        if (keyword is null)
            Assert.Equal("Run one statement at a time.", error.Message);
        else
            Assert.Contains(keyword, error.Message);
        var count = await _runner.RunRawAsync(DataSourceProvider.SqlLite, connection, "SELECT COUNT(*) AS n FROM \"Product\"", allowWrites: false);
        Assert.Equal(4L, count.Rows[0][0]);
    }

    [Fact]
    public async Task Raw_sql_reads_and_writes_with_write_access()
    {
        var connection = Sqlite();

        // Keywords in text and comments don't count.
        var read = await _runner.RunRawAsync(DataSourceProvider.SqlLite, connection,
            "SELECT \"Name\", 'delete me' AS note FROM \"Product\" -- update later\nWHERE \"Name\" LIKE '%Tea' ORDER BY \"Name\"", allowWrites: false);
        Assert.Equal(["Name", "note"], read.Columns.Select(c => c.Name));
        Assert.Equal(["Green Tea", "Iced Tea"], read.Rows.Select(r => r[0]));

        var write = await _runner.RunRawAsync(DataSourceProvider.SqlLite, connection, "DELETE FROM \"Product\" WHERE \"Name\" = 'Mug'", allowWrites: true);
        Assert.Equal(1L, write.Affected);

        var after = await _runner.RunRawAsync(DataSourceProvider.SqlLite, connection, "SELECT COUNT(*) FROM \"Product\"", allowWrites: false);
        Assert.Equal(3L, after.Rows[0][0]);
    }

    [Fact]
    public async Task Reading_a_missing_sqlite_database_fails_instead_of_creating_it()
    {
        var file = Path.Combine(_folder, "missing.db");

        await Assert.ThrowsAsync<GearsException>(() => _runner.RunRawAsync(DataSourceProvider.SqlLite, $"Data Source={file}", "SELECT 1", allowWrites: false));

        Assert.False(File.Exists(file));
    }

    private string LiteDb()
    {
        var connection = $"Filename={Path.Combine(_folder, "shop.litedb")}";
        using var db = new LiteDatabase(connection);
        var products = db.GetCollection("Product");
        // As Ternary.Data's LiteDB mapper stores records: the key as an ObjectId in _id.
        products.Insert(new BsonDocument { ["_id"] = new ObjectId(TeaId), ["Name"] = "Green Tea", ["Price"] = 12.50m, ["InStock"] = true });
        products.Insert(new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Iced Tea", ["Price"] = 9.00m, ["InStock"] = false });
        products.Insert(new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Coffee", ["Price"] = 4.25m, ["InStock"] = true });
        products.Insert(new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Mug", ["Price"] = 15.00m, ["InStock"] = true });
        return connection;
    }

    [Fact]
    public async Task LiteDb_runs_builder_queries()
    {
        var connection = LiteDb();
        var query = QueryTranslator.Translate(CheapOrTea(), Product("_id"), QueryDialect.LiteDb);

        var result = await _runner.RunAsync(DataSourceProvider.LiteDb, connection, query);

        Assert.Equal(["Green Tea", 12.50m, true], result.Rows[0]);
        Assert.Equal("Coffee", result.Rows[1][0]);
        Assert.Equal(2, result.Total);
        Assert.Single(query.Warnings);
    }

    [Fact]
    public async Task LiteDb_finds_by_key()
    {
        var connection = LiteDb();
        var query = QueryTranslator.Translate(new QueryModel
        {
            Source = "Product",
            Filter = new FilterGroup { Children = [new FilterCondition { Field = "Id", Operator = FilterOperator.Equals, Value = "0102030405060708090a0b0c" }] }
        }, Product("_id"), QueryDialect.LiteDb);

        var result = await _runner.RunAsync(DataSourceProvider.LiteDb, connection, query);

        var row = Assert.Single(result.Rows);
        Assert.Equal("0102030405060708090a0b0c", row[0]);
        Assert.Equal("Green Tea", row[1]);
    }

    private static readonly QuerySource Supplier = new("Supplier", "Supplier",
    [
        new QueryField("Id", "_id", QueryFieldType.Key, Nullable: false),
        new QueryField("Name", "Name", QueryFieldType.Text, Nullable: false),
        new QueryField("Country", "Country", QueryFieldType.Text)
    ]);

    private static QuerySource SuppliedProduct(string idName) => Product(idName) with
    {
        Fields = [.. Product(idName).Fields, new QueryField("SupplierId", "SupplierId", QueryFieldType.Key)]
    };

    /// <summary>Products and their suppliers (the mug has none), joined by the key each product holds.</summary>
    private static QueryModel ProductsBySupplier(JoinKind kind) => new()
    {
        Source = "Product",
        Joins = [new QueryJoin { Name = "Supplier", Source = "Supplier", Kind = kind, On = [new JoinMatch("SupplierId", "Id")] }],
        Columns = ["Name", "Supplier.Name"],
        Sort = [new QuerySort("Name")]
    };

    [Fact]
    public async Task LiteDb_joins_in_memory()
    {
        var connection = $"Filename={Path.Combine(_folder, "joins.litedb")}";
        using (var db = new LiteDatabase(connection))
        {
            var leaf = ObjectId.NewObjectId();
            var bean = ObjectId.NewObjectId();
            db.GetCollection("Supplier").Insert([
                new BsonDocument { ["_id"] = leaf, ["Name"] = "Leaf & Co", ["Country"] = "NZ" },
                new BsonDocument { ["_id"] = bean, ["Name"] = "Bean Ltd", ["Country"] = "BR" }]);
            db.GetCollection("Product").Insert([
                new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Green Tea", ["Price"] = 12.50m, ["SupplierId"] = leaf },
                new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Iced Tea", ["Price"] = 9.00m, ["SupplierId"] = leaf },
                new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Coffee", ["Price"] = 4.25m, ["SupplierId"] = bean },
                new BsonDocument { ["_id"] = ObjectId.NewObjectId(), ["Name"] = "Mug", ["Price"] = 15.00m }]);
        }
        QuerySource[] sources = [SuppliedProduct("_id"), Supplier];

        var left = await _runner.RunAsync(DataSourceProvider.LiteDb, connection, QueryTranslator.Translate(ProductsBySupplier(JoinKind.Left), sources, QueryDialect.LiteDb));
        Assert.Equal(["Name", "Supplier.Name"], left.Columns.Select(c => c.Name));
        Assert.Equal([["Coffee", "Bean Ltd"], ["Green Tea", "Leaf & Co"], ["Iced Tea", "Leaf & Co"], ["Mug", null]], left.Rows);
        Assert.Equal(4, left.Total);

        // Filtered on the joined side, then grouped and totalled.
        var query = ProductsBySupplier(JoinKind.Inner);
        query.Filter = new FilterGroup { Children = [new FilterCondition { Field = "Supplier.Country", Operator = FilterOperator.Equals, Value = "nz" }] };
        query.GroupBy = [new QueryGroup("Supplier.Name")];
        query.Aggregates = [new QueryAggregate(AggregateFunction.Sum, "Price")];
        query.Sort = [];
        var totals = await _runner.RunAsync(DataSourceProvider.LiteDb, connection, QueryTranslator.Translate(query, sources, QueryDialect.LiteDb));
        Assert.Equal(["Leaf & Co", 21.50m], Assert.Single(totals.Rows));
    }

    [Fact]
    public async Task MongoDb_joins_with_lookups()
    {
        // As SummaryQueryTests: a connection string with {db} where the database goes, else skipped.
        var template = Environment.GetEnvironmentVariable("GEARS_TEST_MONGODB");
        Assert.SkipWhen(template is null, "Set GEARS_TEST_MONGODB to run against MongoDB.");
        var name = $"gears_joins_{Guid.NewGuid():N}"[..30];
        var connection = template!.Replace("{db}", name);
        var client = new MongoDB.Driver.MongoClient(MongoDB.Driver.MongoUrl.Create(connection));
        var database = client.GetDatabase(name);
        try
        {
            var leaf = MongoDB.Bson.ObjectId.GenerateNewId();
            var bean = MongoDB.Bson.ObjectId.GenerateNewId();
            await database.GetCollection<MongoDB.Bson.BsonDocument>("Supplier").InsertManyAsync([
                new() { ["_id"] = leaf, ["Name"] = "Leaf & Co", ["Country"] = "NZ" },
                new() { ["_id"] = bean, ["Name"] = "Bean Ltd", ["Country"] = "BR" }]);
            await database.GetCollection<MongoDB.Bson.BsonDocument>("Product").InsertManyAsync([
                new() { ["Name"] = "Green Tea", ["Price"] = new MongoDB.Bson.Decimal128(12.50m), ["SupplierId"] = leaf },
                new() { ["Name"] = "Iced Tea", ["Price"] = new MongoDB.Bson.Decimal128(9.00m), ["SupplierId"] = leaf },
                new() { ["Name"] = "Coffee", ["Price"] = new MongoDB.Bson.Decimal128(4.25m), ["SupplierId"] = bean },
                new() { ["Name"] = "Mug", ["Price"] = new MongoDB.Bson.Decimal128(15.00m), ["SupplierId"] = MongoDB.Bson.BsonNull.Value }]);
            QuerySource[] sources = [SuppliedProduct("_id"), Supplier];

            var left = await _runner.RunAsync(DataSourceProvider.MongoDb, connection, QueryTranslator.Translate(ProductsBySupplier(JoinKind.Left), sources, QueryDialect.MongoDb));
            Assert.Equal(["Name", "Supplier.Name"], left.Columns.Select(c => c.Name));
            Assert.Equal([["Coffee", "Bean Ltd"], ["Green Tea", "Leaf & Co"], ["Iced Tea", "Leaf & Co"], ["Mug", null]], left.Rows);
            Assert.Equal(4, left.Total);

            var query = ProductsBySupplier(JoinKind.Inner);
            query.Filter = new FilterGroup { Children = [new FilterCondition { Field = "Supplier.Country", Operator = FilterOperator.Equals, Value = "NZ" }] };
            query.GroupBy = [new QueryGroup("Supplier.Name")];
            query.Aggregates = [new QueryAggregate(AggregateFunction.Sum, "Price")];
            query.Sort = [];
            var totals = await _runner.RunAsync(DataSourceProvider.MongoDb, connection, QueryTranslator.Translate(query, sources, QueryDialect.MongoDb));
            Assert.Equal(["Leaf & Co", 21.50m], Assert.Single(totals.Rows));
        }
        finally
        {
            await client.DropDatabaseAsync(name);
        }
    }

    [Fact]
    public async Task LiteDb_raw_queries_read_unless_writes_are_allowed()
    {
        var connection = LiteDb();

        var read = await _runner.RunRawAsync(DataSourceProvider.LiteDb, connection, "SELECT $.Name FROM Product WHERE $.Price < 10", allowWrites: false);
        Assert.Equal(["Coffee", "Iced Tea"], read.Rows.Select(r => r[0]).Order());

        await Assert.ThrowsAsync<GearsException>(() => _runner.RunRawAsync(DataSourceProvider.LiteDb, connection, "DELETE Product WHERE $.Name = 'Mug'", allowWrites: false));

        var write = await _runner.RunRawAsync(DataSourceProvider.LiteDb, connection, "DELETE Product WHERE $.Name = 'Mug'", allowWrites: true);
        Assert.Equal(1L, write.Affected);
    }

    [Fact]
    public async Task Only_owners_may_run_queries_that_change_data()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Shop", null, DataSourceProvider.SqlLite);
        var queries = host.Services.GetRequiredService<QueryService>();

        var error = await Assert.ThrowsAsync<GearsException>(() => queries.RunRawAsync(project, ProjectRole.Developer, "DELETE FROM \"Product\"", allowWrites: true));

        Assert.Equal(GearsError.Forbidden, error.Error);
    }

    [Fact]
    public void The_schema_comes_from_the_model_with_stored_names()
    {
        var document = new Modeling.ModelDocument
        {
            Interface = "IShop",
            Models =
            [
                new Modeling.RecordModel
                {
                    Name = "Product", StoredName = "Item",
                    Properties = [new Modeling.PropertyModel { Name = "Title", StoredName = "Name", Type = Modeling.PropertyType.String }]
                }
            ]
        };

        var sql = Assert.Single(QuerySchema.Build(document, DataSourceProvider.PgSql, catalog: false));
        var mongo = Assert.Single(QuerySchema.Build(document, DataSourceProvider.MongoDb, catalog: false));

        Assert.Equal(("Product", "Item"), (sql.Source.Name, sql.Source.StoredName));
        Assert.Equal(["Id:Id", "Title:Name"], sql.Source.Fields.Select(f => $"{f.Name}:{f.StoredName}"));
        Assert.Equal("_id", mongo.Source.Fields[0].StoredName);

        // With the catalog (File-Storage-Plan S5): Files, in its schema where the database has them, and each model's files through FileLink.
        var withFiles = QuerySchema.Build(document, DataSourceProvider.PgSql);
        var files = withFiles.Single(s => s.Source.Name == QuerySchema.FilesSource).Source;
        Assert.Equal(("FileRecord", "storage"), (files.StoredName, files.Schema));
        Assert.Null(QuerySchema.Build(document, DataSourceProvider.SqlLite).Single(s => s.Source.Name == QuerySchema.FilesSource).Source.Schema);
        Assert.Equal("_id", QuerySchema.Build(document, DataSourceProvider.MongoDb).Single(s => s.Source.Name == QuerySchema.FilesSource).Source.Fields[0].StoredName);
        var link = withFiles.Single(s => s.Source.Name == "Product").Relations.Single(r => r.Name == "Files").Link!;
        Assert.Equal(("FileLink", "RecordId", "FileId"), (link.Table, link.From.To, link.To.From));
    }

    public void Dispose()
    {
        var file = Path.Combine(_folder, "shop.db");
        foreach (var connection in new[] { $"Data Source={file}", $"Data Source={file};Foreign Keys=True" })
            Ternary.Gears.Data.SqlitePools.Release(connection);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }
}
