using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Users;

namespace Ternary.Gears.Core.Tests;

/// <summary>Authentication plan AU10: an authenticator's codes, and what a reset from the server leaves.</summary>
public class SecondFactorServiceTests
{
    // RFC 6238 appendix B, SHA-1: the secret "12345678901234567890", its 8-digit codes' last 6.
    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Codes_MatchRfc6238(long unixSeconds, string code)
        => Assert.Equal(code, SecondFactorService.CodeAt("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", DateTimeOffset.FromUnixTimeSeconds(unixSeconds)));

    [Fact]
    public async Task ResetFromServer_TakesTheSecondFactorAway()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();
        var factors = host.Services.GetRequiredService<SecondFactorService>();

        var secret = factors.Start(admin, "Gears").Secret;
        Assert.Equal(SecondFactorService.RecoveryCodeCount, factors.Confirm(host.Users.Get(admin.Id), SecondFactorService.CodeAt(secret, DateTimeOffset.UtcNow)).Count);
        Assert.True(factors.Status(host.Users.Get(admin.Id)).Enabled);

        var (reset, _) = host.Users.ResetFromServer(admin.Email);
        Assert.Equal((false, 0), (factors.Status(reset).Enabled, factors.Status(reset).RecoveryCodesLeft));
        Assert.Null(host.Users.Get(admin.Id).TotpSecret);
    }
}
