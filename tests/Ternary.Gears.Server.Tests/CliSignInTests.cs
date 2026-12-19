using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU8: <c>gears login</c> in the browser (a loopback address and PKCE) and
/// with a device code, and the limit on identity-provider users' tokens.
/// </summary>
public partial class SsoTests
{
    private const string CliServer = "http://localhost";

    /// <summary>A clock a test moves on.</summary>
    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static GearsApp CliApp(Action<IServiceCollection>? more = null)
        => new(Edition.Enterprise, services =>
        {
            services.Configure<SignInOptions>(o =>
            {
                o.AllowHttpIdentityProviders = true;
                o.CliPollInterval = TimeSpan.FromSeconds(1);
            });
            more?.Invoke(services);
        });

    private static (GearsCli Cli, StringWriter Output, CliConfig Config) NewCli(GearsApp app, Func<string, bool>? openBrowser = null)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
        var config = new CliConfig { Location = Path.Combine(app.DataPath, "cli", "credentials.json") };
        return (new GearsCli(console, (uri, token) => new GearsClient(uri, token, app.CreateClient()), config, openBrowser ?? (_ => false)), output, config);
    }

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (verifier, challenge);
    }

    private static async Task<string> CodeAsync(HttpClient studio, string redirectUri, string challenge)
    {
        var approved = await Ok<JsonElement>(await studio.PostAsJsonAsync("/api/cli/authorize",
            new { redirectUri, codeChallenge = challenge, codeChallengeMethod = "S256", state = "s", name = "laptop" }, Json));
        return HttpUtility.ParseQueryString(new Uri(approved.GetProperty("redirect").GetString()!).Query)["code"]!;
    }

    private static Task<HttpResponseMessage> ExchangeAsync(GearsApp app, object body)
        => app.CreateClient().PostAsJsonAsync("/api/cli/token", body, Json);

    [Fact]
    public async Task CliLogin_InTheBrowser_SendsACodeToTheCliOnThisMachine()
    {
        // The Studio isn't always where the API is: in Development it's Vite's server.
        using var app = CliApp(services => services.Configure<GearsServerOptions>(o => o.StudioUrl = "http://localhost:5173/"));
        var admin = await app.ActivateAsync();
        using var loopback = new HttpClient();
        Task? browser = null;
        var (cli, output, config) = NewCli(app, url =>
        {
            browser = Task.Run(async () =>
            {
                Assert.StartsWith("http://localhost:5173/cli/authorize?", url);
                var query = HttpUtility.ParseQueryString(new Uri(url).Query);
                var redirect = query["redirect_uri"]!;
                Assert.StartsWith("http://127.0.0.1:", redirect);
                Assert.Equal("S256", query["code_challenge_method"]);
                // Only this sign-in's answer counts: a page with another state can't hand the CLI a code.
                Assert.Equal(404, (int)(await loopback.GetAsync($"{redirect}?code=forged&state=other")).StatusCode);
                var approved = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/cli/authorize", new
                {
                    redirectUri = redirect, codeChallenge = query["code_challenge"], codeChallengeMethod = query["code_challenge_method"],
                    state = query["state"], name = query["name"]
                }, Json));
                var back = await loopback.GetAsync(approved.GetProperty("redirect").GetString());
                Assert.Equal(200, (int)back.StatusCode);
                Assert.Contains("You can close this tab", await back.Content.ReadAsStringAsync());
            });
            return true;
        });

        Assert.True(await cli.LoginAsync(CliServer, null, cancel: TestContext.Current.CancellationToken) == 0, output.ToString());
        await browser!;
        Assert.Equal("dev@ternary.local", config.Servers[CliServer].Email);
        Assert.Contains(config.Servers[CliServer].Token, await File.ReadAllTextAsync(config.Location!, TestContext.Current.CancellationToken));
        var signedIn = Assert.Single(Events(app), e => e.Outcome == SignInOutcome.CliSignedIn);
        Assert.Equal("cli", signedIn.Method);
        Assert.StartsWith("Browser: gears CLI on ", signedIn.Detail);

        // The token works, and a break-glass admin's has no limit.
        using var client = new GearsClient(new Uri(CliServer), config.Servers[CliServer].Token, app.CreateClient());
        Assert.Equal("dev@ternary.local", (await client.MeAsync(TestContext.Current.CancellationToken)).Email);
        Assert.DoesNotContain("The token lasts until", output.ToString());

        // Refused in the browser: the CLI says so.
        var (refusing, _, _) = NewCli(app, url =>
        {
            browser = Task.Run(async () =>
            {
                var query = HttpUtility.ParseQueryString(new Uri(url).Query);
                var refused = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/cli/authorize", new
                {
                    redirectUri = query["redirect_uri"], codeChallenge = query["code_challenge"], codeChallengeMethod = "S256", state = query["state"], deny = true
                }, Json));
                Assert.Contains("error=access_denied", refused.GetProperty("redirect").GetString());
                await loopback.GetAsync(refused.GetProperty("redirect").GetString());
            });
            return true;
        });
        var error = await Assert.ThrowsAsync<CliException>(() => refusing.LoginAsync(CliServer, null, cancel: TestContext.Current.CancellationToken));
        Assert.Equal("The sign-in was refused in the browser.", error.Message);
        await browser!;
    }

    [Fact]
    public async Task CliAuthorize_TakesOnlyLoopbackAddresses_AndACodeOnlyWithItsVerifierAndAddress()
    {
        using var app = CliApp();
        var admin = await app.ActivateAsync();
        var (verifier, challenge) = Pkce();
        const string redirect = "http://127.0.0.1:53682/callback";

        // The approval pages are never shown in another site's frame.
        foreach (var page in new[] { "/cli/authorize", "/cli/device?code=BCDF-GHJK" })
        {
            var response = await app.CreateClient().GetAsync(page);
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        }

        // Nobody signed in, or someone with only an access token, can't approve the CLI.
        Assert.Equal(401, (int)(await app.CreateClient().PostAsJsonAsync("/api/cli/authorize",
            new { redirectUri = redirect, codeChallenge = challenge, codeChallengeMethod = "S256" }, Json)).StatusCode);
        var token = (await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        var bearer = app.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await Problem(await bearer.PostAsJsonAsync("/api/cli/authorize", new { redirectUri = redirect, codeChallenge = challenge, codeChallengeMethod = "S256" }, Json), 403, "forbidden");

        // Only the CLI's own listener, with an S256 challenge.
        foreach (var address in new[] { "https://evil.example/callback", "http://evil.example:53682/callback", "http://127.0.0.1/callback",
                     "http://192.168.1.20:53682/callback", "http://127.0.0.1:53682/callback?x=1", "http://user@127.0.0.1:53682/callback" })
            await Problem(await admin.PostAsJsonAsync("/api/cli/authorize", new { redirectUri = address, codeChallenge = challenge, codeChallengeMethod = "S256" }, Json), 400, "validation");
        await Problem(await admin.PostAsJsonAsync("/api/cli/authorize", new { redirectUri = redirect, codeChallenge = verifier, codeChallengeMethod = "plain" }, Json), 400, "validation");
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/cli/authorize", new { redirectUri = "http://[::1]:53682/callback", codeChallenge = challenge, codeChallengeMethod = "S256" }, Json));

        // A wrong verifier spends the code: the right one can't use it after.
        var code = await CodeAsync(admin, redirect, challenge);
        await Problem(await ExchangeAsync(app, new { code, codeVerifier = Pkce().Verifier, redirectUri = redirect }), 400, "invalid_grant");
        await Problem(await ExchangeAsync(app, new { code, codeVerifier = verifier, redirectUri = redirect }), 400, "invalid_grant");

        // Another address, likewise.
        code = await CodeAsync(admin, redirect, challenge);
        await Problem(await ExchangeAsync(app, new { code, codeVerifier = verifier, redirectUri = "http://127.0.0.1:53683/callback" }), 400, "invalid_grant");

        // The right verifier and address get a token, once.
        code = await CodeAsync(admin, redirect, challenge);
        var issued = await Ok<JsonElement>(await ExchangeAsync(app, new { code, codeVerifier = verifier, redirectUri = redirect }));
        Assert.StartsWith("gears_", issued.GetProperty("token").GetString());
        Assert.Equal("dev@ternary.local", issued.GetProperty("email").GetString());
        await Problem(await ExchangeAsync(app, new { code, codeVerifier = verifier, redirectUri = redirect }), 400, "invalid_grant");
        await Problem(await ExchangeAsync(app, new { code = "made-up", codeVerifier = verifier, redirectUri = redirect }), 400, "invalid_grant");
    }

    [Fact]
    public async Task CliLogin_WithADeviceCode_WaitsForSomeoneSignedInToApproveIt()
    {
        using var app = CliApp();
        var admin = await app.ActivateAsync();
        var cancel = TestContext.Current.CancellationToken;

        // No browser here: the CLI shows a code, and the admin enters it in the Studio.
        var (cli, output, config) = NewCli(app);
        var login = cli.LoginAsync(CliServer, null, cancel: cancel);
        Match shown;
        var waited = 0;
        while (!(shown = Regex.Match(output.ToString(), @"enter ([A-Z]{4}-[A-Z]{4})")).Success)
        {
            Assert.True(waited++ < 100 && !login.IsCompleted, output.ToString());
            await Task.Delay(100, cancel);
        }
        Assert.Contains($"{CliServer}/cli/device", output.ToString());
        var typed = shown.Groups[1].Value.ToLowerInvariant().Replace('-', ' ');
        var request = await Ok<JsonElement>(await admin.GetAsync($"/api/cli/device?code={Uri.EscapeDataString(typed)}", cancel));
        Assert.StartsWith("gears CLI on ", request.GetProperty("name").GetString());
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/cli/device/approve", new { userCode = typed }, Json, cancel));
        // Approved once only.
        await Problem(await admin.PostAsJsonAsync("/api/cli/device/approve", new { userCode = typed }, Json, cancel), 404, "not_found");
        Assert.True(await login == 0, output.ToString());
        Assert.Equal("dev@ternary.local", config.Servers[CliServer].Email);
        Assert.StartsWith("Device code: ", Assert.Single(Events(app), e => e.Outcome == SignInOutcome.CliSignedIn).Detail);

        // Asking before it's approved, then too soon.
        var started = await Ok<JsonElement>(await app.CreateClient().PostAsJsonAsync("/api/cli/device", new { name = "build box" }, Json, cancel));
        var device = started.GetProperty("deviceCode").GetString()!;
        Assert.Equal(1, started.GetProperty("interval").GetInt32());
        Assert.Equal($"{CliServer}/cli/device?code={Uri.EscapeDataString(started.GetProperty("userCode").GetString()!)}", started.GetProperty("verificationUriComplete").GetString());
        await Problem(await ExchangeAsync(app, new { deviceCode = device }), 400, "authorization_pending");
        await Problem(await ExchangeAsync(app, new { deviceCode = device }), 400, "slow_down");

        // Refused: the CLI is told, and the code is gone.
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/cli/device/approve", new { userCode = started.GetProperty("userCode").GetString(), deny = true }, Json, cancel));
        await Problem(await ExchangeAsync(app, new { deviceCode = device }), 403, "access_denied");
        await Problem(await ExchangeAsync(app, new { deviceCode = device }), 400, "invalid_grant");
        await Problem(await admin.GetAsync("/api/cli/device?code=BCDF-GHJK", cancel), 404, "not_found");
        await Problem(await admin.GetAsync("/api/cli/device?code=AEIOU", cancel), 404, "not_found");

        // Nobody signed in can approve one.
        Assert.Equal(401, (int)(await app.CreateClient().PostAsJsonAsync("/api/cli/device/approve", new { userCode = "BCDF-GHJK" }, Json, cancel)).StatusCode);
    }

    [Fact]
    public async Task SsoUsersTokens_LastTheInstanceLimit_AndOlderOnesStopAtIt()
    {
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        using var app = CliApp(services => services.AddSingleton<TimeProvider>(clock));
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var adminToken = (await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/tokens", new { name = "admin" }, Json))).GetProperty("token").GetString()!;

        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat");
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);

        // Asked for a year, or for no end: 90 days.
        var made = await Ok<JsonElement>(await browser.PostJsonAsync("/api/tokens", new { name = "laptop", expiresInDays = 365 }));
        var expires = made.GetProperty("record").GetProperty("expires").GetDateTime();
        Assert.InRange(expires, clock.Now.UtcDateTime.AddDays(90).AddMinutes(-1), clock.Now.UtcDateTime.AddDays(90).AddMinutes(1));
        var patToken = made.GetProperty("token").GetString()!;
        var shorter = await Ok<JsonElement>(await browser.PostJsonAsync("/api/tokens", new { name = "short", expiresInDays = 7 }));
        Assert.InRange(shorter.GetProperty("record").GetProperty("expires").GetDateTime(), clock.Now.UtcDateTime.AddDays(7).AddMinutes(-1), clock.Now.UtcDateTime.AddDays(7).AddMinutes(1));

        // The limit is an instance setting, from 1 to 365 days.
        await Problem(await admin.PutAsJsonAsync("/api/sign-in-settings", new { ssoTokenDays = 0 }, Json), 400, "validation");
        await Problem(await admin.PutAsJsonAsync("/api/sign-in-settings", new { ssoTokenDays = 366 }, Json), 400, "validation");
        var settings = await Ok<JsonElement>(await admin.PutAsJsonAsync("/api/sign-in-settings", new { ssoTokenDays = 30 }, Json));
        Assert.Equal(30, settings.GetProperty("ssoTokenDays").GetInt32());
        Assert.False(settings.GetProperty("passwordsForBreakGlassOnly").GetBoolean());

        async Task<int> MeAsync(string token)
        {
            using var client = app.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return (int)(await client.GetAsync("/api/auth/me")).StatusCode;
        }
        Assert.Equal(200, await MeAsync(patToken));

        // A month on, Pat's 90-day token stops at the new limit; the break-glass admin's doesn't.
        clock.Now += TimeSpan.FromDays(31);
        Assert.Equal(401, await MeAsync(patToken));
        Assert.Equal(200, await MeAsync(adminToken));
    }
}
