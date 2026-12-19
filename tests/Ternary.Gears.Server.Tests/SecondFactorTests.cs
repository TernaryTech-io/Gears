using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU10: a second factor for password sign-in (an authenticator's TOTP codes,
/// with recovery codes), which anyone with a password can turn on, and which an instance setting
/// requires of break-glass admins (decision 9).
/// </summary>
public partial class SsoTests
{
    private const string OwnPassword = "their own passphrase";

    private static async Task<HttpResponseMessage> PasswordAsync(HttpClient client, string email, string password)
        => await client.PostAsJsonAsync("/api/auth/login", new { email, password }, Json);

    /// <summary>The right password for an account with a second factor: a challenge, and no session yet.</summary>
    private static async Task<string> ChallengeAsync(HttpClient client, string email, string password)
    {
        var answer = await Ok<JsonElement>(await PasswordAsync(client, email, password));
        Assert.True(answer.GetProperty("secondFactor").GetBoolean());
        Assert.Equal(401, (int)(await client.GetAsync("/api/auth/me")).StatusCode);
        return answer.GetProperty("challenge").GetString()!;
    }

    private static string SessionCookie(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode);
        return Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(GearsAuth.CookieName + "=", StringComparison.Ordinal)).Split(';')[0];
    }

    private static Task<HttpResponseMessage> SecondCodeAsync(HttpClient client, string challenge, string code)
        => client.PostAsJsonAsync("/api/auth/login/second-factor", new { challenge, code }, Json);

    [Fact]
    public async Task SecondFactor_IsSetUpFromAccount_ThenPasswordsNeedACode_EachUsedOnce_OrARecoveryCode()
    {
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        using var app = new GearsApp(Edition.Community, services => services.AddSingleton<TimeProvider>(clock));
        var admin = await app.ActivateAsync();
        var ann = await MemberAsync(app, admin, null, "ann@example.com", null);
        var elsewhere = await app.LoginAsync("ann@example.com", OwnPassword);

        var status = await Ok<JsonElement>(await ann.GetAsync("/api/auth/second-factor"));
        Assert.Equal((false, true, false), (status.GetProperty("enabled").GetBoolean(), status.GetProperty("canUse").GetBoolean(), status.GetProperty("required").GetBoolean()));
        await Problem(await ann.PostAsJsonAsync("/api/auth/second-factor/confirm", new { code = "123456" }, Json), 409, "conflict");

        // Set up: a secret for the app (and its QR code's address), confirmed by a code from it.
        var setup = await Ok<JsonElement>(await ann.PostAsync("/api/auth/second-factor/start", null));
        var secret = setup.GetProperty("secret").GetString()!;
        Assert.StartsWith("otpauth://totp/Gears%20%28Test%29%3Aann%40example.com?secret=" + secret, setup.GetProperty("uri").GetString());
        string Now() => SecondFactorService.CodeAt(secret, clock.Now);
        await Problem(await ann.PostAsJsonAsync("/api/auth/second-factor/confirm", new { code = "000000" == Now() ? "111111" : "000000" }, Json), 400, "validation");
        var setUpWith = Now();
        var recovery = (await Ok<JsonElement>(await ann.PostAsJsonAsync("/api/auth/second-factor/confirm", new { code = setUpWith }, Json)))
            .GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(SecondFactorService.RecoveryCodeCount, recovery.Count);
        Assert.All(recovery, c => Assert.Matches("^[a-z2-9]{5}-[a-z2-9]{5}$", c));
        Assert.Contains(Events(app), e => e.Outcome == SignInOutcome.SecondFactorChanged && e.Detail == "Set up an authenticator.");
        // Its other sessions end; this one stays.
        Assert.Equal(401, (int)(await elsewhere.GetAsync("/api/auth/me")).StatusCode);
        Assert.True((await Ok<JsonElement>(await ann.GetAsync("/api/auth/me"))).GetProperty("secondFactor").GetBoolean());
        await Problem(await ann.PostAsync("/api/auth/second-factor/start", null), 409, "conflict");

        // The password gives a challenge; a wrong code, or the code already used, doesn't sign in.
        var client = app.CreateClient();
        var challenge = await ChallengeAsync(client, "ann@example.com", OwnPassword);
        Assert.Equal(401, (int)(await SecondCodeAsync(client, challenge, setUpWith == "123456" ? "654321" : "123456")).StatusCode);
        Assert.Equal(401, (int)(await SecondCodeAsync(client, challenge, setUpWith)).StatusCode);
        Assert.Equal(2, Events(app).Count(e => e.Outcome == SignInOutcome.WrongCode));
        clock.Now += TimeSpan.FromSeconds(SecondFactorService.Period);
        var code = Now();
        Assert.Equal("ann@example.com", (await Ok<JsonElement>(await SecondCodeAsync(client, challenge, code))).GetProperty("email").GetString());
        await Ok<JsonElement>(await client.GetAsync("/api/auth/me"));
        Assert.Single(Events(app), e => e.Outcome == SignInOutcome.Success && e.Detail == "With an authenticator code.");
        // A challenge is spent once used, and a code works once.
        Assert.Equal(401, (int)(await SecondCodeAsync(app.CreateClient(), challenge, code)).StatusCode);
        var again = app.CreateClient();
        Assert.Equal(401, (int)(await SecondCodeAsync(again, await ChallengeAsync(again, "ann@example.com", OwnPassword), code)).StatusCode);

        // A recovery code, however it's typed, once.
        var withRecovery = app.CreateClient();
        await Ok<JsonElement>(await SecondCodeAsync(withRecovery, await ChallengeAsync(withRecovery, "ann@example.com", OwnPassword), recovery[0].Replace("-", "").ToUpperInvariant()));
        Assert.Single(Events(app), e => e.Detail == "With a recovery code (9 left).");
        var reused = app.CreateClient();
        Assert.Equal(401, (int)(await SecondCodeAsync(reused, await ChallengeAsync(reused, "ann@example.com", OwnPassword), recovery[0])).StatusCode);

        // Five wrong codes spend a challenge: then even the right one needs the password again.
        var guesser = app.CreateClient();
        var guessed = await ChallengeAsync(guesser, "ann@example.com", OwnPassword);
        for (var i = 0; i < 5; i++)
            await SecondCodeAsync(guesser, guessed, "99999" + i);
        clock.Now += TimeSpan.FromSeconds(SecondFactorService.Period);
        Assert.Equal(401, (int)(await SecondCodeAsync(guesser, guessed, Now())).StatusCode);

        // A sign-in finished by a code starts a new session, and ends a cookie already in the browser.
        clock.Now += TimeSpan.FromSeconds(SecondFactorService.Period);
        var planted = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false };
        var browser = app.CreateClient(planted);
        var oldCookie = SessionCookie(await PasswordAsync(browser, "dev@ternary.local", AdminPassword));
        browser.DefaultRequestHeaders.Add("Cookie", oldCookie);
        var pendingChallenge = (await Ok<JsonElement>(await PasswordAsync(browser, "ann@example.com", OwnPassword))).GetProperty("challenge").GetString()!;
        var fresh = SessionCookie(await SecondCodeAsync(browser, pendingChallenge, Now()));
        Assert.NotEqual(oldCookie, fresh);
        var replay = app.CreateClient(planted);
        replay.DefaultRequestHeaders.Add("Cookie", oldCookie);
        Assert.Equal(401, (int)(await replay.GetAsync("/api/auth/me")).StatusCode);

        // New recovery codes for a code; the old ones stop.
        clock.Now += TimeSpan.FromSeconds(SecondFactorService.Period);
        var renewed = await Ok<JsonElement>(await ann.PostAsJsonAsync("/api/auth/second-factor/recovery-codes", new { code = Now() }, Json));
        Assert.Equal(10, renewed.GetProperty("recoveryCodes").GetArrayLength());
        var old = app.CreateClient();
        Assert.Equal(401, (int)(await SecondCodeAsync(old, await ChallengeAsync(old, "ann@example.com", OwnPassword), recovery[1])).StatusCode);

        // An access token can't change it.
        var token = (await Ok<JsonElement>(await ann.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        var bearer = app.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await Problem(await bearer.PostAsJsonAsync("/api/auth/second-factor/disable", new { password = OwnPassword }, Json), 403, "forbidden");

        // Turned off with the password: a password alone signs in again.
        await Problem(await ann.PostAsJsonAsync("/api/auth/second-factor/disable", new { password = "not it at all" }, Json), 400, "validation");
        Assert.False((await Ok<JsonElement>(await ann.PostAsJsonAsync("/api/auth/second-factor/disable", new { password = OwnPassword }, Json))).GetProperty("enabled").GetBoolean());
        Assert.Equal("ann@example.com", (await Ok<JsonElement>(await PasswordAsync(app.CreateClient(), "ann@example.com", OwnPassword))).GetProperty("email").GetString());
    }

    [Fact]
    public async Task SecondFactor_RequiredOfBreakGlassAdmins_IsSetUpBeforeAnythingElse_AndAdminsCanResetIt()
    {
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        using var app = new GearsApp(Edition.Community, services => services.AddSingleton<TimeProvider>(clock));
        var admin = await app.ActivateAsync();
        Assert.True((await Ok<JsonElement>(await admin.GetAsync("/api/auth/me"))).GetProperty("breakGlass").GetBoolean());
        var ann = await MemberAsync(app, admin, null, "ann@example.com", null);
        await Problem(await ann.PutAsJsonAsync("/api/sign-in-settings", new { requireSecondFactorForBreakGlass = true }, Json), 403, "forbidden");

        var settings = await Ok<JsonElement>(await admin.PutAsJsonAsync("/api/sign-in-settings", new { requireSecondFactorForBreakGlass = true }, Json));
        Assert.True(settings.GetProperty("requireSecondFactorForBreakGlass").GetBoolean());

        // The break-glass admin can now only set one up, this session and the next.
        await Problem(await admin.GetAsync("/api/projects"), 403, "second_factor_setup_required");
        Assert.True((await Ok<JsonElement>(await admin.GetAsync("/api/auth/me"))).GetProperty("mustSetUpSecondFactor").GetBoolean());
        var fresh = await app.LoginAsync("dev@ternary.local", AdminPassword);
        await Problem(await fresh.GetAsync("/api/users"), 403, "second_factor_setup_required");
        // Others aren't asked.
        await Ok<JsonElement>(await ann.GetAsync("/api/projects"));

        var secret = (await Ok<JsonElement>(await admin.PostAsync("/api/auth/second-factor/start", null))).GetProperty("secret").GetString()!;
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/auth/second-factor/confirm", new { code = SecondFactorService.CodeAt(secret, clock.Now) }, Json));
        await Ok<JsonElement>(await admin.GetAsync("/api/projects"));
        Assert.True((await Ok<JsonElement>(await admin.GetAsync("/api/auth/second-factor"))).GetProperty("required").GetBoolean());
        await Problem(await admin.PostAsJsonAsync("/api/auth/second-factor/disable", new { password = AdminPassword }, Json), 409, "conflict");

        // Lost: another admin resets it, and it's set up again before anything else.
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/users", new { email = "boss@example.com", name = "Boss", password = "temporary password", isAdmin = true }, Json));
        var boss = await app.LoginAsync("boss@example.com", "temporary password");
        Assert.True((await boss.PostAsJsonAsync("/api/auth/password", new { currentPassword = "temporary password", newPassword = OwnPassword }, Json)).IsSuccessStatusCode);
        Assert.False((await Ok<JsonElement>(await boss.GetAsync("/api/users"))).EnumerateArray().Single(u => u.GetProperty("email").GetString() == "boss@example.com")
            .GetProperty("breakGlass").GetBoolean());
        var adminId = (await Ok<JsonElement>(await admin.GetAsync("/api/auth/me"))).GetProperty("id").GetString()!;
        await Problem(await ann.PostAsync($"/api/users/{adminId}/reset-second-factor", null), 403, "forbidden");
        Assert.False((await Ok<JsonElement>(await boss.PostAsync($"/api/users/{adminId}/reset-second-factor", null))).GetProperty("secondFactor").GetBoolean());
        Assert.Contains(Events(app), e => e.Outcome == SignInOutcome.SecondFactorChanged && e.Detail == "Second factor reset by boss@example.com.");
        Assert.Equal("dev@ternary.local", (await Ok<JsonElement>(await PasswordAsync(app.CreateClient(), "dev@ternary.local", AdminPassword))).GetProperty("email").GetString());
        await Problem(await admin.GetAsync("/api/projects"), 403, "second_factor_setup_required");

        // Not required any more: no gate.
        await Ok<JsonElement>(await boss.PutAsJsonAsync("/api/sign-in-settings", new { requireSecondFactorForBreakGlass = false }, Json));
        await Ok<JsonElement>(await admin.GetAsync("/api/projects"));
    }
}
