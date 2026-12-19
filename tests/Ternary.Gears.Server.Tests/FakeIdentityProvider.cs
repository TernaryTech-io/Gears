using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ternary.Gears.Server.Tests;

/// <summary>Who the fake identity provider says signed in.</summary>
/// <remarks>
/// Google and Entra's extras (AU7): <paramref name="Hd"/>, Google's Workspace domain;
/// <paramref name="Tid"/> and <paramref name="Oid"/>, Entra's tenant and object ids; with
/// <paramref name="GroupsOverage"/>, the groups are left out of the token for Graph to give.
/// </remarks>
public sealed record FakeUser(string Subject, string? Email, bool? EmailVerified = true, string? Name = null, string[]? Amr = null, string? Sid = null,
    string[]? Groups = null, string? Hd = null, string? Tid = null, string? Oid = null, bool GroupsOverage = false);

/// <summary>How the fake identity provider spoils its next ID token, for the failure tests.</summary>
public sealed record FakeTamper
{
    public string? Issuer { get; init; }
    public string? Audience { get; init; }
    public bool Expired { get; init; }
    public bool WrongNonce { get; init; }

    /// <summary><c>rs256</c> (its key), <c>other-key</c> (another key under the same id), <c>none</c>, or <c>hs256-public</c> (an HMAC keyed with its public key).</summary>
    public string Signing { get; init; } = "rs256";
}

/// <summary>A back-channel logout token the fake identity provider signs, spoiled as the failure tests say.</summary>
public sealed record FakeLogout
{
    public string? Subject { get; init; }
    public string? Sid { get; init; }
    public string? Jti { get; init; } = Guid.NewGuid().ToString("N");
    public bool Events { get; init; } = true;
    public bool Nonce { get; init; }
    public TimeSpan IssuedAgo { get; init; }
    public string Typ { get; init; } = "logout+jwt";
    public string? Issuer { get; init; }
    public string? Audience { get; init; }

    /// <summary>As <see cref="FakeTamper.Signing"/>.</summary>
    public string Signing { get; init; } = "rs256";
}

/// <summary>
/// An OpenID Connect provider for tests, on a loopback port: discovery, keys, an authorize
/// endpoint that answers with JSON (the test plays the browser), a token endpoint that checks
/// the client secret and PKCE, and user info. Codes can be used more than once, so Gears' own
/// replay check is what a replay test meets.
/// </summary>
public sealed class FakeIdentityProvider : IAsyncDisposable
{
    public const string ClientId = "gears-tests";
    public const string ClientSecret = "a secret only the tests know";

    private readonly WebApplication _app;
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "key-1" };
    private readonly RsaSecurityKey _otherKey = new(RSA.Create(2048)) { KeyId = "key-1" };
    private readonly ConcurrentDictionary<string, Grant> _codes = new();
    private readonly ConcurrentDictionary<string, FakeUser> _accessTokens = new();

    private sealed record Grant(string Nonce, string RedirectUri, string Challenge, FakeUser User, FakeTamper Tamper);

    /// <summary>Who signs in next.</summary>
    public FakeUser User { get; set; } = new("subject-1", "pat@example.com", true, "Pat Example");

    /// <summary>How the next token is spoiled.</summary>
    public FakeTamper Tamper { get; set; } = new();

    /// <summary>The response modes discovery lists.</summary>
    public string[] ResponseModes { get; set; } = ["query", "form_post"];

    /// <summary>The token requests' failures, for asserts.</summary>
    public ConcurrentQueue<string> TokenErrors { get; } = new();

    /// <summary>The address it's on.</summary>
    public string BaseUrl { get; private set; } = string.Empty;

    /// <summary>
    /// Entra's multi-tenant endpoint: the issuer to configure is <c>…/organizations/v2.0</c>,
    /// discovery names <c>…/{tenantid}/v2.0</c>, and each token's issuer has its tenant in.
    /// </summary>
    public bool MultiTenant { get; set; }

    /// <summary>
    /// When set, discovery offers a pushed authorization request endpoint (as Pocket ID does),
    /// and it refuses every request with this <c>error_description</c>.
    /// </summary>
    public string? ParRefusal { get; set; }

    /// <summary>Graph answers 403, as without GroupMember.Read.All.</summary>
    public bool GraphRefuses { get; set; }

    /// <summary>The issuer to configure Gears with.</summary>
    public string Issuer => MultiTenant ? BaseUrl + "/organizations/v2.0" : BaseUrl;

    private string TokenIssuer(FakeUser user) => MultiTenant ? $"{BaseUrl}/{user.Tid}/v2.0" : BaseUrl;

    private FakeIdentityProvider(WebApplication app) => _app = app;

    public static async Task<FakeIdentityProvider> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var idp = new FakeIdentityProvider(app);
        idp.Map(app);
        await app.StartAsync();
        idp.BaseUrl = app.Urls.First().TrimEnd('/');
        return idp;
    }

    private void Map(WebApplication app)
    {
        IResult Discovery()
        {
            var document = DiscoveryDocument();
            if (ParRefusal is not null)
                document["pushed_authorization_request_endpoint"] = BaseUrl + "/par";
            return Results.Json(document);
        }
        app.MapPost("/par", () => Results.BadRequest(new { error = "invalid_request", error_description = ParRefusal }));
        Dictionary<string, object> DiscoveryDocument() => new()
        {
            ["issuer"] = MultiTenant ? BaseUrl + "/{tenantid}/v2.0" : BaseUrl,
            ["authorization_endpoint"] = BaseUrl + "/authorize",
            ["token_endpoint"] = BaseUrl + "/token",
            ["userinfo_endpoint"] = BaseUrl + "/userinfo",
            ["end_session_endpoint"] = BaseUrl + "/logout",
            ["jwks_uri"] = BaseUrl + "/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["response_modes_supported"] = ResponseModes,
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
            ["token_endpoint_auth_methods_supported"] = new[] { "client_secret_basic", "client_secret_post" },
            ["backchannel_logout_supported"] = true
        };
        app.MapGet("/.well-known/openid-configuration", Discovery);
        app.MapGet("/organizations/v2.0/.well-known/openid-configuration", Discovery);

        // Graph's group memberships for Entra's groups overage, in pages of two.
        app.MapGet("/graph/v1.0/me/transitiveMemberOf/microsoft.graph.group", (HttpRequest request) =>
        {
            var header = request.Headers.Authorization.ToString();
            if (GraphRefuses || !header.StartsWith("Bearer ", StringComparison.Ordinal) || !_accessTokens.TryGetValue(header[7..], out var user))
                return Results.StatusCode(403);
            var page = int.TryParse(request.Query["page"], out var p) ? p : 0;
            var groups = user.Groups ?? [];
            var value = groups.Skip(page * 2).Take(2).Select(g => new { id = g }).ToArray();
            var body = new Dictionary<string, object> { ["value"] = value };
            if ((page + 1) * 2 < groups.Length)
                body["@odata.nextLink"] = $"{BaseUrl}/graph/v1.0/me/transitiveMemberOf/microsoft.graph.group?page={page + 1}";
            return Results.Json(body);
        });

        app.MapGet("/jwks", () =>
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });
            return Results.Json(new { keys = new[] { new { kty = jwk.Kty, kid = jwk.Kid, use = "sig", alg = "RS256", n = jwk.N, e = jwk.E } } });
        });

        app.MapGet("/authorize", (HttpRequest request) =>
        {
            var q = request.Query;
            if (q["client_id"] != ClientId || q["response_type"] != "code" || q["code_challenge_method"] != "S256" || string.IsNullOrEmpty(q["code_challenge"]))
                return Results.BadRequest(new { error = "invalid_request" });
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _codes[code] = new Grant(q["nonce"].ToString(), q["redirect_uri"].ToString(), q["code_challenge"].ToString(), User, Tamper);
            return Results.Json(new { code, state = q["state"].ToString(), redirect_uri = q["redirect_uri"].ToString(), response_mode = q["response_mode"].ToString(), acr_values = q["acr_values"].ToString() });
        });

        app.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var (id, secret) = ClientOf(request, form);
            if (id != ClientId || secret != ClientSecret)
                return Fail("invalid_client");
            if (form["grant_type"] != "authorization_code" || !_codes.TryGetValue(form["code"].ToString(), out var grant))
                return Fail("invalid_grant");
            if (form["redirect_uri"] != grant.RedirectUri)
                return Fail("invalid_grant: redirect_uri");
            var verifier = form["code_verifier"].ToString();
            if (Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) != grant.Challenge)
                return Fail("invalid_grant: PKCE");
            var accessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _accessTokens[accessToken] = grant.User;
            return Results.Json(new { access_token = accessToken, token_type = "Bearer", expires_in = 300, id_token = IdToken(grant) });
        });

        app.MapGet("/userinfo", (HttpRequest request) =>
        {
            var header = request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || !_accessTokens.TryGetValue(header[7..], out var user))
                return Results.Unauthorized();
            var claims = new Dictionary<string, object?> { ["sub"] = user.Subject, ["email"] = user.Email, ["name"] = user.Name };
            if (user.EmailVerified is { } verified)
                claims["email_verified"] = verified;
            if (user.Groups is { } groups && !user.GroupsOverage)
                claims["groups"] = groups;
            if (user.Hd is { } hd)
                claims["hd"] = hd;
            return Results.Json(claims.Where(c => c.Value is not null).ToDictionary());
        });
    }

    private IResult Fail(string error)
    {
        TokenErrors.Enqueue(error);
        return Results.BadRequest(new { error });
    }

    private static (string? Id, string? Secret) ClientOf(HttpRequest request, IFormCollection form)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Basic ", StringComparison.Ordinal))
        {
            var pair = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..])).Split(':', 2);
            return (Uri.UnescapeDataString(pair[0]), Uri.UnescapeDataString(pair[1]));
        }
        return (form["client_id"], form["client_secret"]);
    }

    private string IdToken(Grant grant)
    {
        var now = DateTime.UtcNow;
        var tamper = grant.Tamper;
        var claims = new Dictionary<string, object> { ["sub"] = grant.User.Subject, ["nonce"] = tamper.WrongNonce ? grant.Nonce[..^4] + "beef" : grant.Nonce };
        if (grant.User.Email is { } email)
            claims["email"] = email;
        if (grant.User.EmailVerified is { } verified)
            claims["email_verified"] = verified;
        if (grant.User.Name is { } name)
            claims["name"] = name;
        if (grant.User.Amr is { } amr)
            claims["amr"] = amr;
        if (grant.User.Sid is { } sid)
            claims["sid"] = sid;
        if (grant.User.Groups is { } groups && !grant.User.GroupsOverage)
            claims["groups"] = groups;
        if (grant.User.GroupsOverage)
        {
            claims["_claim_names"] = new Dictionary<string, object> { ["groups"] = "src1" };
            claims["_claim_sources"] = new Dictionary<string, object> { ["src1"] = new Dictionary<string, object> { ["endpoint"] = BaseUrl + "/graph" } };
        }
        if (grant.User.Hd is { } hd)
            claims["hd"] = hd;
        if (grant.User.Tid is { } tid)
            claims["tid"] = tid;
        if (grant.User.Oid is { } oid)
            claims["oid"] = oid;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = tamper.Issuer ?? TokenIssuer(grant.User),
            Audience = tamper.Audience ?? ClientId,
            IssuedAt = tamper.Expired ? now.AddHours(-2) : now,
            NotBefore = tamper.Expired ? now.AddHours(-2) : now,
            Expires = tamper.Expired ? now.AddHours(-1) : now.AddMinutes(5),
            Claims = claims,
            SigningCredentials = tamper.Signing switch
            {
                "rs256" => new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
                "other-key" => new SigningCredentials(_otherKey, SecurityAlgorithms.RsaSha256),
                "hs256-public" => new SigningCredentials(
                    new SymmetricSecurityKey(_key.Rsa.ExportSubjectPublicKeyInfo()) { KeyId = _key.KeyId }, SecurityAlgorithms.HmacSha256),
                _ => null
            }
        };
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
        return handler.CreateToken(descriptor);
    }

    /// <summary>A back-channel logout token, as the provider would post it.</summary>
    public string LogoutToken(FakeLogout logout)
    {
        var issued = DateTime.UtcNow - logout.IssuedAgo;
        var claims = new Dictionary<string, object>();
        if (logout.Subject is { } sub)
            claims["sub"] = sub;
        if (logout.Sid is { } sid)
            claims["sid"] = sid;
        if (logout.Jti is { } jti)
            claims["jti"] = jti;
        if (logout.Events)
            claims["events"] = new Dictionary<string, object> { ["http://schemas.openid.net/event/backchannel-logout"] = new Dictionary<string, object>() };
        if (logout.Nonce)
            claims["nonce"] = "a nonce";
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = logout.Issuer ?? Issuer,
            Audience = logout.Audience ?? ClientId,
            IssuedAt = issued,
            // Not yet expired, however old: the iat check is what an old token meets.
            Expires = DateTime.UtcNow.AddMinutes(2),
            TokenType = logout.Typ,
            Claims = claims,
            SigningCredentials = logout.Signing switch
            {
                "rs256" => new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
                "other-key" => new SigningCredentials(_otherKey, SecurityAlgorithms.RsaSha256),
                "hs256-public" => new SigningCredentials(
                    new SymmetricSecurityKey(_key.Rsa.ExportSubjectPublicKeyInfo()) { KeyId = _key.KeyId }, SecurityAlgorithms.HmacSha256),
                _ => null
            }
        };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
