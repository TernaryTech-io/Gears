using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Microsoft.Extensions.Logging;
using MyConnector.Authentication;
using MyConnector.Functions;
using Ternary.Data;
using Ternary.Gears.Connectors;

namespace MyConnector.Database;

/// <summary>Which of the account's databases a Database Data Source reads: its settings, drawn as a form.</summary>
public sealed class ServiceDatabaseSettings
{
    /// <summary>The database's name, as the service lists it.</summary>
    [Required, Display(Name = "Database", Description = "The database's name, as the service lists it.")]
    public string Database { get; set; } = "reports";
}

/// <summary>
/// A <b>database kind</b>: a Database Data Source whose connection the service gives (a reporting
/// replica's address and a login that expires). Gears doesn't load a driver from here: it
/// queries the database with its own PostgreSQL provider, using the connection string this
/// resolves. The Gears server resolves it again before it expires.
/// </summary>
public sealed class ServiceDatabase : DatabaseCapability<ServiceDatabaseSettings, ServiceCredentials>
{
    public override string Kind => "my-connector";

    public override string Name => "MyConnector database";

    public override string? Description => "A database of the MyConnector account, reached with a login the service gives.";

    public override DataSourceProvider Provider => DataSourceProvider.PgSql;

    public override async Task<ResolvedConnection> ConnectAsync(ServiceDatabaseSettings settings, ServiceCredentials credentials, IServiceProvider services,
        CancellationToken token = default)
    {
        using var client = new ServiceClient(credentials, (services.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger<ServiceClient>(),
            services.GetService(typeof(HttpMessageHandler)) as HttpMessageHandler);
        var login = await client.DatabaseLoginAsync(settings.Database, token);
        // The builder quotes each value, so a password with a ; in it stays one value.
        var connection = new DbConnectionStringBuilder
        {
            ["Host"] = login.Host, ["Port"] = login.Port, ["Database"] = login.Database, ["Username"] = login.User, ["Password"] = login.Password,
            ["SSL Mode"] = "Require"
        };
        return new ResolvedConnection(connection.ConnectionString, login.ExpiresAt);
    }
}
