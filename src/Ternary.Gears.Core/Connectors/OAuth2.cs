using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Connectors;

/// <summary>Where an OAuth 2 client sends its id and secret when it asks for a token.</summary>
public enum OAuth2ClientPlacement
{
    /// <summary>In the form (<c>client_id</c>, <c>client_secret</c>): what most providers take.</summary>
    Body,
    /// <summary>In a Basic <c>Authorization</c> header.</summary>
    Header
}

/// <summary>
/// What every OAuth 2 credential has: its client, and where it gets tokens. A connector's own
/// OAuth 2 shape derives from <see cref="OAuth2ClientCredentialsBase"/> or
/// <see cref="OAuth2SignInCredentials"/>, giving the provider's addresses as defaults, so the
/// Gears server can sign it in and refresh it from the Vault's JSON alone.
/// </summary>
/// <remarks>The JSON names of these fields are fixed: the server reads them without the shape's class.</remarks>
public abstract class OAuth2Credentials
{
    /// <summary>The client's id, from the provider's app registration.</summary>
    [Required, Display(Name = "Client id")]
    public string ClientId { get; set; } = "";

    /// <summary>The client's secret.</summary>
    [CredentialField(Secret = true), Display(Name = "Client secret")]
    public string ClientSecret { get; set; } = "";

    /// <summary>The provider's token address.</summary>
    [Required, Display(Name = "Token URL")]
    public string TokenUrl { get; set; } = "";

    /// <summary>The scopes asked for, separated by spaces.</summary>
    [Display(Name = "Scopes", Description = "Separated by spaces, as the provider names them.")]
    public string Scopes { get; set; } = "";

    /// <summary>Where the client's id and secret go when asking for a token.</summary>
    [Display(Name = "Client sent in")]
    public OAuth2ClientPlacement SendClientIn { get; set; } = OAuth2ClientPlacement.Body;
}

/// <summary>
/// OAuth 2 with the client credentials grant: the client signs in as itself, with no person.
/// Whatever runs it (the Worker, the app, the server) gets its own token and keeps it until
/// it expires; nothing is kept in the Vault but the client.
/// </summary>
public abstract class OAuth2ClientCredentialsBase : OAuth2Credentials
{
    /// <summary>More of the token request's form, as <c>name=value&amp;…</c>: what a provider asks for besides the standard fields.</summary>
    [Display(Name = "Extra token parameters", Description = "Added to the token request, as name=value&name=value (Auth0 needs audience=…; Box needs box_subject_type and box_subject_id).")]
    public string TokenParameters { get; set; } = "";
}

/// <summary>
/// OAuth 2 with the authorization code grant: a person signs in once, in the Studio (Connect),
/// and the token Gears gets is kept with the credential in the Vault. Only the Gears server
/// refreshes it; the Worker and the app read the token it keeps fresh.
/// </summary>
public abstract class OAuth2SignInCredentials : OAuth2Credentials
{
    /// <summary>The provider's sign-in address.</summary>
    [Required, Display(Name = "Authorization URL")]
    public string AuthorizeUrl { get; set; } = "";

    /// <summary>Whether sign-in uses PKCE (RFC 7636): on unless the provider refuses it.</summary>
    [Display(Name = "Use PKCE")]
    public bool UsePkce { get; set; } = true;

    /// <summary>More of the sign-in address's query, as <c>name=value&amp;…</c>.</summary>
    [Display(Name = "Extra sign-in parameters", Description = "Added to the sign-in address, as name=value&name=value (Google needs access_type=offline&prompt=consent for a refresh token).")]
    public string ExtraParameters { get; set; } = "";

    /// <summary>The token signed in with; null before Connect. Set when the credential is read from the Vault.</summary>
    [JsonIgnore, Browsable(false)]
    public OAuth2Token? Token { get; set; }

    /// <summary>The credential's Vault name, for messages. Set when it's read from the Vault.</summary>
    [JsonIgnore, Browsable(false)]
    public string? CredentialName { get; set; }
}

/// <summary>OAuth 2 with client credentials: the built-in shape for <see cref="CredentialKind.OAuth2ClientCredentials"/>.</summary>
[CredentialShape("oauth2Client", "OAuth 2 (client credentials)", Kind = CredentialKind.OAuth2ClientCredentials,
    Description = "A client that signs in as itself: its id and secret, and the provider's token URL.")]
public sealed class OAuth2ClientCredentials : OAuth2ClientCredentialsBase;

/// <summary>OAuth 2 with a person's sign-in: the built-in shape for <see cref="CredentialKind.OAuth2AuthorizationCode"/>.</summary>
[CredentialShape("oauth2Code", "OAuth 2 (sign in)", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Someone signs in at the provider once, with Connect; Gears keeps the token and refreshes it.")]
public sealed class OAuth2CodeCredentials : OAuth2SignInCredentials;

/// <summary>A token from an OAuth 2 provider.</summary>
/// <param name="AccessToken">What requests carry.</param>
/// <param name="TokenType">Its type (Bearer).</param>
/// <param name="ExpiresAt">When it stops working; null when the provider didn't say.</param>
/// <param name="RefreshToken">What gets the next one; null when the provider gave none.</param>
/// <param name="Scope">The scopes granted, when the provider said.</param>
/// <param name="ObtainedAt">When Gears got it.</param>
public sealed record OAuth2Token(string AccessToken, string TokenType, DateTimeOffset? ExpiresAt, string? RefreshToken, string? Scope,
    DateTimeOffset ObtainedAt)
{
    /// <summary>Whether it has stopped working (or will within <paramref name="margin"/>).</summary>
    public bool IsExpired(DateTimeOffset now, TimeSpan margin = default) => ExpiresAt is { } at && at - margin <= now;

    /// <summary>When the server should refresh it: a quarter of its life before it ends, at most ten minutes. Null when it can't be refreshed or doesn't end.</summary>
    public DateTimeOffset? RefreshAt
    {
        get
        {
            if (RefreshToken is null || ExpiresAt is not { } at)
                return null;
            var life = at - ObtainedAt;
            var early = TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(10).Ticks, Math.Max(0, life.Ticks / 4)));
            return at - early;
        }
    }
}

/// <summary>A provider refused a token request.</summary>
/// <param name="error">The provider's error code (<c>invalid_grant</c>), or the HTTP status.</param>
/// <param name="message">What it said, for people.</param>
public sealed class OAuth2Exception(string error, string message) : Exception(message)
{
    /// <summary>The provider's error code, or the HTTP status.</summary>
    public string Error { get; } = error;

    /// <summary>Whether asking again can't help: the grant (a refresh token, a code) or the client was refused.</summary>
    public bool IsPermanent => Error is "invalid_grant" or "invalid_client" or "unauthorized_client" or "unsupported_grant_type" or "invalid_scope";
}

/// <summary>The OAuth 2 protocol (RFC 6749, with PKCE, RFC 7636): sign-in addresses and token requests.</summary>
public static class OAuth2
{
    /// <summary>The <see cref="IHttpClientFactory"/> client token requests use, when there's a factory.</summary>
    public const string ClientName = "Gears.OAuth2";

    /// <summary>The JSON property a sign-in credential's token is kept in, next to its fields.</summary>
    public const string TokenProperty = "$token";

    /// <summary>The token kept in a credential's Vault JSON; null when it has none.</summary>
    public static OAuth2Token? TokenIn(JsonObject credential)
        => credential[TokenProperty] is JsonObject token ? token.Deserialize<OAuth2Token>(CredentialJson.Options) : null;

    /// <summary>A credential's Vault JSON's OAuth 2 fields, read into the built-in sign-in shape (its token too).</summary>
    public static OAuth2CodeCredentials SignInOf(JsonObject credential)
    {
        var fields = (JsonObject)credential.DeepClone();
        fields.Remove(CredentialJson.ShapeProperty);
        fields.Remove(TokenProperty);
        var client = fields.Deserialize<OAuth2CodeCredentials>(CredentialJson.Options) ?? new OAuth2CodeCredentials();
        client.Token = TokenIn(credential);
        return client;
    }

    /// <summary>A new PKCE code verifier: 43 random URL-safe characters.</summary>
    public static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>A code verifier's S256 challenge.</summary>
    public static string ChallengeOf(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>A new state value: 32 random bytes, URL-safe.</summary>
    public static string NewState() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>Where a person signs in: the provider's authorization address, with the client, scopes, state and PKCE challenge.</summary>
    /// <exception cref="GearsException">The credential's authorization URL isn't an absolute http(s) address.</exception>
    public static string AuthorizeUrl(OAuth2SignInCredentials client, string redirectUri, string state, string? codeChallenge)
    {
        var address = Absolute(client.AuthorizeUrl, "authorization URL");
        List<KeyValuePair<string, string>> query =
        [
            new("response_type", "code"),
            new("client_id", client.ClientId),
            new("redirect_uri", redirectUri),
            new("state", state)
        ];
        if (!string.IsNullOrWhiteSpace(client.Scopes))
            query.Add(new("scope", Scopes(client.Scopes)));
        if (codeChallenge is not null)
        {
            query.Add(new("code_challenge", codeChallenge));
            query.Add(new("code_challenge_method", "S256"));
        }
        foreach (var (name, value) in Pairs(client.ExtraParameters))
            if (!query.Any(q => q.Key == name))
                query.Add(new(name, value));
        var joined = string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        return address.AbsoluteUri + (string.IsNullOrEmpty(address.Query) ? "?" : "&") + joined;
    }

    /// <summary>Exchanges a sign-in's code for a token.</summary>
    /// <exception cref="OAuth2Exception">The provider refused it.</exception>
    public static Task<OAuth2Token> ExchangeCodeAsync(HttpClient http, OAuth2SignInCredentials client, string code, string redirectUri,
        string? verifier, TimeProvider? time = null, CancellationToken token = default)
    {
        List<KeyValuePair<string, string>> form = [new("grant_type", "authorization_code"), new("code", code), new("redirect_uri", redirectUri)];
        if (verifier is not null)
            form.Add(new("code_verifier", verifier));
        return RequestTokenAsync(http, client, form, null, time, token);
    }

    /// <summary>Refreshes a sign-in's token. A provider that gives no new refresh token keeps the old one working, so it's kept.</summary>
    /// <exception cref="OAuth2Exception">The provider refused it.</exception>
    /// <exception cref="InvalidOperationException">The token has no refresh token.</exception>
    public static Task<OAuth2Token> RefreshAsync(HttpClient http, OAuth2SignInCredentials client, OAuth2Token current, TimeProvider? time = null,
        CancellationToken token = default)
    {
        var refresh = current.RefreshToken ?? throw new InvalidOperationException("The token has no refresh token.");
        return RequestTokenAsync(http, client, [new("grant_type", "refresh_token"), new("refresh_token", refresh)], refresh, time, token);
    }

    /// <summary>Gets a token with the client credentials grant.</summary>
    /// <exception cref="OAuth2Exception">The provider refused it.</exception>
    public static Task<OAuth2Token> ClientCredentialsAsync(HttpClient http, OAuth2Credentials client, TimeProvider? time = null,
        CancellationToken token = default)
        => RequestTokenAsync(http, client, [new("grant_type", "client_credentials")], null, time, token);

    /// <summary>The names and values in <c>name=value&amp;name=value</c>, unescaped; pairs with no name are left out.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Pairs(string? text)
    {
        foreach (var pair in (text ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = pair.IndexOf('=');
            var name = Uri.UnescapeDataString(at < 0 ? pair : pair[..at]);
            if (name.Length > 0)
                yield return new(name, at < 0 ? "" : Uri.UnescapeDataString(pair[(at + 1)..]));
        }
    }

    /// <summary>Asks the provider's token address for a token, with the client's id and secret, and the scopes.</summary>
    private static async Task<OAuth2Token> RequestTokenAsync(HttpClient http, OAuth2Credentials client, List<KeyValuePair<string, string>> form,
        string? keptRefresh, TimeProvider? time, CancellationToken token)
    {
        var address = Absolute(client.TokenUrl, "token URL");
        var grant = form[0].Value;
        if (!string.IsNullOrWhiteSpace(client.Scopes) && grant != "authorization_code")
            form.Add(new("scope", Scopes(client.Scopes)));
        if (grant == "client_credentials" && client is OAuth2ClientCredentialsBase { TokenParameters: { Length: > 0 } extra })
            foreach (var (name, value) in Pairs(extra))
                if (!form.Any(f => f.Key == name) && name is not ("client_id" or "client_secret"))
                    form.Add(new(name, value));
        using var request = new HttpRequestMessage(HttpMethod.Post, address);
        if (client.SendClientIn == OAuth2ClientPlacement.Header && client.ClientSecret.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(client.ClientId)}:{Uri.EscapeDataString(client.ClientSecret)}")));
        else
        {
            form.Add(new("client_id", client.ClientId));
            if (client.ClientSecret.Length > 0)
                form.Add(new("client_secret", client.ClientSecret));
        }
        request.Content = new FormUrlEncodedContent(form);
        // Some providers (GitHub) answer with a form unless JSON is asked for.
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, token);
        var body = await response.Content.ReadAsStringAsync(token);
        JsonObject? json = null;
        try
        {
            json = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException) { }
        if (!response.IsSuccessStatusCode || json?["access_token"] is null)
        {
            var error = json?["error"]?.ToString() ?? $"http_{(int)response.StatusCode}";
            var description = json?["error_description"]?.ToString();
            throw new OAuth2Exception(error, $"The provider refused the token request ({error}{(description is null ? "" : $": {description}")}).");
        }
        var now = (time ?? TimeProvider.System).GetUtcNow();
        DateTimeOffset? expires = json["expires_in"] is JsonValue lifetime && double.TryParse(lifetime.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? now.AddSeconds(seconds) : null;
        return new OAuth2Token(json["access_token"]!.ToString(), json["token_type"]?.ToString() ?? "Bearer", expires,
            json["refresh_token"]?.ToString() ?? keptRefresh, json["scope"]?.ToString(), now);
    }

    /// <summary>Scopes separated by single spaces (commas taken too).</summary>
    private static string Scopes(string scopes) => string.Join(' ', scopes.Split([' ', ',', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static Uri Absolute(string? address, string what)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri
            : throw new GearsException(GearsError.Validation, $"The credential's {what} isn't an http(s) address: {address}");

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Signs requests in with OAuth 2: a sign-in credential's kept token (refreshed by the Gears
/// server, never here), or a client credentials token it gets itself and keeps until shortly
/// before it expires.
/// </summary>
/// <remarks>
/// A sign-in credential is read when a node starts; a run longer than the token's life should
/// read it again (<see cref="IConnectorCredentials"/>) for the refreshed one.
/// </remarks>
public sealed class OAuth2Authentication : ICredentialAuthentication<OAuth2Credentials>, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, OAuth2Token> _tokens = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

    /// <summary>Authentication whose token requests go through <paramref name="handler"/> (left open), or a handler of its own.</summary>
    public OAuth2Authentication(HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _ownsHttp = handler is null;
        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(100) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(100) };
        _time = time ?? TimeProvider.System;
    }

    /// <summary>One for the process: client credentials tokens are shared by everything using it.</summary>
    public static OAuth2Authentication Shared { get; } = new();

    /// <summary>How long before a client credentials token expires it's replaced.</summary>
    public static TimeSpan Margin { get; } = TimeSpan.FromMinutes(1);

    /// <inheritdoc/>
    /// <exception cref="GearsException">A sign-in credential isn't connected, or its token has expired.</exception>
    /// <exception cref="OAuth2Exception">The provider refused a client credentials token.</exception>
    public async ValueTask ApplyAsync(HttpRequestMessage request, OAuth2Credentials credentials, CancellationToken token)
    {
        var access = credentials is OAuth2SignInCredentials signIn ? SignedIn(signIn) : await ClientTokenAsync(credentials, token);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.AccessToken);
    }

    /// <summary>A sign-in credential's kept token, when it's still good.</summary>
    /// <exception cref="GearsException">It isn't connected, or its token has expired.</exception>
    public OAuth2Token SignedIn(OAuth2SignInCredentials credentials)
    {
        var name = credentials.CredentialName ?? "The credential";
        var kept = credentials.Token
            ?? throw new GearsException(GearsError.Validation, $"{name} isn't connected: open it in the Studio's Vault and choose Connect.");
        if (kept.IsExpired(_time.GetUtcNow()))
            throw new GearsException(GearsError.Validation, kept.RefreshToken is null
                ? $"{name}'s sign-in expired at {kept.ExpiresAt:u}, and the provider gave no refresh token: Connect again in the Studio."
                : $"{name}'s sign-in expired at {kept.ExpiresAt:u}: the Gears server refreshes it, so it should be back shortly. If it isn't, Connect again in the Studio.");
        return kept;
    }

    /// <summary>A client credentials token: the kept one while it's good, else a new one.</summary>
    /// <exception cref="OAuth2Exception">The provider refused it.</exception>
    public async Task<OAuth2Token> ClientTokenAsync(OAuth2Credentials credentials, CancellationToken token = default)
    {
        var key = KeyOf(credentials);
        if (_tokens.TryGetValue(key, out var kept) && !kept.IsExpired(_time.GetUtcNow(), Margin))
            return kept;
        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            if (_tokens.TryGetValue(key, out kept) && !kept.IsExpired(_time.GetUtcNow(), Margin))
                return kept;
            var fresh = await OAuth2.ClientCredentialsAsync(_http, credentials, _time, token);
            _tokens[key] = fresh;
            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Forgets kept client credentials tokens (after the provider refused one, say).</summary>
    public void Forget() => _tokens.Clear();

    private static string KeyOf(OAuth2Credentials c)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', c.TokenUrl, c.ClientId, c.ClientSecret, c.Scopes, c.SendClientIn,
            (c as OAuth2ClientCredentialsBase)?.TokenParameters))));

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}

/// <summary>
/// The built-in OAuth 2 shapes' tests: a client credentials credential gets a token; a sign-in
/// one is connected and its token hasn't expired.
/// </summary>
public sealed class OAuth2CredentialTest : ICredentialTest<OAuth2ClientCredentials>, ICredentialTest<OAuth2CodeCredentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(OAuth2ClientCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        using var authentication = new OAuth2Authentication(services.GetService(typeof(HttpMessageHandler)) as HttpMessageHandler,
            services.GetService(typeof(TimeProvider)) as TimeProvider);
        try
        {
            var got = await authentication.ClientTokenAsync(credentials, token);
            return CredentialTestResult.Success(got.ExpiresAt is { } at ? $"Got a token, good until {at:u}." : "Got a token.");
        }
        catch (Exception e) when (e is OAuth2Exception or HttpRequestException or GearsException or TaskCanceledException)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }

    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(OAuth2CodeCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        var time = services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System;
        if (credentials.Token is not { } kept)
            return Task.FromResult(CredentialTestResult.Failure("It isn't connected yet: choose Connect and sign in at the provider."));
        if (kept.IsExpired(time.GetUtcNow()))
            return Task.FromResult(CredentialTestResult.Failure($"Its sign-in expired at {kept.ExpiresAt:u}. Connect again."));
        return Task.FromResult(CredentialTestResult.Success(kept.ExpiresAt is { } at ? $"Connected; the token is good until {at:u}." : "Connected."));
    }
}
