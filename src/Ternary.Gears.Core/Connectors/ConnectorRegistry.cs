using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Connectors;

/// <summary>A connector, as Gears found it in an assembly.</summary>
/// <param name="Key">Its key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Icon">Its icon (a Tabler icon's name).</param>
/// <param name="DocsUrl">The outside system's documentation.</param>
/// <param name="Version">Its assembly's version.</param>
/// <param name="Assembly">Its assembly.</param>
/// <param name="Credentials">The keys of its credential shapes.</param>
/// <param name="Storages">The kinds of its storage capabilities.</param>
/// <param name="Options">The keys of its options sources.</param>
/// <param name="NodeTypes">The keys of its node types.</param>
/// <param name="Databases">The kinds of its database capabilities.</param>
public sealed record ConnectorDescriptor(string Key, string Name, string? Description, string? Icon, string? DocsUrl, string? Version,
    Assembly Assembly, IReadOnlyList<string> Credentials, IReadOnlyList<string> Storages, IReadOnlyList<string> Options, IReadOnlyList<string> NodeTypes,
    IReadOnlyList<string> Databases);

/// <summary>A kind of storage Gears can connect: built in (a folder) or a connector's.</summary>
/// <param name="Kind">Its key.</param>
/// <param name="Name">What the Studio calls it.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Credentials">The keys of the credential shapes it signs in with, separated by commas (most take one); null for none.</param>
/// <param name="Settings">The fields of its location.</param>
/// <param name="Connector">The connector it's from; null for Gears' own.</param>
/// <param name="Capability">What makes its storages.</param>
public sealed record StorageKindDescriptor(string Kind, string Name, string? Description, string? Credentials,
    IReadOnlyList<NodeSettingField> Settings, string? Connector, IStorageCapability Capability);

/// <summary>A kind of database connection a connector resolves, for one of the External Data Source providers.</summary>
/// <param name="Kind">Its key.</param>
/// <param name="Name">What the Studio calls it.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Provider">The provider its connections are for.</param>
/// <param name="Credentials">The keys of the credential shapes it signs in with, separated by commas (most take one); null for none.</param>
/// <param name="Settings">The fields of its settings.</param>
/// <param name="Connector">The connector it's from.</param>
/// <param name="Capability">What resolves its connections.</param>
public sealed record DatabaseKindDescriptor(string Kind, string Name, string? Description, DataSourceProvider Provider, string? Credentials,
    IReadOnlyList<NodeSettingField> Settings, string? Connector, IDatabaseCapability Capability);

/// <summary>
/// The connectors in a set of assemblies, with Gears' built-in credential shapes and storage
/// kinds: what's known by key when a storage is connected, a credential is read, or a picker asks
/// for options.
/// </summary>
/// <remarks>
/// A connector is an assembly with <see cref="GearsConnectorAttribute"/>: a node project.
/// Its node types are found by <see cref="NodeTypeRegistry"/> as any node project's are, and
/// tagged with its key (<see cref="NodeTypeDescriptor.Connector"/>). Credential shapes,
/// capabilities and options sources are found in any assembly given, so a node project that
/// isn't a connector can add them too.
/// </remarks>
public sealed class ConnectorRegistry
{
    private readonly Dictionary<string, ConnectorDescriptor> _connectors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CredentialShapeDescriptor> _shapes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StorageKindDescriptor> _storages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DatabaseKindDescriptor> _databases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IConnectorOptions> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<object, IServiceProvider, CancellationToken, Task<CredentialTestResult>>> _tests = new(StringComparer.OrdinalIgnoreCase);

    private ConnectorRegistry()
    {
        Scan(typeof(ConnectorRegistry).Assembly, builtIn: true);
    }

    /// <summary>The connectors found.</summary>
    public IReadOnlyCollection<ConnectorDescriptor> Connectors => _connectors.Values;

    /// <summary>Every credential shape: the built-in ones and the connectors'.</summary>
    public IReadOnlyCollection<CredentialShapeDescriptor> CredentialShapes => _shapes.Values;

    /// <summary>Every storage kind: the built-in ones and the connectors'.</summary>
    public IReadOnlyCollection<StorageKindDescriptor> StorageKinds => _storages.Values;

    /// <summary>Every database kind the connectors resolve.</summary>
    public IReadOnlyCollection<DatabaseKindDescriptor> DatabaseKinds => _databases.Values;

    /// <summary>Every options source's key.</summary>
    public IReadOnlyCollection<string> OptionsSources => _options.Keys;

    /// <summary>Gears' built-ins only.</summary>
    public static ConnectorRegistry BuiltIn { get; } = new();

    /// <summary>The built-ins and what's in the assemblies.</summary>
    /// <exception cref="ArgumentException">Two of them use one key.</exception>
    public static ConnectorRegistry FromAssemblies(params IEnumerable<Assembly> assemblies)
    {
        var registry = new ConnectorRegistry();
        foreach (var assembly in assemblies.Distinct())
            if (assembly != typeof(ConnectorRegistry).Assembly)
                registry.Scan(assembly, builtIn: false);
        return registry;
    }

    /// <summary>The connector with the key, or null.</summary>
    public ConnectorDescriptor? Find(string key) => _connectors.GetValueOrDefault(key);

    /// <summary>The credential shape with the key, or null.</summary>
    public CredentialShapeDescriptor? Shape(string key) => _shapes.GetValueOrDefault(key);

    /// <summary>The storage kind with the key, or null.</summary>
    public StorageKindDescriptor? StorageKind(string kind) => _storages.GetValueOrDefault(kind);

    /// <summary>The database kind with the key, or null.</summary>
    public DatabaseKindDescriptor? DatabaseKind(string kind) => _databases.GetValueOrDefault(kind);

    /// <summary>
    /// Resolves a database connection: the settings' JSON read into the kind's settings (and
    /// checked), the credential read from the Vault into its shape, then the capability's
    /// <see cref="IDatabaseCapability.ConnectAsync"/>.
    /// </summary>
    /// <param name="kind">The database kind.</param>
    /// <param name="settings">Where the database is, by its JSON names.</param>
    /// <param name="credential">The credential's Vault name, for kinds that sign in.</param>
    /// <param name="services">Services with <see cref="IConnectorCredentials"/> (for kinds that sign in), passed on to the capability.</param>
    /// <param name="token">A token to cancel it.</param>
    /// <exception cref="GearsException">The kind isn't known, a required setting is missing, the credential can't be read, or it resolved nothing.</exception>
    public async Task<ResolvedConnection> ResolveDatabaseAsync(string kind, JsonObject settings, string? credential, IServiceProvider services,
        CancellationToken token = default)
    {
        var descriptor = DatabaseKind(kind) ?? throw new GearsException(GearsError.NotFound, $"Gears has no database kind {kind}: is its connector added to the project?");
        var capability = descriptor.Capability;
        var read = ReadSettings(capability.SettingsType, settings, $"The {descriptor.Name} connection");
        object? credentials = null;
        if (capability.CredentialsType is { } shape)
        {
            if (string.IsNullOrWhiteSpace(credential))
                throw new GearsException(GearsError.Validation, $"{descriptor.Name} connections sign in: name a credential.");
            var reader = services.GetService<IConnectorCredentials>()
                ?? throw new InvalidOperationException("Reading credentials needs IConnectorCredentials in the services.");
            credentials = reader.Get(credential, shape);
        }
        var resolved = await capability.ConnectAsync(read, credentials, services, token);
        if (string.IsNullOrWhiteSpace(resolved?.ConnectionString))
            throw new GearsException(GearsError.Validation, $"The {descriptor.Name} connector resolved no connection string.");
        return resolved;
    }

    /// <summary>
    /// A storage of a kind, for a location and a credential: the location's JSON read into the
    /// kind's settings (and checked), the credential read from the Vault into its shape.
    /// </summary>
    /// <param name="kind">The storage kind.</param>
    /// <param name="settings">The location, by its JSON names.</param>
    /// <param name="credential">The credential's Vault name, for kinds that sign in.</param>
    /// <param name="services">Services with <see cref="IConnectorCredentials"/> (for kinds that sign in), passed on to the capability.</param>
    /// <exception cref="GearsException">The kind isn't known, a required setting is missing, or the credential can't be read.</exception>
    public IStorageProvider CreateStorage(string kind, JsonObject settings, string? credential, IServiceProvider services)
    {
        var (capability, location, credentials) = Open(kind, settings, credential, services);
        return capability.Create(location, credentials, services);
    }

    /// <summary>
    /// Tries a storage: opens it from its location and credential and lists the top of it, so a
    /// wrong folder, bucket or key says so before anything uses it.
    /// </summary>
    /// <param name="kind">The storage kind.</param>
    /// <param name="settings">The location, by its JSON names.</param>
    /// <param name="credential">The credential's Vault name, for kinds that sign in.</param>
    /// <param name="services">Services with <see cref="IConnectorCredentials"/> (for kinds that sign in).</param>
    /// <param name="token">A token to cancel it.</param>
    public async Task<CredentialTestResult> TestStorageAsync(string kind, JsonObject settings, string? credential, IServiceProvider services,
        CancellationToken token = default)
    {
        try
        {
            var storage = CreateStorage(kind, settings, credential, services);
            try
            {
                var page = await storage.ListAsync(null, null, 100, token);
                // Looking up a name that isn't there is what a write does first (an S3 HEAD), which a key may be refused when listing isn't.
                await storage.GetAsync($"/gears-test-{Guid.NewGuid():N}", token);
                var count = page.Entries.Count;
                return CredentialTestResult.Success(count == 0 ? "It's reachable, and empty."
                    : $"It's reachable: {(page.Cursor is null ? "" : "at least ")}{count} item{(count == 1 ? "" : "s")} at the top.");
            }
            finally
            {
                (storage as IDisposable)?.Dispose();
            }
        }
        catch (Exception e) when (e is GearsException or FileStorageException)
        {
            return CredentialTestResult.Failure(e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return CredentialTestResult.Failure($"It couldn't be reached: {e.Message}");
        }
    }

    /// <summary>Makes a storage's location (its folder, its bucket) when it isn't there: for a storage the app manages.</summary>
    /// <returns>Whether it was made: false when it was there already.</returns>
    /// <exception cref="GearsException">The kind isn't known or can't make its locations, or the settings or credential can't be read.</exception>
    public async Task<bool> CreateLocationAsync(string kind, JsonObject settings, string? credential, IServiceProvider services, CancellationToken token = default)
    {
        var (capability, location, credentials) = Open(kind, settings, credential, services);
        if (!capability.CanCreate)
            throw new GearsException(GearsError.Validation, $"{capability.Name} storages are made outside Gears.");
        return await capability.CreateLocationAsync(location, credentials, services, token);
    }

    private (IStorageCapability Capability, object Location, object? Credentials) Open(string kind, JsonObject settings, string? credential, IServiceProvider services)
    {
        var descriptor = StorageKind(kind) ?? throw new GearsException(GearsError.NotFound, $"Gears has no storage kind {kind}: is its connector added to the project?");
        var capability = descriptor.Capability;
        var location = ReadSettings(capability.SettingsType, settings, $"The {descriptor.Name} storage");
        object? credentials = null;
        if (capability.CredentialsType is { } shape)
        {
            if (string.IsNullOrWhiteSpace(credential))
                throw new GearsException(GearsError.Validation, $"{descriptor.Name} storages sign in: name a credential.");
            var reader = services.GetService<IConnectorCredentials>()
                ?? throw new InvalidOperationException("Reading credentials needs IConnectorCredentials in the services.");
            credentials = reader.Get(credential, shape);
        }
        return (capability, location, credentials);
    }

    /// <summary>Whether the credential shape has a test (<see cref="ICredentialTest{TCredentials}"/>).</summary>
    public bool HasTest(string shape) => _tests.ContainsKey(shape);

    /// <summary>Tests a credential from the Vault with its shape's test.</summary>
    /// <param name="shape">The credential's shape.</param>
    /// <param name="credential">The credential's Vault name.</param>
    /// <param name="services">Services with <see cref="IConnectorCredentials"/>.</param>
    /// <param name="token">A token to cancel the test.</param>
    /// <exception cref="GearsException">The shape has no test, or the credential can't be read.</exception>
    public Task<CredentialTestResult> TestAsync(string shape, string credential, IServiceProvider services, CancellationToken token = default)
    {
        var descriptor = Shape(shape) ?? throw new GearsException(GearsError.NotFound, $"Gears has no credential shape {shape}.");
        var test = _tests.GetValueOrDefault(shape) ?? throw new GearsException(GearsError.NotFound, $"{descriptor.Name} credentials have no test.");
        var reader = services.GetService<IConnectorCredentials>()
            ?? throw new InvalidOperationException("Testing a credential needs IConnectorCredentials in the services.");
        return test(reader.Get(credential, descriptor.Type), services, token);
    }

    /// <summary>One page of an options source's values.</summary>
    /// <exception cref="GearsException">
    /// There's no source with the key, or the source failed: what the service it asks refused
    /// (a connector's own exception) comes back as a <see cref="GearsError.Platform"/> error with its message, for the picker to show.
    /// </exception>
    public async Task<OptionsPage> OptionsAsync(string source, OptionsRequest request, IServiceProvider services, CancellationToken token = default)
    {
        var options = _options.GetValueOrDefault(source) ?? throw new GearsException(GearsError.NotFound, $"Gears has no options source {source}.");
        try
        {
            return await options.ListAsync(request, services, token);
        }
        catch (Exception e) when (e is not (GearsException or OperationCanceledException or InvalidOperationException or ArgumentException))
        {
            throw new GearsException(GearsError.Platform, e.Message, e);
        }
    }

    /// <summary>Settings' JSON read into their class, with the <see cref="RequiredAttribute"/> ones checked.</summary>
    /// <exception cref="GearsException">The JSON doesn't fit, or a required one is empty.</exception>
    public static object ReadSettings(Type type, JsonObject settings, string what)
    {
        object read;
        try
        {
            read = settings.Deserialize(type, PipelineJson.Options) ?? Activator.CreateInstance(type)!;
        }
        catch (JsonException e)
        {
            throw new GearsException(GearsError.Validation, $"{what}'s settings can't be read: {e.Message}");
        }
        var missing = type.GetProperties()
            .Where(p => p.GetCustomAttribute<RequiredAttribute>() is not null && p.GetValue(read) is null or "")
            .Select(p => p.GetCustomAttribute<DisplayAttribute>()?.GetName() ?? p.Name)
            .ToList();
        if (missing.Count > 0)
            throw new GearsException(GearsError.Validation, $"{what} needs {string.Join(", ", missing)}.");
        return read;
    }

    private void Scan(Assembly assembly, bool builtIn)
    {
        var connector = builtIn ? null : assembly.GetCustomAttribute<GearsConnectorAttribute>();
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
        }
        List<string> shapes = [], storages = [], options = [], databases = [];
        foreach (var type in types.Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true }))
        {
            if (type.GetCustomAttribute<CredentialShapeAttribute>() is { } shape)
            {
                AddShape(type, shape, connector?.Key);
                shapes.Add(shape.Key);
            }
            if (typeof(IStorageCapability).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            {
                var capability = (IStorageCapability)Activator.CreateInstance(type)!;
                AddStorage(capability, connector?.Key);
                storages.Add(capability.Kind);
            }
            if (typeof(IDatabaseCapability).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            {
                var capability = (IDatabaseCapability)Activator.CreateInstance(type)!;
                AddDatabase(capability, connector?.Key);
                databases.Add(capability.Kind);
            }
            if (type.GetConstructor(Type.EmptyTypes) is not null)
                foreach (var tested in type.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICredentialTest<>)))
                    AddTest(type, tested);
            if (typeof(IConnectorOptions).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            {
                var source = (IConnectorOptions)Activator.CreateInstance(type)!;
                if (_options.TryGetValue(source.Key, out var existing) && existing.GetType() != type)
                    throw new ArgumentException($"Two options sources use the key {source.Key}: {existing.GetType().FullName} and {type.FullName}.");
                _options[source.Key] = source;
                options.Add(source.Key);
            }
        }
        if (connector is null)
            return;
        if (_connectors.TryGetValue(connector.Key, out var other) && other.Assembly != assembly)
            throw new ArgumentException($"Two connectors use the key {connector.Key}: {other.Assembly.GetName().Name} and {assembly.GetName().Name}.");
        var nodeTypes = NodeTypeRegistry.FromAssemblies(assembly).Types.Select(t => t.Key).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
            ?? assembly.GetName().Version?.ToString();
        _connectors[connector.Key] = new ConnectorDescriptor(connector.Key, connector.Name, connector.Description, connector.Icon,
            connector.DocsUrl, version, assembly, shapes, storages, options, nodeTypes, databases);
    }

    private void AddShape(Type type, CredentialShapeAttribute shape, string? connector)
    {
        if (_shapes.TryGetValue(shape.Key, out var existing) && existing.Type != type)
            throw new ArgumentException($"Two credential shapes use the key {shape.Key}: {existing.Type.FullName} and {type.FullName}.");
        // The server signs OAuth 2 credentials in from their fields alone, so a shape's kind and base class must agree.
        var signIn = typeof(OAuth2SignInCredentials).IsAssignableFrom(type);
        var client = typeof(OAuth2ClientCredentialsBase).IsAssignableFrom(type);
        if ((shape.Kind == CredentialKind.OAuth2AuthorizationCode) != signIn)
            throw new ArgumentException(signIn
                ? $"{type.FullName} derives from {nameof(OAuth2SignInCredentials)}, so its kind must be {nameof(CredentialKind.OAuth2AuthorizationCode)}."
                : $"{type.FullName}'s kind is {nameof(CredentialKind.OAuth2AuthorizationCode)}, so it must derive from {nameof(OAuth2SignInCredentials)}.");
        if ((shape.Kind == CredentialKind.OAuth2ClientCredentials) != client)
            throw new ArgumentException(client
                ? $"{type.FullName} derives from {nameof(OAuth2ClientCredentialsBase)}, so its kind must be {nameof(CredentialKind.OAuth2ClientCredentials)}."
                : $"{type.FullName}'s kind is {nameof(CredentialKind.OAuth2ClientCredentials)}, so it must derive from {nameof(OAuth2ClientCredentialsBase)}.");
        var fields = NodeTypeRegistry.FieldsOf(type)
            .Select(f =>
            {
                var property = type.GetProperties().First(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name) == f.Name);
                var field = property.GetCustomAttribute<CredentialFieldAttribute>();
                return new CredentialFieldDescriptor(f.Name, f.Label, f.Type, field?.Secret ?? false, f.Required, field?.Help ?? f.Description, f.Options, f.Default);
            })
            .ToList();
        _shapes[shape.Key] = new CredentialShapeDescriptor(shape.Key, shape.Name, shape.Kind, shape.Description, type, fields, connector);
    }

    private void AddTest(Type type, Type tested)
    {
        var shape = tested.GetGenericArguments()[0];
        // A test of an interface that lists its shapes ([CredentialShapes]) tests each of them.
        var shapes = shape.GetCustomAttribute<CredentialShapeAttribute>() is not null || shape.GetCustomAttribute<CredentialShapesAttribute>() is not null
            ? CredentialJson.ShapeTypesOf(shape) : [];
        if (shapes.Count == 0)
            return;
        var instance = Activator.CreateInstance(type)!;
        var method = tested.GetMethod(nameof(ICredentialTest<object>.TestAsync))!;
        foreach (var each in shapes)
            _tests[each.GetCustomAttribute<CredentialShapeAttribute>()!.Key] = (credentials, services, token) => (Task<CredentialTestResult>)method.Invoke(instance, [credentials, services, token])!;
    }

    private void AddDatabase(IDatabaseCapability capability, string? connector)
    {
        if (_databases.TryGetValue(capability.Kind, out var existing) && existing.Capability.GetType() != capability.GetType())
            throw new ArgumentException($"Two database capabilities use the kind {capability.Kind}: {existing.Capability.GetType().FullName} and {capability.GetType().FullName}.");
        var credentials = capability.CredentialsType is { } shape ? CredentialJson.ShapesOf(shape) : null;
        _databases[capability.Kind] = new DatabaseKindDescriptor(capability.Kind, capability.Name, capability.Description, capability.Provider, credentials,
            NodeTypeRegistry.FieldsOf(capability.SettingsType), connector, capability);
    }

    private void AddStorage(IStorageCapability capability, string? connector)
    {
        if (_storages.TryGetValue(capability.Kind, out var existing) && existing.Capability.GetType() != capability.GetType())
            throw new ArgumentException($"Two storage capabilities use the kind {capability.Kind}: {existing.Capability.GetType().FullName} and {capability.GetType().FullName}.");
        var credentials = capability.CredentialsType is { } shape ? CredentialJson.ShapesOf(shape) : null;
        _storages[capability.Kind] = new StorageKindDescriptor(capability.Kind, capability.Name, capability.Description, credentials,
            NodeTypeRegistry.FieldsOf(capability.SettingsType), connector, capability);
    }
}
