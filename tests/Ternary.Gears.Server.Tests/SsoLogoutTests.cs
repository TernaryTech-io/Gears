using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>Authentication plan AU5: signing out at the provider, and the provider's back- and front-channel logout.</summary>
public partial class SsoTests
{
    private static async Task<HttpResponseMessage> BackChannelAsync(GearsApp app, string token, string slug = Slug)
    {
        using var client = app.CreateClient();
        return await client.PostAsync($"/api/auth/sso/{slug}/backchannel", new FormUrlEncodedContent(new Dictionary<string, string> { ["logout_token"] = token }));
    }

    private static async Task<bool> SignedInAsync(Browser browser) => (await browser.GetAsync("/api/auth/me")).IsSuccessStatusCode;

    private static async Task<Browser> SignInAsAsync(GearsApp app, FakeIdentityProvider idp, string subject, string? sid)
    {
        idp.User = new FakeUser(subject, $"{subject}@example.com", true, subject, Sid: sid);
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        return browser;
    }

    [Fact]
    public async Task BackChannelLogout_EndsTheSessionsItNames_AndRefusesEveryBadToken()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        Assert.Equal($"http://localhost/api/auth/sso/{Slug}/backchannel", provider.GetProperty("backChannelLogoutUri").GetString());
        var first = await SignInAsAsync(app, idp, "pat", "sid-1");
        var second = await SignInAsAsync(app, idp, "pat", "sid-2");
        var other = await SignInAsAsync(app, idp, "sam", "sid-3");

        // Every check refuses, with the OAuth error, and ends nothing.
        FakeLogout good = new() { Subject = "pat", Sid = "sid-1" };
        foreach (var (bad, problem) in new (FakeLogout, string)[]
        {
            (good with { Signing = "other-key" }, "Signature"),
            (good with { Signing = "none" }, "Signature"),
            (good with { Signing = "hs256-public" }, "Signature"),
            (good with { Issuer = "https://elsewhere.example.com" }, "Issuer"),
            (good with { Audience = "another-client" }, "Audience"),
            (good with { IssuedAgo = TimeSpan.FromMinutes(30) }, "Lifetime"),
            (good with { Nonce = true }, "Nonce"),
            (good with { Events = false }, "Events"),
            (good with { Typ = "at+jwt" }, "Type"),
            (good with { Subject = null, Sid = null }, "neither"),
            (good with { Jti = null }, "jti")
        })
        {
            var refused = await BackChannelAsync(app, idp.LogoutToken(bad));
            Assert.Equal(400, (int)refused.StatusCode);
            var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("invalid_request", body.GetProperty("error").GetString());
            Assert.Contains(problem, body.GetProperty("error_description").GetString());
            Assert.Equal("no-store", refused.Headers.CacheControl?.ToString());
        }
        Assert.Equal(400, (int)(await BackChannelAsync(app, "not a token")).StatusCode);
        Assert.Equal(404, (int)(await BackChannelAsync(app, idp.LogoutToken(good), "nobody")).StatusCode);
        Assert.True(await SignedInAsync(first));

        // The session it names ends; the same person's other session doesn't.
        var token = idp.LogoutToken(good);
        Assert.Equal(200, (int)(await BackChannelAsync(app, token)).StatusCode);
        Assert.False(await SignedInAsync(first));
        Assert.True(await SignedInAsync(second));
        var logged = Events(app).Last();
        Assert.Equal((SignInOutcome.SignedOutByProvider, "Back-channel logout ended 1 session."), (logged.Outcome, logged.Detail));

        // A token is good once.
        var replay = await BackChannelAsync(app, token);
        Assert.Contains("Replay", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error_description").GetString());

        // With no sid, every session of the subject's through this provider ends; only theirs.
        Assert.Equal(200, (int)(await BackChannelAsync(app, idp.LogoutToken(new FakeLogout { Subject = "pat" }))).StatusCode);
        Assert.False(await SignedInAsync(second));
        Assert.True(await SignedInAsync(other));

        // A sid and a subject that don't belong together end nothing.
        Assert.Equal(200, (int)(await BackChannelAsync(app, idp.LogoutToken(new FakeLogout { Subject = "pat", Sid = "sid-3" }))).StatusCode);
        Assert.True(await SignedInAsync(other));
    }

    [Fact]
    public async Task FrontChannelLogout_EndsTheSidItNames_OrThisBrowsersSession()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var first = await SignInAsAsync(app, idp, "pat", "sid-1");
        var second = await SignInAsAsync(app, idp, "pat", "sid-2");
        var anonymous = new Browser(app);

        // Another issuer is refused; Entra's sid without an issuer is taken.
        Assert.Equal(400, (int)(await anonymous.GetAsync($"/api/auth/sso/{Slug}/frontchannel?iss=https://elsewhere.example.com&sid=sid-1")).StatusCode);
        Assert.True(await SignedInAsync(first));
        var page = await anonymous.GetAsync($"/api/auth/sso/{Slug}/frontchannel?iss={Uri.EscapeDataString(idp.Issuer)}&sid=sid-1");
        Assert.Equal(200, (int)page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", page.Headers.CacheControl?.ToString());
        Assert.False(await SignedInAsync(first));
        Assert.True(await SignedInAsync(second));

        // With no sid, the cookie's session, if it's through this provider; the cookie goes too.
        Assert.Equal(200, (int)(await second.GetAsync($"/api/auth/sso/{Slug}/frontchannel")).StatusCode);
        Assert.False(second.SignedIn);
        Assert.Equal((SignInOutcome.SignedOutByProvider, "Front-channel logout ended 1 session."), (Events(app).Last().Outcome, Events(app).Last().Detail));

        // A password session isn't the provider's to end.
        Assert.Equal(200, (int)(await admin.GetAsync($"/api/auth/sso/{Slug}/frontchannel")).StatusCode);
        Assert.Equal(200, (int)(await admin.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task SigningOut_GoesOnToTheProvidersSignOutPage_WhenItsSetTo()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        Assert.False(provider.GetProperty("signOutAtProvider").GetBoolean());
        Assert.Equal("http://localhost/login", provider.GetProperty("postLogoutRedirectUri").GetString());

        // Off: Gears' session ends, and that's all.
        var browser = await SignInAsAsync(app, idp, "pat", "sid-1");
        Assert.Equal(204, (int)(await browser.SendAsync(HttpMethod.Post, "/api/auth/logout")).StatusCode);
        Assert.False(browser.SignedIn);

        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/identity-providers/{provider.GetProperty("id").GetString()}", new Dictionary<string, object?>
        {
            ["name"] = "Pocket ID", ["slug"] = Slug, ["enabled"] = true, ["issuer"] = idp.Issuer, ["clientId"] = FakeIdentityProvider.ClientId,
            ["justInTime"] = true, ["signOutAtProvider"] = true
        }, Json));

        // On: the answer names the provider's sign-out page, with the sign-in's ID token as the
        // hint. The session keeps that token protected, and out of its ticket.
        browser = await SignInAsAsync(app, idp, "pat", "sid-2");
        var session = Single<GearsSession>(app, s => s.ProviderSessionId == "sid-2");
        Assert.NotNull(session.ProviderIdToken);
        Assert.DoesNotContain("eyJ", session.ProviderIdToken);
        var signOut = await browser.SendAsync(HttpMethod.Post, "/api/auth/logout");
        Assert.Equal(200, (int)signOut.StatusCode);
        Assert.False(browser.SignedIn);
        var redirect = new Uri((await signOut.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("redirect").GetString()!);
        Assert.Equal(idp.Issuer + "/logout", redirect.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal(FakeIdentityProvider.ClientId, query["client_id"].ToString());
        Assert.Equal("http://localhost/login", query["post_logout_redirect_uri"].ToString());
        var hint = new JsonWebToken(query["id_token_hint"].ToString());
        Assert.Equal(("pat", "sid-2", idp.Issuer), (hint.Subject, hint.GetClaim("sid").Value, hint.Issuer));
    }
}
