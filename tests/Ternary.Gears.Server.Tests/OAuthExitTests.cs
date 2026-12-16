using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Connectors;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Connectors C3's exit: OAuth 2 sign-in. A test provider (on Kestrel) signs someone in with
/// Connect (PKCE checked), its token refreshes on the server when it's due, and the Worker's
/// pipeline calls the provider's API with the refreshed token without refreshing it itself. The
/// provider replaces its refresh token each time and refuses an old one, so a second refresher
/// would show. Disconnect forgets the token. Real builds and processes; needs a package feed with
/// Ternary.Gears.Core (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class OAuthExitTests
{
    /// <summary>The test provider: one client, codes with PKCE, refresh tokens that rotate, and an API that wants a live token.</summary>
    private sealed class Provider : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ConcurrentDictionary<string, string> _codes = new();
        private int _issued;

        public string Address { get; private set; } = "";
        /// <summary>Every grant asked for, in order.</summary>
        public ConcurrentQueue<string> Grants { get; } = new();
        /// <summary>The tokens the API was called with.</summary>
        public ConcurrentQueue<string> Calls { get; } = new();
        public string? AccessToken { get; private set; }
        private string? _refresh;
        private DateTimeOffset _expires;
        /// <summary>How long the next token lasts.</summary>
        public int Lifetime { get; set; } = 6;

        public Provider()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.MapGet("/authorize", (HttpRequest request) =>
            {
                var q = request.Query;
                if (q["client_id"] != "gears-client" || q["response_type"] != "code" || q["code_challenge_method"] != "S256" || q["scope"] != "me.read")
                    return Results.BadRequest("A bad sign-in request.");
                var code = $"code-{Guid.NewGuid():N}";
                _codes[code] = q["code_challenge"]!;
                return Results.Redirect($"{q["redirect_uri"]}?code={code}&state={Uri.EscapeDataString(q["state"]!)}");
            });
            _app.MapPost("/token", async (HttpRequest request) =>
            {
                var form = await request.ReadFormAsync();
                Grants.Enqueue(form["grant_type"]!);
                if (form["client_id"] != "gears-client" || form["client_secret"] != "gears-secret")
                    return Results.Json(new { error = "invalid_client" }, statusCode: 401);
                if (form["grant_type"] == "authorization_code")
                {
                    var challenge = _codes.TryRemove(form["code"]!, out var c) ? c : null;
                    var verifier = form["code_verifier"].ToString();
                    var expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    if (challenge is null || challenge != expected)
                        return Results.Json(new { error = "invalid_grant", error_description = "The code or its verifier is wrong." }, statusCode: 400);
                }
                else if (form["grant_type"] != "refresh_token" || form["refresh_token"] != _refresh)
                    return Results.Json(new { error = "invalid_grant", error_description = "That refresh token was replaced." }, statusCode: 400);
                var n = Interlocked.Increment(ref _issued);
                AccessToken = $"access-{n}";
                _refresh = $"refresh-{n}";
                _expires = DateTimeOffset.UtcNow.AddSeconds(Lifetime);
                return Results.Json(new { access_token = AccessToken, token_type = "bearer", expires_in = Lifetime, refresh_token = _refresh });
            });
            _app.MapGet("/me", (HttpRequest request) =>
            {
                var token = request.Headers.Authorization.ToString().Replace("Bearer ", "");
                Calls.Enqueue(token);
                return token == AccessToken && _expires > DateTimeOffset.UtcNow
                    ? Results.Json(new { name = "Ada", token })
                    : Results.Unauthorized();
            });
        }

        public async Task StartAsync()
        {
            await _app.StartAsync();
            Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    [Fact]
    public async Task A_sign_in_connects_refreshes_on_the_server_and_the_worker_uses_the_fresh_token()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        await using var provider = new Provider();
        await provider.StartAsync();
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Signed In", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var credential = $"/api/projects/{id}/environments/development/vault/Provider/credential";

        // The credential: the built-in sign-in shape, pointed at the provider. Not connected yet.
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync(credential, new
        {
            description = "The test provider",
            shape = "oauth2Code",
            fields = new
            {
                clientId = "gears-client", clientSecret = "gears-secret", scopes = "me.read",
                authorizeUrl = $"{provider.Address}/authorize", tokenUrl = $"{provider.Address}/token"
            }
        }, Json));
        Assert.False(saved.GetProperty("signIn").GetProperty("connected").GetBoolean());
        Assert.EndsWith("/api/oauth/callback", saved.GetProperty("redirectUri").GetString());
        Assert.False(saved.GetProperty("values").TryGetProperty("$token", out _));

        // Connect: the provider's sign-in, which sends the browser back to Gears' callback with a code.
        var start = await Ok<JsonElement>(await owner.PostAsync($"{credential}/connect", null));
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var signIn = await browser.GetAsync(start.GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        var back = signIn.Headers.Location!;
        Assert.Equal(start.GetProperty("redirectUri").GetString(), back.GetLeftPart(UriPartial.Path));
        var page = await (await app.CreateClient().GetAsync(back.PathAndQuery)).Content.ReadAsStringAsync();
        Assert.Contains("<h1>Connected</h1>", page);
        Assert.Contains("\"type\":\"gears-oauth\"", page);
        // The state is used up: the same callback again isn't a sign-in.
        Assert.Contains("<h1>Not connected</h1>", await (await app.CreateClient().GetAsync(back.PathAndQuery)).Content.ReadAsStringAsync());

        var connected = (await Ok<JsonElement>(await owner.GetAsync(credential))).GetProperty("signIn");
        Assert.True(connected.GetProperty("connected").GetBoolean());
        Assert.True(connected.GetProperty("canRefresh").GetBoolean());
        Assert.Equal("access-1", provider.AccessToken);

        // When it's due (a quarter of its 6 s before it ends), the server refreshes it; the next lasts an hour.
        provider.Lifetime = 3600;
        var oauth = app.Services.GetRequiredService<OAuth2Connections>();
        Assert.Equal(0, await oauth.RefreshDueAsync());
        await Task.Delay(TimeSpan.FromSeconds(5));
        await WaitForAsync(async () => await oauth.RefreshDueAsync() > 0 || provider.AccessToken != "access-1");
        var refreshed = provider.AccessToken;
        Assert.NotEqual("access-1", refreshed);
        var status = (await Ok<JsonElement>(await owner.GetAsync(credential))).GetProperty("signIn");
        Assert.True(status.GetProperty("refreshedAt").ValueKind == JsonValueKind.String);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("error").ValueKind);

        // The Worker's pipeline calls the provider's API with the credential: the token the server refreshed.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "whoami",
                nodes = new[]
                {
                    new { id = "call", type = "HttpRequest", settings = (object)new { url = $"{provider.Address}/me", auth = "credential", credential = "Provider", into = "me" } }
                },
                connections = Array.Empty<object>()
            }
        }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", new { pipeline = "whoami", values = new { asked = true } }, Json)))
            .GetProperty("runId").GetString();
        JsonElement run = default;
        await WaitForAsync(async () =>
        {
            run = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"));
            return run.GetProperty("status").GetString() is "Completed" or "Failed";
        });
        Assert.Contains(run.GetProperty("nodes").EnumerateArray(), n => n.GetProperty("nodeId").GetString() == "call" && n.GetProperty("status").GetString() == "Done");
        Assert.Equal([refreshed], provider.Calls.Distinct());
        // Only the server asked for tokens: one sign-in, and its refreshes.
        Assert.Equal("authorization_code", provider.Grants.First());
        Assert.All(provider.Grants.Skip(1), g => Assert.Equal("refresh_token", g));

        // Disconnect forgets the token; the client stays.
        var disconnected = await Ok<JsonElement>(await owner.PostAsync($"{credential}/disconnect", null));
        Assert.False(disconnected.GetProperty("signIn").GetProperty("connected").GetBoolean());
        Assert.Equal("gears-client", disconnected.GetProperty("values").GetProperty("clientId").GetString());
    }
}
