using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>Authentication plan AU2: sessions kept on the server, and ending them.</summary>
public class SessionTests
{
    private const string Admin = "dev@ternary.local";

    private static async Task<JsonElement[]> Sessions(HttpClient client) => await Ok<JsonElement[]>(await client.GetAsync("/api/auth/sessions"));

    private static string Id(JsonElement element) => element.GetProperty("id").GetString()!;

    [Fact]
    public async Task Sessions_AreKeptOnTheServer_AndEndedFromAnotherBrowser()
    {
        using var app = new GearsApp();
        var first = await app.ActivateAsync();
        var second = await app.LoginAsync(Admin, AdminPassword);

        var listed = await Sessions(first);
        Assert.Equal(2, listed.Length);
        var mine = Assert.Single(listed, s => s.GetProperty("current").GetBoolean());
        Assert.Equal("setup", mine.GetProperty("method").GetString());
        var other = Assert.Single(listed, s => !s.GetProperty("current").GetBoolean());

        Assert.Equal(204, (int)(await first.DeleteAsync($"/api/auth/sessions/{Id(other)}")).StatusCode);
        await Problem(await second.GetAsync("/api/auth/me"), 401, "unauthorized");
        await Ok<JsonElement>(await first.GetAsync("/api/auth/me"));

        // The session is a row: deleting it on the server signs the browser out.
        var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        db.Delete(db.Find<GearsSession>(q => q.ToList()).Single());
        await Problem(await first.GetAsync("/api/auth/me"), 401, "unauthorized");
    }

    [Fact]
    public async Task SigningIn_AlwaysStartsANewSession_AndEndsTheOldOne()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        await MemberAsync(app, admin, null, "plain@example.com", null);
        var browser = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });

        var old = SessionCookie(await browser.PostAsJsonAsync("/api/auth/login", new { email = Admin, password = AdminPassword }, Json));
        browser.DefaultRequestHeaders.Add("Cookie", old);
        var fresh = SessionCookie(await browser.PostAsJsonAsync("/api/auth/login", new { email = "plain@example.com", password = "their own passphrase" }, Json));
        Assert.NotEqual(old, fresh);

        // Whoever held the old cookie (planted, or left behind) isn't signed in as anyone now.
        var replay = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        replay.DefaultRequestHeaders.Add("Cookie", old);
        await Problem(await replay.GetAsync("/api/auth/me"), 401, "unauthorized");
        // The admin's sessions are only the setup one.
        Assert.Single(await Sessions(admin));

        static string SessionCookie(HttpResponseMessage response)
        {
            Assert.True(response.IsSuccessStatusCode);
            var header = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(GearsAuth.CookieName + "=", StringComparison.Ordinal));
            return header.Split(';')[0];
        }
    }

    [Fact]
    public async Task EndingTheCurrentSession_SignsThisBrowserOut_AndEndOthersKeepsIt()
    {
        using var app = new GearsApp();
        var first = await app.ActivateAsync();
        var second = await app.LoginAsync(Admin, AdminPassword);
        var third = await app.LoginAsync(Admin, AdminPassword);

        var ended = await Ok<JsonElement>(await first.PostAsync("/api/auth/sessions/end-others", null));
        Assert.Equal(2, ended.GetProperty("ended").GetInt32());
        await Problem(await second.GetAsync("/api/auth/me"), 401, "unauthorized");
        await Problem(await third.GetAsync("/api/auth/me"), 401, "unauthorized");

        var current = Assert.Single(await Sessions(first));
        Assert.Equal(204, (int)(await first.DeleteAsync($"/api/auth/sessions/{Id(current)}")).StatusCode);
        await Problem(await first.GetAsync("/api/auth/me"), 401, "unauthorized");
    }

    [Fact]
    public async Task Admins_EndAUsersSessions_AndDisablingEndsThemToo()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var member = await MemberAsync(app, admin, null, "plain@example.com", null);
        var users = await Ok<JsonElement[]>(await admin.GetAsync("/api/users"));
        var id = Id(users.Single(u => u.GetProperty("email").GetString() == "plain@example.com"));

        Assert.Single(await Ok<JsonElement[]>(await admin.GetAsync($"/api/users/{id}/sessions")));
        await Problem(await member.GetAsync($"/api/users/{id}/sessions"), 403, "forbidden");
        Assert.Equal(1, (await Ok<JsonElement>(await admin.DeleteAsync($"/api/users/{id}/sessions"))).GetProperty("ended").GetInt32());
        await Problem(await member.GetAsync("/api/auth/me"), 401, "unauthorized");
        var log = await Ok<JsonElement[]>(await admin.GetAsync($"/api/users/sign-ins?user={id}"));
        Assert.Equal("SessionsEnded", log[0].GetProperty("outcome").GetString());

        // Disabled, then enabled again: the old session doesn't come back.
        var again = await app.LoginAsync("plain@example.com", "their own passphrase");
        await Ok<JsonElement>(await admin.PatchAsJsonAsync($"/api/users/{id}", new { disabled = true }, Json));
        await Ok<JsonElement>(await admin.PatchAsJsonAsync($"/api/users/{id}", new { disabled = false }, Json));
        await Problem(await again.GetAsync("/api/auth/me"), 401, "unauthorized");
        Assert.Empty(await Ok<JsonElement[]>(await admin.GetAsync($"/api/users/{id}/sessions")));
    }

    [Fact]
    public async Task ANewPassword_EndsYourOtherSessions_AndAResetEndsThemAll()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var other = await app.LoginAsync(Admin, AdminPassword);

        Assert.Equal(204, (int)(await admin.PostAsJsonAsync("/api/auth/password", new { currentPassword = AdminPassword, newPassword = "a brand new passphrase" }, Json)).StatusCode);
        await Problem(await other.GetAsync("/api/auth/me"), 401, "unauthorized");
        await Ok<JsonElement>(await admin.GetAsync("/api/auth/me"));

        var member = await MemberAsync(app, admin, null, "plain@example.com", null);
        var id = Id((await Ok<JsonElement[]>(await admin.GetAsync("/api/users"))).Single(u => u.GetProperty("email").GetString() == "plain@example.com"));
        await Ok<JsonElement>(await admin.PostAsync($"/api/users/{id}/reset-password", null));
        await Problem(await member.GetAsync("/api/auth/me"), 401, "unauthorized");
    }

    [Fact]
    public async Task Sessions_EndAfterTheIdleTimeout_AndArePruned()
    {
        using var app = new GearsApp(services: s => s.Configure<SignInOptions>(o => o.IdleTimeout = TimeSpan.FromSeconds(3)));
        var admin = await app.ActivateAsync();
        await app.LoginAsync(Admin, AdminPassword);

        await Task.Delay(TimeSpan.FromSeconds(4));
        await Problem(await admin.GetAsync("/api/auth/me"), 401, "unauthorized");
        // The other session was never used again: the cleanup deletes it.
        Assert.Equal(1, app.Services.GetRequiredService<Users.SessionService>().Prune(TimeSpan.FromSeconds(3)));
    }
}
