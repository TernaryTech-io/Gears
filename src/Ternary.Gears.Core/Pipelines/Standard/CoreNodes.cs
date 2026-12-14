using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Jint;
using Jint.Runtime;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Connectors;
using Ternary.Gears.Expressions;
using Ternary.Gears.Pipelines.Data;
using Expr = Ternary.Gears.Expressions.Expressions;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>Where nodes write a value: a name, with <c>.</c> reaching inside (<c>customer.name</c>).</summary>
internal static class ValuePaths
{
    /// <summary>Sets the value at <paramref name="path"/>, making the objects on the way; each name matches one that's there ignoring case.</summary>
    public static void Set(JsonObject values, string path, JsonNode? value)
    {
        var names = path.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0)
            return;
        var target = values;
        for (var i = 0; i < names.Length - 1; i++)
        {
            var key = KeyOf(target, names[i]);
            if (target[key] is not JsonObject inner)
                target[key] = inner = new JsonObject();
            target = inner;
        }
        target[KeyOf(target, names[^1])] = value;
    }

    /// <summary>The value at <paramref name="path"/> (<c>body</c>, <c>order.customer</c>), each name ignoring case; null when it isn't there.</summary>
    public static JsonNode? Get(JsonObject values, string path)
    {
        JsonNode? at = values;
        foreach (var name in path.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            at = at is JsonObject o ? o.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;
        return at;
    }

    private static string KeyOf(JsonObject target, string name)
        => target.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Key ?? name;

    /// <summary>Text with <c>{{ }}</c> worked out on the item, as JSON.</summary>
    public static JsonNode? Evaluate(string? text, Func<string, object?> names)
        => string.IsNullOrEmpty(text) ? null : Expr.ToJson(Expr.Evaluate(text, names));

    /// <summary>Text with <c>{{ }}</c> worked out on the item, as text.</summary>
    public static string Text(string? text, Func<string, object?> names)
        => string.IsNullOrEmpty(text) ? string.Empty : Expr.Display(Expr.Evaluate(text, names));
}

/// <summary>One value the Set values node sets.</summary>
public sealed class ValueAssignment
{
    /// <summary>Its name: <c>customer.name</c> reaches inside.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Its value: text, or <c>{{ }}</c> on the item's values (<c>{{ Amount * 100 }}</c>). Empty clears it.</summary>
    public string? Value { get; set; }
}

/// <summary>The Set values node's settings.</summary>
public sealed class SetValuesSettings
{
    [Picks(SettingPicks.Assignments)]
    [Display(Name = "Values", Description = "Each one's name and value: text, or {{ }} on the item's values. customer.name reaches inside.")]
    public List<ValueAssignment> Values { get; set; } = [];

    [Display(Name = "Keep the rest", Description = "Keep the item's other values. Turned off, the item has only the values set here.")]
    public bool KeepOthers { get; set; } = true;
}

/// <summary>
/// Map &amp; Transform: sets values on the item, each from text or an expression on its values (as
/// they were before this node), and keeps or drops the rest.
/// </summary>
[NodeType("Set values", Key = "SetValues", Category = "Transform & Map", Kind = NodeKind.Transform,
    Description = "Sets values on the item from text or {{ }} expressions, and keeps or drops the rest.")]
public sealed class SetValuesNode : Node<SetValuesSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var names = Correction.NamesOf(context.State);
        var values = Settings.KeepOthers ? context.State.Values : new JsonObject();
        foreach (var assignment in Settings.Values.Where(a => !string.IsNullOrWhiteSpace(a.Name)))
        {
            try
            {
                ValuePaths.Set(values, assignment.Name, ValuePaths.Evaluate(assignment.Value, names));
            }
            catch (ExpressionException e)
            {
                return Task.FromResult(Failure($"{assignment.Name}'s value doesn't read: {e.Message}"));
            }
        }
        if (!Settings.KeepOthers)
        {
            context.State.Values.Clear();
            foreach (var (key, value) in values.ToList())
            {
                values.Remove(key);
                context.State.Values[key] = value;
            }
            context.State.Shape = null;
        }
        return Task.FromResult(Success());
    }
}

/// <summary>A Branch node's case: an output, and when items take it.</summary>
public sealed class BranchCase
{
    /// <summary>The output's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>When an item takes it: <c>{{ Amount > 1000 }}</c>.</summary>
    public string? Condition { get; set; }
}

/// <summary>Which cases an item takes.</summary>
public enum BranchMode
{
    /// <summary>The first case that holds (as a switch does).</summary>
    First,
    /// <summary>Every case that holds: a copy of the item leaves by each.</summary>
    All
}

/// <summary>The Branch node's settings.</summary>
public sealed class BranchSettings
{
    [Picks(SettingPicks.Cases)]
    [Display(Name = "Cases", Description = "Each case is an output, with the condition that sends items its way. Items no case takes leave by Otherwise.")]
    public List<BranchCase> Cases { get; set; } = [];

    [Display(Name = "Takes", Description = "The first case that holds, or every one (a copy leaves by each).")]
    public BranchMode Mode { get; set; } = BranchMode.First;
}

/// <summary>
/// Rules &amp; Routing: sends each item along the first of its cases whose condition holds (an if, or a
/// switch), or every one, or Otherwise when none does.
/// </summary>
[NodeType("Branch", Key = "Branch", Category = "Flow", Kind = NodeKind.Flow,
    Description = "Sends each item along the case whose condition holds (if, or switch), or Otherwise.")]
[Outputs(Otherwise)]
[OutputsFrom(nameof(BranchSettings.Cases))]
public sealed class BranchNode : Node<BranchSettings>
{
    public const string Otherwise = "Otherwise";

    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var names = Correction.NamesOf(context.State);
        var taken = new List<string>();
        foreach (var branch in Settings.Cases.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            if (string.IsNullOrWhiteSpace(branch.Condition))
                return Task.FromResult(Failure($"The case {branch.Name} has no condition."));
            try
            {
                if (!Expr.Test(branch.Condition, names))
                    continue;
            }
            catch (ExpressionException e)
            {
                return Task.FromResult(Failure($"The case {branch.Name}'s condition doesn't read: {e.Message}"));
            }
            taken.Add(branch.Name.Trim());
            if (Settings.Mode == BranchMode.First)
                break;
        }
        if (taken.Count == 0)
            return Task.FromResult(Output(Otherwise));
        foreach (var other in taken.Skip(1))
            context.Emit(context.State.Clone(), other);
        return Task.FromResult(Output(taken[0]));
    }
}

/// <summary>The Script node's settings.</summary>
public sealed class ScriptSettings
{
    [Picks(SettingPicks.Script)]
    [Display(Name = "Script", Description = "JavaScript. The item's values are item: change them, or return new ones. gears.log, gears.output(name), gears.fail(message) and gears.emit(values, output) are there too.")]
    public string? Code { get; set; } = "// item holds the item's values: change them, or return new ones.\nitem.checked = true;\n";

    [Picks(SettingPicks.Names)]
    [Display(Name = "Outputs", Description = "Outputs besides Success and Failure, for gears.output(name) and gears.emit(values, name).")]
    public List<string> Outputs { get; set; } = [];

    [Range(1, 30)]
    [Display(Name = "Time limit (s)", Description = "How long it may run for one item.")]
    public int Seconds { get; set; } = 5;
}

/// <summary>
/// Core: runs JavaScript (in Jint, inside Gears) over each item. It can change the item's values
/// or give new ones, send it to an output, fail it, or emit more items. It has a time limit, a
/// memory limit and a cap on statements, and no access to the network, files or .NET.
/// </summary>
[NodeType("Script", Key = "Script", Category = "Code", Kind = NodeKind.Core,
    Description = "Runs JavaScript over each item: change its values, route it, or emit more. Sandboxed, with limits.")]
[OutputsFrom(nameof(ScriptSettings.Outputs))]
public sealed class ScriptNode : Node<ScriptSettings>
{
    /// <summary>The most memory a script may take, in bytes.</summary>
    public const long MemoryLimit = 32 * 1024 * 1024;

    /// <summary>The most statements a script may run for one item.</summary>
    public const int StatementLimit = 5_000_000;

    private const string Fail = "__gears_fail__";

    private const string Prelude = """
        "use strict";
        const gears = Object.freeze({
          log: (...parts) => __log(parts.map(p => typeof p === 'string' ? p : JSON.stringify(p)).join(' ')),
          output: name => { __output(String(name)); },
          fail: message => { __fail(String(message)); throw '__gears_fail__'; },
          emit: (values, output) => { __emit(JSON.stringify(values ?? {}), output == null ? 'Success' : String(output)); },
          run: Object.freeze(JSON.parse(__run))
        });
        const __values = JSON.parse(__item);
        const __result = (function (item, gears) {

        """;

    private const string Ending = """

        })(__values, gears);
        JSON.stringify(__result === undefined ? __values : __result);
        """;

    // Where the script's first line is, in what Jint runs.
    private static readonly int FirstLine = Prelude.Split('\n').Length;

    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (string.IsNullOrWhiteSpace(Settings.Code))
            return Task.FromResult(Failure("The script is empty."));
        var log = new List<string>();
        string? output = null, failed = null;
        var emitted = new List<(JsonObject Values, string Output)>();
        var outputs = new HashSet<string>([NodeOutputs.Success, NodeOutputs.Failure, .. Settings.Outputs.Select(o => o.Trim())], StringComparer.OrdinalIgnoreCase);
        string Known(string name) => outputs.Contains(name) ? outputs.First(o => string.Equals(o, name, StringComparison.OrdinalIgnoreCase))
            : throw new JavaScriptException($"The node has no output {name}: add it to Outputs.");

        // The item's values go in as JSON, as the state has them; what's returned (or left in item) comes back the same way.
        var engine = new Engine(options => options
            .Strict()
            .TimeoutInterval(TimeSpan.FromSeconds(Math.Clamp(Settings.Seconds, 1, 30)))
            .LimitMemory(MemoryLimit)
            .MaxStatements(StatementLimit)
            .LimitRecursion(256)
            .CancellationToken(context.Cancellation));
        engine.SetValue("__item", context.State.Values.ToJsonString());
        engine.SetValue("__run", new JsonObject { ["runId"] = context.RunId.ToString(), ["node"] = context.NodeId, ["pipeline"] = context.Pipeline }.ToJsonString());
        engine.SetValue("__log", new Action<string>(line =>
        {
            if (log.Count < 200)
                log.Add(line.Length > 1000 ? line[..1000] + "…" : line);
            context.Log.LogInformation("Script {Node}: {Line}", context.NodeId, line);
        }));
        engine.SetValue("__output", new Action<string>(name => output = Known(name)));
        engine.SetValue("__fail", new Action<string>(message => failed ??= message));
        engine.SetValue("__emit", new Action<string, string>((json, name) =>
        {
            if (emitted.Count >= 1000)
                throw new JavaScriptException("A script may emit up to 1000 items.");
            emitted.Add((JsonNode.Parse(json) as JsonObject ?? throw new JavaScriptException("gears.emit takes an object."), Known(name)));
        }));

        string? result;
        try
        {
            var value = engine.Evaluate(Prelude + Settings.Code + Ending);
            result = value.IsString() ? value.AsString() : null;
        }
        catch (JavaScriptException e) when (failed is not null && e.Error.IsString() && e.Error.AsString() == Fail)
        {
            return Task.FromResult(Failure(failed));
        }
        catch (JavaScriptException e)
        {
            return Task.FromResult(Failure(failed ?? $"{Where(e.Location.Start.Line)}{e.Message}"));
        }
        catch (Acornima.ParseErrorException e)
        {
            return Task.FromResult(Failure($"{Where(e.LineNumber)}{e.Description}"));
        }
        catch (TimeoutException)
        {
            return Task.FromResult(Failure($"The script ran longer than {Settings.Seconds} s."));
        }
        catch (MemoryLimitExceededException)
        {
            return Task.FromResult(Failure($"The script took more than {MemoryLimit / 1024 / 1024} MB."));
        }
        catch (StatementsCountOverflowException)
        {
            return Task.FromResult(Failure($"The script ran more than {StatementLimit:N0} statements."));
        }
        catch (RecursionDepthOverflowException)
        {
            return Task.FromResult(Failure("The script called itself too deeply."));
        }
        if (failed is not null)
            return Task.FromResult(Failure(failed));

        // What it returned, or item as it left it.
        if (result is not null)
        {
            if (JsonNode.Parse(result) is not JsonObject values)
                return Task.FromResult(Failure("The script returned something other than an object: return the item's new values, or nothing."));
            context.State.Values.Clear();
            foreach (var (key, value) in values.ToList())
            {
                values.Remove(key);
                context.State.Values[key] = value;
            }
        }
        foreach (var (values, to) in emitted)
            context.Emit(WorkState.Of(values), to);
        var message = log.Count == 0 ? null : string.Join('\n', log);
        return Task.FromResult(output is null || output == NodeOutputs.Success ? Success(message)
            : output == NodeOutputs.Failure ? Failure(message ?? "The script sent it to Failure.")
            : Output(output, message));

        static string Where(int line) => line - FirstLine + 1 is > 0 and var at ? $"Line {at}: " : string.Empty;
    }
}

/// <summary>An HTTP request's method.</summary>
public enum RequestMethod { Get, Post, Put, Patch, Delete, Head }

/// <summary>How an HTTP request proves who sends it.</summary>
public enum RequestAuth
{
    None,
    /// <summary><c>Authorization: Bearer</c> with a Vault secret.</summary>
    Bearer,
    /// <summary><c>Authorization: Basic</c> with a user name and a Vault secret as the password.</summary>
    Basic,
    /// <summary>A header of its own (X-Api-Key) with a Vault secret.</summary>
    Header,
    /// <summary>A credential of one of Gears' own shapes: an API key, a user name and password, a bearer token, or OAuth 2.</summary>
    Credential
}

/// <summary>What an HTTP request's body is.</summary>
public enum RequestBody { None, Json, Text }

/// <summary>A name with a value: a header, or a query value.</summary>
public sealed class NamedValue
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Text, or <c>{{ }}</c> on the item's values.</summary>
    public string? Value { get; set; }
}

/// <summary>The HTTP request node's settings.</summary>
public sealed class HttpRequestSettings
{
    [Display(Name = "Method")]
    public RequestMethod Method { get; set; } = RequestMethod.Get;

    [Required, Picks(SettingPicks.Template)]
    [Display(Name = "Address", Description = "https://… with {{ }} on the item's values: https://api.example.com/orders/{{ id }}")]
    public string? Url { get; set; }

    [Picks(SettingPicks.Pairs)]
    [Display(Name = "Query", Description = "Added to the address, each value with {{ }} worked out.")]
    public List<NamedValue> Query { get; set; } = [];

    [Picks(SettingPicks.Pairs)]
    [Display(Name = "Headers", Description = "Each value with {{ }} worked out. Credentials belong in Authentication, from the Vault.")]
    public List<NamedValue> Headers { get; set; } = [];

    [Display(Name = "Body")]
    public RequestBody Body { get; set; } = RequestBody.None;

    [Picks(SettingPicks.Template), ShownWhen(nameof(Body), RequestBody.Json, RequestBody.Text)]
    [Display(Name = "Content", Description = "The body: {\"id\": \"{{ id }}\"}, or {{ order }} for a value as JSON. Empty sends the item's values as JSON.")]
    public string? Content { get; set; }

    [Display(Name = "Authentication")]
    public RequestAuth Auth { get; set; } = RequestAuth.None;

    [Picks(SettingPicks.Secret), ShownWhen(nameof(Auth), RequestAuth.Bearer, RequestAuth.Basic, RequestAuth.Header)]
    [Display(Name = "Secret", Description = "The Vault secret with the token, password or key (each environment has its own value).")]
    public string? Secret { get; set; }

    [ShownWhen(nameof(Auth), RequestAuth.Basic)]
    [Display(Name = "User", Description = "The user name; the secret is the password.")]
    public string? User { get; set; }

    [ShownWhen(nameof(Auth), RequestAuth.Header)]
    [Display(Name = "Header", Description = "The header the secret goes in (X-Api-Key).")]
    public string? Header { get; set; }

    [Picks(SettingPicks.Credential, Kinds = "apiKey,basic,bearer,oauth2Client,oauth2Code"), ShownWhen(nameof(Auth), RequestAuth.Credential)]
    [Display(Name = "Credential", Description = "A Vault credential: an API key, a user name and password, a bearer token, or OAuth 2 (a client, or a sign-in Gears keeps fresh).")]
    public string? Credential { get; set; }

    [Display(Name = "Into", Description = "The value the response goes in: its status, headers and body.")]
    public string Into { get; set; } = "response";

    [Display(Name = "Fail on an error status", Description = "A status outside 200–299 sends the item to Failure (with the response kept).")]
    public bool FailOnError { get; set; } = true;

    [Range(1, 120)]
    [Display(Name = "Timeout (s)")]
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>
/// External Connections: calls another system's HTTP API, with credentials from the Vault, and
/// keeps its response in a value. An Execute step sends only GET and HEAD, and shows what the
/// other methods would send.
/// </summary>
[NodeType("HTTP request", Key = "HttpRequest", Category = "Connections", Kind = NodeKind.App,
    Description = "Calls an HTTP API, with credentials from the Vault, and keeps its response.")]
public sealed class HttpRequestNode(IGearsSecrets? secrets = null, NodeRunOptions? options = null, IHttpClientFactory? clients = null) : Node<HttpRequestSettings>
{
    /// <summary>The named client it asks <see cref="IHttpClientFactory"/> for.</summary>
    public const string ClientName = "Gears.HttpRequest";

    /// <summary>The largest response body it reads, in bytes.</summary>
    public const int MaxBody = 5 * 1024 * 1024;

    private static readonly HttpClient Shared = new() { Timeout = Timeout.InfiniteTimeSpan };

    // Headers a trace never shows.
    private static readonly HashSet<string> Hidden = new(["Authorization", "Proxy-Authorization", "Cookie"], StringComparer.OrdinalIgnoreCase);

    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var names = Correction.NamesOf(context.State);
        HttpRequestMessage request;
        string? body;
        try
        {
            (request, body) = Build(context.State.Values, names);
        }
        catch (ExpressionException e)
        {
            return Failure($"The request doesn't read: {e.Message}");
        }
        catch (RequestException e)
        {
            return Failure(e.Message);
        }
        using (request)
        {
            if (Settings.Auth == RequestAuth.Credential)
            {
                try
                {
                    await SignInAsync(request, context.Cancellation);
                }
                catch (RequestException e)
                {
                    return Failure(e.Message);
                }
            }
            var into = string.IsNullOrWhiteSpace(Settings.Into) ? "response" : Settings.Into.Trim();
            if (options?.DryRun == true && Settings.Method is not (RequestMethod.Get or RequestMethod.Head))
            {
                ValuePaths.Set(context.State.Values, into, new JsonObject
                {
                    ["sent"] = false,
                    ["request"] = new JsonObject
                    {
                        ["method"] = request.Method.Method,
                        ["url"] = request.RequestUri!.ToString(),
                        ["headers"] = HeadersOf(request.Headers, request.Content?.Headers, Settings.Auth == RequestAuth.Header ? Settings.Header : null),
                        ["body"] = body
                    }
                });
                return Success($"Not sent: an Execute step sends only GET and HEAD requests. A run sends this {request.Method.Method}.");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.Cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(Settings.TimeoutSeconds, 1, 120)));
            var client = clients?.CreateClient(ClientName) ?? Shared;
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;
                var (content, tooBig) = await ReadAsync(response, timeout.Token);
                if (tooBig)
                    return Failure($"{Describe(request)} answered with more than {MaxBody / 1024 / 1024} MB.");
                ValuePaths.Set(context.State.Values, into, new JsonObject
                {
                    ["status"] = status,
                    ["ok"] = response.IsSuccessStatusCode,
                    ["headers"] = HeadersOf(response.Headers, response.Content.Headers, null),
                    ["body"] = content
                });
                return !response.IsSuccessStatusCode && Settings.FailOnError
                    ? Failure($"{Describe(request)} answered {status} {response.ReasonPhrase}.")
                    : Success();
            }
            catch (OperationCanceledException) when (!context.Cancellation.IsCancellationRequested)
            {
                return Failure($"{Describe(request)} didn't answer within {Settings.TimeoutSeconds} s.");
            }
            catch (HttpRequestException e)
            {
                return Failure($"{Describe(request)} couldn't be reached: {e.Message}");
            }
        }
    }

    private (HttpRequestMessage Request, string? Body) Build(JsonObject values, Func<string, object?> names)
    {
        var address = ValuePaths.Text(Settings.Url, names).Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new RequestException(string.IsNullOrEmpty(address) ? "The request has no address." : $"{address} isn't an http or https address.");
        var query = Settings.Query.Where(q => !string.IsNullOrWhiteSpace(q.Name))
            .Select(q => $"{Uri.EscapeDataString(q.Name.Trim())}={Uri.EscapeDataString(ValuePaths.Text(q.Value, names))}").ToList();
        if (query.Count > 0)
            uri = new UriBuilder(uri) { Query = string.Join('&', new[] { uri.Query.TrimStart('?') }.Where(q => q.Length > 0).Concat(query)) }.Uri;

        var request = new HttpRequestMessage(new HttpMethod(Settings.Method.ToString().ToUpperInvariant()), uri);
        string? body = null;
        if (Settings.Body != RequestBody.None && Settings.Method is not (RequestMethod.Get or RequestMethod.Head))
        {
            if (Settings.Body == RequestBody.Json)
            {
                // Text (a JSON template) goes as it is; one expression's value goes as JSON.
                body = string.IsNullOrWhiteSpace(Settings.Content) ? values.ToJsonString()
                    : Expr.Evaluate(Settings.Content, names) is var value && value is string text ? text : Expr.ToJson(value)?.ToJsonString() ?? "null";
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }
            else
            {
                body = ValuePaths.Text(Settings.Content, names);
                request.Content = new StringContent(body, Encoding.UTF8, "text/plain");
            }
        }
        foreach (var header in Settings.Headers.Where(h => !string.IsNullOrWhiteSpace(h.Name)))
        {
            var name = header.Name.Trim();
            var value = ValuePaths.Text(header.Value, names);
            if (!request.Headers.TryAddWithoutValidation(name, value))
            {
                if (request.Content is null)
                    throw new RequestException($"The header {name} goes with a body, and the request has none.");
                request.Content.Headers.Remove(name);
                request.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }
        Authenticate(request);
        return (request, body);
    }

    /// <summary>Signs the request in with a credential of one of Gears' own shapes; an OAuth 2 client gets (and keeps) its token here.</summary>
    private async Task SignInAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(Settings.Credential))
            throw new RequestException("Credential authentication needs a credential.");
        if (secrets is null)
            throw new RequestException("This host has no Vault to read the credential from.");
        var name = Settings.Credential.Trim();
        try
        {
            var value = secrets.Reveal(name) ?? throw new RequestException($"The Vault secret {name} has no value in this environment.");
            var shape = (CredentialJson.ShapeIn(value) is { } key ? ConnectorRegistry.BuiltIn.Shape(key) : null)
                ?? throw new RequestException($"{name} isn't a credential of one of Gears' own shapes (API key, user name and password, bearer token, OAuth 2).");
            var credentials = CredentialJson.Read(name, value, shape.Type);
            if (credentials is OAuth2Credentials oauth)
                await OAuth2Authentication.Shared.ApplyAsync(request, oauth, token);
            else
                await BuiltInAuthentication.Instance.ApplyAsync(request, credentials, token);
        }
        catch (Exception e) when (e is GearsException or OAuth2Exception or HttpRequestException)
        {
            throw new RequestException(e is HttpRequestException ? $"{name}'s token couldn't be got: {e.Message}" : e.Message);
        }
    }

    private void Authenticate(HttpRequestMessage request)
    {
        if (Settings.Auth is RequestAuth.None or RequestAuth.Credential)
            return;
        if (string.IsNullOrWhiteSpace(Settings.Secret))
            throw new RequestException($"{Settings.Auth} authentication needs a Vault secret.");
        if (secrets is null)
            throw new RequestException("This host has no Vault to read the secret from.");
        string secret;
        try
        {
            secret = secrets.Reveal(Settings.Secret.Trim()) is { Length: > 0 } value ? value
                : throw new RequestException($"The Vault secret {Settings.Secret} has no value in this environment.");
        }
        catch (GearsException e)
        {
            throw new RequestException(e.Message);
        }
        switch (Settings.Auth)
        {
            case RequestAuth.Bearer:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                break;
            case RequestAuth.Basic:
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Settings.User}:{secret}")));
                break;
            case RequestAuth.Header:
                if (string.IsNullOrWhiteSpace(Settings.Header))
                    throw new RequestException("Header authentication needs the header's name.");
                request.Headers.Remove(Settings.Header.Trim());
                request.Headers.TryAddWithoutValidation(Settings.Header.Trim(), secret);
                break;
        }
    }

    private static async Task<(JsonNode? Body, bool TooBig)> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > MaxBody)
            return (null, true);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBody)
                return (null, true);
        }
        if (buffer.Length == 0)
            return (null, false);
        var charset = response.Content.Headers.ContentType?.CharSet;
        Encoding encoding;
        try { encoding = charset is { Length: > 0 } ? Encoding.GetEncoding(charset.Trim('"')) : Encoding.UTF8; }
        catch (ArgumentException) { encoding = Encoding.UTF8; }
        var text = encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        if (response.Content.Headers.ContentType?.MediaType is { } type && type.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try { return (JsonNode.Parse(text), false); }
            catch (System.Text.Json.JsonException) { }
        }
        return (JsonValue.Create(text), false);
    }

    private static JsonObject HeadersOf(HttpHeaders headers, HttpHeaders? content, string? secretHeader)
    {
        var all = new JsonObject();
        foreach (var (name, values) in headers.Concat(content ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>()))
            if (!Hidden.Contains(name) && !string.Equals(name, secretHeader, StringComparison.OrdinalIgnoreCase))
                all[name.ToLowerInvariant()] = string.Join(", ", values);
        return all;
    }

    private static string Describe(HttpRequestMessage request) => $"{request.Method.Method} {request.RequestUri!.GetLeftPart(UriPartial.Path)}";

    private sealed class RequestException(string message) : Exception(message);
}
