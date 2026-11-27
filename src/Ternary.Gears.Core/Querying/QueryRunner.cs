using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using MongoDB.Driver;
using Ternary.Data;
using Ternary.Data.Query;
using Lite = LiteDB;
using Mongo = MongoDB.Bson;

namespace Ternary.Gears.Querying;

/// <summary>A column of a <see cref="QueryResult"/>.</summary>
/// <param name="Name">The column's name: the field's, or what the database returned for raw queries.</param>
/// <param name="Type">The field's type, when the query came from the builder.</param>
public sealed record QueryColumn(string Name, QueryFieldType? Type);

/// <summary>A database Gears connected to, as it describes itself.</summary>
/// <param name="ServerVersion">The server's version, as its driver reports it.</param>
/// <param name="Database">The database (or SQLite file) connected to.</param>
/// <param name="Milliseconds">How long connecting took.</param>
public sealed record ConnectionTest(string? ServerVersion, string? Database, long Milliseconds);

/// <summary>Rows a query returned.</summary>
/// <param name="Columns">The columns.</param>
/// <param name="Rows">The rows, at most <see cref="QueryRunner.MaxRows"/>. Keys and binary values are hex text.</param>
/// <param name="Total">The rows matching, ignoring paging (builder queries); the groups, for queries that summarize.</param>
/// <param name="Affected">The rows or documents changed (raw queries that write).</param>
/// <param name="Truncated">More rows came back than are shown.</param>
/// <param name="Milliseconds">How long it took.</param>
public sealed record QueryResult(IReadOnlyList<QueryColumn> Columns, IReadOnlyList<object?[]> Rows, long? Total, long? Affected, bool Truncated, long Milliseconds);

/// <summary>
/// Runs queries against a project's database with the provider's own driver. Reads are read-only
/// in the database where it can enforce that, and raw queries are checked before they run.
/// </summary>
/// <remarks>
/// Read-only enforcement: SQLite opens the file read-only, PostgreSQL and MySQL run in read-only
/// transactions, SQL Server rolls back. Raw SQL that reads must be one statement without
/// data-changing keywords; raw MongoDB commands must be <c>find</c>, <c>aggregate</c> (without
/// <c>$out</c>/<c>$merge</c>), <c>count</c> or <c>distinct</c>; raw LiteDB queries must be a <c>SELECT</c>.
/// </remarks>
public sealed partial class QueryRunner
{
    /// <summary>The most rows a query returns.</summary>
    public const int MaxRows = 1000;

    private const int TimeoutSeconds = 30;

    /// <summary>Runs a translated builder query: the rows and the total.</summary>
    /// <exception cref="GearsException">The database refused the query or couldn't be reached.</exception>
    public Task<QueryResult> RunAsync(DataSourceProvider provider, string connectionString, TranslatedQuery query, CancellationToken token = default)
        => Guard(provider, async () => provider switch
        {
            DataSourceProvider.MongoDb when query.MongoAggregate is not null => await RunMongoAggregateAsync(connectionString, query, token),
            DataSourceProvider.MongoDb => await RunMongoAsync(connectionString, query, token),
            DataSourceProvider.LiteDb when query.Joined is not null => JoinLiteDb(connectionString, query),
            DataSourceProvider.LiteDb when query.Summary is not null => SummarizeLiteDb(connectionString, query),
            DataSourceProvider.LiteDb => RunLiteDb(connectionString, query),
            _ => await RunSqlAsync(provider, connectionString, query.Command!.Select, query.Command.Count, query.Command.Parameters, query.Columns, write: false, token)
        });

    /// <summary>Runs a query written in the database's language.</summary>
    /// <param name="provider">The database.</param>
    /// <param name="connectionString">Where it is.</param>
    /// <param name="text">SQL, a MongoDB command document (JSON) or a LiteDB query.</param>
    /// <param name="allowWrites">Whether the query may change data; otherwise it's checked and run read-only.</param>
    /// <param name="token">Cancels it.</param>
    /// <exception cref="GearsException">The query isn't allowed, or the database refused it.</exception>
    public Task<QueryResult> RunRawAsync(DataSourceProvider provider, string connectionString, string text, bool allowWrites, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new GearsException(GearsError.Validation, "Write a query to run.");
        return Guard(provider, async () => provider switch
        {
            DataSourceProvider.MongoDb => await RunMongoCommandAsync(connectionString, text, allowWrites, token),
            DataSourceProvider.LiteDb => RunLiteDbRaw(connectionString, text, allowWrites),
            _ => await RunSqlAsync(provider, connectionString, CheckSql(text, allowWrites), null, [], null, allowWrites, token)
        });
    }

    /// <summary>How long a connection test waits for the database.</summary>
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Connects to a database and reads what it is, changing nothing: a SQLite file is opened
    /// read-only, so a missing one fails rather than being made.
    /// </summary>
    /// <exception cref="GearsException">It couldn't be reached, or refused the login.</exception>
    public async Task<ConnectionTest> TestConnectionAsync(DataSourceProvider provider, string connectionString, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new GearsException(GearsError.Validation, "Enter the connection string.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TestTimeout);
        var watch = Stopwatch.StartNew();
        try
        {
            if (provider == DataSourceProvider.MongoDb)
                return await TestMongoAsync(connectionString, watch, timeout.Token);
            if (provider == DataSourceProvider.LiteDb)
                return await Task.Run(() => TestLiteDb(connectionString, watch), timeout.Token);
            if (provider == DataSourceProvider.DuckDb)
                RequireDuckDbFile(connectionString);
            await using var connection = Factory(provider).CreateConnection()!;
            connection.ConnectionString = provider == DataSourceProvider.SqlLite ? ReadOnlySqlite(connectionString) : connectionString;
            await connection.OpenAsync(timeout.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            command.CommandTimeout = (int)TestTimeout.TotalSeconds;
            await command.ExecuteScalarAsync(timeout.Token);
            var database = string.IsNullOrEmpty(connection.Database) && provider == DataSourceProvider.SqlLite
                ? new SqliteConnectionStringBuilder(connectionString).DataSource
                : connection.Database;
            return new ConnectionTest(connection.ServerVersion, string.IsNullOrEmpty(database) ? null : database, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new GearsException(GearsError.Validation, $"{provider}: no answer in {TestTimeout.TotalSeconds:0} seconds. Check the server's name and port, and that Gears' server can reach it.");
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or ArgumentException or FormatException or KeyNotFoundException or System.Net.Sockets.SocketException
            or MongoException or Mongo.BsonException or Lite.LiteException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            throw new GearsException(GearsError.Validation, $"{provider}: {e.GetBaseException().Message}", e);
        }
    }

    /// <summary>MongoDB: the database the connection string names, pinged, and the server's version.</summary>
    private static async Task<ConnectionTest> TestMongoAsync(string connectionString, Stopwatch watch, CancellationToken token)
    {
        var url = MongoUrl.Create(connectionString);
        if (string.IsNullOrEmpty(url.DatabaseName))
            throw new GearsException(GearsError.Validation, "MongoDb: the connection string doesn't name a database (mongodb://…/crm).");
        var settings = MongoClientSettings.FromUrl(url);
        settings.ServerSelectionTimeout = TestTimeout;
        var database = new MongoClient(settings).GetDatabase(url.DatabaseName);
        await database.RunCommandAsync<Mongo.BsonDocument>(new Mongo.BsonDocument("ping", 1), cancellationToken: token);
        var info = await database.RunCommandAsync<Mongo.BsonDocument>(new Mongo.BsonDocument("buildInfo", 1), cancellationToken: token);
        return new ConnectionTest($"MongoDB {info.GetValue("version", "").AsString}", url.DatabaseName, watch.ElapsedMilliseconds);
    }

    /// <summary>LiteDB: the file opened read-only (a missing one isn't made) and its collections read.</summary>
    private static ConnectionTest TestLiteDb(string connectionString, Stopwatch watch)
    {
        using var db = OpenLiteDb(connectionString, readOnly: true);
        _ = db.GetCollectionNames().Count();
        var version = typeof(Lite.LiteDatabase).Assembly.GetName().Version;
        return new ConnectionTest($"LiteDB {version?.ToString(3)}", Path.GetFileName(new Lite.ConnectionString(connectionString).Filename), watch.ElapsedMilliseconds);
    }

    /// <summary>Turns the database's own errors into messages for the Studio.</summary>
    private static async Task<QueryResult> Guard(DataSourceProvider provider, Func<Task<QueryResult>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception e) when (e is DbException or MongoException or Lite.LiteException or FormatException or Mongo.BsonException or InvalidOperationException or ArgumentException)
        {
            throw new GearsException(GearsError.Validation, $"{provider}: {e.Message}", e);
        }
    }

    // ---- SQL ----

    private static async Task<QueryResult> RunSqlAsync(DataSourceProvider provider, string connectionString, string select, string? count,
        IReadOnlyList<QueryParameter> parameters, IReadOnlyList<QueryField>? fields, bool write, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        if (provider == DataSourceProvider.DuckDb)
            RequireDuckDbFile(connectionString);
        await using var connection = Factory(provider).CreateConnection()!;
        connection.ConnectionString = provider == DataSourceProvider.SqlLite && !write ? ReadOnlySqlite(connectionString) : connectionString;
        await connection.OpenAsync(token);

        // MySQL's read-only transactions must be started by SQL; ADO.NET's BeginTransaction can't.
        DbTransaction? transaction = null;
        if (provider == DataSourceProvider.MySql)
            await ExecuteAsync(connection, null, write ? "START TRANSACTION" : "START TRANSACTION READ ONLY", token);
        else
            transaction = await connection.BeginTransactionAsync(token);
        if (provider == DataSourceProvider.PgSql && !write)
            await ExecuteAsync(connection, transaction, "SET TRANSACTION READ ONLY", token);

        var committed = false;
        try
        {
            var columns = new List<QueryColumn>();
            var rows = new List<object?[]>();
            var truncated = false;
            long? affected;
            await using (var command = Command(connection, transaction, select, parameters, provider))
            await using (var reader = await command.ExecuteReaderAsync(token))
            {
                for (var i = 0; i < reader.FieldCount; i++)
                    columns.Add(new QueryColumn(fields?[i].Name ?? reader.GetName(i), fields?[i].Type));
                while (await reader.ReadAsync(token))
                {
                    if (rows.Count == MaxRows)
                    {
                        truncated = true;
                        break;
                    }
                    var row = new object?[reader.FieldCount];
                    for (var i = 0; i < row.Length; i++)
                        row[i] = Display(reader.IsDBNull(i) ? null : reader.GetValue(i), columns[i].Type);
                    rows.Add(row);
                }
                affected = reader.RecordsAffected >= 0 && reader.FieldCount == 0 ? reader.RecordsAffected : null;
            }

            long? total = null;
            if (count is not null)
            {
                await using var command = Command(connection, transaction, count, parameters, provider);
                total = Convert.ToInt64(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            }

            if (write)
            {
                await Finish(connection, transaction, provider, commit: true, token);
                committed = true;
            }
            return new QueryResult(columns, rows, total, affected, truncated, watch.ElapsedMilliseconds);
        }
        finally
        {
            // Reads always roll back: on SQL Server that's what keeps them read-only.
            if (!committed)
                await Finish(connection, transaction, provider, commit: false, CancellationToken.None);
        }
    }

    private static async Task Finish(DbConnection connection, DbTransaction? transaction, DataSourceProvider provider, bool commit, CancellationToken token)
    {
        if (provider == DataSourceProvider.MySql)
            await ExecuteAsync(connection, null, commit ? "COMMIT" : "ROLLBACK", token);
        else if (commit)
            await transaction!.CommitAsync(token);
        else
            await transaction!.RollbackAsync(token);
    }

    private static DbCommand Command(DbConnection connection, DbTransaction? transaction, string text, IReadOnlyList<QueryParameter> parameters,
        DataSourceProvider provider = default)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        command.CommandTimeout = TimeoutSeconds;
        foreach (var parameter in parameters)
        {
            var p = command.CreateParameter();
            // DuckDB.NET names parameters without the $ its SQL writes; the others take @name.
            p.ParameterName = provider == DataSourceProvider.DuckDb ? parameter.Name : "@" + parameter.Name;
            p.Value = parameter.Value ?? DBNull.Value;
            command.Parameters.Add(p);
        }
        return command;
    }

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction? transaction, string text, CancellationToken token)
    {
        await using var command = Command(connection, transaction, text, []);
        await command.ExecuteNonQueryAsync(token);
    }

    private static DbProviderFactory Factory(DataSourceProvider provider) => provider switch
    {
        DataSourceProvider.SqlLite => SqliteFactory.Instance,
        DataSourceProvider.PgSql => Npgsql.NpgsqlFactory.Instance,
        DataSourceProvider.MsSql => Microsoft.Data.SqlClient.SqlClientFactory.Instance,
        DataSourceProvider.MySql => MySql.Data.MySqlClient.MySqlClientFactory.Instance,
        DataSourceProvider.DuckDb => DuckDB.NET.Data.DuckDBClientFactory.Instance,
        _ => throw new GearsException(GearsError.Validation, $"{provider} databases can't be queried.")
    };

    /// <summary>
    /// A DuckDB file must exist: opening a missing one would create it. In-memory databases are
    /// private to the connection (or shared while the app holds one), so there's nothing to test.
    /// </summary>
    private static void RequireDuckDbFile(string connectionString)
    {
        var duck = new Ternary.Data.DuckDb.DuckDbConnectionString(connectionString);
        if (duck.IsMemory)
            throw new GearsException(GearsError.Validation, "DuckDb: an in-memory database lives inside the application that opened it; Gears can only query a DuckDB file.");
        if (!duck.File.Exists)
            throw new GearsException(GearsError.Validation, $"DuckDb: {duck.File.FullName} doesn't exist.");
    }

    /// <summary>The SQLite file opened read-only (<see cref="Data.SqlitePools.ReadOnly"/>), which also fails, rather than creating it, when it's missing.</summary>
    private static string ReadOnlySqlite(string connectionString) => Data.SqlitePools.ReadOnly(connectionString);

    /// <summary>Raw SQL that may only read: one statement, no keywords that change data or settings.</summary>
    private static string CheckSql(string text, bool allowWrites)
    {
        if (allowWrites)
            return text;
        var code = SqlNoise().Replace(text, " ").Trim().TrimEnd(';');
        if (code.Contains(';'))
            throw new GearsException(GearsError.Validation, "Run one statement at a time.");
        var match = SqlWriteKeyword().Match(code);
        if (match.Success)
            throw new GearsException(GearsError.Forbidden, $"Read-only: this query can't use {match.Value.ToUpperInvariant()}. Only project owners can change data, on Development.");
        return text;
    }

    /// <summary>Comments and quoted text and names, which can hold anything.</summary>
    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/|'(?:[^']|'')*'|""(?:[^""]|"""")*""|`[^`]*`|\[[^\]]*\]", RegexOptions.Singleline)]
    private static partial Regex SqlNoise();

    [GeneratedRegex(@"\b(insert|update|delete|merge|upsert|replace|drop|alter|create|truncate|rename|grant|revoke|exec|execute|call|copy|attach|detach|vacuum|reindex|pragma|set|lock|into|commit|rollback|begin|savepoint|declare|load|handler|do)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SqlWriteKeyword();

    // ---- MongoDB ----

    private static IMongoDatabase MongoDatabase(string connectionString)
    {
        var url = MongoUrl.Create(connectionString);
        return new MongoClient(url).GetDatabase(url.DatabaseName ?? throw new GearsException(GearsError.Validation, "The MongoDB connection string doesn't name a database."));
    }

    private static async Task<QueryResult> RunMongoAsync(string connectionString, TranslatedQuery query, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var spec = query.Mongo!;
        var collection = MongoDatabase(connectionString).GetCollection<Mongo.BsonDocument>(spec.Collection);
        var filter = Mongo.BsonDocument.Parse(spec.Filter);
        var find = collection.Find(filter);
        if (spec.Projection is not null)
            find = find.Project<Mongo.BsonDocument>(Mongo.BsonDocument.Parse(spec.Projection));
        if (spec.Sort is not null)
            find = find.Sort(Mongo.BsonDocument.Parse(spec.Sort));
        var limit = Math.Min(spec.Limit ?? MaxRows + 1, MaxRows + 1);
        var documents = await find.Skip(spec.Skip).Limit(limit).ToListAsync(token);
        var total = await collection.CountDocumentsAsync(filter, cancellationToken: token);

        var columns = query.Columns.Select(f => new QueryColumn(f.Name, f.Type)).ToList();
        var rows = documents.Take(MaxRows)
            .Select(d => query.Columns.Select(f => Display(FromBson(d.GetValue(f.StoredName, Mongo.BsonNull.Value)), f.Type)).ToArray())
            .ToList();
        return new QueryResult(columns, rows, total, null, documents.Count > MaxRows, watch.ElapsedMilliseconds);
    }

    /// <summary>A summarizing query: the pipeline's groups, sorted and paged, and how many groups there are.</summary>
    private static async Task<QueryResult> RunMongoAggregateAsync(string connectionString, TranslatedQuery query, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var spec = query.MongoAggregate!;
        var collection = MongoDatabase(connectionString).GetCollection<Mongo.BsonDocument>(spec.Collection);
        var stages = Mongo.Serialization.BsonSerializer.Deserialize<Mongo.BsonArray>(spec.Pipeline).Select(s => s.AsBsonDocument).ToList();
        List<Mongo.BsonDocument> page = [.. stages];
        if (spec.Sort is not null)
            page.Add(new Mongo.BsonDocument("$sort", Mongo.BsonDocument.Parse(spec.Sort)));
        if (spec.Skip > 0)
            page.Add(new Mongo.BsonDocument("$skip", spec.Skip));
        page.Add(new Mongo.BsonDocument("$limit", Math.Min(spec.Limit ?? MaxRows + 1, MaxRows + 1)));
        var documents = await (await collection.AggregateAsync<Mongo.BsonDocument>(page, cancellationToken: token)).ToListAsync(token);
        var counted = await (await collection.AggregateAsync<Mongo.BsonDocument>(stages.Append(new Mongo.BsonDocument("$count", "n")).ToList(), cancellationToken: token)).FirstOrDefaultAsync(token);

        var columns = query.Columns.Select(f => new QueryColumn(f.Name, f.Type)).ToList();
        var rows = documents.Take(MaxRows)
            .Select(d => query.Columns.Select(f => Display(FromBson(d.GetValue(f.StoredName, Mongo.BsonNull.Value)), f.Type)).ToArray())
            .ToList();
        return new QueryResult(columns, rows, counted?["n"].ToInt64() ?? 0, null, documents.Count > MaxRows, watch.ElapsedMilliseconds);
    }

    private static readonly string[] MongoReads = ["find", "aggregate", "count", "distinct"];
    private static readonly string[] MongoWrites = ["insert", "update", "delete", "findandmodify"];

    private static async Task<QueryResult> RunMongoCommandAsync(string connectionString, string text, bool allowWrites, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var command = Mongo.BsonDocument.Parse(text);
        var name = command.ElementCount > 0 ? command.GetElement(0).Name.ToLowerInvariant() : "";
        var writes = MongoWrites.Contains(name);
        if (!MongoReads.Contains(name) && !writes)
            throw new GearsException(GearsError.Validation, $"Run find, aggregate, count or distinct{(allowWrites ? ", or insert, update, delete or findAndModify" : "")}.");
        if (writes && !allowWrites)
            throw new GearsException(GearsError.Forbidden, $"Read-only: {command.GetElement(0).Name} changes data. Only project owners can change data, on Development.");
        if (name == "aggregate" && command.GetValue("pipeline", new Mongo.BsonArray()).AsBsonArray
                .Any(stage => stage.IsBsonDocument && stage.AsBsonDocument.Names.Any(n => n is "$out" or "$merge")) && !allowWrites)
            throw new GearsException(GearsError.Forbidden, "Read-only: $out and $merge write data. Only project owners can change data, on Development.");

        var result = await MongoDatabase(connectionString).RunCommandAsync<Mongo.BsonDocument>(command, cancellationToken: token);
        var documents = result.TryGetValue("cursor", out var cursor) && cursor.AsBsonDocument.TryGetValue("firstBatch", out var batch)
            ? batch.AsBsonArray.Select(v => v.IsBsonDocument ? v.AsBsonDocument : new Mongo.BsonDocument("value", v)).ToList()
            : name == "distinct" ? result["values"].AsBsonArray.Select(v => new Mongo.BsonDocument("value", v)).ToList()
            : [result];
        long? affected = writes && result.TryGetValue("n", out var n) ? n.ToInt64() : null;
        return Documents(documents.Select(d => d.Names.Select(k => (k, FromBson(d[k])))), affected, watch.ElapsedMilliseconds);
    }

    private static object? FromBson(Mongo.BsonValue value) => value switch
    {
        Mongo.BsonNull or Mongo.BsonUndefined => null,
        Mongo.BsonObjectId id => id.Value.ToString(),
        Mongo.BsonBinaryData { SubType: Mongo.BsonBinarySubType.UuidStandard } binary => binary.ToGuid(Mongo.GuidRepresentation.Standard),
        Mongo.BsonBinaryData binary => Convert.ToHexString(binary.Bytes).ToLowerInvariant(),
        Mongo.BsonDecimal128 d => (decimal)d.Value,
        Mongo.BsonDateTime dt => dt.ToUniversalTime(),
        Mongo.BsonDocument or Mongo.BsonArray => Mongo.BsonExtensionMethods.ToJson(value),
        _ => Mongo.BsonTypeMapper.MapToDotNetValue(value)
    };

    // ---- LiteDB ----

    private static QueryResult RunLiteDb(string connectionString, TranslatedQuery query)
    {
        var watch = Stopwatch.StartNew();
        var spec = query.Command!;
        var parameters = new Lite.BsonDocument();
        foreach (var parameter in spec.Parameters)
            parameters[parameter.Name] = ToLiteBson(parameter.Value);

        using var db = OpenLiteDb(connectionString, readOnly: true);
        var documents = new List<Lite.BsonDocument>();
        using (var reader = db.Execute(spec.Select, parameters))
        {
            while (reader.Read() && documents.Count <= MaxRows)
                documents.Add(reader.Current.AsDocument);
        }
        long total;
        using (var reader = db.Execute(spec.Count, parameters))
            total = reader.Read() ? First(reader.Current).AsInt64 : 0;

        var columns = query.Columns.Select(f => new QueryColumn(f.Name, f.Type)).ToList();
        var rows = documents.Take(MaxRows)
            .Select(d => query.Columns.Select(f => Display(FromLiteBson(d.TryGetValue(f.StoredName, out var v) ? v : Lite.BsonValue.Null), f.Type)).ToArray())
            .ToList();
        return new QueryResult(columns, rows, total, null, documents.Count > MaxRows, watch.ElapsedMilliseconds);
    }

    /// <summary>
    /// A summarizing query on LiteDB, which groups by one expression only: every matching document
    /// is read (not just the first <see cref="MaxRows"/>) and grouped and totalled here.
    /// </summary>
    private static QueryResult SummarizeLiteDb(string connectionString, TranslatedQuery query)
    {
        var watch = Stopwatch.StartNew();
        var spec = query.Command!;
        var parameters = new Lite.BsonDocument();
        foreach (var parameter in spec.Parameters)
            parameters[parameter.Name] = ToLiteBson(parameter.Value);

        using var db = OpenLiteDb(connectionString, readOnly: true);
        using var reader = db.Execute(spec.Select, parameters);
        IEnumerable<Func<string, object?>> Records()
        {
            while (reader.Read())
            {
                var document = reader.Current.AsDocument;
                yield return name => document.TryGetValue(name, out var value) ? FromLiteBson(value) : null;
            }
        }
        var (rows, total) = QuerySummarizer.Summarize(query.Summary!, Records());
        var columns = query.Columns.Select(f => new QueryColumn(f.Name, f.Type)).ToList();
        var shown = rows.Take(MaxRows).Select(r => r.Select((v, i) => Display(v, columns[i].Type)).ToArray()).ToList();
        return new QueryResult(columns, shown, total, null, rows.Count > MaxRows, watch.ElapsedMilliseconds);
    }

    /// <summary>The most records a joined LiteDB query reads from each collection to join them in memory.</summary>
    public const int MaxJoinedRecords = 50_000;

    /// <summary>
    /// A joined query on LiteDB, which can't join: each collection it names is read whole (at most
    /// <see cref="MaxJoinedRecords"/> records), and joined, filtered, sorted and paged (or grouped
    /// and totalled) here (<see cref="MemoryQuery"/>).
    /// </summary>
    /// <exception cref="GearsException">A collection has more records than that.</exception>
    private static QueryResult JoinLiteDb(string connectionString, TranslatedQuery query)
    {
        var watch = Stopwatch.StartNew();
        var spec = query.Joined!;
        using var db = OpenLiteDb(connectionString, readOnly: true);
        var records = new Dictionary<string, List<Func<string, object?>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var read in spec.Reads)
        {
            List<Func<string, object?>> found = [];
            foreach (var document in db.GetCollection(read.Collection).FindAll())
            {
                if (found.Count == MaxJoinedRecords)
                    throw new GearsException(GearsError.Validation,
                        $"{read.Source} has more than {MaxJoinedRecords:N0} records, too many to join in memory: LiteDB can't join, so Gears reads each collection to. Query it without the join.");
                found.Add(name => document.TryGetValue(name, out var value) ? FromLiteBson(value) : null);
            }
            records[read.Source] = found;
        }
        var result = MemoryQuery.Run(spec.Query, spec.Sources, name => records.GetValueOrDefault(name) ?? []);
        var columns = result.Columns.Select(f => new QueryColumn(f.Name, f.Type)).ToList();
        var rows = result.Rows.Take(MaxRows).Select(r => r.Select((v, i) => Display(v, columns[i].Type)).ToArray()).ToList();
        return new QueryResult(columns, rows, result.Total, null, result.Rows.Count > MaxRows, watch.ElapsedMilliseconds);
    }

    private static QueryResult RunLiteDbRaw(string connectionString, string text, bool allowWrites)
    {
        var watch = Stopwatch.StartNew();
        if (!allowWrites)
        {
            var code = text.Trim().TrimEnd(';');
            if (code.Contains(';') || !Regex.IsMatch(code, @"^(select|explain)\b", RegexOptions.IgnoreCase))
                throw new GearsException(GearsError.Forbidden, "Read-only: run one SELECT. Only project owners can change data, on Development.");
        }
        using var db = OpenLiteDb(connectionString, readOnly: !allowWrites);
        var documents = new List<Lite.BsonValue>();
        using (var reader = db.Execute(text))
        {
            while (reader.Read() && documents.Count <= MaxRows)
                documents.Add(reader.Current);
        }
        // A statement that changes data returns how many documents it changed.
        long? affected = documents is [{ IsNumber: true } single] && !Regex.IsMatch(text.TrimStart(), @"^select\b", RegexOptions.IgnoreCase) ? single.AsInt64 : null;
        var result = Documents(documents.Take(MaxRows).Select(v => v.IsDocument
            ? v.AsDocument.Keys.Select(k => (k, FromLiteBson(v.AsDocument[k])))
            : new[] { ("value", FromLiteBson(v)) }), affected, watch.ElapsedMilliseconds);
        return result with { Truncated = documents.Count > MaxRows };
    }

    /// <summary>
    /// Opens a LiteDB file shared (unless the connection string says how), as Ternary.Data does,
    /// so the application using it isn't locked out; read-only, a missing file isn't made.
    /// </summary>
    /// <exception cref="GearsException">Read-only, and there's no file there.</exception>
    private static Lite.LiteDatabase OpenLiteDb(string connectionString, bool readOnly)
    {
        var connection = new Lite.ConnectionString(connectionString);
        if (!connectionString.Contains("Connection=", StringComparison.OrdinalIgnoreCase))
            connection.Connection = Lite.ConnectionType.Shared;
        if (readOnly)
        {
            if (!File.Exists(connection.Filename))
                throw new GearsException(GearsError.Validation, $"There's no LiteDB file at {connection.Filename}.");
            connection.ReadOnly = true;
        }
        return new Lite.LiteDatabase(connection);
    }

    private static Lite.BsonValue First(Lite.BsonValue value) => value.IsDocument ? value.AsDocument.Values.FirstOrDefault() ?? Lite.BsonValue.Null : value;

    private static Lite.BsonValue ToLiteBson(object? value) => value switch
    {
        null => Lite.BsonValue.Null,
        QueryKey key => new Lite.ObjectId(key.Bytes),
        DateOnly d => new Lite.BsonValue(d.ToDateTime(TimeOnly.MinValue)),
        TimeOnly t => new Lite.BsonValue(t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
        _ => new Lite.BsonValue(value)
    };

    private static object? FromLiteBson(Lite.BsonValue value) => value.Type switch
    {
        Lite.BsonType.Null or Lite.BsonType.MinValue or Lite.BsonType.MaxValue => null,
        Lite.BsonType.ObjectId => value.AsObjectId.ToString(),
        Lite.BsonType.Binary => Convert.ToHexString(value.AsBinary).ToLowerInvariant(),
        Lite.BsonType.Document or Lite.BsonType.Array => Lite.JsonSerializer.Serialize(value),
        _ => value.RawValue
    };

    // ---- Results ----

    /// <summary>Rows from documents, with the columns in order of first appearance.</summary>
    private static QueryResult Documents(IEnumerable<IEnumerable<(string Key, object? Value)>> documents, long? affected, long milliseconds)
    {
        var names = new List<string>();
        var maps = new List<Dictionary<string, object?>>();
        foreach (var document in documents)
        {
            var map = new Dictionary<string, object?>();
            foreach (var (key, value) in document)
            {
                if (!names.Contains(key))
                    names.Add(key);
                map[key] = Display(value, null);
            }
            maps.Add(map);
        }
        var rows = maps.Select(m => names.Select(n => m.GetValueOrDefault(n)).ToArray()).ToList();
        return new QueryResult(names.Select(n => new QueryColumn(n, null)).ToList(), rows, null, affected, rows.Count > MaxRows, milliseconds);
    }

    /// <summary>A value as the Studio shows it: bytes as hex, SQLite's integers as booleans for boolean fields.</summary>
    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    private static object? Display(object? value, QueryFieldType? type) => value switch
    {
        null => null,
        byte[] bytes => Convert.ToHexString(bytes).ToLowerInvariant(),
        // DuckDB.NET reads BLOBs as streams.
        Stream stream => Convert.ToHexString(ReadAll(stream)).ToLowerInvariant(),
        long l when type == QueryFieldType.Boolean => l != 0,
        _ => value
    };
}
