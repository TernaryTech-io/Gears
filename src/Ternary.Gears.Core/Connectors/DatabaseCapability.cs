using Ternary.Data;

namespace Ternary.Gears.Connectors;

/// <summary>
/// A database connection a connector resolved: a connection string for one of the providers
/// Gears reads and queries, and when it stops working (an IAM or Entra token's expiry).
/// </summary>
/// <param name="ConnectionString">The connection string, for the capability's provider.</param>
/// <param name="ExpiresAt">When it stops working; null when it doesn't.</param>
public sealed record ResolvedConnection(string ConnectionString, DateTimeOffset? ExpiresAt = null);

/// <summary>
/// A <b>capability</b>: a way to reach a database. A connector doesn't bring a database driver:
/// it resolves a connection for one of the providers Gears already reads and queries (Azure SQL
/// with an Entra service principal, RDS with IAM tokens, a vendor's replica whose address comes
/// from its API). Gears finds the public, non-abstract classes implementing it in a connector's
/// assembly, and makes them with no arguments.
/// </summary>
public interface IDatabaseCapability
{
    /// <summary>The kind's key, unique among the database kinds Gears knows (<c>AzureSqlEntra</c>).</summary>
    string Kind { get; }

    /// <summary>What the Studio calls it.</summary>
    string Name { get; }

    /// <summary>What it's for.</summary>
    string? Description { get; }

    /// <summary>The provider its connections are for: one of the External Data Source providers.</summary>
    DataSourceProvider Provider { get; }

    /// <summary>The settings class for where the database is (its server, its database, pickers), drawn as a form.</summary>
    Type SettingsType { get; }

    /// <summary>The credentials shape it signs in with; null when it needs none.</summary>
    Type? CredentialsType { get; }

    /// <summary>Resolves the connection.</summary>
    /// <param name="settings">Where the database is, read into <see cref="SettingsType"/>.</param>
    /// <param name="credentials">The credentials, read into <see cref="CredentialsType"/>; null when it needs none.</param>
    /// <param name="services">The host's services (an HTTP client factory, logging).</param>
    /// <param name="token">A token to cancel it.</param>
    Task<ResolvedConnection> ConnectAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token = default);
}

/// <summary>A database capability whose settings are <typeparamref name="TSettings"/> and that signs in with <typeparamref name="TCredentials"/>.</summary>
public abstract class DatabaseCapability<TSettings, TCredentials> : IDatabaseCapability
    where TSettings : class, new()
    where TCredentials : class
{
    /// <inheritdoc/>
    public abstract string Kind { get; }

    /// <inheritdoc/>
    public abstract string Name { get; }

    /// <inheritdoc/>
    public virtual string? Description => null;

    /// <inheritdoc/>
    public abstract DataSourceProvider Provider { get; }

    /// <inheritdoc/>
    public Type SettingsType => typeof(TSettings);

    /// <inheritdoc/>
    public Type? CredentialsType => typeof(TCredentials);

    /// <inheritdoc/>
    public Task<ResolvedConnection> ConnectAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token = default)
        => ConnectAsync((TSettings)settings, (TCredentials)(credentials ?? throw new ArgumentNullException(nameof(credentials))), services, token);

    /// <inheritdoc cref="IDatabaseCapability.ConnectAsync"/>
    public abstract Task<ResolvedConnection> ConnectAsync(TSettings settings, TCredentials credentials, IServiceProvider services, CancellationToken token = default);
}

/// <summary>A database capability whose settings are <typeparamref name="TSettings"/> and that needs no credentials.</summary>
public abstract class DatabaseCapability<TSettings> : IDatabaseCapability where TSettings : class, new()
{
    /// <inheritdoc/>
    public abstract string Kind { get; }

    /// <inheritdoc/>
    public abstract string Name { get; }

    /// <inheritdoc/>
    public virtual string? Description => null;

    /// <inheritdoc/>
    public abstract DataSourceProvider Provider { get; }

    /// <inheritdoc/>
    public Type SettingsType => typeof(TSettings);

    /// <inheritdoc/>
    public Type? CredentialsType => null;

    /// <inheritdoc/>
    public Task<ResolvedConnection> ConnectAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token = default)
        => ConnectAsync((TSettings)settings, services, token);

    /// <inheritdoc cref="IDatabaseCapability.ConnectAsync"/>
    public abstract Task<ResolvedConnection> ConnectAsync(TSettings settings, IServiceProvider services, CancellationToken token = default);
}

/// <summary>
/// A connector-resolved database's settings as each environment's Vault keeps them: the kind's
/// settings as JSON, marked with <see cref="KindProperty"/>, as a storage's location is.
/// </summary>
public static partial class DatabaseLocation
{
    /// <summary>The JSON property naming the database kind.</summary>
    public const string KindProperty = "$database";

    /// <summary>The Vault value for a kind's settings.</summary>
    public static string Write(string kind, System.Text.Json.Nodes.JsonObject settings)
    {
        var json = (System.Text.Json.Nodes.JsonObject)settings.DeepClone();
        json.Remove(KindProperty);
        json.Insert(0, KindProperty, kind);
        return json.ToJsonString();
    }

    /// <summary>A Vault value's kind and settings; null when it isn't a connector's settings (a connection string, or nothing).</summary>
    public static (string Kind, System.Text.Json.Nodes.JsonObject Settings)? Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart()[0] != '{')
            return null;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(value) is not System.Text.Json.Nodes.JsonObject json
                || json[KindProperty] is not System.Text.Json.Nodes.JsonValue kind || !kind.TryGetValue<string>(out var name))
                return null;
            json.Remove(KindProperty);
            return (name, json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="kind"/> can be a database kind's key: letters, digits, dots, dashes and underscores.</summary>
    public static bool IsKind(string? kind) => kind is { Length: > 0 and <= 100 } && KindRule().IsMatch(kind);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]*$")]
    private static partial System.Text.RegularExpressions.Regex KindRule();
}
