using System.Security.Claims;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ternary.Gears.Licensing;

/// <summary>Reads, verifies and (for the dev stub and tests) writes license tokens: ES256 JWS.</summary>
public static class LicenseToken
{
    /// <summary>The issuer of platform licenses.</summary>
    public const string PlatformIssuer = "https://platform.ternary.tech";

    /// <summary>The issuer of dev-stub licenses.</summary>
    public const string DevIssuer = "urn:ternary:gears:dev";

    /// <summary>Signs <paramref name="claims"/> with <paramref name="key"/> (ES256).</summary>
    public static string Write(LicenseClaims claims, SecurityKey key, string issuer)
    {
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            IssuedAt = claims.IssuedAt.UtcDateTime,
            NotBefore = claims.IssuedAt.UtcDateTime,
            Expires = claims.Expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = claims.InstanceId.ToString(),
                ["org"] = claims.OrganizationId,
                ["orgName"] = claims.OrganizationName,
                ["edition"] = JsonNamingPolicy.CamelCase.ConvertName(claims.Edition.ToString()),
                ["maxProjects"] = claims.Limits.MaxProjects,
                ["maxSeats"] = claims.Limits.MaxSeats,
                ["maxViewers"] = claims.Limits.MaxViewers,
                ["offline"] = claims.Offline
            }
        });
    }

    /// <summary>
    /// Verifies the signature and issuer of <paramref name="token"/> and reads its claims. The
    /// lifetime isn't checked here: an expired license still says what was licensed, and
    /// <see cref="LicenseService"/> decides what expiry means.
    /// </summary>
    /// <returns>The claims, or <see langword="null"/> with <paramref name="error"/> set.</returns>
    public static LicenseClaims? Read(string token, IEnumerable<SecurityKey> trustedKeys, IEnumerable<string> issuers, out string? error)
    {
        error = null;
        var handler = new JsonWebTokenHandler();
        var result = handler.ValidateTokenAsync(token.Trim(), new TokenValidationParameters
        {
            ValidIssuers = issuers,
            ValidateAudience = false,
            ValidateLifetime = false,
            RequireExpirationTime = true,
            IssuerSigningKeys = trustedKeys,
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256]
        }).GetAwaiter().GetResult();
        if (!result.IsValid)
        {
            error = result.Exception?.Message ?? "The license token doesn't verify.";
            return null;
        }

        try
        {
            var jwt = (JsonWebToken)result.SecurityToken;
            var edition = Enum.Parse<Edition>(jwt.GetClaim("edition").Value, ignoreCase: true);
            return new LicenseClaims
            {
                InstanceId = Guid.Parse(jwt.Subject),
                OrganizationId = jwt.GetClaim("org").Value,
                OrganizationName = jwt.TryGetClaim("orgName", out var name) ? name.Value : string.Empty,
                Edition = edition,
                Limits = new EditionLimits(Int(jwt, "maxProjects"), Int(jwt, "maxSeats"), Int(jwt, "maxViewers")),
                Offline = jwt.TryGetClaim("offline", out var offline) && bool.TryParse(offline.Value, out var isOffline) && isOffline,
                IssuedAt = jwt.IssuedAt,
                Expires = jwt.ValidTo
            };
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            error = $"The license token is missing or has malformed claims: {ex.Message}";
            return null;
        }
    }

    /// <summary>A required integer claim. A missing limit must not read as unlimited.</summary>
    private static int Int(JsonWebToken jwt, string claim)
        => jwt.TryGetClaim(claim, out Claim value) && int.TryParse(value.Value, out var number)
            ? number
            : throw new FormatException($"Claim '{claim}' is missing or isn't a whole number.");
}
