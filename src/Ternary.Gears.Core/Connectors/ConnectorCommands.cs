using System.Text.Json.Nodes;

namespace Ternary.Gears.Connectors;

/// <summary>
/// The Worker's connector commands, for what only it can run (a project's own connector):
/// <list type="bullet">
/// <item><c>gears-work test-credential &lt;shape&gt; &lt;name&gt;</c>;</item>
/// <item><c>gears-work options &lt;source&gt; [--settings json] [--filter text] [--cursor c]</c>;</item>
/// <item><c>gears-work test-storage &lt;kind&gt; --settings json [--credential name]</c>;</item>
/// <item><c>gears-work create-storage &lt;kind&gt; --settings json [--credential name]</c>;</item>
/// <item><c>gears-work resolve-database &lt;kind&gt; --settings json [--credential name]</c>: the connection string and its expiry.</item>
/// </list>
/// Each returns its result as JSON (an <c>error</c> when it fails), as the other commands do.
/// </summary>
public static class ConnectorCommands
{
    /// <summary>The command names.</summary>
    public const string TestCredential = "test-credential", Options = "options", TestStorage = "test-storage", CreateStorage = "create-storage",
        ResolveDatabase = "resolve-database";

    /// <summary>Whether a command is one of these.</summary>
    public static bool Handles(string? command) => command is TestCredential or Options or TestStorage or CreateStorage or ResolveDatabase;

    /// <summary>Runs one of the commands, with the Worker's services (its vault among them).</summary>
    /// <param name="command">The command.</param>
    /// <param name="args">The Worker's arguments: <c>gears-work</c>, the command, then its own.</param>
    /// <param name="registry">The connectors the Worker has.</param>
    /// <param name="services">The Worker's services.</param>
    /// <param name="token">A token to cancel the command.</param>
    public static async Task<JsonObject> RunAsync(string command, string[] args, ConnectorRegistry registry, IServiceProvider services, CancellationToken token = default)
    {
        try
        {
            switch (command)
            {
                case TestCredential:
                    if (args.Length < 4)
                        return Error("Name the credential: gears-work test-credential <shape> <name>.");
                    var result = await registry.TestAsync(args[2], args[3], services, token);
                    var answer = new JsonObject { ["succeeded"] = result.Succeeded, ["message"] = result.Message };
                    if (result.Fill is { Count: > 0 } fill)
                        answer["fill"] = new JsonObject([.. fill.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))]);
                    return answer;
                case Options:
                    if (args.Length < 3)
                        return Error("Name the options source: gears-work options <source>.");
                    var settings = Settings(args);
                    var page = await registry.OptionsAsync(args[2], new OptionsRequest(settings, Option(args, "--filter"), Option(args, "--cursor")), services, token);
                    return new JsonObject
                    {
                        ["items"] = new JsonArray([.. page.Items.Select(i => (JsonNode)new JsonObject { ["value"] = i.Value, ["label"] = i.Label, ["description"] = i.Description })]),
                        ["cursor"] = page.Cursor
                    };
                case TestStorage:
                    if (args.Length < 3)
                        return Error("Name the storage kind: gears-work test-storage <kind> --settings <json>.");
                    var tested = await registry.TestStorageAsync(args[2], Settings(args), Option(args, "--credential"), services, token);
                    return new JsonObject { ["succeeded"] = tested.Succeeded, ["message"] = tested.Message };
                case CreateStorage:
                    if (args.Length < 3)
                        return Error("Name the storage kind: gears-work create-storage <kind> --settings <json>.");
                    var made = await registry.CreateLocationAsync(args[2], Settings(args), Option(args, "--credential"), services, token);
                    return new JsonObject { ["created"] = made };
                case ResolveDatabase:
                    if (args.Length < 3)
                        return Error("Name the database kind: gears-work resolve-database <kind> --settings <json>.");
                    var resolved = await registry.ResolveDatabaseAsync(args[2], Settings(args), Option(args, "--credential"), services, token);
                    return new JsonObject { ["connectionString"] = resolved.ConnectionString, ["expiresAt"] = resolved.ExpiresAt };
                default:
                    return Error($"There's no connector command {command}.");
            }
        }
        catch (GearsException e)
        {
            return Error(e.Message);
        }
        catch (Ternary.Data.StorageNotSupportedException e)
        {
            return Error(e.Message);
        }
    }

    /// <summary>A result that failed.</summary>
    public static JsonObject Error(string message) => new() { ["error"] = message };

    private static JsonObject Settings(string[] args) => Option(args, "--settings") is { } json ? JsonNode.Parse(json) as JsonObject ?? [] : [];

    private static string? Option(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
