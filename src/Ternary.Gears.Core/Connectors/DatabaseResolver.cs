using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Hosting;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Connectors;

/// <summary>Runs one of a Worker's connector commands (<see cref="ConnectorCommands"/>) and returns its JSON.</summary>
public delegate Task<JsonElement> WorkerCommand(IReadOnlyList<string> args, CancellationToken token);

/// <summary>
/// Database Data Sources' connections on the Gears server (Connectors C4): a connection string
/// from the environment's Vault as it is, or a connector's settings resolved into one. The shipped
/// and installed connectors resolve in-process; a project's own, in its Worker (<c>resolve-database</c>), which
/// returns only the string and its expiry. A resolved connection is kept in memory, never on
/// disk, until shortly before it expires, and at most <see cref="Kept"/>.
/// </summary>
public sealed class DatabaseResolver(ProjectVault vault, ProjectConnectors connectors, AppHostManager hosts, TimeProvider time)
{
    /// <summary>The longest a resolved connection is kept, so a changed credential is picked up.</summary>
    public static TimeSpan Kept { get; } = TimeSpan.FromMinutes(5);

    /// <summary>How long before it expires a connection is resolved again.</summary>
    public static TimeSpan Margin { get; } = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, (ResolvedConnection Connection, DateTimeOffset Until)> _kept = new(StringComparer.Ordinal);

    /// <summary>A saved Database Data Source's connection in an environment.</summary>
    /// <param name="project">The project.</param>
    /// <param name="slug">The environment.</param>
    /// <param name="source">The data source's name, for messages.</param>
    /// <param name="database">Its connection.</param>
    /// <param name="worker">Runs a project's own connector; null for the environment's running Worker. <see cref="NoWorker"/> refuses.</param>
    /// <param name="token">A token to cancel it.</param>
    /// <exception cref="GearsException">The Vault has no value for it, its settings are another kind's, or the connector couldn't resolve it.</exception>
    public async Task<ResolvedConnection> ResolveAsync(GearsProject project, EnvironmentSlug slug, string source, DatabaseConnection database,
        WorkerCommand? worker = null, CancellationToken token = default)
    {
        string? value;
        try
        {
            value = vault.Reveal(project, slug, database.Secret);
        }
        catch (GearsException e) when (e.Error == GearsError.NotFound)
        {
            value = null;
        }
        if (database.Connector is not { Length: > 0 } kind)
            return value is { Length: > 0 }
                ? new ResolvedConnection(value)
                : throw new GearsException(GearsError.Validation,
                    $"{source} has no connection string in {slug}: the Vault secret {database.Secret} has no value there. Set it with Connection on External Data Sources.");
        var location = DatabaseLocation.Read(value)
            ?? throw new GearsException(GearsError.Validation,
                $"{source} has no {kind} settings in {slug}: the Vault secret {database.Secret} doesn't hold them. Set them with Connection on External Data Sources.");
        if (!string.Equals(location.Kind, kind, StringComparison.OrdinalIgnoreCase))
            throw new GearsException(GearsError.Validation, $"{source}'s settings in {slug} are for {location.Kind}, but it connects with {kind}. Set them again.");
        var key = Hash($"{project.Id}\n{slug}\n{database.Provider}\n{kind}\n{database.Credential}\n{value}");
        var now = time.GetUtcNow();
        if (_kept.TryGetValue(key, out var kept) && kept.Until > now)
            return kept.Connection;
        var resolved = await ConnectAsync(project, slug, database.Provider, kind, location.Settings, database.Credential, worker, token);
        var until = now + Kept;
        if (resolved.ExpiresAt is { } expires && expires - Margin < until)
            until = expires - Margin;
        if (until > now)
            _kept[key] = (resolved, until);
        return resolved;
    }

    /// <summary>Resolves a connector's settings into a connection, kept nowhere (the wizard's, before it's saved).</summary>
    /// <param name="project">The project.</param>
    /// <param name="slug">The environment.</param>
    /// <param name="provider">The provider the data source is for: the kind's must be the same.</param>
    /// <param name="kind">The database kind.</param>
    /// <param name="settings">Its settings, by their JSON names.</param>
    /// <param name="credential">The credential's Vault name, for kinds that sign in.</param>
    /// <param name="worker">Runs a project's own connector; null for the environment's running Worker. <see cref="NoWorker"/> refuses.</param>
    /// <param name="token">A token to cancel it.</param>
    /// <exception cref="GearsException">The kind isn't known here, is for another provider, or couldn't resolve it.</exception>
    public async Task<ResolvedConnection> ConnectAsync(GearsProject project, EnvironmentSlug slug, DataSourceProvider provider, string kind, JsonObject settings,
        string? credential, WorkerCommand? worker = null, CancellationToken token = default)
    {
        var registry = connectors.ServerRegistry(project, slug);
        if (registry.DatabaseKind(kind) is { } onServer)
        {
            Check(onServer.Name, onServer.Provider, provider);
            await using var services = connectors.Services(project, slug);
            return await registry.ResolveDatabaseAsync(kind, settings, credential, services, token);
        }
        var own = connectors.Known(project, slug).AllDatabases.FirstOrDefault(d => string.Equals(d.Kind, kind, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, $"Gears has no database kind {kind} in this environment: is its connector added and built?");
        Check(own.Name, own.Provider, provider);
        List<string> args = [ConnectorCommands.ResolveDatabase, own.Kind, "--settings", settings.ToJsonString()];
        if (!string.IsNullOrWhiteSpace(credential))
            args.AddRange(["--credential", credential.Trim()]);
        var result = worker is null ? await hosts.WorkerCommandAsync(project, slug, args, token) : await worker(args, token);
        if (result.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new GearsException(GearsError.Validation, error.GetString()!);
        var text = result.TryGetProperty("connectionString", out var connection) && connection.ValueKind == JsonValueKind.String ? connection.GetString() : null;
        if (string.IsNullOrWhiteSpace(text))
            throw new GearsException(GearsError.Validation, $"The {own.Name} connector resolved no connection string.");
        DateTimeOffset? expires = result.TryGetProperty("expiresAt", out var at) && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var when) ? when : null;
        return new ResolvedConnection(text, expires);
    }

    /// <summary>A <see cref="WorkerCommand"/> for where no Worker can run one: a project's own connector then can't resolve.</summary>
    public static WorkerCommand NoWorker { get; } = (_, _) =>
        throw new GearsException(GearsError.Validation, "A project's own database connector resolves in its Worker, which can't run here.");

    /// <summary>Forgets the connections kept for a project's environment (its Vault or connectors changed).</summary>
    public void Forget() => _kept.Clear();

    private static void Check(string name, DataSourceProvider kind, DataSourceProvider provider)
    {
        if (kind != provider)
            throw new GearsException(GearsError.Validation,
                $"{name} connects to {ExternalDataSources.ProviderName(kind)} databases, not {ExternalDataSources.ProviderName(provider)}.");
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
