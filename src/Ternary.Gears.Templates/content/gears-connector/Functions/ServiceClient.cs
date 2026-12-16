using System.Net;
#if (useStorage || useOptions || useDatabase)
using System.Net.Http.Json;
#endif
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MyConnector.Authentication;
using Ternary.Gears.Connectors;

namespace MyConnector.Functions;

#if (useDatabase)
/// <summary>Where one of the account's databases is, and a login for it that expires.</summary>
public sealed record ServiceDatabaseLogin(string Host, int Port, string Database, string User, string Password, DateTimeOffset? ExpiresAt);

#endif
#if (useStorage || useOptions)
/// <summary>A file or folder on the service, as its API gives it.</summary>
public sealed record ServiceItem(string Id, string Name, string? Folder, bool IsFolder, long? Size = null, string? ContentType = null,
    DateTime? Modified = null, string? ETag = null);

/// <summary>A page of a folder's items, and where the next starts (null on the last).</summary>
public sealed record ServicePage(List<ServiceItem> Items, string? Next);

#endif
/// <summary>
/// Every call the connector makes to the service: nodes, storages, tests and options call these,
/// never the service directly. The HTTP pipeline signs each try in, retries what's safe to, keeps
/// to a rate limit and logs each request without its secrets.
/// </summary>
/// <remarks>
/// The calls here are an example API's: change them to the service's own. A service with a .NET
/// SDK of its own can use it instead of HTTP, as the S3 connector does.
/// </remarks>
/// <param name="credentials">The credential's values, from the Vault.</param>
/// <param name="logger">Where requests are logged.</param>
/// <param name="inner">What sends the requests: null for the network; a test's fake.</param>
public sealed class ServiceClient(ServiceCredentials credentials, ILogger? logger = null, HttpMessageHandler? inner = null) : IDisposable
{
#if (auth == "oauth2-client" || auth == "oauth2-code")
    private readonly HttpClient _http = ConnectorHttp.Create(new ServiceAuthentication(inner), credentials,
#else
    private readonly HttpClient _http = ConnectorHttp.Create(new ServiceAuthentication(), credentials,
#endif
        new ConnectorHttpOptions { BaseAddress = new Uri(credentials.BaseUrl), RequestsPerSecond = 10 }, logger, inner);

    /// <summary>Checks the service answers to the credential.</summary>
    public async Task PingAsync(CancellationToken token)
        => (await _http.GetAsync("", token)).EnsureSuccessStatusCode();

    /// <summary>Reads a resource as JSON.</summary>
    public async Task<JsonNode?> GetAsync(string path, CancellationToken token)
    {
        using var response = await _http.GetAsync(path, token);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
    }
#if (useStorage || useOptions)

    /// <summary>A page of a folder's items (null for the top).</summary>
    public async Task<ServicePage> ListAsync(string? folder, string? cursor, CancellationToken token)
    {
        var query = $"files?folder={Uri.EscapeDataString(folder ?? "")}" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
        return await _http.GetFromJsonAsync<ServicePage>(query, token) ?? new ServicePage([], null);
    }

    /// <summary>One item; null when there's none with the id.</summary>
    public async Task<ServiceItem?> FindAsync(string id, CancellationToken token)
    {
        using var response = await _http.GetAsync($"files/{Uri.EscapeDataString(id)}", token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ServiceItem>(token);
    }
#endif
#if (useDatabase)

    /// <summary>A database's address and a login for it.</summary>
    public async Task<ServiceDatabaseLogin> DatabaseLoginAsync(string database, CancellationToken token)
        => await _http.GetFromJsonAsync<ServiceDatabaseLogin>($"databases/{Uri.EscapeDataString(database)}/login", token)
            ?? throw new HttpRequestException($"The service gave no login for {database}.");
#endif
#if (useStorage)

    /// <summary>A file's content.</summary>
    public async Task<Stream> DownloadAsync(string id, CancellationToken token)
    {
        var response = await _http.GetAsync($"files/{Uri.EscapeDataString(id)}/content", HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(token);
    }

    /// <summary>Writes a file into a folder (null for the top), replacing one with its name when <paramref name="overwrite"/>.</summary>
    public async Task<ServiceItem> UploadAsync(string? folder, string name, Stream content, string? contentType, bool overwrite, CancellationToken token)
    {
        using var body = new StreamContent(content);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType ?? "application/octet-stream");
        var query = $"files?folder={Uri.EscapeDataString(folder ?? "")}&name={Uri.EscapeDataString(name)}&overwrite={(overwrite ? "true" : "false")}";
        using var response = await _http.PutAsync(query, body, token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ServiceItem>(token))!;
    }

    /// <summary>Deletes a file or an empty folder.</summary>
    public async Task DeleteAsync(string id, CancellationToken token)
    {
        using var response = await _http.DeleteAsync($"files/{Uri.EscapeDataString(id)}", token);
        if (response.StatusCode != HttpStatusCode.NotFound)
            response.EnsureSuccessStatusCode();
    }
#endif

    public void Dispose() => _http.Dispose();
}
