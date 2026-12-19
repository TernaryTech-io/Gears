using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>Authentication plan AU7: Google, Microsoft Entra ID and GitHub, against fakes of each.</summary>
public partial class SsoTests
{
    [Fact]
    public async Task Google_MapsByWorkspaceDomain_AndLetsInOnlyMappedDomains()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => { b["vendor"] = "Google"; b["justInTime"] = true; });
        Assert.Equal(("Google", "hd"), (provider.GetProperty("vendor").GetString(), provider.GetProperty("groupsClaim").GetString()));
        var shop = await ProjectAsync(admin, "Shop");
        await MapAsync(admin, provider.GetProperty("id").GetString()!, new { group = "example.com", target = "ProjectRole", projectId = shop, role = "Builder" });

        // A Workspace account in the mapped domain gets in, with the role.
        idp.User = new FakeUser("g-1", "pat@example.com", true, "Pat", Hd: "example.com");
        Assert.Equal("/projects", (await SsoAsync(new Browser(app))).Location);
        Assert.Equal("Builder", MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value.GetProperty("role").GetString());

        // Anyone can have a Google account: one outside the mapped domains isn't created.
        idp.User = new FakeUser("g-2", "sam@gmail.com", true, "Sam");
        Assert.StartsWith("/login?sso=NoMapping", (await SsoAsync(new Browser(app))).Location);
        idp.User = new FakeUser("g-3", "lee@example.org", true, "Lee", Hd: "example.org");
        Assert.StartsWith("/login?sso=NoMapping", (await SsoAsync(new Browser(app))).Location);
    }

    [Fact]
    public async Task Entra_IsTheObjectIdInAnAllowedTenant_AndGroupsPastTheLimitComeFromGraph()
    {
        await using var idp = await FakeIdentityProvider.StartAsync();
        idp.MultiTenant = true;
        using var app = new GearsApp(Ternary.Gears.Licensing.Edition.Enterprise, services => services.Configure<SignInOptions>(o =>
        {
            o.AllowHttpIdentityProviders = true;
            o.GraphUrl = idp.BaseUrl + "/graph";
        }));
        var admin = await app.ActivateAsync();
        var tenant = Guid.NewGuid().ToString();
        var other = Guid.NewGuid().ToString();

        // The multi-tenant issuer's discovery names a template, which is fine; the provider needs its tenants.
        var discovery = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers/discover", new { issuer = idp.Issuer }, Json));
        Assert.True(discovery.GetProperty("ok").GetBoolean(), discovery.GetProperty("problems").ToString());
        await Problem(await admin.PostAsJsonAsync("/api/identity-providers", new
        {
            name = "Microsoft", slug = Slug, enabled = true, vendor = "Entra", issuer = idp.Issuer, clientId = FakeIdentityProvider.ClientId,
            clientSecret = FakeIdentityProvider.ClientSecret
        }, Json), 400, "validation");
        var provider = await AddProviderAsync(admin, idp, b => { b["vendor"] = "Entra"; b["allowedTenants"] = tenant.ToUpperInvariant(); b["justInTime"] = true; });
        Assert.Equal(tenant, provider.GetProperty("allowedTenants").GetString());

        // The user is the object id, under the tenant's own issuer: another app's pairwise sub is the same person.
        idp.User = new FakeUser("pairwise-1", "pat@contoso.com", null, "Pat", Tid: tenant, Oid: "oid-1");
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        var login = Single<UserLogin>(app, l => l.Subject == "oid-1");
        Assert.Equal($"{idp.BaseUrl}/{tenant}/v2.0", login.Issuer);
        idp.User = idp.User with { Subject = "pairwise-2" };
        var again = new Browser(app);
        await SsoAsync(again);
        Assert.Equal((await browser.MeAsync()).GetProperty("id").GetString(), (await again.MeAsync()).GetProperty("id").GetString());

        // Another tenant is refused.
        idp.User = new FakeUser("pairwise-3", "sam@fabrikam.com", null, "Sam", Tid: other, Oid: "oid-3");
        Assert.StartsWith("/login?sso=SsoFailed", (await SsoAsync(new Browser(app))).Location);
        Assert.Contains("allowed tenants", Events(app).Last().Detail);

        // Past Entra's limit, the groups come from Graph, page by page.
        var shop = await ProjectAsync(admin, "Shop");
        await MapAsync(admin, provider.GetProperty("id").GetString()!, new { group = "group-4", target = "ProjectRole", projectId = shop, role = "Editor" });
        idp.User = new FakeUser("pairwise-1", "pat@contoso.com", null, "Pat", Tid: tenant, Oid: "oid-1",
            Groups: ["group-1", "group-2", "group-3", "group-4", "group-5"], GroupsOverage: true);
        Assert.Equal("/projects", (await SsoAsync(new Browser(app))).Location);
        Assert.Equal("Editor", MemberOf(await MembersAsync(admin, shop), "pat@contoso.com")!.Value.GetProperty("role").GetString());

        // Without Graph, a provider with mappings refuses, rather than take the role away.
        idp.GraphRefuses = true;
        Assert.StartsWith("/login?sso=SsoFailed", (await SsoAsync(new Browser(app))).Location);
        Assert.StartsWith("Groups:", Events(app).Last().Detail);
        Assert.Equal("Editor", MemberOf(await MembersAsync(admin, shop), "pat@contoso.com")!.Value.GetProperty("role").GetString());
    }

    private static async Task<string> GitHubSignInAsync(Browser browser, string slug = "github")
    {
        var start = await browser.GetAsync($"/api/auth/sso/{slug}/start");
        Assert.True((int)start.StatusCode == 302, $"{(int)start.StatusCode}: {await start.Content.ReadAsStringAsync()}");
        using var http = new HttpClient();
        var answer = await http.GetFromJsonAsync<JsonElement>(start.Headers.Location!);
        Assert.Contains("user:email", answer.GetProperty("scope").GetString());
        var callback = new Uri(answer.GetProperty("redirect_uri").GetString()!).PathAndQuery
            + $"?code={answer.GetProperty("code").GetString()}&state={Uri.EscapeDataString(answer.GetProperty("state").GetString()!)}";
        var back = await browser.GetAsync(callback);
        Assert.True((int)back.StatusCode == 302, $"{(int)back.StatusCode}: {await back.Content.ReadAsStringAsync()}");
        return back.Headers.Location!.OriginalString;
    }

    [Fact]
    public async Task GitHub_SignsInByUserId_WithItsOrganizationsAndTeams()
    {
        using var app = NewApp();
        await using var gitHub = await FakeGitHub.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers", new
        {
            name = "GitHub", slug = "github", enabled = true, kind = "GitHub", issuer = gitHub.BaseUrl,
            clientId = FakeGitHub.ClientId, clientSecret = FakeGitHub.ClientSecret, justInTime = true
        }, Json));
        Assert.Equal("read:user user:email read:org", provider.GetProperty("scopes").GetString());
        var shop = await ProjectAsync(admin, "Shop");
        await MapAsync(admin, provider.GetProperty("id").GetString()!, new { group = "acme/ops", target = "ProjectRole", projectId = shop, role = "Builder" });

        // Teams come page by page; the second gives the role.
        gitHub.User = new FakeGitHubUser(4242, "pat", "Pat Example", [("old@example.com", false, true), ("pat@example.com", true, true)], ["acme"], ["acme/builders", "acme/ops"]);
        var browser = new Browser(app);
        Assert.Equal("/projects", await GitHubSignInAsync(browser));
        Assert.Equal("pat@example.com", (await browser.MeAsync()).GetProperty("email").GetString());
        Assert.Equal("Builder", MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value.GetProperty("role").GetString());
        var login = Single<UserLogin>(app, l => l.Subject == "4242");
        Assert.Equal(gitHub.BaseUrl, login.Issuer);

        // A renamed login is the same user: the id is who it is.
        gitHub.User = gitHub.User with { Login = "pat-renamed", Name = "Pat Renamed" };
        var again = new Browser(app);
        Assert.Equal("/projects", await GitHubSignInAsync(again));
        var me = await again.MeAsync();
        Assert.Equal(((await browser.MeAsync()).GetProperty("id").GetString(), "Pat Renamed"), (me.GetProperty("id").GetString(), me.GetProperty("name").GetString()));

        // Without read:org, a provider with mappings refuses, rather than take the role away.
        gitHub.NoOrgAccess = true;
        Assert.StartsWith("/login?sso=SsoFailed", await GitHubSignInAsync(new Browser(app)));
        Assert.StartsWith("Groups:", Events(app).Last().Detail);
        gitHub.NoOrgAccess = false;

        // Someone new with no verified email isn't created; someone outside the mapped teams isn't either.
        gitHub.User = new FakeGitHubUser(7, "sam", null, [("sam@example.com", true, false)], ["acme"], ["acme/ops"]);
        Assert.StartsWith("/login?sso=NoEmail", await GitHubSignInAsync(new Browser(app)));
        gitHub.User = new FakeGitHubUser(8, "lee", null, [("lee@example.com", true, true)], ["other"], ["other/team"]);
        Assert.StartsWith("/login?sso=NoMapping", await GitHubSignInAsync(new Browser(app)));
    }
}
