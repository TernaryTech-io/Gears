using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Ternary.Gears.Server.Tests;

/// <summary>Who the fake GitHub says signed in: its numeric id, the login (which can change), emails, organizations and teams (<c>org/slug</c>).</summary>
public sealed record FakeGitHubUser(long Id, string Login, string? Name, (string Email, bool Primary, bool Verified)[] Emails, string[] Orgs, string[] Teams);

/// <summary>
/// GitHub Enterprise Server for tests, on a loopback port: the OAuth authorize endpoint answers
/// with JSON (the test plays the browser), the token endpoint checks the secret and PKCE, and the
/// API (<c>/api/v3</c>) gives the user, emails, organizations and teams, the teams in pages of one.
/// </summary>
public sealed class FakeGitHub : IAsyncDisposable
{
    public const string ClientId = "gears-github";
    public const string ClientSecret = "a github secret only the tests know";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, (string RedirectUri, string Challenge, FakeGitHubUser User)> _codes = new();
    private readonly ConcurrentDictionary<string, FakeGitHubUser> _tokens = new();

    public FakeGitHubUser User { get; set; } = new(4242, "pat", "Pat Example", [("pat@example.com", true, true)], ["acme"], ["acme/builders"]);

    /// <summary>The organizations and teams answer 403, as without read:org.</summary>
    public bool NoOrgAccess { get; set; }

    public string BaseUrl { get; private set; } = string.Empty;

    private FakeGitHub(WebApplication app) => _app = app;

    public static async Task<FakeGitHub> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var gitHub = new FakeGitHub(app);
        gitHub.Map(app);
        await app.StartAsync();
        gitHub.BaseUrl = app.Urls.First().TrimEnd('/');
        return gitHub;
    }

    private void Map(WebApplication app)
    {
        app.MapGet("/login/oauth/authorize", (HttpRequest request) =>
        {
            var q = request.Query;
            if (q["client_id"] != ClientId || q["code_challenge_method"] != "S256" || string.IsNullOrEmpty(q["code_challenge"]))
                return Results.BadRequest(new { error = "invalid_request" });
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _codes[code] = (q["redirect_uri"].ToString(), q["code_challenge"].ToString(), User);
            return Results.Json(new { code, state = q["state"].ToString(), redirect_uri = q["redirect_uri"].ToString(), scope = q["scope"].ToString() });
        });

        app.MapPost("/login/oauth/access_token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            if (form["client_id"] != ClientId || form["client_secret"] != ClientSecret)
                return Results.Json(new { error = "incorrect_client_credentials" });
            if (!_codes.TryRemove(form["code"].ToString(), out var grant) || form["redirect_uri"] != grant.RedirectUri)
                return Results.Json(new { error = "bad_verification_code" });
            if (Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) != grant.Challenge)
                return Results.Json(new { error = "bad_verification_code", error_description = "PKCE" });
            var token = "gho_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _tokens[token] = grant.User;
            return Results.Json(new { access_token = token, token_type = "bearer", scope = "read:user,user:email,read:org" });
        });

        FakeGitHubUser? Caller(HttpRequest request)
        {
            var header = request.Headers.Authorization.ToString();
            return header.StartsWith("Bearer ", StringComparison.Ordinal) && request.Headers.UserAgent.Count > 0 && _tokens.TryGetValue(header[7..], out var user) ? user : null;
        }

        app.MapGet("/api/v3/user", (HttpRequest request) => Caller(request) is { } user
            ? Results.Json(new { id = user.Id, login = user.Login, name = user.Name })
            : Results.StatusCode(401));
        app.MapGet("/api/v3/user/emails", (HttpRequest request) => Caller(request) is { } user
            ? Results.Json(user.Emails.Select(e => new { email = e.Email, primary = e.Primary, verified = e.Verified }))
            : Results.StatusCode(401));
        app.MapGet("/api/v3/user/orgs", (HttpRequest request) => Caller(request) is not { } user ? Results.StatusCode(401)
            : NoOrgAccess ? Results.StatusCode(403)
            : Results.Json(user.Orgs.Select(o => new { login = o })));
        app.MapGet("/api/v3/user/teams", (HttpRequest request, HttpResponse response) =>
        {
            if (Caller(request) is not { } user)
                return Results.StatusCode(401);
            if (NoOrgAccess)
                return Results.StatusCode(403);
            var page = int.TryParse(request.Query["page"], out var p) ? p : 1;
            if (page < user.Teams.Length)
                response.Headers.Link = $"<{BaseUrl}/api/v3/user/teams?per_page=100&page={page + 1}>; rel=\"next\", <{BaseUrl}/api/v3/user/teams?page={user.Teams.Length}>; rel=\"last\"";
            return Results.Json(user.Teams.Skip(page - 1).Take(1).Select(t => new { slug = t.Split('/')[1], organization = new { login = t.Split('/')[0] } }));
        });
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
