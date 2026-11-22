using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Ternary.Data;
using Ternary.Data.MsSql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Pipelines.Tests;

// What an app's GearsWork.cs declares: the work records on their own interface, and a data
// source and provider for the app's provider (here, the three the tests run on).

public interface ITestWorkRecord : IRecord;

[DbTable("gears_work_run")]
public class TestWorkRun : WorkRunRecord, ITestWorkRecord;

[DbTable("gears_work_item")]
public class TestWorkItem : WorkItemRecord, ITestWorkRecord;

[DbTable("gears_work_state")]
public class TestWorkState : WorkStateRecord, ITestWorkRecord;

[DbTable("gears_work_lineage")]
public class TestWorkLineage : WorkLineageRecord, ITestWorkRecord;

[DbTable("gears_work_count")]
public class TestWorkCount : WorkCountRecord, ITestWorkRecord;

[DbTable("gears_work_host")]
public class TestWorkHost : WorkHostRecord, ITestWorkRecord;

[DbTable("gears_work_profile")]
public class TestWorkProfile : WorkProfileRecord, ITestWorkRecord;

[DbTable("gears_work_worker")]
public class TestWorkWorker : WorkWorkerRecord, ITestWorkRecord;

public class TestWorkSqlLiteDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : SqlLiteDataSource<TestWorkSqlLiteDb, ITestWorkRecord>(settings, options, logger);

public class TestWorkSqlLiteProvider(ILogger<TestWorkSqlLiteProvider> logger, SqlLiteDataSourceFactory factory)
    : SqlLiteProvider<TestWorkSqlLiteDb, ITestWorkRecord>(logger, factory);

public class TestWorkPgSqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : PgSqlDataSource<TestWorkPgSqlDb, ITestWorkRecord>(settings, options, logger);

public class TestWorkPgSqlProvider(ILogger<TestWorkPgSqlProvider> logger, PgSqlDataSourceFactory factory)
    : PgSqlDataProvider<TestWorkPgSqlDb, ITestWorkRecord>(logger, factory);

public class TestWorkMsSqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MsSqlDataSource<TestWorkMsSqlDb, ITestWorkRecord>(settings, options, logger);

public class TestWorkMsSqlProvider(ILogger<TestWorkMsSqlProvider> logger, MsSqlDataSourceFactory factory)
    : MsSqlDataSourceProvider<TestWorkMsSqlDb, ITestWorkRecord>(logger, factory);

/// <summary>A database of its own for one test class, made with the work tables and dropped after.</summary>
public abstract class WorkStoreHost : IAsyncLifetime
{
    private ServiceProvider? _services;

    protected abstract DataSourceProvider Provider { get; }

    /// <summary>The connection string to a new database, or null when there's no server to use.</summary>
    protected abstract string? NewDatabase();

    protected abstract void DropDatabase(string connectionString);

    public string? ConnectionString { get; private set; }
    public IServiceProvider Services => _services ?? throw new InvalidOperationException("The host isn't started.");
    public IWorkStore Store => Services.GetRequiredService<IWorkStore>();

    /// <summary>Why the tests are skipped, when they are.</summary>
    public string? Unavailable { get; private set; }

    public ValueTask InitializeAsync()
    {
        ConnectionString = NewDatabase();
        if (ConnectionString is null)
        {
            Unavailable = $"No {Provider} server: set its TERNARY_ environment variable to run these.";
            return ValueTask.CompletedTask;
        }
        // As GearsWork.cs will: the work tables write in large batches, and a count may wait for a
        // large write on SQL Server.
        var settings = new DatabaseSettings { Provider = Provider, ConnectionString = ConnectionString, MaxBatchSize = 1000, ExecutionTimeout = 300 };
        var services = new ServiceCollection().AddLogging();
        _ = Provider switch
        {
            DataSourceProvider.SqlLite => services.UseSqlLiteDataSource(typeof(ITestWorkRecord), settings),
            DataSourceProvider.PgSql => services.UsePgSqlDataSource(typeof(ITestWorkRecord), settings),
            DataSourceProvider.MsSql => services.UseMsSqlDataSource(typeof(ITestWorkRecord), settings),
            _ => throw new NotSupportedException()
        };
        services.AddPipelineStore<TestWorkRun, TestWorkItem, TestWorkState, TestWorkLineage, TestWorkCount, TestWorkHost, TestWorkProfile, TestWorkWorker>(typeof(ITestWorkRecord), Provider);
        _services = services.BuildServiceProvider();
        _services.GetRequiredService<WorkTables>().EnsureCreated();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is not null)
            await _services.DisposeAsync();
        if (ConnectionString is not null)
            DropDatabase(ConnectionString);
        GC.SuppressFinalize(this);
    }

    protected static string Unique() => $"gears_rt_{Guid.NewGuid():N}"[..20];
}

public sealed class SqliteWorkStoreHost : WorkStoreHost
{
    private string? _file;

    protected override DataSourceProvider Provider => DataSourceProvider.SqlLite;

    protected override string? NewDatabase()
    {
        _file = Path.Combine(Path.GetTempPath(), $"{Unique()}.db");
        return $"Data Source={_file}";
    }

    protected override void DropDatabase(string connectionString)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(new Microsoft.Data.Sqlite.SqliteConnection(connectionString));
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_file + suffix); } catch (IOException) { }
    }
}

public sealed class PgSqlWorkStoreHost : WorkStoreHost
{
    protected override DataSourceProvider Provider => DataSourceProvider.PgSql;

    protected override string? NewDatabase()
    {
        var server = Environment.GetEnvironmentVariable("TERNARY_PGSQL");
        if (string.IsNullOrWhiteSpace(server))
            return null;
        var name = Unique();
        using (var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(server) { Database = "postgres" }.ConnectionString))
        {
            connection.Open();
            using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            command.ExecuteNonQuery();
        }
        return new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
    }

    protected override void DropDatabase(string connectionString)
    {
        NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var name = builder.Database;
        builder.Database = "postgres";
        using var connection = new NpgsqlConnection(builder.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
        command.ExecuteNonQuery();
    }
}

public sealed class MsSqlWorkStoreHost : WorkStoreHost
{
    private const string LocalDb = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true";

    protected override DataSourceProvider Provider => DataSourceProvider.MsSql;

    protected override string? NewDatabase()
    {
        var server = Environment.GetEnvironmentVariable("TERNARY_MSSQL");
        if (string.IsNullOrWhiteSpace(server))
            server = OperatingSystem.IsWindows() ? LocalDb : null;
        if (server is null)
            return null;
        var name = Unique();
        using (var connection = new SqlConnection(new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString))
        {
            connection.Open();
            using var command = new SqlCommand($"CREATE DATABASE [{name}]", connection);
            command.ExecuteNonQuery();
        }
        return new SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString;
    }

    protected override void DropDatabase(string connectionString)
    {
        SqlConnection.ClearPool(new SqlConnection(connectionString));
        var builder = new SqlConnectionStringBuilder(connectionString);
        var name = builder.InitialCatalog;
        builder.InitialCatalog = "master";
        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        using var command = new SqlCommand($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]", connection);
        command.ExecuteNonQuery();
    }
}
