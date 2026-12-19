using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU3: signing in with an OpenID Connect identity provider (a fake one on a
/// loopback port), linking, just-in-time users, and every check a token must pass.
/// </summary>
public partial class SsoTests
{
    private const string Slug = "pocket";

    private static GearsApp NewApp(Edition edition = Edition.Enterprise)
        => new(edition, services => services.Configure<SignInOptions>(o => o.AllowHttpIdentityProviders = true));

    /// <summary>A browser that keeps its own cookies, Secure ones included, and doesn't follow redirects.</summary>
    private sealed class Browser(GearsApp app)
    {
        private readonly HttpClient _client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        public Dictionary<string, string> Cookies { get; private set; } = [];

        public Browser WithCookies(Dictionary<string, string> cookies)
        {
            Cookies = new(cookies);
            return this;
        }

        public bool SignedIn => Cookies.ContainsKey(GearsAuth.CookieName);

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content = null)
        {
            using var request = new HttpRequestMessage(method, url) { Content = content };
            if (Cookies.Count > 0)
                request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
            var response = await _client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var headers))
                foreach (var header in headers)
                {
                    var pair = header.Split(';')[0];
                    var name = pair[..pair.IndexOf('=')];
                    var value = pair[(pair.IndexOf('=') + 1)..];
                    if (value.Length == 0 || header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                        Cookies.Remove(name);
                    else
                        Cookies[name] = value;
                }
            return response;
        }

        public Task<HttpResponseMessage> GetAsync(string url) => SendAsync(HttpMethod.Get, url);

        public Task<HttpResponseMessage> PostJsonAsync(string url, object body) => SendAsync(HttpMethod.Post, url, JsonContent.Create(body, options: Json));

        public async Task PasswordSignInAsync(string email, string password)
            => await Ok<JsonElement>(await PostJsonAsync("/api/auth/login", new { email, password }));

        public async Task<JsonElement> MeAsync() => await Ok<JsonElement>(await GetAsync("/api/auth/me"));
    }

    /// <summary>One trip through the provider: start, the provider's answer, and the form post back.</summary>
    private sealed record Trip(HttpResponseMessage Callback, string Location, Dictionary<string, string> CookiesBefore, Dictionary<string, string> Form);

    private static async Task<Trip> SsoAsync(Browser browser, string startUrl = $"/api/auth/sso/{Slug}/start")
    {
        var start = await browser.GetAsync(startUrl);
        Assert.True((int)start.StatusCode == 302, $"{(int)start.StatusCode}: {await start.Content.ReadAsStringAsync()}");
        using var http = new HttpClient();
        var answer = await http.GetFromJsonAsync<JsonElement>(start.Headers.Location!);
        Assert.Equal("form_post", answer.GetProperty("response_mode").GetString());
        var form = new Dictionary<string, string> { ["code"] = answer.GetProperty("code").GetString()!, ["state"] = answer.GetProperty("state").GetString()! };
        var before = new Dictionary<string, string>(browser.Cookies);
        var callback = await browser.SendAsync(HttpMethod.Post, new Uri(answer.GetProperty("redirect_uri").GetString()!).PathAndQuery, new FormUrlEncodedContent(form));
        Assert.True((int)callback.StatusCode == 302, $"{(int)callback.StatusCode}: {await callback.Content.ReadAsStringAsync()}");
        return new Trip(callback, callback.Headers.Location!.OriginalString, before, form);
    }

    private static async Task<JsonElement> AddProviderAsync(HttpClient admin, FakeIdentityProvider idp, Action<Dictionary<string, object?>>? change = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = "Pocket ID", ["slug"] = Slug, ["enabled"] = true, ["issuer"] = idp.Issuer,
            ["clientId"] = FakeIdentityProvider.ClientId, ["clientSecret"] = FakeIdentityProvider.ClientSecret, ["justInTime"] = false
        };
        change?.Invoke(body);
        return await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers", body, Json));
    }

    private static List<SignInEvent> Events(GearsApp app)
        => [.. app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<SignInEvent>(q => q.ToList()).OrderBy(e => e.At).ThenBy(e => e.Id.ToString())];

    private static T Single<T>(GearsApp app, Func<T, bool> where) where T : RecordBase, IGearsRecord
        => Assert.Single(app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<T>(q => q.ToList()), t => where(t));

    [Fact]
    public async Task JustInTime_CreatesTheUser_SignsThemIn_AndKeepsTheirProfileCurrent()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        Assert.Equal($"http://localhost/api/auth/sso/{Slug}/callback", provider.GetProperty("redirectUri").GetString());
        Assert.False(provider.TryGetProperty("clientSecret", out _));
        Assert.True(provider.GetProperty("hasSecret").GetBoolean());

        var choices = await Ok<JsonElement>(await app.CreateClient().GetAsync("/api/auth/providers"));
        Assert.Equal("Pocket ID", Assert.Single(choices.GetProperty("providers").EnumerateArray()).GetProperty("name").GetString());

        // A browser already signed in (as the admin) signs in through the provider: a new session, and the old one ends.
        var browser = new Browser(app);
        await browser.PasswordSignInAsync("dev@ternary.local", AdminPassword);
        var adminCookie = browser.Cookies[GearsAuth.CookieName];
        idp.User = new FakeUser("subject-1", "pat@example.com", true, "Pat Example", Sid: "idp-session-1");
        var trip = await SsoAsync(browser, $"/api/auth/sso/{Slug}/start?next=/projects/abc");
        Assert.Equal("/projects/abc", trip.Location);
        Assert.NotEqual(adminCookie, browser.Cookies[GearsAuth.CookieName]);
        var stale = await new Browser(app).WithCookies(new() { [GearsAuth.CookieName] = adminCookie }).GetAsync("/api/auth/me");
        await Problem(stale, 401, "unauthorized");

        var me = await browser.MeAsync();
        Assert.Equal("pat@example.com", me.GetProperty("email").GetString());
        Assert.Equal("Pat Example", me.GetProperty("name").GetString());
        Assert.False(me.GetProperty("hasPassword").GetBoolean());
        Assert.Equal(["Pocket ID"], me.GetProperty("externalLogins").EnumerateArray().Select(e => e.GetString()));
        var session = Assert.Single(await Ok<JsonElement[]>(await browser.GetAsync("/api/auth/sessions")));
        Assert.Equal("sso", session.GetProperty("method").GetString());
        Assert.Equal("Pocket ID", session.GetProperty("provider").GetString());

        var providerId = provider.GetProperty("id").GetString()!;
        var login = Single<UserLogin>(app, l => l.Provider == providerId);
        Assert.Equal(("subject-1", idp.Issuer), (login.Subject, login.Issuer));
        var user = Single<GearsUser>(app, u => u.Email == "pat@example.com");
        Assert.Equal(providerId, user.CreatedBy);
        var stored = Single<GearsSession>(app, s => s.UserId == user.Id);
        Assert.Equal((providerId, "subject-1", "idp-session-1"), (stored.Provider, stored.ProviderSubject, stored.ProviderSessionId));

        // The subject, not the email, says who it is: a new email at the provider updates the profile.
        idp.User = idp.User with { Email = "pat@new.example.com", Name = "Pat New" };
        await SsoAsync(new Browser(app));
        user = Single<GearsUser>(app, u => u.Id == user.Id);
        Assert.Equal(("pat@new.example.com", "Pat New"), (user.Email, user.Name));
        Assert.Equal(2, Events(app).Count(e => e.Method == "sso" && e.Outcome == SignInOutcome.Success && e.Provider == providerId));
    }

    [Fact]
    public async Task WithoutALink_OrWithAnEmailAnotherUserHas_SignInIsRefused_AndLogged()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        await AddProviderAsync(admin, idp);

        var browser = new Browser(app);
        var trip = await SsoAsync(browser);
        Assert.Equal($"/login?sso=NotLinked&provider={Slug}", trip.Location);
        Assert.False(browser.SignedIn);
        Assert.Equal(SignInOutcome.NotLinked, Events(app).Last().Outcome);

        // Just in time, but a Gears user already has the email: they link it from their Account page instead.
        var provider = await Ok<JsonElement[]>(await admin.GetAsync("/api/identity-providers"));
        await MemberAsync(app, admin, null, "pat@example.com", null);
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/identity-providers/{provider[0].GetProperty("id").GetString()}", new
        {
            name = "Pocket ID", slug = Slug, enabled = true, issuer = idp.Issuer, clientId = FakeIdentityProvider.ClientId, justInTime = true
        }, Json));
        trip = await SsoAsync(new Browser(app));
        Assert.StartsWith("/login?sso=EmailTaken", trip.Location);
        Assert.Equal(SignInOutcome.EmailTaken, Events(app).Last().Outcome);
    }

    [Fact]
    public async Task AProviderRefusingTheRequestBeforeSignIn_SendsThemBack_WithItsReasonInTheLog()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        idp.ParRefusal = "The redirect_uri is not registered for this client.";
        await AddProviderAsync(admin, idp, b => b["justInTime"] = true);

        var browser = new Browser(app);
        var start = await browser.SendAsync(HttpMethod.Get, $"/api/auth/sso/{Slug}/start");
        Assert.Equal(System.Net.HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal($"/login?sso=SsoFailed&provider={Slug}", start.Headers.Location!.OriginalString);
        Assert.False(browser.SignedIn);
        var logged = Events(app).Last(e => e.Outcome == SignInOutcome.SsoFailed);
        Assert.Contains("redirect_uri is not registered", logged.Detail);
    }

    [Fact]
    public async Task EveryFailedCheck_IsRefused_WithTheReasonInTheLog()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        await AddProviderAsync(admin, idp, b => b["justInTime"] = true);

        (string Case, FakeTamper Tamper, string Check)[] cases =
        [
            ("signed with another key", new() { Signing = "other-key" }, "Signature"),
            ("unsigned (alg none)", new() { Signing = "none" }, "Signature"),
            ("HS256 keyed with the public key", new() { Signing = "hs256-public" }, "Signature"),
            ("another issuer", new() { Issuer = "https://attacker.example" }, "Issuer"),
            ("another audience", new() { Audience = "another-client" }, "Audience"),
            ("expired", new() { Expired = true }, "Lifetime"),
            ("another nonce", new() { WrongNonce = true }, "Nonce")
        ];
        foreach (var (name, tamper, check) in cases)
        {
            idp.Tamper = tamper;
            var browser = new Browser(app);
            var trip = await SsoAsync(browser);
            Assert.True(trip.Location == $"/login?sso=SsoFailed&provider={Slug}", $"{name}: {trip.Location}");
            Assert.False(browser.SignedIn, name);
            var logged = Events(app).Last();
            Assert.Equal(SignInOutcome.SsoFailed, logged.Outcome);
            Assert.True(logged.Detail?.StartsWith(check + ":", StringComparison.Ordinal) == true, $"{name}: {logged.Detail}");
        }
        Assert.DoesNotContain(app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsUser>(q => q.ToList()), u => u.Email == "pat@example.com");

        // The same answer posted twice: the second is a replay, even where the provider would take its code again.
        idp.Tamper = new();
        var first = await SsoAsync(new Browser(app));
        Assert.Equal("/projects", first.Location);
        var replay = new Browser(app).WithCookies(first.CookiesBefore);
        var again = await replay.SendAsync(HttpMethod.Post, $"/api/auth/sso/{Slug}/callback", new FormUrlEncodedContent(first.Form));
        Assert.Equal($"/login?sso=SsoFailed&provider={Slug}", again.Headers.Location!.OriginalString);
        Assert.False(replay.SignedIn);
        Assert.StartsWith("State:", Events(app).Last().Detail);
        Assert.Empty(idp.TokenErrors);
    }

    [Fact]
    public async Task Linking_FromTheAccountPage_LetsAPasswordUserSignInWithTheProvider()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp);
        var providerId = provider.GetProperty("id").GetString()!;
        await MemberAsync(app, admin, null, "sam@example.com", null);

        var browser = new Browser(app);
        await browser.PasswordSignInAsync("sam@example.com", "their own passphrase");
        var cookie = browser.Cookies[GearsAuth.CookieName];
        var methods = await Ok<JsonElement>(await browser.GetAsync("/api/auth/logins"));
        Assert.Equal(Slug, Assert.Single(methods.GetProperty("available").EnumerateArray()).GetProperty("slug").GetString());

        // The link address works only for the user who asked, in their own browser.
        var url = (await Ok<JsonElement>(await browser.PostJsonAsync($"/api/auth/sso/{Slug}/link", new { }))).GetProperty("url").GetString()!;
        var stranger = new Browser(app);
        Assert.Equal("/account?link=Expired", (await stranger.GetAsync(url)).Headers.Location!.OriginalString);

        idp.User = new FakeUser("sam-at-pocket", "sam@pocket.example", true, "Sam");
        var trip = await SsoAsync(browser, url);
        Assert.Equal($"/account?link=Linked&provider={Slug}", trip.Location);
        // Linking signs nobody in: the session stays.
        Assert.Equal(cookie, browser.Cookies[GearsAuth.CookieName]);
        Assert.Equal("sam@example.com", (await browser.MeAsync()).GetProperty("email").GetString());
        Assert.Equal(SignInOutcome.Linked, Events(app).Last().Outcome);

        // Now the provider signs Sam in, and Gears takes the provider's email.
        var other = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(other)).Location);
        Assert.Equal("sam@pocket.example", (await other.MeAsync()).GetProperty("email").GetString());

        // Unlinked, it doesn't.
        methods = await Ok<JsonElement>(await browser.SendAsync(HttpMethod.Delete, $"/api/auth/logins/{providerId}"));
        Assert.Empty(methods.GetProperty("links").EnumerateArray());
        Assert.StartsWith("/login?sso=NotLinked", (await SsoAsync(new Browser(app))).Location);

        // A break-glass admin is never linked.
        await Problem(await admin.PostAsJsonAsync($"/api/auth/sso/{Slug}/link", new { }, Json), 409, "conflict");
    }

    [Fact]
    public async Task LinkingByEmail_NeedsAVerifiedEmail_InAnAllowedDomain()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        // Linking by email without a domain to trust isn't allowed.
        await Problem(await admin.PostAsJsonAsync("/api/identity-providers", new
        {
            name = "Pocket ID", slug = Slug, enabled = true, issuer = idp.Issuer, clientId = FakeIdentityProvider.ClientId,
            clientSecret = FakeIdentityProvider.ClientSecret, linkByVerifiedEmail = true
        }, Json), 400, "validation");
        await AddProviderAsync(admin, idp, b =>
        {
            b["linkByVerifiedEmail"] = true;
            b["allowedDomains"] = "example.com";
        });
        await MemberAsync(app, admin, null, "sam@example.com", null);
        await MemberAsync(app, admin, null, "lee@other.org", null);

        idp.User = new FakeUser("sam-1", "sam@example.com", EmailVerified: null);
        Assert.StartsWith("/login?sso=EmailNotVerified", (await SsoAsync(new Browser(app))).Location);
        Assert.Equal("The token has no email_verified claim.", Events(app).Last().Detail);
        idp.User = idp.User with { EmailVerified = false };
        Assert.StartsWith("/login?sso=EmailNotVerified", (await SsoAsync(new Browser(app))).Location);

        idp.User = new FakeUser("lee-1", "lee@other.org", true);
        Assert.StartsWith("/login?sso=DomainNotAllowed", (await SsoAsync(new Browser(app))).Location);

        idp.User = new FakeUser("sam-1", "sam@example.com", true);
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        Assert.Equal("sam@example.com", (await browser.MeAsync()).GetProperty("email").GetString());
        Assert.Equal("Linked by verified email.", Events(app).Last().Detail);
    }

    [Fact]
    public async Task ARequiredSecondFactor_MustBeInTheToken()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        await AddProviderAsync(admin, idp, b =>
        {
            b["justInTime"] = true;
            b["requiredAmr"] = "mfa, otp";
            b["acrValues"] = "phr";
        });

        idp.User = new FakeUser("subject-1", "pat@example.com", true, Amr: ["pwd"]);
        Assert.StartsWith("/login?sso=MfaRequired", (await SsoAsync(new Browser(app))).Location);
        idp.User = idp.User with { Amr = ["pwd", "otp"] };
        Assert.Equal("/projects", (await SsoAsync(new Browser(app))).Location);
    }

    [Fact]
    public async Task Settings_AreForAdmins_AndPasswordsCanBeKeptForBreakGlassAdmins()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var editor = await MemberAsync(app, admin, null, "ed@example.com", null);
        await Problem(await editor.GetAsync("/api/identity-providers"), 403, "forbidden");

        await Problem(await admin.PostAsJsonAsync("/api/identity-providers", new { name = "Bad", slug = "Not A Slug", enabled = false, issuer = "ftp://x", clientId = "" }, Json), 400, "validation");
        // Turning passwords off for everyone else needs a provider to sign in with.
        await Problem(await admin.PutAsJsonAsync("/api/sign-in-settings", new { passwordsForBreakGlassOnly = true }, Json), 409, "conflict");

        var discovered = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers/discover", new { issuer = idp.Issuer }, Json));
        Assert.True(discovered.GetProperty("ok").GetBoolean());
        Assert.True(discovered.GetProperty("pkce").GetBoolean());
        Assert.True(discovered.GetProperty("backChannelLogout").GetBoolean());
        Assert.Equal(1, discovered.GetProperty("keys").GetInt32());
        var wrong = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers/discover", new { issuer = idp.Issuer + "/realm" }, Json));
        Assert.False(wrong.GetProperty("ok").GetBoolean());

        var provider = await AddProviderAsync(admin, idp);
        var id = provider.GetProperty("id").GetString()!;
        Assert.True((await Ok<JsonElement>(await admin.PutAsJsonAsync("/api/sign-in-settings", new { passwordsForBreakGlassOnly = true }, Json)))
            .GetProperty("passwordsForBreakGlassOnly").GetBoolean());
        Assert.True((await Ok<JsonElement>(await app.CreateClient().GetAsync("/api/auth/providers"))).GetProperty("passwordsForBreakGlassOnly").GetBoolean());

        var refused = await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "ed@example.com", password = "their own passphrase" }, Json);
        await Problem(refused, 403, "forbidden");
        Assert.Equal(SignInOutcome.PasswordNotAllowed, Events(app).Last().Outcome);
        await app.LoginAsync("dev@ternary.local", AdminPassword);

        // The last provider can't be turned off or removed while it's the only way in for everyone else.
        var off = new { name = "Pocket ID", slug = Slug, enabled = false, issuer = idp.Issuer, clientId = FakeIdentityProvider.ClientId };
        await Problem(await admin.PutAsJsonAsync($"/api/identity-providers/{id}", off, Json), 409, "conflict");
        await Problem(await admin.DeleteAsync($"/api/identity-providers/{id}"), 409, "conflict");

        await Ok<JsonElement>(await admin.PutAsJsonAsync("/api/sign-in-settings", new { passwordsForBreakGlassOnly = false }, Json));
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/identity-providers/{id}", off, Json));
        await Problem(await new Browser(app).GetAsync($"/api/auth/sso/{Slug}/start"), 404, "not_found");
        Assert.Empty((await Ok<JsonElement>(await app.CreateClient().GetAsync("/api/auth/providers"))).GetProperty("providers").EnumerateArray());
        Assert.Equal(204, (int)(await admin.DeleteAsync($"/api/identity-providers/{id}")).StatusCode);
    }
}
