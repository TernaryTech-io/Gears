using System.ComponentModel.DataAnnotations;
#if (auth != "oauth2-client" && auth != "oauth2-code")
using System.Net.Http.Headers;
#endif
#if (auth == "basic")
using System.Text;
#endif
using Ternary.Gears.Connectors;

namespace MyConnector.Authentication;

/// <summary>
/// The credentials shape: its properties are the fields the Studio's Vault asks for. A credential
/// is one Vault secret; settings name it, never its values.
/// </summary>
#if (auth == "apikey")
[CredentialShape("my-connector", "MyConnector API key", Kind = CredentialKind.ApiKey, Description = "Where the service is, and a key for it.")]
#elif (auth == "basic")
[CredentialShape("my-connector", "MyConnector sign-in", Kind = CredentialKind.Basic, Description = "Where the service is, and a user name and password for it.")]
#elif (auth == "bearer")
[CredentialShape("my-connector", "MyConnector token", Kind = CredentialKind.Bearer, Description = "Where the service is, and a token for it.")]
#elif (auth == "oauth2-client")
[CredentialShape("my-connector", "MyConnector client", Kind = CredentialKind.OAuth2ClientCredentials,
    Description = "Where the service is, and an OAuth 2 client registered with it.")]
#elif (auth == "oauth2-code")
[CredentialShape("my-connector", "MyConnector sign-in", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Where the service is, and an OAuth 2 client registered with it. Someone signs in once with Connect; Gears keeps the token fresh.")]
#else
[CredentialShape("my-connector", "MyConnector account", Kind = CredentialKind.Custom, Description = "Where the service is, and a key for it.")]
#endif
#if (auth == "oauth2-client")
public sealed class ServiceCredentials : OAuth2ClientCredentialsBase
#elif (auth == "oauth2-code")
public sealed class ServiceCredentials : OAuth2SignInCredentials
#else
public sealed class ServiceCredentials
#endif
{
#if (auth == "oauth2-client" || auth == "oauth2-code")
    /// <summary>
    /// The provider's addresses and scopes, as the form's defaults: people fill in only the
    /// client's id and secret. The client, token and sign-in fields come from the base class.
    /// </summary>
    public ServiceCredentials()
    {
#if (auth == "oauth2-code")
        AuthorizeUrl = "https://auth.example.com/oauth/authorize";
#endif
        TokenUrl = "https://auth.example.com/oauth/token";
        Scopes = "read";
    }

#endif
    /// <summary>The service's address.</summary>
    [Required, Display(Name = "Service address")]
    public string BaseUrl { get; set; } = "https://api.example.com/";
#if (auth == "apikey")

    /// <summary>The key.</summary>
    [Required, Display(Name = "API key"), CredentialField(Secret = true, Help = "From the service's settings page.")]
    public string ApiKey { get; set; } = "";

    /// <summary>The header the key goes in.</summary>
    [Required, Display(Name = "Header")]
    public string Header { get; set; } = "X-Api-Key";
#elif (auth == "basic")

    /// <summary>The user name.</summary>
    [Required, Display(Name = "User name")]
    public string User { get; set; } = "";

    /// <summary>The password.</summary>
    [Required, Display(Name = "Password"), CredentialField(Secret = true)]
    public string Password { get; set; } = "";
#elif (auth == "bearer")

    /// <summary>The token.</summary>
    [Required, Display(Name = "Token"), CredentialField(Secret = true, Help = "From the service's settings page.")]
    public string Token { get; set; } = "";
#elif (auth == "custom")

    /// <summary>The key.</summary>
    [Required, Display(Name = "API key"), CredentialField(Secret = true, Help = "From the service's settings page.")]
    public string ApiKey { get; set; } = "";
#endif
}

#if (auth == "oauth2-client" || auth == "oauth2-code")
/// <summary>
/// Signs each request in with OAuth 2: Gears' <see cref="OAuth2Authentication"/> gets a client
/// credentials token (and keeps it until it expires), or uses the sign-in's token, which the Gears
/// server keeps fresh.
/// </summary>
/// <param name="tokens">What token requests go through: null for the network; a test's fake.</param>
public sealed class ServiceAuthentication(HttpMessageHandler? tokens = null) : ICredentialAuthentication<ServiceCredentials>
{
    private readonly OAuth2Authentication _oauth = tokens is null ? OAuth2Authentication.Shared : new OAuth2Authentication(tokens);

    public ValueTask ApplyAsync(HttpRequestMessage request, ServiceCredentials credentials, CancellationToken token)
        => _oauth.ApplyAsync(request, credentials, token);
}
#else
/// <summary>Signs each request in.</summary>
public sealed class ServiceAuthentication : ICredentialAuthentication<ServiceCredentials>
{
    public ValueTask ApplyAsync(HttpRequestMessage request, ServiceCredentials credentials, CancellationToken token)
    {
#if (auth == "apikey")
        request.Headers.Remove(credentials.Header);
        request.Headers.Add(credentials.Header, credentials.ApiKey);
#elif (auth == "basic")
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.User}:{credentials.Password}")));
#elif (auth == "bearer")
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Token);
#else
        // The service's own scheme: here, the key as a bearer token.
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.ApiKey);
#endif
        return ValueTask.CompletedTask;
    }
}
#endif

/// <summary>The Studio's Test button: signs in and changes nothing.</summary>
public sealed class ServiceCredentialTest : ICredentialTest<ServiceCredentials>
{
    public async Task<CredentialTestResult> TestAsync(ServiceCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = new Functions.ServiceClient(credentials, inner: services.GetService(typeof(HttpMessageHandler)) as HttpMessageHandler);
            await client.PingAsync(token);
            return CredentialTestResult.Success();
        }
        catch (HttpRequestException e)
        {
            return CredentialTestResult.Failure($"The service refused the credential, or couldn't be reached: {e.Message}");
        }
#if (auth == "oauth2-client" || auth == "oauth2-code")
        catch (Exception e) when (e is OAuth2Exception or Ternary.Gears.GearsException)
        {
            // The provider refused a token, or the sign-in isn't connected.
            return CredentialTestResult.Failure(e.Message);
        }
#endif
    }
}
