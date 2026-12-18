using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>The sign-in log: every sign-in, failed sign-in and sign-out, for admins to read.</summary>
public sealed class SignInLog(IDataSourceProvider<IGearsRecord, Key> db, TimeProvider clock)
{
    /// <summary>How long events are kept.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private const int MaxEmail = 256;
    private const int MaxUserAgent = 256;
    private const int MaxDetail = 500;

    /// <summary>Records an event.</summary>
    /// <param name="user">The user, when one matched.</param>
    /// <param name="email">The email given; the user's when <see langword="null"/>.</param>
    /// <param name="method">How: <c>password</c>, <c>setup</c>, <c>recovery</c>, <c>server</c> or <c>sso</c>.</param>
    /// <param name="outcome">What happened.</param>
    /// <param name="ip">The client's address.</param>
    /// <param name="userAgent">The browser's user agent.</param>
    /// <param name="provider">The <see cref="IdentityProvider"/>'s id, for a sign-in through one.</param>
    /// <param name="detail">More about a failure.</param>
    public void Record(GearsUser? user, string? email, string method, SignInOutcome outcome, string? ip = null, string? userAgent = null,
        string? provider = null, string? detail = null)
    {
        var given = (email ?? user?.Email ?? string.Empty).Trim().ToLowerInvariant();
        db.Insert(new SignInEvent
        {
            At = clock.GetUtcNow().UtcDateTime,
            UserId = user?.Id.ToString() ?? string.Empty,
            Email = given.Length > MaxEmail ? given[..MaxEmail] : given,
            Method = method,
            Outcome = outcome,
            Provider = provider,
            Detail = detail is { Length: > MaxDetail } ? detail[..MaxDetail] : detail,
            Ip = ip,
            UserAgent = userAgent is { Length: > MaxUserAgent } ? userAgent[..MaxUserAgent] : userAgent
        });
    }

    /// <summary>The latest events, newest first, for one user or everyone.</summary>
    /// <param name="userId">Only this user's, or everyone's when <see langword="null"/>.</param>
    /// <param name="limit">The most to return.</param>
    public IReadOnlyList<SignInEvent> Recent(Key? userId = null, int limit = 200)
    {
        var since = clock.GetUtcNow().UtcDateTime - Retention;
        var events = db.Find<SignInEvent>(q => q.Where(e => e.At >= since).ToList());
        var id = userId?.ToString();
        return [.. events.Where(e => id is null || e.UserId == id).OrderByDescending(e => e.At).Take(Math.Clamp(limit, 1, 1000))];
    }

    /// <summary>Deletes events older than <see cref="Retention"/>.</summary>
    /// <returns>How many were deleted.</returns>
    public int Prune()
    {
        var cutoff = clock.GetUtcNow().UtcDateTime - Retention;
        var old = db.Find<SignInEvent>(q => q.Where(e => e.At < cutoff).ToList()).ToList();
        if (old.Count > 0)
            db.Delete<SignInEvent>(old);
        return old.Count;
    }
}
