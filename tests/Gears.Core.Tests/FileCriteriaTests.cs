using System.Data.Common;
using System.Text.Json;
using LiteDB;
using Microsoft.Data.Sqlite;
using MongoDB.Driver;
using Gears.Data;
using Gears.Data.Query;
using Gears.Querying;
using Gears.Search;
using Mongo = MongoDB.Bson;

namespace Gears.Core.Tests;

/// <summary>
/// Search-Plan SR1: the files' criteria on their tags and metadata, which Gears.Data keeps as
/// JSON text, matched exactly by each database: SQLite and LiteDB files always; PostgreSQL, SQL
/// Server, MySQL and MongoDB when <c>GEARS_TEST_{PROVIDER}</c> holds a connection string with a
/// <c>{db}</c> placeholder (a fresh database per run, left behind).
/// </summary>
public sealed class FileCriteriaTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ternary-gears-tests", "file-criteria", Guid.NewGuid().ToString("N"))).FullName;
    private readonly QueryRunner _runner = new();

    // As Gears.Data's converters write them.
    private static readonly JsonSerializerOptions Stored = new(JsonSerializerDefaults.General);

    /// <summary>
    /// The files: a's tags hold "invoice" and b's "invoices"; d's need escaping in JSON (é, +, and
    /// &lt; &gt; in a value), and a's note holds quotes.
    /// </summary>
    private static readonly (string Name, string[] Tags, Dictionary<string, string> Metadata)[] Files =
    [
        ("a.pdf", ["invoice", "Paid"], new() { ["source.pdf.author"] = "Jane Doe", ["gears.note"] = "say \"hi\"" }),
        ("b.pdf", ["invoices"], new() { ["source.pdf.author"] = "Janet" }),
        ("c.pdf", [], new()),
        ("d.pdf", ["Café", "a+b"], new() { ["source.pdf.title"] = "Q1 <draft>", ["source.pdf.author"] = "" })
    ];

    private static QuerySource Source(string idName) => new("Files", "Files",
    [
        new QueryField("Id", idName, QueryFieldType.Key, Nullable: false),
        new QueryField("FileName", "FileName", QueryFieldType.Text, Nullable: false),
        new QueryField("Tags", "Tags", QueryFieldType.Text),
        new QueryField("Metadata", "Metadata", QueryFieldType.Text)
    ]);

    private static FilterGroup Where(string field, FilterOperator op, string? value = null, List<string>? values = null)
        => new() { Children = [new FilterCondition { Field = field, Operator = op, Value = value, Values = values }] };

    /// <summary>Each criterion, and the files it finds.</summary>
    private static readonly (FilterGroup Filter, string[] Found)[] Cases =
    [
        // A tag exactly, case aside: "invoice" isn't "invoices".
        (Where("Tags", FilterOperator.Equals, "invoice"), ["a.pdf"]),
        (Where("Tags", FilterOperator.Equals, "INVOICE"), ["a.pdf"]),
        (Where("Tags", FilterOperator.NotEquals, "invoice"), ["b.pdf", "c.pdf", "d.pdf"]),
        (Where("Tags", FilterOperator.Contains, "voice"), ["a.pdf", "b.pdf"]),
        (Where("Tags", FilterOperator.In, values: ["invoices", "paid"]), ["a.pdf", "b.pdf"]),
        (Where("Tags", FilterOperator.NotIn, values: ["invoice", "a+b"]), ["b.pdf", "c.pdf"]),
        (Where("Tags", FilterOperator.IsEmpty), ["c.pdf"]),
        (Where("Tags", FilterOperator.IsNotEmpty), ["a.pdf", "b.pdf", "d.pdf"]),
        // Escaped in JSON.
        (Where("Tags", FilterOperator.Equals, "a+b"), ["d.pdf"]),
        (Where("Tags", FilterOperator.Equals, "Café"), ["d.pdf"]),
        // A property's value exactly, by its name.
        (Where("Metadata.source.pdf.author", FilterOperator.Equals, "Jane"), []),
        (Where("Metadata.source.pdf.author", FilterOperator.Equals, "jane doe"), ["a.pdf"]),
        (Where("Metadata.source.pdf.author", FilterOperator.StartsWith, "Jan"), ["a.pdf", "b.pdf"]),
        (Where("Metadata.source.pdf.author", FilterOperator.NotEquals, "Janet"), ["a.pdf", "d.pdf"]),
        (Where("Metadata.source.pdf.author", FilterOperator.IsEmpty), ["c.pdf", "d.pdf"]),
        (Where("Metadata.source.pdf.author", FilterOperator.IsNotEmpty), ["a.pdf", "b.pdf"]),
        (Where("Metadata.source.pdf.title", FilterOperator.Equals, "Q1 <draft>"), ["d.pdf"]),
        (Where("Metadata.gears.note", FilterOperator.Equals, "say \"hi\""), ["a.pdf"]),
        // Checked in memory, on what the database narrowed: "doe" is in a's author, not in its name.
        (Where("Metadata.source.pdf.author", FilterOperator.Contains, "doe"), ["a.pdf"]),
        (Where("Metadata.source.pdf.author", FilterOperator.Contains, "pdf"), []),
        (Where("Metadata.source.pdf.author", FilterOperator.NotContains, "doe"), ["b.pdf", "d.pdf"]),
        (Where("Metadata.source.pdf.author", FilterOperator.EndsWith, "et"), ["b.pdf"])
    ];

    private async Task AssertCasesAsync(DataSourceProvider provider, string connection, QueryDialect dialect, string idName)
    {
        foreach (var (filter, found) in Cases)
        {
            var (rewritten, refinements) = FileCriteria.Rewrite(filter);
            var query = new QueryModel { Source = "Files", Columns = ["FileName", "Metadata"], Filter = rewritten, Sort = [new QuerySort("FileName")] };
            var result = await _runner.RunAsync(provider, connection, QueryTranslator.Translate(query, Source(idName), dialect));
            var names = result.Rows.Where(r => refinements.All(f => f.Matches(r[1]))).Select(r => (string)r[0]!).ToList();
            var condition = (FilterCondition)filter.Children[0];
            Assert.True(found.SequenceEqual(names), $"{provider}: {condition.Field} {condition.Operator} {condition.Value ?? string.Join(",", condition.Values ?? [])} found {string.Join(", ", names)}");
        }
    }

    [Fact]
    public async Task Sqlite_matches_tags_and_metadata_exactly()
    {
        var file = Path.Combine(_folder, "files.db");
        await using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            await Execute(connection, """CREATE TABLE "Files" ("Id" BLOB NOT NULL PRIMARY KEY, "FileName" TEXT NOT NULL, "Tags" TEXT NULL, "Metadata" TEXT NULL)""");
            foreach (var f in Files)
                await Execute(connection, """INSERT INTO "Files" VALUES (randomblob(12), $n, $t, $m)""", ("$n", f.Name), ("$t", Json(f.Tags)), ("$m", Json(f.Metadata)));
        }
        await AssertCasesAsync(DataSourceProvider.Sqlite, $"Data Source={file}", QueryDialect.Sqlite, "Id");
    }

    [Fact]
    public async Task LiteDb_matches_tags_and_metadata_exactly()
    {
        var connection = $"Filename={Path.Combine(_folder, "files.litedb")}";
        using (var db = new LiteDatabase(connection))
        {
            var files = db.GetCollection("Files");
            foreach (var f in Files)
                files.Insert(new BsonDocument { ["_id"] = LiteDB.ObjectId.NewObjectId(), ["FileName"] = f.Name, ["Tags"] = Json(f.Tags), ["Metadata"] = Json(f.Metadata) });
        }
        await AssertCasesAsync(DataSourceProvider.LiteDb, connection, QueryDialect.LiteDb, "_id");
    }

    public static TheoryData<DataSourceProvider> Servers => [DataSourceProvider.PgSql, DataSourceProvider.MsSql, DataSourceProvider.MySql];

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Sql_servers_match_tags_and_metadata_exactly(DataSourceProvider provider)
    {
        var variable = $"GEARS_TEST_{provider.ToString().ToUpperInvariant()}";
        var template = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(template is null, $"Set {variable} to run against {provider}.");
        var name = $"gears_criteria_{Guid.NewGuid():N}"[..30];
        DbProviderFactory factory = provider switch
        {
            DataSourceProvider.PgSql => Npgsql.NpgsqlFactory.Instance,
            DataSourceProvider.MsSql => Microsoft.Data.SqlClient.SqlClientFactory.Instance,
            _ => MySql.Data.MySqlClient.MySqlClientFactory.Instance
        };
        await using (var admin = factory.CreateConnection()!)
        {
            admin.ConnectionString = template!.Replace("{db}", provider switch { DataSourceProvider.PgSql => "postgres", DataSourceProvider.MsSql => "master", _ => "mysql" });
            await admin.OpenAsync();
            await Execute(admin, $"CREATE DATABASE {name}");
        }
        var connectionString = template.Replace("{db}", name);
        var (id, text) = provider switch
        {
            DataSourceProvider.PgSql => ("text", "text"),
            DataSourceProvider.MsSql => ("varbinary(12)", "nvarchar(max)"),
            _ => ("varbinary(12)", "longtext")
        };
        var dialect = provider switch { DataSourceProvider.PgSql => QueryDialect.PostgreSql, DataSourceProvider.MsSql => QueryDialect.SqlServer, _ => QueryDialect.MySql };
        string Q(string identifier) => dialect switch { QueryDialect.SqlServer => $"[{identifier}]", QueryDialect.MySql => $"`{identifier}`", _ => $"\"{identifier}\"" };
        await using (var connection = factory.CreateConnection()!)
        {
            connection.ConnectionString = connectionString;
            await connection.OpenAsync();
            await Execute(connection, $"CREATE TABLE {Q("Files")} ({Q("Id")} {id} NOT NULL, {Q("FileName")} varchar(100) NOT NULL, {Q("Tags")} {text} NULL, {Q("Metadata")} {text} NULL)");
            var i = 0;
            foreach (var f in Files)
                await Execute(connection, $"INSERT INTO {Q("Files")} VALUES (@id, @n, @t, @m)",
                    ("@id", provider == DataSourceProvider.PgSql ? $"{i++:x24}" : (object)new byte[12] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)i++ }),
                    ("@n", f.Name), ("@t", Json(f.Tags)), ("@m", Json(f.Metadata)));
        }
        await AssertCasesAsync(provider, connectionString, dialect, "Id");
    }

    [Fact]
    public async Task MongoDb_matches_tags_and_metadata_exactly()
    {
        var template = Environment.GetEnvironmentVariable("GEARS_TEST_MONGODB");
        Assert.SkipWhen(template is null, "Set GEARS_TEST_MONGODB to run against MongoDB.");
        var connectionString = template!.Replace("{db}", $"gears_criteria_{Guid.NewGuid():N}"[..30]);
        var url = MongoUrl.Create(connectionString);
        var files = new MongoClient(url).GetDatabase(url.DatabaseName).GetCollection<Mongo.BsonDocument>("Files");
        await files.InsertManyAsync(Files.Select(f => new Mongo.BsonDocument
        {
            ["_id"] = Mongo.ObjectId.GenerateNewId(), ["FileName"] = f.Name, ["Tags"] = Json(f.Tags), ["Metadata"] = Json(f.Metadata)
        }));
        await AssertCasesAsync(DataSourceProvider.MongoDb, connectionString, QueryDialect.MongoDb, "_id");
    }

    [Fact]
    public void What_can_only_be_checked_in_memory_stays_beside_the_other_criteria()
    {
        var any = new FilterGroup
        {
            Logic = FilterLogic.Or,
            Children =
            [
                new FilterCondition { Field = "FileName", Operator = FilterOperator.Contains, Value = "q1" },
                new FilterCondition { Field = "Metadata.source.pdf.author", Operator = FilterOperator.Contains, Value = "doe" }
            ]
        };
        var error = Assert.Throws<GearsException>(() => FileCriteria.Rewrite(any));
        Assert.Contains("any of", error.Message);
        // Inside groups of "all of", it's still top level.
        var all = new FilterGroup { Children = [new FilterGroup { Children = [any.Children[1]] }] };
        Assert.Single(FileCriteria.Rewrite(all).Refinements);
        // Comparisons tags and metadata don't have, and values they need.
        Assert.Throws<GearsException>(() => FileCriteria.Rewrite(Where("Tags", FilterOperator.GreaterThan, "a")));
        Assert.Throws<GearsException>(() => FileCriteria.Rewrite(Where("Tags", FilterOperator.Equals, " ")));
        Assert.Throws<GearsException>(() => FileCriteria.Rewrite(Where("Metadata.", FilterOperator.Equals, "a")));
        // Other fields are left as they are.
        var other = Where("FileName", FilterOperator.Contains, "a");
        Assert.Same(other.Children[0], FileCriteria.Rewrite(other).Filter!.Children[0]);
    }

    private static string Json<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value, Stored);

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
        Gears.Data.SqlitePools.Release($"Data Source={Path.Combine(_folder, "files.db")}");
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }
}
