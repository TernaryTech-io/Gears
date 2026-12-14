using System.Text.Json.Nodes;
using GearsNodes.Connector.Authentication;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Connectors;

namespace GearsNodes.Connector.Functions;

/// <summary>
/// Every call the connector makes to the service: nodes, tests and options call these, never the
/// service directly. The HTTP pipeline signs each try in, retries what's safe to, keeps to a rate
/// limit and logs each request without its secrets.
/// </summary>
public sealed class ServiceClient(ServiceCredentials credentials, ILogger? logger = null) : IDisposable
{
    private readonly HttpClient _http = ConnectorHttp.Create(new ServiceAuthentication(), credentials,
        new ConnectorHttpOptions { BaseAddress = new Uri(credentials.BaseUrl), RequestsPerSecond = 10 }, logger);

    /// <summary>Checks the service answers to the key.</summary>
    public async Task PingAsync(CancellationToken token)
        => (await _http.GetAsync("", token)).EnsureSuccessStatusCode();

    /// <summary>Reads a resource as JSON.</summary>
    public async Task<JsonNode?> GetAsync(string path, CancellationToken token)
    {
        using var response = await _http.GetAsync(path, token);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
    }

    public void Dispose() => _http.Dispose();
}
