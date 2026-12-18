using System.Net;
using System.Text.Json.Nodes;
using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Core.Tests;

/// <summary>OAuth 2 in the connector SDK: its shapes, the protocol, and signing requests in.</summary>
public class OAuth2Tests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static OAuth2CodeCredentials SignIn() => new()
    {
        ClientId = "client-1", ClientSecret = "secret-1", AuthorizeUrl = "https://auth.example.test/authorize?tenant=t1",
        TokenUrl = "https://auth.example.test/token", Scopes = "files.read, offline_access", ExtraParameters = "prompt=consent&access_type=offline"
    };

    private static OAuth2ClientCredentials Client() => new()
    {
        ClientId = "client-1", ClientSecret = "secret-1", TokenUrl = "https://auth.example.test/token", Scopes = "api"
    };

    private static string TokenJson(string access, int expiresIn = 3600, string? refresh = null)
        => new JsonObject { ["access_token"] = access, ["token_type"] = "bearer", ["expires_in"] = expiresIn, ["refresh_token"] = refresh }.ToJsonString();

    private static Dictionary<string, string> Form(string body)
        => body.Split('&').Select(p => p.Split('=')).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

    [Fact]
    public void The_built_in_shapes_are_known_with_their_kinds_and_fields()
    {
        var code = ConnectorRegistry.BuiltIn.Shape("oauth2Code");
        var client = ConnectorRegistry.BuiltIn.Shape("oauth2Client");

        Assert.Equal(CredentialKind.OAuth2AuthorizationCode, code?.Kind);
        Assert.Equal(CredentialKind.OAuth2ClientCredentials, client?.Kind);
        var fields = code!.Fields.Select(f => f.Name).ToList();
        Assert.Contains("authorizeUrl", fields);
        Assert.Contains("usePkce", fields);
        // The kept token and the name it's read under aren't fields people fill in.
        Assert.DoesNotContain("token", fields);
        Assert.DoesNotContain("credentialName", fields);
        Assert.True(code.Fields.Single(f => f.Name == "clientSecret").Secret);
        Assert.Equal(true, code.Fields.Single(f => f.Name == "usePkce").Default?.GetValue<bool>());
    }

    [Fact]
    public void A_sign_ins_token_is_kept_next_to_its_fields_and_read_back()
    {
        var credentials = SignIn();
        credentials.Token = new OAuth2Token("access-1", "Bearer", Noon.AddHours(1), "refresh-1", "files.read", Noon);

        var value = CredentialJson.Write(credentials);
        var json = JsonNode.Parse(value)!.AsObject();
        var read = (OAuth2CodeCredentials)CredentialJson.Read("Drive", value, typeof(OAuth2CodeCredentials));

        Assert.Equal("access-1", json[OAuth2.TokenProperty]?["accessToken"]?.GetValue<string>());
        Assert.Equal("Drive", read.CredentialName);
        Assert.Equal(credentials.Token, read.Token);
        Assert.Equal("refresh-1", OAuth2.SignInOf(json).Token?.RefreshToken);
    }

    [Fact]
    public void The_sign_in_address_has_the_client_scopes_state_challenge_and_extra_parameters()
    {
        var url = new Uri(OAuth2.AuthorizeUrl(SignIn(), "https://gears.test/api/oauth/callback", "state-1", OAuth2.ChallengeOf("verifier")));
        var query = Form(url.Query.TrimStart('?'));

        Assert.Equal("auth.example.test", url.Host);
        Assert.Equal("t1", query["tenant"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("client-1", query["client_id"]);
        Assert.Equal("https://gears.test/api/oauth/callback", query["redirect_uri"]);
        Assert.Equal("state-1", query["state"]);
        Assert.Equal("files.read offline_access", query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(OAuth2.ChallengeOf("verifier"), query["code_challenge"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Equal("consent", query["prompt"]);
    }

    [Fact]
    public void A_pkce_challenge_is_the_verifiers_url_safe_sha256()
    {
        // RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", OAuth2.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        Assert.Equal(43, OAuth2.NewVerifier().Length);
    }

    [Fact]
    public async Task A_code_is_exchanged_with_its_verifier_and_the_token_read()
    {
        var provider = new FakeHttpHandler().Answer(HttpStatusCode.OK, TokenJson("access-1", 3600, "refresh-1"));
        using var http = new HttpClient(provider);

        var token = await OAuth2.ExchangeCodeAsync(http, SignIn(), "code-1", "https://gears.test/api/oauth/callback", "verifier-1", new Clock(Noon), Token);

        var form = Form(Assert.Single(provider.Requests).Body!);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal("code-1", form["code"]);
        Assert.Equal("verifier-1", form["code_verifier"]);
        Assert.Equal("client-1", form["client_id"]);
        Assert.Equal("secret-1", form["client_secret"]);
        Assert.Equal(new OAuth2Token("access-1", "bearer", Noon.AddHours(1), "refresh-1", null, Noon), token);
    }

    [Fact]
    public async Task A_refresh_keeps_the_refresh_token_when_the_provider_gives_no_new_one()
    {
        var provider = new FakeHttpHandler().Answer(HttpStatusCode.OK, TokenJson("access-2"));
        using var http = new HttpClient(provider);
        var current = new OAuth2Token("access-1", "Bearer", Noon, "refresh-1", null, Noon.AddHours(-1));

        var token = await OAuth2.RefreshAsync(http, SignIn(), current, new Clock(Noon), Token);

        Assert.Equal(("access-2", "refresh-1"), (token.AccessToken, token.RefreshToken));
        var form = Form(Assert.Single(provider.Requests).Body!);
        Assert.Equal(("refresh_token", "refresh-1"), (form["grant_type"], form["refresh_token"]));
    }

    [Fact]
    public async Task A_refused_grant_is_a_permanent_oauth_error()
    {
        var provider = new FakeHttpHandler().Answer(HttpStatusCode.BadRequest, """{ "error": "invalid_grant", "error_description": "Token revoked" }""");
        using var http = new HttpClient(provider);

        var error = await Assert.ThrowsAsync<OAuth2Exception>(() =>
            OAuth2.RefreshAsync(http, SignIn(), new OAuth2Token("a", "Bearer", Noon, "r", null, Noon), token: Token));

        Assert.True(error.IsPermanent);
        Assert.Contains("Token revoked", error.Message);
    }

    [Fact]
    public async Task A_client_credentials_token_is_got_once_and_kept_until_shortly_before_it_expires()
    {
        var clock = new Clock(Noon);
        var provider = new FakeHttpHandler().Answer(HttpStatusCode.OK, TokenJson("access-1", 600)).Answer(HttpStatusCode.OK, TokenJson("access-2", 600));
        using var authentication = new OAuth2Authentication(provider, clock);
        var credentials = Client();
        credentials.SendClientIn = OAuth2ClientPlacement.Header;

        async Task<string?> Sign()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.test/");
            await authentication.ApplyAsync(request, credentials, Token);
            return request.Headers.Authorization?.ToString();
        }

        Assert.Equal("Bearer access-1", await Sign());
        clock.Now = Noon.AddMinutes(8);
        Assert.Equal("Bearer access-1", await Sign());
        clock.Now = Noon.AddMinutes(9.5);
        Assert.Equal("Bearer access-2", await Sign());

        Assert.Equal(2, provider.Requests.Count);
        var first = provider.Requests[0];
        Assert.StartsWith("Basic ", first.Headers["Authorization"]);
        Assert.DoesNotContain("client_secret", first.Body);
        Assert.Equal(("client_credentials", "api"), (Form(first.Body!)["grant_type"], Form(first.Body!)["scope"]));
    }

    [Fact]
    public async Task A_client_credentials_request_takes_extra_token_parameters_and_keeps_a_token_for_each()
    {
        var provider = new FakeHttpHandler().Answer(HttpStatusCode.OK, TokenJson("enterprise")).Answer(HttpStatusCode.OK, TokenJson("user"));
        using var authentication = new OAuth2Authentication(provider);
        var enterprise = Client();
        enterprise.TokenParameters = "box_subject_type=enterprise&box_subject_id=123&client_id=ignored";
        var user = Client();
        user.TokenParameters = "box_subject_type=user&box_subject_id=456";

        var first = await authentication.ClientTokenAsync(enterprise, Token);
        var second = await authentication.ClientTokenAsync(user, Token);
        var again = await authentication.ClientTokenAsync(enterprise, Token);

        Assert.Equal(("enterprise", "user", "enterprise"), (first.AccessToken, second.AccessToken, again.AccessToken));
        Assert.Equal(2, provider.Requests.Count);
        var form = Form(provider.Requests[0].Body!);
        Assert.Equal(("enterprise", "123", "client-1"), (form["box_subject_type"], form["box_subject_id"], form["client_id"]));
        Assert.Equal("Extra token parameters", ConnectorRegistry.BuiltIn.Shape("oauth2Client")!.Fields.Single(f => f.Name == "tokenParameters").Label);
    }

    [Fact]
    public async Task A_sign_in_uses_its_kept_token_and_says_when_it_isnt_connected_or_has_expired()
    {
        var clock = new Clock(Noon);
        using var authentication = new OAuth2Authentication(new FakeHttpHandler(), clock);
        var credentials = SignIn();
        credentials.CredentialName = "Drive";
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.test/");

        var missing = await Assert.ThrowsAsync<GearsException>(() => authentication.ApplyAsync(request, credentials, Token).AsTask());
        credentials.Token = new OAuth2Token("access-1", "Bearer", Noon.AddMinutes(5), "refresh-1", null, Noon.AddMinutes(-55));
        await authentication.ApplyAsync(request, credentials, Token);
        clock.Now = Noon.AddMinutes(6);
        var expired = await Assert.ThrowsAsync<GearsException>(() => authentication.ApplyAsync(request, credentials, Token).AsTask());

        Assert.Contains("Drive isn't connected", missing.Message);
        Assert.Equal("Bearer access-1", request.Headers.Authorization?.ToString());
        Assert.Contains("refreshes it", expired.Message);
    }

    [Fact]
    public void A_token_is_due_a_quarter_of_its_life_before_it_ends_at_most_ten_minutes()
    {
        Assert.Equal(Noon.AddMinutes(50), new OAuth2Token("a", "Bearer", Noon.AddHours(1), "r", null, Noon).RefreshAt);
        Assert.Equal(Noon.AddMinutes(15), new OAuth2Token("a", "Bearer", Noon.AddMinutes(20), "r", null, Noon).RefreshAt);
        Assert.Null(new OAuth2Token("a", "Bearer", Noon.AddHours(1), null, null, Noon).RefreshAt);
    }

    [Fact]
    public async Task The_built_in_client_credentials_test_gets_a_token()
    {
        using var services = ConnectorTestKit.Services(new MemorySecrets().SetCredential("api", Client()),
            s => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<HttpMessageHandler>(s,
                new FakeHttpHandler().Answer(HttpStatusCode.Unauthorized, """{ "error": "invalid_client" }""")));

        var result = await ConnectorRegistry.BuiltIn.TestAsync("oauth2Client", "api", services, Token);

        Assert.False(result.Succeeded);
        Assert.Contains("invalid_client", result.Message);
    }
}
