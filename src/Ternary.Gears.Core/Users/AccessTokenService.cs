using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>
/// Personal access tokens for the CLI. The plain token is shown once; only its hash is kept.
/// People who sign in through an identity provider get tokens that last at most
/// <see cref="SsoTokenLifetime"/> (Authentication plan, AU8): their own expiry is capped when
/// made, and an older token past that limit stops working.
/// </summary>
public sealed class AccessTokenService(IDataSourceProvider<IGearsRecord, Key> db, TimeProvider clock)
{
    /// <summary>The prefix every token starts with, so leaked tokens are easy to spot.</summary>
    public const string TokenPrefix = "gears_";

    /// <summary>How long tokens last for identity-provider users until an admin sets otherwise.</summary>
    public const int DefaultSsoTokenDays = 90;

    /// <summary>The longest <see cref="SsoTokenDays"/> an admin may set.</summary>
    public const int MaxSsoTokenDays = 365;

    /// <summary>How long tokens last, in days, for people who sign in through an identity provider.</summary>
    public int SsoTokenDays() => db.Find<GearsInstance>(q => q.FirstOrDefault())?.SsoTokenDays is { } days and > 0 ? days : DefaultSsoTokenDays;

    /// <summary>Sets <see cref="SsoTokenDays"/>.</summary>
    /// <exception cref="GearsException">Out of range, or setup isn't done.</exception>
    public void SetSsoTokenDays(int days)
    {
        if (days is < 1 or > MaxSsoTokenDays)
            throw new GearsException(GearsError.Validation, $"Tokens for identity-provider users last from 1 to {MaxSsoTokenDays} days.");
        var instance = db.Find<GearsInstance>(q => q.FirstOrDefault()) ?? throw new GearsException(GearsError.Conflict, "Finish setup first.");
        instance.SsoTokenDays = days;
        db.Update(instance);
    }

    /// <summary>The longest a token of an identity-provider user lasts.</summary>
    public TimeSpan SsoTokenLifetime() => TimeSpan.FromDays(SsoTokenDays());

    /// <summary>
    /// Whether the user signs in through an identity provider: linked to one that still exists,
    /// and not a break-glass admin (who keeps a password for when providers are down).
    /// </summary>
    public bool IsSsoUser(Key userId)
    {
        var user = db.Find<GearsUser>(q => q.FirstOrDefault(u => u.Id == userId));
        if (user is null || user.BreakGlass)
            return false;
        var logins = db.Find<UserLogin>(q => q.Where(l => l.UserId == userId).ToList()).Select(l => l.Provider).ToList();
        if (logins.Count == 0)
            return false;
        var providers = db.Find<IdentityProvider>(q => q.ToList()).Select(p => p.Id.ToString()).ToHashSet(StringComparer.Ordinal);
        return logins.Any(providers.Contains);
    }

    /// <summary>A user's tokens, newest first.</summary>
    public IReadOnlyList<AccessToken> List(Key userId)
        => [.. db.Find<AccessToken>(q => q.ToList()).Where(t => t.UserId == userId).OrderByDescending(t => t.Version.CreatedAt)];

    /// <summary>Creates a token.</summary>
    /// <returns>The record and the plain token, which can't be recovered later.</returns>
    public (AccessToken Record, string Token) Create(Key userId, string name, TimeSpan? lifetime = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new GearsException(GearsError.Validation, "Name the token, for example after the machine it's for.");
        if (IsSsoUser(userId))
        {
            var longest = SsoTokenLifetime();
            lifetime = lifetime is { } asked && asked < longest ? asked : longest;
        }
        var token = TokenPrefix + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var record = db.Insert(new AccessToken
        {
            UserId = userId,
            Name = name.Trim(),
            TokenHash = Hash(token),
            Prefix = token[..(TokenPrefix.Length + 6)],
            Expires = lifetime is { } l ? clock.GetUtcNow().UtcDateTime + l : null
        });
        return (record, token);
    }

    /// <summary>The token's record if it's valid and unexpired, updating when it was last used.</summary>
    public AccessToken? Validate(string token)
    {
        if (string.IsNullOrEmpty(token) || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
            return null;
        var hash = Hash(token);
        var record = db.Find<AccessToken>(q => q.FirstOrDefault(t => t.TokenHash == hash));
        var now = clock.GetUtcNow().UtcDateTime;
        if (record is null || record.Expires is { } expires && expires <= now)
            return null;
        // A token made before the limit (or before the user was linked) ends with it too.
        if ((record.Expires is null || record.Expires - record.Version.CreatedAt > SsoTokenLifetime())
            && now - record.Version.CreatedAt >= SsoTokenLifetime() && IsSsoUser(record.UserId))
            return null;
        if (record.LastUsed is null || now - record.LastUsed > TimeSpan.FromMinutes(5))
        {
            record.LastUsed = now;
            db.Update(record);
        }
        return record;
    }

    /// <summary>Revokes one of a user's tokens.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.NotFound"/>.</exception>
    public void Revoke(Key userId, Key tokenId)
    {
        var record = List(userId).FirstOrDefault(t => t.Id == tokenId)
            ?? throw new GearsException(GearsError.NotFound, "No such token.");
        db.Delete(record);
    }

    /// <summary>Revokes all of a user's tokens (a provider removed them over SCIM, AU9).</summary>
    /// <returns>How many there were.</returns>
    public int RevokeAll(Key userId)
    {
        var all = List(userId);
        if (all.Count > 0)
            db.Delete<AccessToken>([.. all]);
        return all.Count;
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
