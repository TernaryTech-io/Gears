using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Licensing;
using Ternary.Gears.Server.Auth;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>Authentication plan AU1: lockouts, rate limits, the cookie, timeouts, reset-admin and the sign-in log.</summary>
public class SignInTests
{
    private const string Admin = "dev@ternary.local";

    private static Task<HttpResponseMessage> Login(HttpClient client, string email, string password)
        => client.PostAsJsonAsync("/api/auth/login", new { email, password }, Json);

    [Fact]
    public async Task Login_LocksOutAnEmail_AfterTenFailures_EvenForTheRightPassword()
    {
        using var app = new GearsApp();
        var admin = await app.ActivateAsync();
        var client = app.CreateClient();

        for (var i = 0; i < 10; i++)
            await Problem(await Login(client, Admin, "wrong password!!"), 401, "unauthorized");
        await Problem(await Login(client, Admin, AdminPassword), 429, "busy");
        // Another email from the same address isn't locked out.
        await Problem(await Login(client, "other@example.com", "wrong password!!"), 401, "unauthorized");

        var log = await Ok<JsonElement[]>(await admin.GetAsync("/api/users/sign-ins"));
        string Outcome(JsonElement e) => e.GetProperty("outcome").GetString()!;
        Assert.Equal(10, log.Count(e => Outcome(e) == "WrongPassword"));
        Assert.Single(log, e => Outcome(e) == "LockedOut");
        Assert.Single(log, e => Outcome(e) == "UnknownEmail" && e.GetProperty("email").GetString() == "other@example.com");
        Assert.Single(log, e => Outcome(e) == "Success" && e.GetProperty("method").GetString() == "setup");
    }

    [Fact]
    public async Task SignInEndpoints_AreRateLimited_PerAddress()
    {
        using var app = new GearsApp(services: s => s.Configure<SignInOptions>(o => o.RequestsPerMinute = 3));
        await app.ActivateAsync(); // two of the three: setup is limited too
        var client = app.CreateClient();

        await Problem(await Login(client, Admin, "wrong password!!"), 401, "unauthorized");
        await Problem(await Login(client, Admin, AdminPassword), 429, "busy");
        // The setup state isn't limited.
        await Ok<JsonElement>(await client.GetAsync("/api/setup"));
    }

    [Fact]
    public async Task TheCookie_IsLax_AndSecure_WhenThePublicUrlIsHttps()
    {
        using (var plain = new GearsApp())
        {
            await plain.ActivateAsync();
            var cookie = SessionCookie(await Login(plain.CreateClient(), Admin, AdminPassword));
            Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
        }

        using var proxied = new GearsApp(services: s => s.Configure<GearsServerOptions>(o => o.PublicUrl = "https://gears.example.com"));
        await proxied.ActivateAsync();
        var secure = SessionCookie(await Login(proxied.CreateClient(), Admin, AdminPassword));
        Assert.Contains("samesite=lax", secure, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", secure, StringComparison.OrdinalIgnoreCase);

        static string SessionCookie(HttpResponseMessage response)
        {
            Assert.True(response.IsSuccessStatusCode);
            return Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(GearsAuth.CookieName + "=", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sessions_EndAtTheAbsoluteTimeout_HoweverActive()
    {
        using var app = new GearsApp(services: s => s.Configure<SignInOptions>(o => o.AbsoluteTimeout = TimeSpan.FromSeconds(3)));
        var admin = await app.ActivateAsync();

        await Ok<JsonElement>(await admin.GetAsync("/api/auth/me"));
        await Task.Delay(TimeSpan.FromSeconds(4));
        await Problem(await admin.GetAsync("/api/auth/me"), 401, "unauthorized");
    }

    [Fact]
    public async Task ResetAdmin_GivesATemporaryPassword_FromTheServer()
    {
        using var app = new GearsApp();
        var admin = await app.ActivateAsync();
        var (output, error) = (new StringWriter(), new StringWriter());

        Assert.Equal(0, GearsServer.ResetAdmin(app.Services, Admin, output, error));
        var temporary = Regex.Match(output.ToString(), $"{Regex.Escape(Admin)}: (\\S+)").Groups[1].Value;
        var reset = await app.LoginAsync(Admin, temporary);
        Assert.True((await Ok<JsonElement>(await reset.GetAsync("/api/auth/me"))).GetProperty("mustChangePassword").GetBoolean());
        await Problem(await Login(app.CreateClient(), Admin, AdminPassword), 401, "unauthorized");

        Assert.Equal(1, GearsServer.ResetAdmin(app.Services, "nobody@example.com", output, error));
        Assert.Contains("No admin has the email", error.ToString());
    }

    [Fact]
    public async Task SignInLog_IsForAdmins_AndRecordsSignOuts()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var member = await MemberAsync(app, admin, null, "plain@example.com", null);

        await Problem(await member.GetAsync("/api/users/sign-ins"), 403, "forbidden");
        Assert.Equal(204, (int)(await member.PostAsync("/api/auth/logout", null)).StatusCode);

        var users = await Ok<JsonElement[]>(await admin.GetAsync("/api/users"));
        var plain = users.Single(u => u.GetProperty("email").GetString() == "plain@example.com");
        Assert.NotEqual(JsonValueKind.Null, plain.GetProperty("lastSignIn").ValueKind);
        Assert.True(users.Single(u => u.GetProperty("email").GetString() == Admin).GetProperty("breakGlass").GetBoolean());

        var log = await Ok<JsonElement[]>(await admin.GetAsync($"/api/users/sign-ins?user={plain.GetProperty("id").GetString()}"));
        Assert.Equal(["SignedOut", "Success"], log.Select(e => e.GetProperty("outcome").GetString()));
    }
}
