using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Ternary.Gears.Licensing;

namespace Ternary.Gears.Core.Tests;

public class LicenseTokenTests
{
    private static readonly SecurityKey Key = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "test" };

    private static LicenseClaims Claims(Edition edition = Edition.Department) => new()
    {
        InstanceId = Guid.NewGuid(),
        OrganizationId = "org-1",
        OrganizationName = "Acme",
        Edition = edition,
        Limits = EditionLimits.For(edition),
        IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        Expires = DateTimeOffset.UtcNow.AddDays(30)
    };

    [Fact]
    public void WrittenToken_ReadsBackItsClaims()
    {
        var claims = Claims();
        var token = LicenseToken.Write(claims, Key, LicenseToken.PlatformIssuer);

        var read = LicenseToken.Read(token, [Key], [LicenseToken.PlatformIssuer], out var error);

        Assert.Null(error);
        Assert.Equal((claims.InstanceId, claims.OrganizationId, Edition.Department, claims.Limits),
            (read!.InstanceId, read.OrganizationId, read.Edition, read.Limits));
    }

    [Fact]
    public void TokenSignedByAnotherKey_IsRejected()
    {
        var other = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "test" };
        var token = LicenseToken.Write(Claims(), other, LicenseToken.PlatformIssuer);

        Assert.Null(LicenseToken.Read(token, [Key], [LicenseToken.PlatformIssuer], out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void TamperedToken_IsRejected()
    {
        var token = LicenseToken.Write(Claims(Edition.Community), Key, LicenseToken.PlatformIssuer);
        var parts = token.Split('.');
        var payload = Base64UrlEncoder.Decode(parts[1]).Replace("\"community\"", "\"enterprise\"").Replace("\"maxProjects\":1", "\"maxProjects\":-1");
        var tampered = $"{parts[0]}.{Base64UrlEncoder.Encode(payload)}.{parts[2]}";

        Assert.Null(LicenseToken.Read(tampered, [Key], [LicenseToken.PlatformIssuer], out _));
    }

    [Fact]
    public void DevIssuer_IsRejectedWhereOnlyThePlatformIsTrusted()
    {
        var token = LicenseToken.Write(Claims(), Key, LicenseToken.DevIssuer);

        Assert.Null(LicenseToken.Read(token, [Key], [LicenseToken.PlatformIssuer], out _));
    }

    [Fact]
    public void ExpiredToken_StillReads_SoTheServiceCanDecideWhatExpiryMeans()
    {
        var claims = Claims() with { IssuedAt = DateTimeOffset.UtcNow.AddDays(-40), Expires = DateTimeOffset.UtcNow.AddDays(-10) };
        var token = LicenseToken.Write(claims, Key, LicenseToken.PlatformIssuer);

        Assert.NotNull(LicenseToken.Read(token, [Key], [LicenseToken.PlatformIssuer], out _));
    }

    [Theory]
    [InlineData(-1, 1000, 1, true)]
    [InlineData(1, 0, 1, true)]
    [InlineData(1, 1, 1, false)]
    [InlineData(5, 4, 2, false)]
    public void Allows_ChecksAgainstTheLimit(int limit, int current, int adding, bool allowed)
        => Assert.Equal(allowed, EditionLimits.Allows(limit, current, adding));
}
