using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Locks out an email from one address after <see cref="SignInOptions.MaxFailures"/> failed
/// password sign-ins in a row, for <see cref="SignInOptions.Lockout"/>.
/// </summary>
/// <remarks>
/// Kept per email and address, not per email alone: someone elsewhere can't lock a break-glass
/// admin out by failing on purpose. Guessing from many addresses is slowed by the per-address
/// rate limit instead. Unknown emails are counted the same way, so a lockout doesn't reveal which
/// emails exist. Kept in memory: a restart forgets it.
/// </remarks>
public sealed class SignInThrottle(IOptionsMonitor<SignInOptions> options, TimeProvider clock)
{
    private const int MaxEntries = 10_000;
    private readonly ConcurrentDictionary<(string Email, string Ip), Entry> _entries = new();

    /// <summary>Whether this email is locked out from this address now.</summary>
    public bool IsLockedOut(string email, string? ip)
        => _entries.TryGetValue(Key(email, ip), out var entry) && entry.LockedUntil > clock.GetUtcNow();

    /// <summary>Counts a failure. Returns whether it locked the email out.</summary>
    public bool Failed(string email, string? ip)
    {
        var settings = options.CurrentValue;
        var now = clock.GetUtcNow();
        if (_entries.Count > MaxEntries)
            foreach (var stale in _entries.Where(e => e.Value.Last + settings.Lockout < now && e.Value.LockedUntil < now).Select(e => e.Key).ToList())
                _entries.TryRemove(stale, out _);
        var entry = _entries.AddOrUpdate(Key(email, ip),
            _ => new Entry(1, now, DateTimeOffset.MinValue),
            (_, old) => old.Last + settings.Lockout < now ? new Entry(1, now, DateTimeOffset.MinValue) : old with { Failures = old.Failures + 1, Last = now });
        if (entry.Failures < settings.MaxFailures)
            return false;
        _entries[Key(email, ip)] = new Entry(0, now, now + settings.Lockout);
        return true;
    }

    /// <summary>Forgets the failures after a successful sign-in.</summary>
    public void Succeeded(string email, string? ip) => _entries.TryRemove(Key(email, ip), out _);

    private static (string, string) Key(string email, string? ip) => ((email ?? string.Empty).Trim().ToLowerInvariant(), ip ?? string.Empty);

    private sealed record Entry(int Failures, DateTimeOffset Last, DateTimeOffset LockedUntil);
}
