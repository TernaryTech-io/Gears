using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Keeps the Studio's sign-in tickets in the Gears database (<see cref="GearsSession"/>), so the
/// cookie carries only a session id and a session can be ended from the server: by the user, an
/// admin, a password change, or (with SSO) the identity provider's logout (Authentication plan, AU2).
/// </summary>
/// <remarks>
/// A session ends after <see cref="SignInOptions.IdleTimeout"/> without a request, and at its
/// absolute expiry however active. "Last seen" is written at most once a minute, and a failed
/// write (a parallel request got there first) is ignored.
/// </remarks>
public sealed class GearsTicketStore(
    IDataSourceProvider<IGearsRecord, Key> db,
    IDataProtectionProvider protection,
    IOptionsMonitor<SignInOptions> options,
    TimeProvider clock,
    ILogger<GearsTicketStore> logger) : ITicketStore
{
    /// <summary>The claim holding the session's id, in the stored ticket.</summary>
    public const string SessionClaim = "gears:session";

    private static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(1);
    private const int MaxUserAgent = 256;
    private readonly IDataProtector _protector = protection.CreateProtector("Ternary.Gears.Sessions");
    private readonly IDataProtector _idTokens = protection.CreateProtector("Ternary.Gears.Sessions.IdToken");

    /// <summary>The ID token a session's sign-in brought, for <c>id_token_hint</c>, or <see langword="null"/>.</summary>
    public string? IdTokenOf(GearsSession session)
    {
        if (string.IsNullOrEmpty(session.ProviderIdToken))
            return null;
        try
        {
            return _idTokens.Unprotect(session.ProviderIdToken);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public Task<string> StoreAsync(AuthenticationTicket ticket) => StoreAsync(ticket, null!, CancellationToken.None);

    public Task<string> StoreAsync(AuthenticationTicket ticket, CancellationToken cancellationToken) => StoreAsync(ticket, null!, cancellationToken);

    public Task<string> StoreAsync(AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var principal = ticket.Principal;
        if (principal.FindFirstValue(ClaimTypes.NameIdentifier) is not { } user || !Key.TryParse(user, out var userId))
            throw new InvalidOperationException("A sign-in ticket without a user id can't be stored.");
        var now = clock.GetUtcNow().UtcDateTime;
        var signedIn = long.TryParse(principal.FindFirstValue(GearsAuth.SignedInClaim), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
            : now;
        // The provider's ID token is kept apart, protected, and not in the ticket that every
        // request reads.
        var identity = principal.Identity as ClaimsIdentity;
        string? idToken = null;
        if (identity?.FindFirst(IdentityProviderEvents.ProviderIdTokenClaim) is { } idTokenClaim)
        {
            idToken = idTokenClaim.Value;
            identity.RemoveClaim(idTokenClaim);
        }
        var session = db.Insert(new GearsSession
        {
            UserId = userId,
            Method = principal.FindFirstValue(GearsAuth.MethodClaim) ?? string.Empty,
            Provider = principal.FindFirstValue(IdentityProviderEvents.ProviderClaim),
            ProviderSubject = principal.FindFirstValue(IdentityProviderEvents.ProviderSubjectClaim),
            ProviderSessionId = principal.FindFirstValue(IdentityProviderEvents.ProviderSessionClaim),
            ProviderIdToken = idToken is null ? null : _idTokens.Protect(idToken),
            Created = now,
            LastSeen = now,
            AbsoluteExpiry = signedIn + options.CurrentValue.AbsoluteTimeout,
            Ip = httpContext?.ClientIp(),
            UserAgent = Shorten(httpContext?.UserAgent())
        });
        // The ticket names its session, so the signed-in user's requests know which one is theirs.
        identity?.AddClaim(new Claim(SessionClaim, session.Id.ToString()));
        session.Ticket = Protect(ticket);
        db.Update(session);
        return Task.FromResult(session.Id.ToString());
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket) => RenewAsync(key, ticket, null!, CancellationToken.None);

    public Task RenewAsync(string key, AuthenticationTicket ticket, CancellationToken cancellationToken) => RenewAsync(key, ticket, null!, cancellationToken);

    public Task RenewAsync(string key, AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken)
    {
        // Twice: a parallel request may have just written "last seen".
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (Find(key) is not { } session)
                return Task.CompletedTask;
            // A ticket from a sign-in (not a renewal) doesn't name its session yet.
            if (ticket.Principal.FindFirstValue(SessionClaim) is null)
                (ticket.Principal.Identity as ClaimsIdentity)?.AddClaim(new Claim(SessionClaim, key));
            session.Ticket = Protect(ticket);
            session.LastSeen = clock.GetUtcNow().UtcDateTime;
            try
            {
                db.Update(session);
                return Task.CompletedTask;
            }
            catch (Exception ex) when (attempt == 0 && ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Renewing session {Session} conflicted; trying again.", key);
            }
        }
        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key) => RetrieveAsync(key, null!, CancellationToken.None);

    public Task<AuthenticationTicket?> RetrieveAsync(string key, CancellationToken cancellationToken) => RetrieveAsync(key, null!, cancellationToken);

    public Task<AuthenticationTicket?> RetrieveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken)
    {
        if (Find(key) is not { } session)
            return Task.FromResult<AuthenticationTicket?>(null);
        var now = clock.GetUtcNow().UtcDateTime;
        if (session.AbsoluteExpiry <= now || session.LastSeen + options.CurrentValue.IdleTimeout <= now)
        {
            TryDelete(session);
            return Task.FromResult<AuthenticationTicket?>(null);
        }
        if (now - session.LastSeen >= SeenEvery)
        {
            session.LastSeen = now;
            session.Ip = httpContext?.ClientIp() ?? session.Ip;
            try
            {
                db.Update(session);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Session {Session}'s last-seen time wasn't saved.", key);
            }
        }
        return Task.FromResult(Unprotect(session.Ticket));
    }

    public Task RemoveAsync(string key) => RemoveAsync(key, null!, CancellationToken.None);

    public Task RemoveAsync(string key, CancellationToken cancellationToken) => RemoveAsync(key, null!, cancellationToken);

    public Task RemoveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken)
    {
        if (Find(key) is { } session)
            TryDelete(session);
        return Task.CompletedTask;
    }

    private GearsSession? Find(string key)
        => !string.IsNullOrEmpty(key) && Key.TryParse(key, out var id) ? db.Find<GearsSession>(q => q.FirstOrDefault(s => s.Id == id)) : null;

    private void TryDelete(GearsSession session)
    {
        try
        {
            db.Delete(session);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Already gone (a parallel request, or the cleanup): nothing to do.
            logger.LogDebug(ex, "Session {Session} wasn't deleted.", session.Id);
        }
    }

    private string Protect(AuthenticationTicket ticket)
        => Convert.ToBase64String(_protector.Protect(TicketSerializer.Default.Serialize(ticket)));

    private AuthenticationTicket? Unprotect(string stored)
    {
        try
        {
            return TicketSerializer.Default.Deserialize(_protector.Unprotect(Convert.FromBase64String(stored)));
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException)
        {
            // The Data Protection keys changed: the session can't be read, so it's over.
            logger.LogInformation(ex, "A session's ticket couldn't be read; it's treated as ended.");
            return null;
        }
    }

    private static string? Shorten(string? agent) => agent is { Length: > MaxUserAgent } ? agent[..MaxUserAgent] : agent;
}
