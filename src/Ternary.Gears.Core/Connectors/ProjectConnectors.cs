using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Hosting;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Connectors;

/// <summary>What an environment can use: Gears' own credential shapes and storage kinds, and the connectors (shipped and the project's).</summary>
/// <param name="Shapes">Gears' own credential shapes.</param>
/// <param name="Storages">Gears' own storage kinds.</param>
/// <param name="Connectors">The connectors: shipped ones first, then the project's from its Worker's catalog.</param>
public sealed record EnvironmentConnectors(IReadOnlyList<CredentialShapeInfo> Shapes, IReadOnlyList<StorageKindInfo> Storages, IReadOnlyList<ConnectorInfo> Connectors)
{
    /// <summary>Every credential shape it knows.</summary>
    public IEnumerable<CredentialShapeInfo> AllShapes => Shapes.Concat(Connectors.SelectMany(i => i.Credentials));

    /// <summary>Every database kind its connectors resolve.</summary>
    public IEnumerable<DatabaseKindInfo> AllDatabases => Connectors.SelectMany(i => i.Databases ?? []);
}

/// <summary>A credential as the Studio edits it: its shape, and its fields without the secret ones' values.</summary>
/// <param name="Name">Its Vault name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Shape">Its shape's key.</param>
/// <param name="Values">Its fields that aren't secrets.</param>
/// <param name="SecretsSet">Its secret fields that have a value.</param>
/// <param name="SignIn">For an OAuth 2 sign-in credential: whether it's connected, and until when.</param>
/// <param name="RedirectUri">For an OAuth 2 sign-in credential: the address to register with the provider.</param>
public sealed record CredentialView(string Name, string? Description, string Shape, JsonObject Values, IReadOnlyList<string> SecretsSet,
    OAuth2Status? SignIn = null, string? RedirectUri = null);

/// <summary>
/// A project's connectors and credentials for the Studio: what an environment can use, saving
/// a credential's fields into the Vault as its shape says (a secret left blank keeps its value),
/// reading it back without its secrets, testing it, and options for pickers. Tests and options
/// run on the server for Gears' own, the shipped and the installed connectors, and in the
/// environment's running Worker for the project's own.
/// </summary>
public sealed class ProjectConnectors(ProjectVault vault, NodeCatalogs catalogs, EnvironmentService environments, AppHostManager hosts,
    ILoggerFactory loggers, IHttpClientFactory? clients = null, ServerConnectors? server = null)
{
    private static readonly Lazy<ConnectorRegistry> Shipped = new(ShippedConnectors.Registry);

    /// <summary>
    /// What the server runs itself for the environment: the built-ins, the shipped connectors, and
    /// the installed ones the environment uses (Connectors C5).
    /// </summary>
    public ConnectorRegistry ServerRegistry(GearsProject project, EnvironmentSlug slug) => server?.Registry(project, slug) ?? Shipped.Value;

    /// <summary>Every storage kind the environment knows: Gears' own, then the connectors'.</summary>
    public IReadOnlyList<StorageKindInfo> StorageKinds(GearsProject project, EnvironmentSlug slug)
    {
        var known = Known(project, slug);
        return [.. known.Storages, .. known.Connectors.SelectMany(i => i.Storages)];
    }

    /// <summary>What the environment can use: the catalog of its Worker's applied commit (Development's latest).</summary>
    public EnvironmentConnectors Known(GearsProject project, EnvironmentSlug slug)
    {
        var catalog = slug.IsDevelopment
            ? catalogs.Latest(project)
            : environments.Info(project, slug).AppliedCommit is { } commit ? catalogs.Get(project, commit) : null;
        // What the server runs (shipped, and installed ones the environment uses) first; the Worker's own after.
        var installed = server?.InUse(project, slug) ?? [];
        var onServer = ConnectorCatalog.Describe(ServerRegistry(project, slug))
            .Select(i => installed.Any(c => string.Equals(c.Key, i.Key, StringComparison.OrdinalIgnoreCase)) ? i with { Installed = true } : i).ToList();
        var own = (catalog?.Connectors ?? []).Where(i => !onServer.Any(s => string.Equals(s.Key, i.Key, StringComparison.OrdinalIgnoreCase)));
        return new EnvironmentConnectors(ConnectorCatalog.BuiltInShapes, ConnectorCatalog.BuiltInStorages, [.. onServer, .. own]);
    }

    /// <summary>A credential's shape and fields, without its secrets' values.</summary>
    /// <exception cref="GearsException">There's no such secret, or it isn't a credential of a shape the environment knows.</exception>
    public CredentialView Read(GearsProject project, EnvironmentSlug slug, string name)
    {
        var info = vault.List(project, slug).Secrets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
        var (json, shape) = Stored(project, slug, info.Name)
            ?? throw new GearsException(GearsError.Validation, $"{info.Name} isn't a credential: it has no value, or a plain one.");
        var values = new JsonObject();
        List<string> secrets = [];
        foreach (var field in shape.Fields)
        {
            var value = json[field.Name];
            if (field.Secret)
            {
                if (value is JsonValue v && v.ToString().Length > 0)
                    secrets.Add(field.Name);
            }
            else if (value is not null)
                values[field.Name] = value.DeepClone();
        }
        return new CredentialView(info.Name, info.Description, shape.Key, values, secrets);
    }

    /// <summary>
    /// Saves a credential: its fields, as its shape says, into one Vault secret. A secret field
    /// left blank keeps its value when the secret was a credential of the same shape.
    /// </summary>
    /// <exception cref="GearsException">The shape isn't known, a field isn't the shape's, or a required one is empty.</exception>
    public CredentialView Save(GearsProject project, GearsUser user, EnvironmentSlug slug, string name, string? description, string shapeKey, JsonObject fields)
    {
        var shape = Known(project, slug).AllShapes.FirstOrDefault(s => string.Equals(s.Key, shapeKey, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, $"Gears has no credential shape {shapeKey} in this environment: is its connector added and built?");
        var unknown = fields.Select(f => f.Key).Where(k => !shape.Fields.Any(f => f.Name == k)).ToList();
        if (unknown.Count > 0)
            throw new GearsException(GearsError.Validation, $"{shape.Name} credentials have no {string.Join(", ", unknown)}.");
        var existing = vault.List(project, slug).Secrets.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ? Stored(project, slug, name) : null;
        var kept = existing is { } was && string.Equals(was.Shape.Key, shape.Key, StringComparison.OrdinalIgnoreCase) ? was.Json : null;
        var json = new JsonObject { [CredentialJson.ShapeProperty] = shape.Key };
        foreach (var field in shape.Fields)
        {
            var value = fields[field.Name]?.DeepClone() ?? field.Default?.DeepClone();
            if (field.Secret && (value is null || value.ToString().Length == 0) && kept?[field.Name] is { } previous)
                value = previous.DeepClone();
            if (field.Required && (value is null || value.ToString().Length == 0))
                throw new GearsException(GearsError.Validation, $"{shape.Name} credentials need {field.Label}.");
            if (value is not null)
                json[field.Name] = value;
        }
        // A sign-in's token stays while it's for the same client, scopes and provider.
        if (kept?[OAuth2.TokenProperty] is JsonObject token && SignInFields.All(f => JsonNode.DeepEquals(kept[f], json[f])))
            json[OAuth2.TokenProperty] = token.DeepClone();
        vault.Set(project, user, slug, name, description, json.ToJsonString());
        return Read(project, slug, name);
    }

    /// <summary>Tests a credential: on the server for Gears' own and the shipped shapes, else in the environment's running Worker.</summary>
    /// <exception cref="GearsException">It isn't a credential, its shape has no test, or (for a project's own) the Worker isn't running.</exception>
    public async Task<CredentialTestResult> TestAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token = default)
    {
        var view = Read(project, slug, name);
        var registry = ServerRegistry(project, slug);
        if (registry.Shape(view.Shape) is not null)
        {
            if (!registry.HasTest(view.Shape))
                throw new GearsException(GearsError.Validation, $"{view.Shape} credentials have no test.");
            await using var services = Services(project, slug);
            return await registry.TestAsync(view.Shape, view.Name, services, token);
        }
        var result = await hosts.WorkerCommandAsync(project, slug, [ConnectorCommands.TestCredential, view.Shape, view.Name], token);
        return new CredentialTestResult(result.GetProperty("succeeded").GetBoolean(), result.GetProperty("message").GetString() ?? "")
        {
            Fill = result.TryGetProperty("fill", out var fill) && fill.ValueKind == JsonValueKind.Object
                ? fill.EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetString() ?? "") : null
        };
    }

    /// <summary>One page of an options source's values: on the server for the shipped connectors, else in the environment's running Worker.</summary>
    public async Task<OptionsPage> OptionsAsync(GearsProject project, EnvironmentSlug slug, string source, JsonObject settings, string? filter, string? cursor,
        CancellationToken token = default)
    {
        var registry = ServerRegistry(project, slug);
        if (registry.OptionsSources.Contains(source, StringComparer.OrdinalIgnoreCase))
        {
            await using var services = Services(project, slug);
            return await registry.OptionsAsync(source, new OptionsRequest(settings, filter, cursor), services, token);
        }
        List<string> args = [ConnectorCommands.Options, source, "--settings", settings.ToJsonString()];
        if (filter is not null)
            args.AddRange(["--filter", filter]);
        if (cursor is not null)
            args.AddRange(["--cursor", cursor]);
        var result = await hosts.WorkerCommandAsync(project, slug, args, token);
        var items = result.GetProperty("items").EnumerateArray()
            .Select(i => new OptionItem(i.GetProperty("value").GetString() ?? "", i.GetProperty("label").GetString() ?? "",
                i.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null))
            .ToList();
        return new OptionsPage(items, result.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null);
    }

    /// <summary>The fields a sign-in's token was got for: changing one means signing in again.</summary>
    private static readonly string[] SignInFields = ["clientId", "clientSecret", "tokenUrl", "authorizeUrl", "scopes"];

    /// <summary>A stored credential's JSON and its shape; null when it has no value, isn't a credential, or its shape isn't known here.</summary>
    private (JsonObject Json, CredentialShapeInfo Shape)? Stored(GearsProject project, EnvironmentSlug slug, string name)
    {
        var value = vault.Reveal(project, slug, name);
        if (CredentialJson.ShapeIn(value) is not { } key || JsonNode.Parse(value!) is not JsonObject json)
            return null;
        var shape = Known(project, slug).AllShapes.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, $"{name} is a {key} credential, which this environment doesn't know: is its connector added and built?");
        return (json, shape);
    }

    /// <summary>The services shipped code runs with: the environment's Vault and credentials, logging, and the server's HTTP clients.</summary>
    internal ServiceProvider Services(GearsProject project, EnvironmentSlug slug)
    {
        var services = new ServiceCollection();
        var secrets = new VaultSecrets(vault, project, slug);
        services.AddSingleton<IGearsSecrets>(secrets);
        services.AddSingleton<IConnectorCredentials>(new VaultCredentials(secrets));
        services.AddSingleton(loggers);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        if (clients is not null)
            services.AddSingleton(clients);
        return services.BuildServiceProvider();
    }
}

/// <summary>An environment's Vault as <see cref="IGearsSecrets"/>, on the server.</summary>
/// <param name="vault">The project's vault.</param>
/// <param name="project">The project.</param>
/// <param name="slug">The environment.</param>
public sealed class VaultSecrets(ProjectVault vault, GearsProject project, EnvironmentSlug slug) : IGearsSecrets
{
    /// <inheritdoc/>
    public string? Reveal(string name) => vault.Reveal(project, slug, name);
}
