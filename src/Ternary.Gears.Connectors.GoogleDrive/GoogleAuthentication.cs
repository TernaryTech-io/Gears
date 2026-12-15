using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>
/// Signs requests in to Google: a service account gets a token with its key (the JWT bearer
/// flow) and keeps it until a minute before it expires; a sign-in uses the token the Gears
/// server keeps fresh.
/// </summary>
public sealed class GoogleAuthentication : ICredentialAuthentication<IGoogleCredentials>, IDisposable
{
    /// <summary>The JWT bearer grant's name.</summary>
    public const string JwtBearerGrant = "urn:ietf:params:oauth:grant-type:jwt-bearer";

    private static readonly ConditionalWeakTable<HttpMessageHandler, GoogleAuthentication> ByHandler = [];
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _time;
    private readonly OAuth2Authentication _oauth;
    private readonly ConcurrentDictionary<string, OAuth2Token> _tokens = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

    /// <summary>Authentication whose token requests go through <paramref name="handler"/> (left open), or a handler of its own.</summary>
    public GoogleAuthentication(HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _ownsHttp = handler is null;
        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(100) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(100) };
        _time = time ?? TimeProvider.System;
        _oauth = handler is null && time is null ? OAuth2Authentication.Shared : new OAuth2Authentication(handler, time);
    }

    /// <summary>One for the process: service account tokens are shared by everything using it.</summary>
    public static GoogleAuthentication Shared { get; } = new();

    /// <summary>The one for requests sent through <paramref name="handler"/> (a test's fake), or <see cref="Shared"/>, so tokens are kept between clients.</summary>
    public static GoogleAuthentication For(HttpMessageHandler? handler)
        => handler is null ? Shared : ByHandler.GetValue(handler, h => new GoogleAuthentication(h));

    /// <inheritdoc/>
    /// <exception cref="GearsException">The key can't be read, or a sign-in isn't connected or has expired.</exception>
    /// <exception cref="OAuth2Exception">Google refused the service account's token.</exception>
    public async ValueTask ApplyAsync(HttpRequestMessage request, IGoogleCredentials credentials, CancellationToken token)
    {
        var access = credentials switch
        {
            GoogleServiceAccountCredentials account => await TokenAsync(account, token),
            GoogleSignInCredentials signIn => _oauth.SignedIn(signIn),
            _ => throw new ArgumentException($"{credentials.GetType().Name} isn't a Google credential.", nameof(credentials))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.AccessToken);
    }

    /// <summary>A service account's token: the kept one while it's good, else a new one.</summary>
    /// <exception cref="GearsException">The key can't be read.</exception>
    /// <exception cref="OAuth2Exception">Google refused it.</exception>
    public async Task<OAuth2Token> TokenAsync(GoogleServiceAccountCredentials credentials, CancellationToken token = default)
    {
        var key = ServiceAccountKey.Parse(credentials.Key);
        var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\n', key.ClientEmail, key.PrivateKeyId, key.PrivateKey, key.TokenUri, credentials.Subject, credentials.Scopes))));
        if (_tokens.TryGetValue(cacheKey, out var kept) && !kept.IsExpired(_time.GetUtcNow(), OAuth2Authentication.Margin))
            return kept;
        var gate = _gates.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            if (_tokens.TryGetValue(cacheKey, out kept) && !kept.IsExpired(_time.GetUtcNow(), OAuth2Authentication.Margin))
                return kept;
            var fresh = await RequestAsync(key, credentials, token);
            _tokens[cacheKey] = fresh;
            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Forgets kept service account tokens.</summary>
    public void Forget() => _tokens.Clear();

    /// <summary>
    /// The signed assertion a service account trades for a token: RS256 over its email, the
    /// scopes, the token address, an hour's life and, for domain-wide delegation, the user.
    /// </summary>
    /// <exception cref="GearsException">The private key isn't a PEM RSA key.</exception>
    public static string Assertion(ServiceAccountKey key, string scopes, string? subject, DateTimeOffset now)
    {
        var header = new JsonObject { ["alg"] = "RS256", ["typ"] = "JWT" };
        if (!string.IsNullOrWhiteSpace(key.PrivateKeyId))
            header["kid"] = key.PrivateKeyId;
        var claims = new JsonObject
        {
            ["iss"] = key.ClientEmail,
            ["scope"] = string.Join(' ', scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            ["aud"] = key.TokenUri,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds()
        };
        if (!string.IsNullOrWhiteSpace(subject))
            claims["sub"] = subject.Trim();
        var signed = $"{Base64Url(Encoding.UTF8.GetBytes(header.ToJsonString()))}.{Base64Url(Encoding.UTF8.GetBytes(claims.ToJsonString()))}";
        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(key.PrivateKey);
        }
        catch (Exception e) when (e is ArgumentException or CryptographicException)
        {
            throw new GearsException(GearsError.Validation, $"The service account's private key can't be read: {e.Message}");
        }
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{signed}.{Base64Url(signature)}";
    }

    private async Task<OAuth2Token> RequestAsync(ServiceAccountKey key, GoogleServiceAccountCredentials credentials, CancellationToken token)
    {
        var now = _time.GetUtcNow();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = JwtBearerGrant,
            ["assertion"] = Assertion(key, credentials.Scopes, credentials.Subject, now)
        });
        using var response = await _http.PostAsync(key.TokenUri, form, token);
        var body = await response.Content.ReadAsStringAsync(token);
        JsonObject? json = null;
        try
        {
            json = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
        }
        if (!response.IsSuccessStatusCode || json?["access_token"] is not JsonValue access)
        {
            var error = json?["error"]?.GetValue<string>() ?? ((int)response.StatusCode).ToString();
            var why = json?["error_description"]?.GetValue<string>() ?? $"Google answered {(int)response.StatusCode} {response.ReasonPhrase}.";
            throw new OAuth2Exception(error, error switch
            {
                "unauthorized_client" when !string.IsNullOrWhiteSpace(credentials.Subject)
                    => $"Google refused to let {key.ClientEmail} act as {credentials.Subject}: give it domain-wide delegation for these scopes in the Workspace admin console. ({why})",
                "invalid_grant" => $"Google refused the service account's key: it may have been deleted or disabled, or the server's clock is off. ({why})",
                _ => $"Google refused the service account's token request: {why}"
            });
        }
        var expires = json["expires_in"]?.GetValue<int>() is { } seconds ? now.AddSeconds(seconds) : (DateTimeOffset?)null;
        return new OAuth2Token(access.GetValue<string>(), json["token_type"]?.GetValue<string>() ?? "Bearer", expires, null,
            credentials.Scopes, now);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
        if (!ReferenceEquals(_oauth, OAuth2Authentication.Shared))
            _oauth.Dispose();
    }
}

/// <summary>
/// The Studio's Test button for Google credentials: signs in, and asks Drive who it is and
/// how many shared drives it sees. It changes nothing.
/// </summary>
public sealed class GoogleCredentialTest : ICredentialTest<GoogleServiceAccountCredentials>, ICredentialTest<GoogleSignInCredentials>
{
    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(GoogleServiceAccountCredentials credentials, IServiceProvider services, CancellationToken token)
        => TestAsync((IGoogleCredentials)credentials, services, token);

    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(GoogleSignInCredentials credentials, IServiceProvider services, CancellationToken token)
        => TestAsync((IGoogleCredentials)credentials, services, token);

    private static async Task<CredentialTestResult> TestAsync(IGoogleCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = GoogleDriveClient.For(credentials, services);
            var user = await client.AboutAsync(token);
            var drives = await client.ListDrivesAsync(null, null, 100, token);
            var count = drives.Drives.Count;
            var more = drives.NextPageToken is null ? "" : " or more";
            return CredentialTestResult.Success($"Signed in as {user.EmailAddress ?? user.DisplayName ?? "the account"}; it sees {count}{more} shared drive{(count == 1 && more == "" ? "" : "s")}.");
        }
        catch (GoogleDriveException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException or HttpRequestException or TimeoutException)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
