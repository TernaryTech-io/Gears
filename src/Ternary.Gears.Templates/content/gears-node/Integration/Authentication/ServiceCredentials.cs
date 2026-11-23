using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using Ternary.Gears.Integrations;

namespace GearsNodes.Integration.Authentication;

/// <summary>
/// The credentials shape: its properties are the fields the Studio's Vault asks for. A credential
/// is one Vault secret; node settings name it, never its values.
/// </summary>
[CredentialShape("GearsNodes", "GearsNodes API key", Kind = CredentialKind.Custom, Description = "Where the service is, and a key for it.")]
public sealed class ServiceCredentials
{
    /// <summary>The service's address.</summary>
    [Required, Display(Name = "Service address")]
    public string BaseUrl { get; set; } = "https://api.example.com/";

    /// <summary>The key.</summary>
    [Required, Display(Name = "API key"), CredentialField(Secret = true, Help = "From the service's settings page.")]
    public string ApiKey { get; set; } = "";
}

/// <summary>Signs each request in: here, the key as a bearer token.</summary>
public sealed class ServiceAuthentication : ICredentialAuthentication<ServiceCredentials>
{
    public ValueTask ApplyAsync(HttpRequestMessage request, ServiceCredentials credentials, CancellationToken token)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.ApiKey);
        return ValueTask.CompletedTask;
    }
}

/// <summary>The Studio's Test button: signs in and changes nothing.</summary>
public sealed class ServiceCredentialTest : ICredentialTest<ServiceCredentials>
{
    public async Task<CredentialTestResult> TestAsync(ServiceCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = new Functions.ServiceClient(credentials);
            await client.PingAsync(token);
            return CredentialTestResult.Success();
        }
        catch (HttpRequestException e)
        {
            return CredentialTestResult.Failure($"The service refused the key, or couldn't be reached: {e.Message}");
        }
    }
}
