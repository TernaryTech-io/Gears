using System.Data.Common;
using LiteDB;
using Microsoft.Data.Sqlite;
using MongoDB.Driver;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Querying;
using Mongo = MongoDB.Bson;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Summarizing queries (groups and totals) run by each database: SQLite and LiteDB files always;
/// PostgreSQL, MongoDB, SQL Server and MySQL when <c>GEARS_TEST_{PROVIDER}</c> holds a connection
/// string with a <c>{db}</c> placeholder (a fresh database per run, left behind).
/// </summary>
public sealed class SummaryQueryTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ternary-gears-tests", "summary", Guid.NewGuid().ToString("N"))).FullName;
    private readonly QueryRunner _runner = new();

    /// <summary>Region, total, items and when: two orders in West in November, one in October, one in East.</summary>
    private static readonly (string? Region, decimal Total, int Items, DateTime Placed)[] Orders =
    [
        ("West", 10.50m, 1, new DateTime(2026, 10, 3, 9, 0, 0, DateTimeKind.Utc)),
        ("West", 20.00m, 3, new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc)),
        ("East", 5.00m, 2, new DateTime(2026, 11, 2, 8, 30, 0, DateTimeKind.Utc)),
        ("West", 1.25m, 2, new DateTime(2026, 11, 20, 17, 0, 0, DateTimeKind.Utc)),
        (null, 3.00m, 1, new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc))
    ];

    private static QuerySource Source(string idName) => new("Order", "Orders",
    [
        new QueryField("Id", idName, QueryFieldType.Key, Nullable: false),
        new QueryField("Region", "Region", QueryFieldType.Text),
        new QueryField("Total", "Total", QueryFieldType.Decimal, Nullable: false),
        new QueryField("Items", "Items", QueryFieldType.Integer, Nullable: false),
        new QueryField("Placed", "Placed", QueryFieldType.DateTime)
    ]);

    /// <summary>Orders over 2 by region and month: how many, revenue, average items; most revenue first.</summary>
    private static QueryModel ByRegionAndMonth() => new()
    {
        Source = "Order",
        Filter = new FilterGroup { Children = [new FilterCondition { Field = "Total", Operator = FilterOperator.GreaterThan, Value = "2" }] },
        GroupBy = [new QueryGroup("Region"), new QueryGroup("Placed", DateBucket.Month)],
        Aggregates =
        [
            new QueryAggregate(AggregateFunction.Count),
            new QueryAggregate(AggregateFunction.Sum, "Total", "Revenue"),
            new QueryAggregate(AggregateFunction.Average, "Items")
        ],
        Sort = [new QuerySort("Revenue", Descending: true)]
    };

    /// <summary>The expected rows of <see cref="ByRegionAndMonth"/>, with numbers as doubles to compare across databases.</summary>
    private static readonly (string? Region, string Month, long Count, double Revenue, double Items)[] Expected =
    [
        ("West", "2026-11", 1, 20.00, 3),
        ("West", "2026-10", 1, 10.50, 1),
        ("East", "2026-11", 1, 5.00, 2),
        (null, "2026-11", 1, 3.00, 1)
    ];

    private static void AssertSummary(QueryResult result)
    {
        Assert.Equal(["Region", "Placed", "Count", "Revenue", "Average of Items"], result.Columns.Select(c => c.Name));
        Assert.Equal(4, result.Total);
        Assert.Equal(Expected, result.Rows.Select(r => ((string?)r[0], (string)r[1]!, Convert.ToInt64(r[2]), Convert.ToDouble(r[3]), Convert.ToDouble(r[4]))));
    }

    private static readonly QueryModel CountAll = new() { Source = "Order", Aggregates = [new QueryAggregate(AggregateFunction.Count), new QueryAggregate(AggregateFunction.Count, "Region")] };

    [Fact]
    public async Task Sqlite_summarizes()
    {
        var file = Path.Combine(_folder, "shop.db");
        await using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            // As EF Core stores them: decimals and dates as text.
            await Execute(connection, """CREATE TABLE "Orders" ("Id" BLOB NOT NULL PRIMARY KEY, "Region" TEXT NULL, "Total" TEXT NOT NULL, "Items" INTEGER NOT NULL, "Placed" TEXT NULL)""");
            foreach (var o in Orders)
                await Execute(connection, """INSERT INTO "Orders" VALUES (randomblob(12), $r, $t, $i, $p)""",
                    ("$r", o.Region), ("$t", o.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)), ("$i", o.Items), ("$p", o.Placed.ToString("yyyy-MM-dd HH:mm:ss")));
        }
        var connectionString = $"Data Source={file}";
        AssertSummary(await _runner.RunAsync(DataSourceProvider.SqlLite, connectionString, QueryTranslator.Translate(ByRegionAndMonth(), Source("Id"), QueryDialect.Sqlite)));
        var counts = await _runner.RunAsync(DataSourceProvider.SqlLite, connectionString, QueryTranslator.Translate(CountAll, Source("Id"), QueryDialect.Sqlite));
        Assert.Equal([5L, 4L], Assert.Single(counts.Rows));
    }

    [Fact]
    public async Task LiteDb_summarizes_every_matching_document()
    {
        var connection = $"Filename={Path.Combine(_folder, "shop.litedb")}";
        using (var db = new LiteDatabase(connection))
        {
            var orders = db.GetCollection("Orders");
            foreach (var o in Orders)
                orders.Insert(new BsonDocument { ["_id"] = LiteDB.ObjectId.NewObjectId(), ["Region"] = o.Region, ["Total"] = o.Total, ["Items"] = o.Items, ["Placed"] = o.Placed });
        }
        AssertSummary(await _runner.RunAsync(DataSourceProvider.LiteDb, connection, QueryTranslator.Translate(ByRegionAndMonth(), Source("_id"), QueryDialect.LiteDb)));
        var counts = await _runner.RunAsync(DataSourceProvider.LiteDb, connection, QueryTranslator.Translate(CountAll, Source("_id"), QueryDialect.LiteDb));
        Assert.Equal([5L, 4L], Assert.Single(counts.Rows));
    }

    public static TheoryData<DataSourceProvider> Servers => [DataSourceProvider.PgSql, DataSourceProvider.MsSql, DataSourceProvider.MySql];

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Sql_servers_summarize(DataSourceProvider provider)
    {
        var template = Environment.GetEnvironmentVariable($"GEARS_TEST_{provider.ToString().ToUpperInvariant()}");
        Assert.SkipWhen(template is null, $"Set GEARS_TEST_{provider.ToString().ToUpperInvariant()} to run against {provider}.");
        var name = $"gears_summary_{Guid.NewGuid():N}"[..30];
        DbProviderFactory factory = provider switch
        {
            DataSourceProvider.PgSql => Npgsql.NpgsqlFactory.Instance,
            DataSourceProvider.MsSql => Microsoft.Data.SqlClient.SqlClientFactory.Instance,
            _ => MySql.Data.MySqlClient.MySqlClientFactory.Instance
        };
        var server = template!.Replace("{db}", provider switch { DataSourceProvider.PgSql => "postgres", DataSourceProvider.MsSql => "master", _ => "mysql" });
        await using (var admin = factory.CreateConnection()!)
        {
            admin.ConnectionString = server;
            await admin.OpenAsync();
            await Execute(admin, $"CREATE DATABASE {name}");
        }
        var connectionString = template.Replace("{db}", name);
        var (id, total, date) = provider switch
        {
            DataSourceProvider.PgSql => ("text", "numeric(18,2)", "timestamp with time zone"),
            DataSourceProvider.MsSql => ("varbinary(12)", "decimal(18,2)", "datetime2"),
            _ => ("varbinary(12)", "decimal(18,2)", "datetime(6)")
        };
        var dialect = provider switch { DataSourceProvider.PgSql => QueryDialect.PostgreSql, DataSourceProvider.MsSql => QueryDialect.SqlServer, _ => QueryDialect.MySql };
        string Q(string identifier) => SqlQuote(dialect, identifier);
        await using (var connection = factory.CreateConnection()!)
        {
            connection.ConnectionString = connectionString;
            await connection.OpenAsync();
            await Execute(connection, $"CREATE TABLE {Q("Orders")} ({Q("Id")} {id} NOT NULL, {Q("Region")} varchar(20) NULL, {Q("Total")} {total} NOT NULL, {Q("Items")} int NOT NULL, {Q("Placed")} {date} NULL)");
            var i = 0;
            foreach (var o in Orders)
                await Execute(connection, $"INSERT INTO {Q("Orders")} VALUES (@id, @r, @t, @i, @p)",
                    ("@id", provider == DataSourceProvider.PgSql ? $"{i++:x24}" : (object)new byte[12] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)i++ }),
                    ("@r", o.Region), ("@t", o.Total), ("@i", o.Items), ("@p", o.Placed));
        }
        AssertSummary(await _runner.RunAsync(provider, connectionString, QueryTranslator.Translate(ByRegionAndMonth(), Source("Id"), dialect)));
        var counts = await _runner.RunAsync(provider, connectionString, QueryTranslator.Translate(CountAll, Source("Id"), dialect));
        Assert.Equal([5L, 4L], Assert.Single(counts.Rows).Select(v => Convert.ToInt64(v)));
    }

    [Fact]
    public async Task MongoDb_summarizes()
    {
        var template = Environment.GetEnvironmentVariable("GEARS_TEST_MONGODB");
        Assert.SkipWhen(template is null, "Set GEARS_TEST_MONGODB to run against MongoDB.");
        var connectionString = template!.Replace("{db}", $"gears_summary_{Guid.NewGuid():N}"[..30]);
        var url = MongoUrl.Create(connectionString);
        var orders = new MongoClient(url).GetDatabase(url.DatabaseName).GetCollection<Mongo.BsonDocument>("Orders");
        await orders.InsertManyAsync(Orders.Select(o => new Mongo.BsonDocument
        {
            ["_id"] = Mongo.ObjectId.GenerateNewId(), ["Region"] = o.Region is null ? Mongo.BsonNull.Value : o.Region,
            ["Total"] = new Mongo.BsonDecimal128(o.Total), ["Items"] = o.Items, ["Placed"] = o.Placed
        }));
        AssertSummary(await _runner.RunAsync(DataSourceProvider.MongoDb, connectionString, QueryTranslator.Translate(ByRegionAndMonth(), Source("_id"), QueryDialect.MongoDb)));
        var counts = await _runner.RunAsync(DataSourceProvider.MongoDb, connectionString, QueryTranslator.Translate(CountAll, Source("_id"), QueryDialect.MongoDb));
        Assert.Equal([5L, 4L], Assert.Single(counts.Rows).Select(v => Convert.ToInt64(v)));
    }

    private static string SqlQuote(QueryDialect dialect, string identifier) => dialect switch
    {
        QueryDialect.SqlServer => $"[{identifier}]",
        QueryDialect.MySql => $"`{identifier}`",
        _ => $"\"{identifier}\""
    };

    private static async Task Execute(DbConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        await command.ExecuteNonQueryAsync();
    }

    public void Dispose()
    {
        Ternary.Gears.Data.SqlitePools.Release($"Data Source={Path.Combine(_folder, "shop.db")}");
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }
}
