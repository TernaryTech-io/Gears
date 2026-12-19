using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Auth;

/// <summary>What a checked logout token names: the provider's session id, its subject, or both.</summary>
public sealed record LogoutRequest(string? SessionId, string? Subject);

/// <summary>
/// Logout with identity providers (Authentication plan, AU5): the address of the provider's sign-out
/// page when signing out of Gears, and the checks on a back-channel logout token (OpenID Connect
/// Back-Channel Logout 1.0).
/// </summary>
public static class ProviderLogout
{
    /// <summary>The event a logout token's <c>events</c> claim must hold.</summary>
    public const string BackChannelEvent = "http://schemas.openid.net/event/backchannel-logout";

    /// <summary>How old a logout token may be (its <c>iat</c>).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The provider's sign-out page for the session's sign-in, with <c>id_token_hint</c> and
    /// <c>post_logout_redirect_uri</c>; <see langword="null"/> when the session isn't through a
    /// provider set to sign out there too, or the provider has no sign-out page.
    /// </summary>
    public static async Task<string?> SignOutAddressAsync(HttpContext context, GearsSession session)
    {
        var services = context.RequestServices;
        if (session.Provider is not { } id || !Key.TryParse(id, out var key)
            || services.GetRequiredService<IdentityProviderService>().Find(key) is not { Enabled: true, SignOutAtProvider: true } provider)
            return null;
        if (provider.Kind == IdentityProviderKind.GitHub)
            return null;
        if (provider.Kind == IdentityProviderKind.Saml)
        {
            try
            {
                return SamlSignIn.SignOutAddress(context, provider, session);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                services.GetRequiredService<ILogger<IdentityProviderSchemes>>().LogWarning(e, "{Provider}'s single logout couldn't be started.", provider.Name);
                return null;
            }
        }
        string? endpoint;
        var options = IdentityProviderSchemes.OptionsOf(provider, services);
        try
        {
            endpoint = options.ConfigurationManager is { } manager
                ? (await manager.GetConfigurationAsync(context.RequestAborted)).EndSessionEndpoint
                : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The provider can't be reached: Gears' own session ends all the same.
            services.GetRequiredService<ILogger<IdentityProviderSchemes>>().LogWarning(e, "{Provider}'s sign-out page couldn't be found.", provider.Name);
            return null;
        }
        if (string.IsNullOrEmpty(endpoint))
            return null;
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = provider.ClientId,
            ["post_logout_redirect_uri"] = IdentityProviderSchemes.PublicBase(context) + IdentityProviderSchemes.PostLogoutPath
        };
        if (services.GetRequiredService<GearsTicketStore>().IdTokenOf(session) is { } hint)
            query["id_token_hint"] = hint;
        return QueryHelpers.AddQueryString(endpoint, query);
    }

    /// <summary>
    /// Checks a back-channel logout token like an ID token (signature against the provider's
    /// keys, issuer, audience, expiry when it has one), then as the specification says: an
    /// <c>iat</c> no older than <see cref="MaxAge"/>, the logout event, no <c>nonce</c>, a
    /// <c>sid</c> or <c>sub</c>, and a <c>jti</c> not seen before.
    /// </summary>
    /// <returns>What it names, or why it's refused.</returns>
    public static async Task<(LogoutRequest? Request, string? Problem)> CheckAsync(IdentityProvider provider, string token, IServiceProvider services, CancellationToken cancellationToken)
    {
        var options = IdentityProviderSchemes.OptionsOf(provider, services);
        if (options.ConfigurationManager is not { } manager)
            return (null, "The provider's settings couldn't be read.");
        var clock = services.GetRequiredService<TimeProvider>();
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        TokenValidationResult result;
        for (var attempt = 0; ; attempt++)
        {
            Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration configuration;
            try
            {
                configuration = await manager.GetConfigurationAsync(cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return (null, $"The provider's discovery document couldn't be read: {e.Message}");
            }
            result = await handler.ValidateTokenAsync(token, new TokenValidationParameters
            {
                ValidIssuer = string.IsNullOrEmpty(configuration.Issuer) ? provider.Issuer : configuration.Issuer,
                ValidAudience = provider.ClientId,
                IssuerSigningKeys = configuration.SigningKeys,
                ValidAlgorithms = ConfigureIdentityProvider.Algorithms,
                RequireSignedTokens = true,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateIssuerSigningKey = true,
                // exp came late to the specification: checked when it's there.
                RequireExpirationTime = false,
                ValidateLifetime = true,
                ClockSkew = Skew
            });
            // Keys may have rolled over since they were read: read them again, once.
            if (!result.IsValid && attempt == 0 && result.Exception is SecurityTokenSignatureKeyNotFoundException)
            {
                manager.RequestRefresh();
                continue;
            }
            break;
        }
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
            return (null, IdentityProviderEvents.Describe(result.Exception));

        if (jwt.Typ is { Length: > 0 } typ && !typ.Equals("logout+jwt", StringComparison.OrdinalIgnoreCase) && !typ.Equals("JWT", StringComparison.OrdinalIgnoreCase))
            return (null, $"Type: a logout token's typ is logout+jwt, not {typ}.");
        if (!jwt.TryGetPayloadValue<long>("iat", out var issuedAt))
            return (null, "Lifetime: the logout token has no iat.");
        var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(issuedAt);
        if (age > MaxAge + Skew || age < -Skew)
            return (null, $"Lifetime: the logout token was issued {(age < TimeSpan.Zero ? "in the future" : $"{(int)age.TotalMinutes} minutes ago")}.");
        if (jwt.TryGetClaim("nonce", out _))
            return (null, "Nonce: a logout token mustn't have a nonce.");
        if (!HasLogoutEvent(jwt))
            return (null, $"Events: the logout token's events claim doesn't hold {BackChannelEvent}.");
        var sid = jwt.TryGetClaim("sid", out var sidClaim) && sidClaim.Value.Length > 0 ? sidClaim.Value : null;
        var sub = jwt.Subject is { Length: > 0 } subject ? subject : null;
        if (sid is null && sub is null)
            return (null, "The logout token names neither a session (sid) nor a subject (sub).");
        if (jwt.Id is not { Length: > 0 } jti)
            return (null, "The logout token has no jti.");
        if (!services.GetRequiredService<SsoStateCache>().FirstUse($"logout\n{jwt.Issuer}\n{jti}"))
            return (null, "Replay: this logout token was used before.");
        return (new LogoutRequest(sid, sub), null);
    }

    /// <summary>Whether the token's <c>events</c> claim is a JSON object holding the back-channel logout event, itself an object.</summary>
    private static bool HasLogoutEvent(JsonWebToken jwt)
    {
        if (!jwt.TryGetClaim("events", out var claim))
            return false;
        try
        {
            using var events = JsonDocument.Parse(claim.Value);
            return events.RootElement.ValueKind == JsonValueKind.Object
                && events.RootElement.TryGetProperty(BackChannelEvent, out var value)
                && value.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Ends the sessions a provider's logout names, and logs each one's user as signed out by the provider.</summary>
    /// <returns>How many were ended.</returns>
    public static int End(IdentityProvider provider, LogoutRequest request, string channel, HttpContext context)
    {
        var services = context.RequestServices;
        var ended = services.GetRequiredService<SessionService>().EndForProvider(provider.Id.ToString(), request.SessionId, request.Subject);
        var users = services.GetRequiredService<UserService>();
        var log = services.GetRequiredService<SignInLog>();
        foreach (var userId in ended.Select(s => s.UserId).Distinct())
        {
            GearsUser? user;
            try
            {
                user = users.Get(userId);
            }
            catch (GearsException)
            {
                continue;
            }
            var count = ended.Count(s => s.UserId == userId);
            log.Record(user, null, "sso", SignInOutcome.SignedOutByProvider, context.ClientIp(), context.UserAgent(), provider.Id.ToString(),
                $"{channel} logout ended {count} session{(count == 1 ? string.Empty : "s")}.");
        }
        return ended.Count;
    }
}
