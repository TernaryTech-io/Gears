using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>Personal access tokens for the CLI. The plain token is shown once; only its hash is kept.</summary>
public sealed class AccessTokenService(IDataSourceProvider<IGearsRecord, Key> db, TimeProvider clock)
{
    /// <summary>The prefix every token starts with, so leaked tokens are easy to spot.</summary>
    public const string TokenPrefix = "gears_";

    /// <summary>A user's tokens, newest first.</summary>
    public IReadOnlyList<AccessToken> List(Key userId)
        => [.. db.Find<AccessToken>(q => q.ToList()).Where(t => t.UserId == userId).OrderByDescending(t => t.Version.CreatedAt)];

    /// <summary>Creates a token.</summary>
    /// <returns>The record and the plain token, which can't be recovered later.</returns>
    public (AccessToken Record, string Token) Create(Key userId, string name, TimeSpan? lifetime = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new GearsException(GearsError.Validation, "Name the token, for example after the machine it's for.");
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

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
