using Ternary.Gears.Connectors;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// What a new connector has: the <c>gears-connector</c> template's options
/// (<see cref="ProjectWorkspace.ConnectorFiles"/>, <c>gears connectors new</c>).
/// </summary>
/// <param name="Auth">How it signs in to its service (<see cref="AuthKinds"/>); <c>none</c> for node types only, with no service.</param>
/// <param name="Storage">A storage kind: a connected storage, and a drive in the File Explorer. It brings a folder picker with it.</param>
/// <param name="Options">A pick list for settings (a folder picker).</param>
/// <param name="Nodes">An example node type.</param>
/// <param name="Tests">A test project, which <c>gears build</c> runs.</param>
/// <param name="Database">A database kind: a Database Data Source whose connection the service resolves.</param>
public sealed record ConnectorTemplateOptions(string Auth = "custom", bool Storage = false, bool Options = false, bool Nodes = true, bool Tests = true,
    bool Database = false)
{
    /// <summary>The ways a connector can sign in: <c>none</c>, then the credential kinds the template writes.</summary>
    public static IReadOnlyList<string> AuthKinds { get; } = ["none", "apikey", "basic", "bearer", "custom", "oauth2-client", "oauth2-code"];

    /// <summary>A plain node project: node types, with no service to sign in to, and no tests.</summary>
    public static ConnectorTemplateOptions NodesOnly { get; } = new("none", Tests: false);

    /// <summary>Whether it talks to an outside service (it has credentials and a client).</summary>
    public bool HasService => !string.Equals(Auth, "none", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why these options don't go together; none when they do.</summary>
    public IEnumerable<string> Problems()
    {
        if (!AuthKinds.Contains(Auth, StringComparer.OrdinalIgnoreCase))
            yield return $"A connector signs in with one of {string.Join(", ", AuthKinds)}, not {Auth}.";
        else if (!HasService && (Storage || Options || Database))
            yield return "A storage, a picker or a database comes from a service: pick how the connector signs in to it (--auth).";
        else if (!HasService && !Nodes)
            yield return "With no service and no node types it would be empty: keep the nodes, or pick how it signs in (--auth).";
    }

    /// <summary>The template's parameters for a connector named <paramref name="name"/>: its key, then these options.</summary>
    public Dictionary<string, string> Parameters(string name) => new()
    {
        ["connectorKey"] = GearsConnectorAttribute.KeyOf(name),
        ["auth"] = Auth.ToLowerInvariant(),
        ["storage"] = Bool(Storage),
        ["options"] = Bool(Options),
        ["nodes"] = Bool(Nodes),
        ["tests"] = Bool(Tests),
        ["database"] = Bool(Database)
    };

    private static string Bool(bool value) => value ? "true" : "false";
}
