using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Cli;

/// <summary>A failed call to the Gears server: its message, error code and body.</summary>
public sealed class GearsApiException(int status, string code, string message, JsonElement? body) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public JsonElement? Body { get; } = body;
}

public sealed record Me(string Id, string Email, string Name, bool IsAdmin);
public sealed record ProjectInfo(string Id, string Name, string Slug, string RootNamespace, string Provider, string Role);
public sealed record RepositoryInfo(bool Exists, string? Head, string Slug, string RootNamespace, string Provider);
public sealed record ModelIssue(string Path, string Message);
public sealed record ModelChange(string Risk, string Target, string Description);
public sealed record CheckResult(List<ModelIssue> Issues, List<string> Unsupported, List<ModelChange> Changes, bool NeedsConfirmation, bool CanSave);
public sealed record BuildRun(string Id, string Title, string Status, string? Commit, string? Log);
public sealed record SourceFile(string Path, string Content);

/// <summary>What a push came back with.</summary>
/// <param name="Run">The run it started, when accepted.</param>
/// <param name="Changes">The changes it found.</param>
/// <param name="NothingToPush">There were no new commits.</param>
public sealed record PushResponse(BuildRun? Run, List<ModelChange> Changes, bool NothingToPush);
public sealed record NodeSetting(string Name, string Type, string Label, string? Description, bool Required);
public sealed record NodeType(string Key, string Name, string? Category, string? Description, string Gather, bool ChangesShape, List<string> Outputs, List<NodeSetting> Settings, string? Assembly);
public sealed record PipelineProblem(string Severity, string Path, string Message);
public sealed record PipelineChecks(string Name, List<PipelineProblem> Issues);
public sealed record NodeCatalog(string? Commit, bool Described, DateTime? Since, List<NodeType> NodeTypes, List<PipelineChecks> Pipelines, List<JsonElement> Unreadable);
public sealed record NodeTemplate(string Name, List<SourceFile> Files);

/// <summary>A device sign-in (<c>gears login --device</c>): the code to show, where to enter it, and how often to ask.</summary>
public sealed record CliDevice(string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, int Interval, int ExpiresIn);

/// <summary>Where <c>gears login</c> sends people: the Studio's approval pages (in Development, Vite's server).</summary>
public sealed record CliPages(string AuthorizeUrl, string DeviceUrl);

/// <summary>The access token <c>gears login</c> got, and whose it is.</summary>
public sealed record CliToken(string Token, string Email, string Name, DateTime? Expires);

/// <summary>A new connector's parts (<c>gears connectors new</c>): how it signs in, and whether it has a storage, a picker, nodes, tests and a database kind.</summary>
public sealed record ConnectorOptions(string Auth = "custom", bool Storage = false, bool Options = false, bool Nodes = true, bool Tests = true, bool Database = false);

/// <summary>The Gears server API the CLI uses, authenticated with a personal access token (none for <c>gears login</c>'s own calls).</summary>
public sealed class GearsClient : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly HttpClient _http;

    /// <summary>A client for <paramref name="server"/>. Tests pass a <paramref name="http"/> client for an in-memory server.</summary>
    public GearsClient(Uri server, string token, HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.BaseAddress ??= server;
        _http.Timeout = TimeSpan.FromMinutes(10);
        if (!string.IsNullOrEmpty(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    /// <summary>The Studio's approval pages, or <see langword="null"/> from a server older than them.</summary>
    public async Task<CliPages?> CliPagesAsync(CancellationToken token = default)
    {
        try
        {
            return await Get<CliPages>("api/cli", token);
        }
        catch (GearsApiException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    /// <summary>Starts a device sign-in.</summary>
    public Task<CliDevice> StartDeviceAsync(string name, CancellationToken token = default)
        => Send<CliDevice>(HttpMethod.Post, "api/cli/device", JsonContent.Create(new { name }, options: Json), token);

    /// <summary>
    /// Trades a browser sign-in's code (with its PKCE verifier and address) or a device code for
    /// an access token. Until a device code is approved this throws <see cref="GearsApiException"/>
    /// with <c>authorization_pending</c> or <c>slow_down</c>.
    /// </summary>
    public Task<CliToken> CliTokenAsync(string? code, string? codeVerifier, string? redirectUri, string? deviceCode, CancellationToken token = default)
        => Send<CliToken>(HttpMethod.Post, "api/cli/token", JsonContent.Create(new { code, codeVerifier, redirectUri, deviceCode }, options: Json), token);

    public Task<Me> MeAsync(CancellationToken token = default) => Get<Me>("api/auth/me", token);

    public Task<List<ProjectInfo>> ProjectsAsync(CancellationToken token = default) => Get<List<ProjectInfo>>("api/projects", token);

    public Task<RepositoryInfo> RepositoryAsync(string project, CancellationToken token = default) => Get<RepositoryInfo>($"api/projects/{project}/repository", token);

    public Task<BuildRun> BuildRunAsync(string project, string run, CancellationToken token = default) => Get<BuildRun>($"api/projects/{project}/builds/{run}", token);

    /// <summary>Downloads a bundle of the commits after <paramref name="since"/> (all when null) to <paramref name="file"/>.</summary>
    /// <returns>The server's head, or <see langword="null"/> when there's nothing new.</returns>
    public async Task<string?> DownloadBundleAsync(string project, string? since, string file, CancellationToken token = default)
    {
        using var response = await _http.GetAsync($"api/projects/{project}/repository/bundle{(since is null ? "" : $"?since={since}")}", HttpCompletionOption.ResponseHeadersRead, token);
        await EnsureSuccess(response, token);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        await using (var target = File.Create(file))
            await response.Content.CopyToAsync(target, token);
        return response.Headers.TryGetValues("X-Gears-Head", out var head) ? head.First() : null;
    }

    public Task<CheckResult> CheckAsync(string project, IEnumerable<SourceFile> files, IEnumerable<string> renames, CancellationToken token = default)
        => Send<CheckResult>(HttpMethod.Post, $"api/projects/{project}/repository/check", JsonContent.Create(new { files, renames }, options: Json), token);

    /// <summary>Pushes a bundle built on <paramref name="baseCommit"/>.</summary>
    public async Task<PushResponse> PushAsync(string project, string file, string baseCommit, bool confirmed, IEnumerable<string> renames, string? message, CancellationToken token = default)
    {
        var query = $"base={baseCommit}&confirmed={(confirmed ? "true" : "false")}"
            + (string.IsNullOrWhiteSpace(message) ? "" : $"&message={Uri.EscapeDataString(message)}")
            + string.Concat(renames.Select(r => $"&rename={Uri.EscapeDataString(r)}"));
        await using var stream = File.OpenRead(file);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-git-bundle");
        var body = await Send<JsonElement>(HttpMethod.Post, $"api/projects/{project}/repository/push?{query}", content, token);
        if (body.TryGetProperty("nothingToPush", out var nothing) && nothing.GetBoolean())
            return new PushResponse(null, [], true);
        return new PushResponse(body.GetProperty("run").Deserialize<BuildRun>(Json), body.GetProperty("changes").Deserialize<List<ModelChange>>(Json) ?? [], false);
    }

    /// <summary>The node types an environment's commit was built with (the Worker's catalog).</summary>
    public Task<NodeCatalog> NodesAsync(string project, string environment, CancellationToken token = default)
        => Get<NodeCatalog>($"api/projects/{project}/nodes?environment={Uri.EscapeDataString(environment)}", token);

    /// <summary>Has the server build the head of Development and list its Worker's node types.</summary>
    public async Task<BuildRun> RefreshNodesAsync(string project, CancellationToken token = default)
        => (await Send<JsonElement>(HttpMethod.Post, $"api/projects/{project}/nodes/refresh", null, token)).GetProperty("run").Deserialize<BuildRun>(Json)!;

    /// <summary>A new node project's files: node types only (the server's gears-connector template).</summary>
    public Task<NodeTemplate> NodeTemplateAsync(string project, string name, CancellationToken token = default)
        => Get<NodeTemplate>($"api/projects/{project}/nodes/template?name={Uri.EscapeDataString(name)}", token);

    /// <summary>A new connector's files, with the parts <paramref name="options"/> ask for (the server's gears-connector template).</summary>
    public Task<NodeTemplate> ConnectorTemplateAsync(string project, string name, ConnectorOptions options, CancellationToken token = default)
        => Get<NodeTemplate>($"api/projects/{project}/connectors/template?name={Uri.EscapeDataString(name)}&auth={Uri.EscapeDataString(options.Auth)}"
            + $"&storage={Flag(options.Storage)}&options={Flag(options.Options)}&nodes={Flag(options.Nodes)}&tests={Flag(options.Tests)}&database={Flag(options.Database)}", token);

    /// <summary>What an environment can use: Gears' own credential shapes and storage kinds, and its connectors.</summary>
    public Task<JsonElement> ConnectorsAsync(string project, string environment, CancellationToken token = default)
        => Get<JsonElement>($"api/projects/{project}/environments/{Uri.EscapeDataString(environment)}/connectors", token);

    private static string Flag(bool value) => value ? "true" : "false";

    public async Task<BuildRun> UpdateDevelopmentAsync(string project, CancellationToken token = default)
        => (await Send<JsonElement>(HttpMethod.Post, $"api/projects/{project}/environments/development/update", null, token)).GetProperty("run").Deserialize<BuildRun>(Json)!;

    private Task<T> Get<T>(string path, CancellationToken token) => Send<T>(HttpMethod.Get, path, null, token);

    private async Task<T> Send<T>(HttpMethod method, string path, HttpContent? content, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, token);
        }
        catch (HttpRequestException ex)
        {
            throw new GearsApiException(0, "unreachable", $"The Gears server at {_http.BaseAddress} can't be reached: {ex.Message}", null);
        }
        using (response)
        {
            await EnsureSuccess(response, token);
            return (await response.Content.ReadFromJsonAsync<T>(Json, token))!;
        }
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
            return;
        var text = await response.Content.ReadAsStringAsync(token);
        JsonElement? body = null;
        try { body = JsonDocument.Parse(text).RootElement; } catch (JsonException) { }
        var code = body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty("error", out var e) ? e.GetString() ?? "error" : "error";
        var title = body is { ValueKind: JsonValueKind.Object } b2 && b2.TryGetProperty("title", out var t) ? t.GetString() : null;
        throw new GearsApiException((int)response.StatusCode, code, title ?? $"The server answered {(int)response.StatusCode}.", body);
    }

    public void Dispose() => _http.Dispose();
}
