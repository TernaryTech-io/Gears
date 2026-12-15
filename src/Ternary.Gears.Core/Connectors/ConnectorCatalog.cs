using Ternary.Data;
using System.Reflection;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Connectors;

/// <summary>A credential shape, as the catalog and the Studio know it.</summary>
/// <param name="Key">Its key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">How it signs in.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Fields">Its form.</param>
/// <param name="Connector">The connector it's from; null for Gears' own.</param>
/// <param name="Testable">Whether it has a credential test (the Studio's Test button).</param>
public sealed record CredentialShapeInfo(string Key, string Name, CredentialKind Kind, string? Description,
    IReadOnlyList<CredentialFieldDescriptor> Fields, string? Connector, bool Testable);

/// <summary>A storage kind, as the catalog and the Studio know it.</summary>
/// <param name="Kind">Its key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Credentials">The keys of the credential shapes it signs in with, separated by commas (most take one); null for none.</param>
/// <param name="Settings">Its location's form.</param>
/// <param name="Connector">The connector it's from; null for Gears' own.</param>
/// <param name="Creatable">Whether Gears can make its locations (a managed storage's folder or bucket).</param>
public sealed record StorageKindInfo(string Kind, string Name, string? Description, string? Credentials,
    IReadOnlyList<NodeSettingField> Settings, string? Connector, bool Creatable = false);

/// <summary>A database kind, as the catalog and the Studio know it.</summary>
/// <param name="Kind">Its key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Provider">The provider its connections are for.</param>
/// <param name="Credentials">The keys of the credential shapes it signs in with, separated by commas (most take one); null for none.</param>
/// <param name="Settings">Its settings' form.</param>
/// <param name="Connector">The connector it's from.</param>
public sealed record DatabaseKindInfo(string Kind, string Name, string? Description, DataSourceProvider Provider, string? Credentials,
    IReadOnlyList<NodeSettingField> Settings, string? Connector);

/// <summary>A connector, as a Worker describes it and the catalog keeps it.</summary>
/// <param name="Key">Its key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="DocsUrl">The outside system's documentation.</param>
/// <param name="Version">Its version.</param>
/// <param name="Assembly">Its assembly's name.</param>
/// <param name="Credentials">Its credential shapes.</param>
/// <param name="Storages">Its storage kinds.</param>
/// <param name="Options">Its options sources' keys.</param>
/// <param name="NodeTypes">Its node types' keys.</param>
/// <param name="Shipped">Whether it ships with Gears (so the server can run it).</param>
/// <param name="Databases">Its database kinds; null in catalogs from before them.</param>
/// <param name="Installed">Whether it's a connector installed for the install that this environment uses (so the server runs it).</param>
public sealed record ConnectorInfo(string Key, string Name, string? Description, string? Icon, string? DocsUrl, string? Version, string Assembly,
    IReadOnlyList<CredentialShapeInfo> Credentials, IReadOnlyList<StorageKindInfo> Storages, IReadOnlyList<string> Options,
    IReadOnlyList<string> NodeTypes, bool Shipped = false, IReadOnlyList<DatabaseKindInfo>? Databases = null, bool Installed = false);

/// <summary>What Gears knows of connectors, as JSON-ready records: what a Worker describes, and what the server knows itself.</summary>
public static class ConnectorCatalog
{
    /// <summary>The connectors in a registry.</summary>
    public static IReadOnlyList<ConnectorInfo> Describe(ConnectorRegistry registry)
        => [.. registry.Connectors.OrderBy(i => i.Key, StringComparer.OrdinalIgnoreCase).Select(i => new ConnectorInfo(
            i.Key, i.Name, i.Description, i.Icon, i.DocsUrl, i.Version, i.Assembly.GetName().Name ?? "",
            [.. i.Credentials.Select(registry.Shape).OfType<CredentialShapeDescriptor>().Select(s => Shape(registry, s))],
            [.. i.Storages.Select(registry.StorageKind).OfType<StorageKindDescriptor>().Select(Storage)],
            i.Options, i.NodeTypes, ShippedConnectors.Assemblies.Contains(i.Assembly),
            [.. i.Databases.Select(registry.DatabaseKind).OfType<DatabaseKindDescriptor>().Select(Database)]))];

    /// <summary>Gears' own credential shapes (API key, Basic, Bearer).</summary>
    public static IReadOnlyList<CredentialShapeInfo> BuiltInShapes
        => [.. ConnectorRegistry.BuiltIn.CredentialShapes.OrderBy(s => s.Key).Select(s => Shape(ConnectorRegistry.BuiltIn, s))];

    /// <summary>Gears' own storage kinds (folders and shares).</summary>
    public static IReadOnlyList<StorageKindInfo> BuiltInStorages
        => [.. ConnectorRegistry.BuiltIn.StorageKinds.OrderBy(k => k.Kind).Select(Storage)];

    /// <summary>A shape's record.</summary>
    public static CredentialShapeInfo Shape(ConnectorRegistry registry, CredentialShapeDescriptor shape)
        => new(shape.Key, shape.Name, shape.Kind, shape.Description, shape.Fields, shape.Connector, registry.HasTest(shape.Key));

    /// <summary>A database kind's record.</summary>
    public static DatabaseKindInfo Database(DatabaseKindDescriptor kind)
        => new(kind.Kind, kind.Name, kind.Description, kind.Provider, kind.Credentials, kind.Settings, kind.Connector);

    /// <summary>A storage kind's record.</summary>
    public static StorageKindInfo Storage(StorageKindDescriptor kind)
        => new(kind.Kind, kind.Name, kind.Description, kind.Credentials, kind.Settings, kind.Connector, kind.Capability.CanCreate);
}

/// <summary>
/// The connectors that ship with Gears (S3): the server registers their assemblies when it
/// starts, before anything uses the standard node types, so workflows on the server, the
/// palette's built-ins and the Studio's credential tests have them without a Worker. A project's
/// Worker has them as a package beside the engine.
/// </summary>
public static class ShippedConnectors
{
    private static readonly List<Assembly> List = [];
    private static readonly Lock Gate = new();

    /// <summary>The shipped connectors' assemblies.</summary>
    public static IReadOnlyList<Assembly> Assemblies
    {
        get
        {
            lock (Gate)
                return [.. List];
        }
    }

    /// <summary>Adds a connector's assembly (once).</summary>
    public static void Add(Assembly assembly)
    {
        lock (Gate)
            if (!List.Contains(assembly))
                List.Add(assembly);
    }

    /// <summary>The engine's assembly and the shipped connectors': where the standard node types are.</summary>
    public static IReadOnlyList<Assembly> WithEngine => [typeof(PipelineRuntime).Assembly, .. Assemblies];

    /// <summary>A registry of the shipped connectors (and the built-ins).</summary>
    public static ConnectorRegistry Registry() => ConnectorRegistry.FromAssemblies(Assemblies);
}
