using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>A call to a web hook: its method, headers, query and body.</summary>
public sealed record HookCall(string Method, IReadOnlyDictionary<string, string> Headers, IReadOnlyDictionary<string, string> Query, byte[] Body,
    string? ContentType);

/// <summary>What a web hook answers: a status, and a body (JSON unless the content type says otherwise).</summary>
public sealed record HookAnswer(int Status, JsonNode? Body, string ContentType = "application/json");

/// <summary>
/// Web hooks: a call to <c>/hooks/{environment}/{app}/{path}</c> starts the environment's
/// workflow whose Web hook trigger has that path and method, once the call passes the trigger's
/// check (a secret, a signature or an Api Key). The run's values hold the call; the caller is
/// answered when it's done, at once, or by a Respond node, as the trigger says.
/// </summary>
public sealed class WebHooks(WorkflowService workflows, WorkflowRunner runner, ProjectVault vault, ApiKeyService keys, EnvironmentService environments,
    ILogger<WebHooks> log)
{
    /// <summary>The largest body taken.</summary>
    public const int MaxBody = 1024 * 1024;

    // Not passed on to the run.
    private static readonly HashSet<string> Private = new(StringComparer.OrdinalIgnoreCase) { "Authorization", "Cookie", "Proxy-Authorization" };

    /// <summary>Answers a call to <paramref name="path"/> in <paramref name="environment"/>.</summary>
    /// <exception cref="GearsException">No workflow listens there (404), the call fails its check (401), or too many runs are going (429).</exception>
    public async Task<HookAnswer> CallAsync(GearsProject project, EnvironmentSlug environment, string path, HookCall call, CancellationToken token = default)
    {
        var wanted = Trim(path);
        var (_, definitions) = await workflows.DefinitionsAsync(project, environment, token);
        var found = definitions
            .SelectMany(w => w.Nodes.Where(n => string.Equals(n.Type, "WebHookTrigger", StringComparison.OrdinalIgnoreCase)).Select(n => (Workflow: w, Node: n)))
            .Select(x => (x.Workflow, x.Node, Settings: (WebHookSettings)NodeTypeRegistry.ReadSettings(NodeHost.Standard.Find("WebHookTrigger")!, x.Node.Settings)))
            .Where(x => string.Equals(Trim(x.Settings.Path ?? ""), wanted, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var hook = found.FirstOrDefault(x => x.Settings.Method == HookMethod.Any || string.Equals(x.Settings.Method.ToString(), call.Method, StringComparison.OrdinalIgnoreCase));
        if (hook.Workflow is null)
            throw found.Count > 0
                ? new GearsException(GearsError.NotFound, $"The web hook {wanted} takes {string.Join(", ", found.Select(f => f.Settings.Method.ToString().ToUpperInvariant()))}.")
                : new GearsException(GearsError.NotFound, $"No workflow in {environments.Info(project, environment).Name} has the web hook {wanted}.");

        if (Refused(project, environment, hook.Settings, call) is { } reason)
        {
            log.LogWarning("A call to the web hook {Path} in {Project} ({Environment}) was refused: {Reason}", wanted, project.Slug, environment.Value, reason);
            throw new GearsException(GearsError.Unauthorized, reason);
        }

        var values = Values(call);
        var trigger = $"Web hook {wanted}";
        switch (hook.Settings.Reply)
        {
            case HookReply.AtOnce:
                // Its own run, after the call is answered; its errors are in the run.
                _ = Task.Run(async () =>
                {
                    try { await runner.RunAsync(project, environment, null, hook.Workflow, values, trigger, hook.Node.Id, null, CancellationToken.None); }
                    catch (Exception e) { log.LogWarning(e, "The web hook {Path}'s run couldn't start.", wanted); }
                }, CancellationToken.None);
                return new HookAnswer(202, new JsonObject { ["accepted"] = true });
            case HookReply.RespondNode:
            {
                var reply = new WorkflowReply();
                var run = await runner.RunAsync(project, environment, null, hook.Workflow, values, trigger, hook.Node.Id, reply, token);
                if (reply.Status is { } status)
                    return new HookAnswer(status, reply.Body, reply.ContentType);
                return run.Status == "Failed" ? Failed(run) : new HookAnswer(204, null);
            }
            default:
            {
                var run = await runner.RunAsync(project, environment, null, hook.Workflow, values, trigger, hook.Node.Id, null, token);
                if (run.Status == "Failed")
                    return Failed(run);
                var last = run.Trace?.LastOrDefault(t => t.Items.Count > 0)?.Items[0].State["values"];
                return new HookAnswer(200, last?.DeepClone() ?? new JsonObject());
            }
        }
    }

    private static HookAnswer Failed(WorkflowRunInfo run) => new(500, new JsonObject { ["error"] = run.Error ?? "The run failed.", ["runId"] = run.Id });

    /// <summary>Why the call fails the trigger's check; null when it passes.</summary>
    private string? Refused(GearsProject project, EnvironmentSlug environment, WebHookSettings settings, HookCall call)
    {
        switch (settings.Check)
        {
            case HookCheck.Secret:
            {
                var header = string.IsNullOrWhiteSpace(settings.Header) ? "X-Gears-Secret" : settings.Header.Trim();
                var expected = SecretOf(project, environment, settings);
                if (expected is null)
                    return $"The trigger's secret ({settings.Secret}) has no value in this environment's Vault.";
                return Header(call, header) is { } given && Same(given, expected) ? null : $"The {header} header doesn't hold the secret.";
            }
            case HookCheck.Signature:
            {
                var header = string.IsNullOrWhiteSpace(settings.Header) ? "X-Signature-256" : settings.Header.Trim();
                var secret = SecretOf(project, environment, settings);
                if (secret is null)
                    return $"The trigger's secret ({settings.Secret}) has no value in this environment's Vault.";
                if (Header(call, header) is not { } given)
                    return $"The call has no {header} header.";
                var hash = settings.Algorithm == HookAlgorithm.Sha1
                    ? HMACSHA1.HashData(Encoding.UTF8.GetBytes(secret), call.Body)
                    : HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), call.Body);
                var signature = given.Contains('=') && given.IndexOf('=') < 8 ? given[(given.IndexOf('=') + 1)..] : given;
                return Same(signature.Trim().ToLowerInvariant(), Convert.ToHexStringLower(hash)) || Same(signature.Trim(), Convert.ToBase64String(hash))
                    ? null : $"The {header} signature doesn't match the body.";
            }
            case HookCheck.ApiKey:
            {
                var authorization = Header(call, "Authorization") ?? "";
                var key = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? keys.Validate(authorization["Bearer ".Length..].Trim()) : null;
                return key is not null && key.ProjectId == project.Id && string.Equals(key.Environment, environment.Value, StringComparison.OrdinalIgnoreCase)
                    ? null : "Send one of the project's Api Keys for this environment as Authorization: Bearer ….";
            }
            default:
                return null;
        }
    }

    private string? SecretOf(GearsProject project, EnvironmentSlug environment, WebHookSettings settings)
        => string.IsNullOrWhiteSpace(settings.Secret) ? null : vault.Reveal(project, environment, settings.Secret.Trim()) is { Length: > 0 } value ? value : null;

    private static bool Same(string given, string expected)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    private static string? Header(HookCall call, string name)
        => call.Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The run's values: the call's body (its JSON, or its text), query, headers (not the private ones) and method.</summary>
    private static JsonObject Values(HookCall call)
    {
        var text = Encoding.UTF8.GetString(call.Body);
        JsonNode? body = null;
        if (text.Length > 0)
        {
            try { body = JsonNode.Parse(text); }
            catch (JsonException) { body = JsonValue.Create(text); }
        }
        return new JsonObject
        {
            ["body"] = body,
            ["query"] = new JsonObject([.. call.Query.Select(q => KeyValuePair.Create(q.Key, (JsonNode?)JsonValue.Create(q.Value)))]),
            ["headers"] = new JsonObject([.. call.Headers.Where(h => !Private.Contains(h.Key))
                .Select(h => KeyValuePair.Create(h.Key.ToLowerInvariant(), (JsonNode?)JsonValue.Create(h.Value)))]),
            ["method"] = call.Method.ToUpperInvariant()
        };
    }

    private static string Trim(string path) => path.Trim().Trim('/');
}
