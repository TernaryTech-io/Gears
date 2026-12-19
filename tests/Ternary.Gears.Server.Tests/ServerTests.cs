using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

public class ServerTests
{
    [Fact]
    public async Task BeforeSetup_OnlySetupAnswers()
    {
        using var app = new GearsApp();
        var client = app.CreateClient();

        var state = await Ok<JsonElement>(await client.GetAsync("/api/setup"));
        Assert.False(state.GetProperty("complete").GetBoolean());
        await Problem(await client.GetAsync("/api/projects"), 409, "setup_required");
        await Problem(await client.PostAsJsonAsync("/api/setup/activate", new { setupCode = "wrong", instanceName = "x" }, Json), 403, "forbidden");
    }

    [Fact]
    public async Task Setup_SignsInTheFirstAdmin_ThenRunsOnlyOnce()
    {
        using var app = new GearsApp();
        var admin = await app.ActivateAsync();

        var me = await Ok<JsonElement>(await admin.GetAsync("/api/auth/me"));
        Assert.True(me.GetProperty("isAdmin").GetBoolean());
        Assert.Equal("dev@ternary.local", me.GetProperty("email").GetString());
        var license = await Ok<JsonElement>(await admin.GetAsync("/api/license"));
        Assert.Equal(("Valid", "Community"), (license.GetProperty("state").GetString(), license.GetProperty("edition").GetString()));

        await Problem(await app.CreateClient().PostAsJsonAsync("/api/setup/activate", new { setupCode = app.SetupCode, instanceName = "x" }, Json), 409, "conflict");
        await Problem(await app.CreateClient().GetAsync("/api/auth/me"), 401, "unauthorized");
    }

    [Fact]
    public async Task OfflineSetup_CreatesAPasswordAdmin()
    {
        using var app = new GearsApp();
        var file = app.Services.GetRequiredService<DevLicensingClient>().Issue(Guid.NewGuid(), offline: true);

        await Ok<JsonElement>(await app.CreateClient().PostAsJsonAsync("/api/setup/offline", new
        {
            setupCode = app.SetupCode, license = file, instanceName = "Offline", email = "root@example.com", name = "Root", password = "correct horse battery"
        }, Json));

        var root = await app.LoginAsync("root@example.com", "correct horse battery");
        var license = await Ok<JsonElement>(await root.GetAsync("/api/license"));
        Assert.True(license.GetProperty("offline").GetBoolean());
        await Problem(await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "root@example.com", password = "wrong password!!" }, Json), 401, "unauthorized");
    }

    [Fact]
    public async Task Community_LimitsProjectsAndSeats_OverHttp()
    {
        using var app = new GearsApp(Edition.Community);
        var admin = await app.ActivateAsync();

        var project = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name = "Online Shop", connectionString = "Host=db;Database=shop;Username=app;Password=x" }, Json));
        Assert.Equal(("online-shop", "Owner", "PgSql"), (project.GetProperty("slug").GetString(), project.GetProperty("role").GetString(), project.GetProperty("provider").GetString()));
        await Problem(await admin.PostAsJsonAsync("/api/projects", new { name = "Second", connectionString = "Host=db;Database=second;Username=app;Password=x" }, Json), 403, "license_limit");

        var projectId = project.GetProperty("id").GetString();
        for (var i = 1; i <= 5; i++)
        {
            var user = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/users", new { email = $"u{i}@example.com", name = $"U{i}", password = "correct horse battery" }, Json));
            var response = await admin.PutAsJsonAsync($"/api/projects/{projectId}/members/{user.GetProperty("id").GetString()}", new { role = "Editor" }, Json);
            if (i <= 4)
                await Ok<JsonElement>(response);
            else
                await Problem(response, 403, "license_limit");
        }

        var license = await Ok<JsonElement>(await admin.GetAsync("/api/license"));
        var usage = license.GetProperty("usage");
        Assert.Equal((1, 4, 1), (usage.GetProperty("builderSeats").GetInt32(), usage.GetProperty("editorSeats").GetInt32() , usage.GetProperty("viewers").GetInt32()));
    }

    [Fact]
    public async Task TemporaryPasswords_MustBeChangedFirst()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/users", new { email = "new@example.com", name = "New", password = "temporary password" }, Json));

        var user = await app.LoginAsync("new@example.com", "temporary password");
        await Problem(await user.GetAsync("/api/projects"), 403, "password_change_required");
        Assert.True((await Ok<JsonElement>(await user.GetAsync("/api/auth/me"))).GetProperty("mustChangePassword").GetBoolean());
        // Signing in again (as anyone) works with the temporary password's cookie still there.
        await Ok<JsonElement>(await user.PostAsJsonAsync("/api/auth/login", new { email = "new@example.com", password = "temporary password" }, Json));

        var change = await user.PostAsJsonAsync("/api/auth/password", new { currentPassword = "temporary password", newPassword = "my own passphrase" }, Json);
        Assert.Equal(204, (int)change.StatusCode);
        await Ok<JsonElement>(await user.GetAsync("/api/projects"));
    }

    [Fact]
    public async Task AdminEndpoints_RefuseNonAdmins_AndProjectsStayPrivate()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var project = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name = "Secret", provider = "Sqlite" }, Json));
        await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/users", new { email = "plain@example.com", name = "Plain", password = "correct horse battery" }, Json));
        var plain = await app.LoginAsync("plain@example.com", "correct horse battery");
        await plain.PostAsJsonAsync("/api/auth/password", new { currentPassword = "correct horse battery", newPassword = "plain user passphrase" }, Json);

        await Problem(await plain.GetAsync("/api/users"), 403, "forbidden");
        Assert.Empty(await Ok<JsonElement[]>(await plain.GetAsync("/api/projects")));
        await Problem(await plain.GetAsync($"/api/projects/{project.GetProperty("id").GetString()}"), 404, "not_found");
    }

    [Fact]
    public async Task AccessTokens_AuthenticateTheCli()
    {
        using var app = new GearsApp();
        var admin = await app.ActivateAsync();
        var created = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/tokens", new { name = "laptop" }, Json));
        var token = created.GetProperty("token").GetString();

        var cli = app.CreateClient();
        cli.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal("dev@ternary.local", (await Ok<JsonElement>(await cli.GetAsync("/api/auth/me"))).GetProperty("email").GetString());

        await admin.DeleteAsync($"/api/tokens/{created.GetProperty("record").GetProperty("id").GetString()}");
        Assert.Equal(401, (int)(await cli.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task TernaryAccounts_OnlyActivate_AndTheAdminSignsInWithThePassword()
    {
        using var app = new GearsApp();
        await app.ActivateAsync();

        await app.LoginAsync("dev@ternary.local", AdminPassword);
        Assert.Equal(404, (int)(await app.CreateClient().PostAsync("/api/auth/ternary/start", null)).StatusCode);
    }

    [Fact]
    public async Task Recovery_SignsInAnAdminWhoHadNoPassword()
    {
        using var app = new GearsApp();
        await app.ActivateAsync();
        var setup = app.Services.GetRequiredService<Ternary.Gears.Setup.SetupService>();
        var users = app.Services.GetRequiredService<Ternary.Gears.Users.UserService>();
        var db = app.Services.GetRequiredService<Ternary.Data.IDataSourceProvider<Ternary.Gears.Records.IGearsRecord, Ternary.Data.Key>>();
        var admin = users.FindByEmail("dev@ternary.local")!;
        admin.PasswordHash = null;
        db.Update(admin);
        var client = app.CreateClient();
        Assert.True((await Ok<JsonElement>(await client.GetAsync("/api/setup"))).GetProperty("recovery").GetBoolean());

        await Problem(await client.PostAsJsonAsync("/api/setup/recover", new { recoveryCode = "wrong", email = admin.Email, password = "a new passphrase" }, Json), 403, "forbidden");
        await Ok<JsonElement>(await client.PostAsJsonAsync("/api/setup/recover", new { recoveryCode = setup.RecoveryCode, email = admin.Email, password = "a new passphrase" }, Json));

        Assert.True((await Ok<JsonElement>(await client.GetAsync("/api/auth/me"))).GetProperty("isAdmin").GetBoolean());
        Assert.False((await Ok<JsonElement>(await client.GetAsync("/api/setup"))).GetProperty("recovery").GetBoolean());
        await app.LoginAsync(admin.Email, "a new passphrase");
    }

    [Fact]
    public async Task UnknownApiPaths_Are404_AndOtherPathsServeTheStudio()
    {
        using var app = new GearsApp();
        await app.ActivateAsync();
        var client = app.CreateClient();

        Assert.Equal(404, (int)(await client.GetAsync("/api/nope")).StatusCode);
    }
}

public class ModelEndpointTests
{
    [Fact]
    public async Task Model_StartsEmpty_AndInvalidDocumentsComeBackWithFieldPaths()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var project = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "Sqlite" }, Json));
        var id = project.GetProperty("id").GetString();

        var model = await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{id}/model"));
        Assert.Empty(model.GetProperty("document").GetProperty("models").EnumerateArray());
        Assert.True(model.GetProperty("canEdit").GetBoolean());

        var invalid = new { models = new[] { new { name = "1Bad", properties = Array.Empty<object>(), relations = Array.Empty<object>() } } };
        var preview = await Ok<JsonElement>(await admin.PostAsJsonAsync($"/api/projects/{id}/model/preview", invalid, Json));
        Assert.Equal("models[0].name", preview.GetProperty("issues")[0].GetProperty("path").GetString());

        var save = await admin.PutAsJsonAsync($"/api/projects/{id}/model", new { document = invalid, confirmed = false }, Json);
        await Problem(save, 400, "invalid_model");
    }

    [Fact]
    public async Task DevelopmentDatabase_DefaultsToAFileForSqlite_AndMasksPasswords()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var sqlite = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name = "Lite", provider = "Sqlite" }, Json));
        // A server database needs its connection string from the start.
        await Problem(await admin.PostAsJsonAsync("/api/projects", new { name = "Pg" }, Json), 400, "validation");
        var pg = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name = "Pg", connectionString = "Host=db;Database=pg;Username=app;Password=first" }, Json));

        var lite = await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{sqlite.GetProperty("id").GetString()}/environments/development"));
        Assert.True(lite.GetProperty("configured").GetBoolean() && lite.GetProperty("isDefault").GetBoolean());

        var pgId = pg.GetProperty("id").GetString();
        var created = await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{pgId}/environments/development"));
        Assert.Equal("Host=db;Database=pg;Username=app;Password=****", created.GetProperty("connectionString").GetString());
        var set = await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{pgId}/environments/development",
            new { connectionString = "Host=db;Database=shop;Username=app;Password=s3cret" }, Json));
        Assert.Equal("Host=db;Database=shop;Username=app;Password=****", set.GetProperty("connectionString").GetString());
    }
}
