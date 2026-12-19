using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Password sign-ins waiting for a second factor's code (Authentication plan, AU10): the right
/// password gives a challenge, not a session, and the challenge plus a right code gives the
/// session. Kept in memory: a challenge lasts minutes, takes a few tries, and a restart only
/// means signing in again.
/// </summary>
public sealed class SecondFactorChallenges(TimeProvider clock, IOptionsMonitor<SignInOptions> options)
{
    /// <summary>How many codes one challenge takes before it's spent.</summary>
    public const int Attempts = 5;

    private const int MaxPending = 1000;

    private sealed class Pending(Key userId, string email, DateTimeOffset expires)
    {
        public Key UserId { get; } = userId;
        public string Email { get; } = email;
        public DateTimeOffset Expires { get; } = expires;
        public int AttemptsLeft { get; set; } = Attempts;
    }

    private readonly ConcurrentDictionary<string, Pending> _pending = new();

    /// <summary>A challenge for a user whose password was right.</summary>
    public string Create(Key userId, string email)
    {
        var now = clock.GetUtcNow();
        foreach (var (key, old) in _pending)
            if (old.Expires <= now)
                _pending.TryRemove(key, out _);
        if (_pending.Count >= MaxPending)
            throw new GearsException(GearsError.Busy, "Too many sign-ins are waiting for a code. Try again in a minute.");
        var id = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _pending[id] = new Pending(userId, email, now + options.CurrentValue.SecondFactorLifetime);
        return id;
    }

    /// <summary>The user and email a live challenge is for, or <see langword="null"/>.</summary>
    public (Key UserId, string Email)? Find(string? challenge)
        => challenge is not null && _pending.TryGetValue(challenge, out var pending) && pending.Expires > clock.GetUtcNow()
            ? (pending.UserId, pending.Email)
            : null;

    /// <summary>A wrong code: one try fewer, and the challenge is spent after the last.</summary>
    /// <returns>Whether the challenge can take another code.</returns>
    public bool Failed(string challenge)
    {
        lock (_pending)
        {
            if (!_pending.TryGetValue(challenge, out var pending))
                return false;
            if (--pending.AttemptsLeft > 0)
                return true;
            _pending.TryRemove(challenge, out _);
            return false;
        }
    }

    /// <summary>Spends a challenge, once its code was right.</summary>
    public void Done(string challenge) => _pending.TryRemove(challenge, out _);
}
