using System.Text.Json.Nodes;

namespace Ternary.Gears.Integrations;

/// <summary>
/// The Worker's integration commands, for what only it can run (a project's own integration):
/// <c>gears-work test-credential &lt;shape&gt; &lt;name&gt;</c> and
/// <c>gears-work options &lt;source&gt; [--settings json] [--filter text] [--cursor c]</c>. Each
/// returns its result as JSON (an <c>error</c> when it fails), as the other commands do.
/// </summary>
public static class IntegrationCommands
{
    /// <summary>The command names.</summary>
    public const string TestCredential = "test-credential", Options = "options";

    /// <summary>Whether a command is one of these.</summary>
    public static bool Handles(string? command) => command is TestCredential or Options;

    /// <summary>Runs one of the commands, with the Worker's services (its vault among them).</summary>
    /// <param name="command">The command.</param>
    /// <param name="args">The Worker's arguments: <c>gears-work</c>, the command, then its own.</param>
    /// <param name="registry">The integrations the Worker has.</param>
    /// <param name="services">The Worker's services.</param>
    /// <param name="token">A token to cancel the command.</param>
    public static async Task<JsonObject> RunAsync(string command, string[] args, IntegrationRegistry registry, IServiceProvider services, CancellationToken token = default)
    {
        try
        {
            switch (command)
            {
                case TestCredential:
                    if (args.Length < 4)
                        return Error("Name the credential: gears-work test-credential <shape> <name>.");
                    var result = await registry.TestAsync(args[2], args[3], services, token);
                    return new JsonObject { ["succeeded"] = result.Succeeded, ["message"] = result.Message };
                case Options:
                    if (args.Length < 3)
                        return Error("Name the options source: gears-work options <source>.");
                    var settings = Option(args, "--settings") is { } json ? JsonNode.Parse(json) as JsonObject ?? [] : [];
                    var page = await registry.OptionsAsync(args[2], new OptionsRequest(settings, Option(args, "--filter"), Option(args, "--cursor")), services, token);
                    return new JsonObject
                    {
                        ["items"] = new JsonArray([.. page.Items.Select(i => (JsonNode)new JsonObject { ["value"] = i.Value, ["label"] = i.Label, ["description"] = i.Description })]),
                        ["cursor"] = page.Cursor
                    };
                default:
                    return Error($"There's no integration command {command}.");
            }
        }
        catch (GearsException e)
        {
            return Error(e.Message);
        }
    }

    /// <summary>A result that failed.</summary>
    public static JsonObject Error(string message) => new() { ["error"] = message };

    private static string? Option(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
