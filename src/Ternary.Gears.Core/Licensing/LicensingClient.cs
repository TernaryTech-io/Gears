using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Ternary.Gears.Licensing;

/// <summary>A started device sign-in (RFC 8628): show the code and link, then poll.</summary>
public sealed record DeviceAuthorization(string DeviceCode, string UserCode, string VerificationUri, string? VerificationUriComplete, int ExpiresIn, int Interval);

/// <summary>Where a device sign-in stands.</summary>
public enum DeviceTokenStatus
{
    /// <summary>The user hasn't approved yet; poll again after the interval.</summary>
    Pending,
    /// <summary>Polling too fast; add five seconds to the interval.</summary>
    SlowDown,
    /// <summary>The code expired; start again.</summary>
    Expired,
    /// <summary>The user declined.</summary>
    Denied,
    /// <summary>Approved: <see cref="DeviceTokenResult.AccessToken"/> is set.</summary>
    Approved
}

/// <summary>The result of one poll.</summary>
public sealed record DeviceTokenResult(DeviceTokenStatus Status, string? AccessToken = null);

/// <summary>A Ternary platform account.</summary>
public sealed record PlatformAccount(string Id, string Email, string Name);

/// <summary>A Ternary platform organization.</summary>
public sealed record PlatformOrganization(string Id, string Name);

/// <summary>The result of activating an instance.</summary>
public sealed record ActivationResult(string License, PlatformAccount Account, PlatformOrganization Organization);

/// <summary>The result of a check-in.</summary>
/// <param name="Revoked">The platform revoked the license.</param>
/// <param name="License">The refreshed license token, unless revoked.</param>
public sealed record CheckInResult(bool Revoked, string? License);

/// <summary>Thrown when the platform can't be reached or answers with an error.</summary>
public sealed class LicensingException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The Ternary platform's licensing API, as frozen in Ternary-Platform-Plan.md: device sign-in,
/// account lookup, activation and check-in.
/// </summary>
public interface ILicensingClient
{
    /// <summary>Starts a device sign-in.</summary>
    Task<DeviceAuthorization> AuthorizeDeviceAsync(CancellationToken token = default);

    /// <summary>Polls a device sign-in once.</summary>
    Task<DeviceTokenResult> PollDeviceTokenAsync(string deviceCode, CancellationToken token = default);

    /// <summary>The account an access token belongs to (used to sign in to an activated instance).</summary>
    Task<PlatformAccount> GetAccountAsync(string accessToken, CancellationToken token = default);

    /// <summary>Activates this instance for the signed-in account's chosen organization.</summary>
    Task<ActivationResult> ActivateAsync(string accessToken, Guid instanceId, string instanceName, string gearsVersion, CancellationToken token = default);

    /// <summary>Reports usage and receives a refreshed license.</summary>
    Task<CheckInResult> CheckInAsync(string license, Guid instanceId, string gearsVersion, LicenseUsage usage, CancellationToken token = default);
}

/// <summary>Calls the Ternary platform over HTTPS.</summary>
public sealed class PlatformLicensingClient(HttpClient http, IOptions<LicensingOptions> options) : ILicensingClient
{
    private const string ClientId = "gears";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private Uri Url(string path) => new(new Uri(options.Value.PlatformUrl.TrimEnd('/') + "/"), path);

    /// <inheritdoc/>
    public async Task<DeviceAuthorization> AuthorizeDeviceAsync(CancellationToken token = default)
        => await Send<DeviceAuthorization>(HttpMethod.Post, "device/authorize", null, new { clientId = ClientId }, token);

    /// <inheritdoc/>
    public async Task<DeviceTokenResult> PollDeviceTokenAsync(string deviceCode, CancellationToken token = default)
    {
        using var response = await Request(HttpMethod.Post, "device/token", null, new { clientId = ClientId, deviceCode }, token);
        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadFromJsonAsync<TokenBody>(Json, token);
            return new DeviceTokenResult(DeviceTokenStatus.Approved, body?.AccessToken);
        }
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorBody>(Json, token);
            return error?.Error switch
            {
                "authorization_pending" => new(DeviceTokenStatus.Pending),
                "slow_down" => new(DeviceTokenStatus.SlowDown),
                "expired_token" => new(DeviceTokenStatus.Expired),
                "access_denied" => new(DeviceTokenStatus.Denied),
                _ => throw new LicensingException($"The platform rejected the device token request: {error?.Error ?? "unknown error"}.")
            };
        }
        throw new LicensingException($"The platform answered {(int)response.StatusCode} to a device token request.");
    }

    /// <inheritdoc/>
    public async Task<PlatformAccount> GetAccountAsync(string accessToken, CancellationToken token = default)
        => await Send<PlatformAccount>(HttpMethod.Get, "me", accessToken, null, token);

    /// <inheritdoc/>
    public async Task<ActivationResult> ActivateAsync(string accessToken, Guid instanceId, string instanceName, string gearsVersion, CancellationToken token = default)
        => await Send<ActivationResult>(HttpMethod.Post, "activate", accessToken, new { instanceId, instanceName, gearsVersion }, token);

    /// <inheritdoc/>
    public async Task<CheckInResult> CheckInAsync(string license, Guid instanceId, string gearsVersion, LicenseUsage usage, CancellationToken token = default)
    {
        var body = await Send<CheckInBody>(HttpMethod.Post, "check-in", license,
            new { instanceId, gearsVersion, usage = new { usage.Projects, usage.BuilderSeats, usage.EditorSeats, usage.Viewers } }, token);
        return new CheckInResult(body.Status == "revoked", body.License);
    }

    private async Task<T> Send<T>(HttpMethod method, string path, string? bearer, object? body, CancellationToken token)
    {
        using var response = await Request(method, path, bearer, body, token);
        if (!response.IsSuccessStatusCode)
            throw new LicensingException($"The platform answered {(int)response.StatusCode} to {method} {path}.");
        return await response.Content.ReadFromJsonAsync<T>(Json, token)
            ?? throw new LicensingException($"The platform sent an empty answer to {method} {path}.");
    }

    private async Task<HttpResponseMessage> Request(HttpMethod method, string path, string? bearer, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, Url(path));
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        try
        {
            return await http.SendAsync(request, token);
        }
        catch (HttpRequestException ex)
        {
            throw new LicensingException($"The Ternary platform at {options.Value.PlatformUrl} can't be reached: {ex.Message}", ex);
        }
    }

    private sealed record TokenBody(string AccessToken, int ExpiresIn);
    private sealed record ErrorBody(string Error);
    private sealed record CheckInBody(string Status, string? License);
}
