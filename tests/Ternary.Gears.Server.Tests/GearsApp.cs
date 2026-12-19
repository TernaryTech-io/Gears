using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Licensing;
using Ternary.Gears.Setup;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The Gears server on a temp SQLite database and data folder, with the dev licensing stub.
/// <paramref name="services"/> changes its services after Program registers them (a fake HTTP handler).
/// </summary>
public sealed class GearsApp(Edition edition = Edition.Community, Action<IServiceCollection>? services = null) : WebApplicationFactory<Program>
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ternary-gears-server-tests", Guid.NewGuid().ToString("N"));

    /// <summary>The Gears data folder of this app: repositories, databases and keys.</summary>
    public string DataPath => _folder;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_folder);
        builder.UseEnvironment("Testing");
        // Host settings, so Program sees them while it registers services.
        builder.UseSetting("Gears:DataPath", _folder);
        builder.UseSetting("Gears:Licensing:Mode", "Dev");
        builder.UseSetting("Gears:Licensing:DevEdition", edition.ToString());
        builder.UseSetting("TernaryData:DataSources:Gears:Provider", "Sqlite");
        builder.UseSetting("TernaryData:DataSources:Gears:ConnectionString", $"Data Source={Path.Combine(_folder, "gears.db")}");
        builder.UseSetting("TernaryData:DataSources:Gears:Mode", "NewDatabase");
        builder.UseSetting("Gears:Workspaces:PackageFeed", PackageFeed);
        // Every test client shares one address; a test that limits it sets its own (SignInTests).
        builder.UseSetting("Gears:SignIn:RequestsPerMinute", "10000");
        if (services is not null)
            builder.ConfigureServices(services);
    }

    /// <summary>The package feed generated projects build from: <c>GEARS_PACKAGE_FEED</c>, or <c>artifacts/packages</c>.</summary>
    public static string PackageFeed => Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 } feed
        ? feed : Path.Combine(GearsRoot, "artifacts", "packages");

    /// <summary>The Ternary.Gears folder (artifacts/packages), found above the test output.</summary>
    public static string GearsRoot { get; } = FindGearsRoot();

    private static string FindGearsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ternary.Gears.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Ternary.Gears.slnx wasn't found above the test output.");
    }

    public string SetupCode => Services.GetRequiredService<SetupService>().SetupCode;

    /// <summary>The first admin's password in <see cref="ActivateAsync"/>.</summary>
    public const string AdminPassword = "correct horse battery";

    /// <summary>Activates through the dev stub; returns a client signed in as the first admin.</summary>
    public async Task<HttpClient> ActivateAsync()
    {
        var client = CreateClient();
        // Long requests (a rerun of 100,000 items) outlast HttpClient's default 100 seconds.
        client.Timeout = TimeSpan.FromMinutes(30);
        var device = await Ok<JsonElement>(await client.PostAsJsonAsync("/api/setup/activate", new { setupCode = SetupCode, instanceName = "Test", email = "dev@ternary.local", name = "Dev Admin", password = AdminPassword }, Json));
        var poll = await Ok<JsonElement>(await client.PostAsJsonAsync("/api/setup/activate/complete",
            new { setupCode = SetupCode, deviceCode = device.GetProperty("deviceCode").GetString() }, Json));
        Assert.Equal("Approved", poll.GetProperty("status").GetString());
        return client;
    }

    /// <summary>A new client signed in with a password.</summary>
    public async Task<HttpClient> LoginAsync(string email, string password)
    {
        var client = CreateClient();
        // Long requests (a rerun of 100,000 items) outlast HttpClient's default 100 seconds.
        client.Timeout = TimeSpan.FromMinutes(30);
        await Ok<JsonElement>(await client.PostAsJsonAsync("/api/auth/login", new { email, password }, Json));
        return client;
    }

    /// <summary>A new user signed in (with their own password), on the project with <paramref name="role"/> unless it's null.</summary>
    public static async Task<HttpClient> MemberAsync(GearsApp app, HttpClient owner, string? projectId, string email, string? role)
    {
        var user = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/users", new { email, name = email.Split('@')[0], password = "temporary password" }, Json));
        if (projectId is not null)
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{projectId}/members/{user.GetProperty("id").GetString()}", new { role }, Json));
        var client = await app.LoginAsync(email, "temporary password");
        Assert.True((await client.PostAsJsonAsync("/api/auth/password", new { currentPassword = "temporary password", newPassword = "their own passphrase" }, Json)).IsSuccessStatusCode);
        return client;
    }

    /// <summary>A server group (AU12) by name, made if there's none, with these users put in it. Admins only.</summary>
    /// <returns>The group's id.</returns>
    public static async Task<string> GroupAsync(HttpClient admin, string name, params string[] userIds)
    {
        var all = await Ok<JsonElement>(await admin.GetAsync("/api/groups"));
        var found = all.EnumerateArray().FirstOrDefault(g => string.Equals(g.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase));
        var id = found.ValueKind == JsonValueKind.Object
            ? found.GetProperty("id").GetString()!
            : (await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/groups", new { name }, Json))).GetProperty("id").GetString()!;
        foreach (var user in userIds)
            await Ok<JsonElement>(await admin.PutAsync($"/api/groups/{id}/members/{user}", null));
        return id;
    }

    /// <summary>Maps a group name in an environment to server groups (none: nobody).</summary>
    public static async Task<JsonElement> MapGroupAsync(HttpClient owner, string projectId, string environment, string name, params string[] groupIds)
        => await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{projectId}/environments/{environment}/groups/{Uri.EscapeDataString(name)}", new { groupIds }, Json));

    /// <summary>
    /// <paramref name="name"/> in one environment only, as a group of its own ("Finance testing")
    /// with these users: how a test gives each environment its own members (AU12).
    /// </summary>
    /// <returns>The server group's id.</returns>
    public static async Task<string> EnvironmentGroupAsync(HttpClient admin, string projectId, string environment, string name, params string[] userIds)
    {
        var id = await GroupAsync(admin, $"{name} {environment}", userIds);
        await MapGroupAsync(admin, projectId, environment, name, id);
        return id;
    }

    /// <summary>Waits up to three minutes for <paramref name="condition"/>.</summary>
    public static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 180; i++)
        {
            if (await condition())
                return;
            await Task.Delay(1000);
        }
        Assert.Fail("Timed out.");
    }

    /// <summary>Asserts success and reads the body.</summary>
    public static async Task<T> Ok<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    /// <summary>Adds environments to a project, after Development in that order (a new project has only Development).</summary>
    public static async Task AddEnvironmentsAsync(HttpClient owner, string projectId, params string[] names)
    {
        foreach (var name in names)
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{projectId}/environments", new { name }, Json));
    }

    /// <summary>Saves a model document (confirming risky changes) and waits for its build run to succeed.</summary>
    public static async Task SaveModelAsync(HttpClient client, string projectId, object document)
    {
        // A document that doesn't say which commit it was read at is read at the head (the
        // repository may exist before the first model save: File Categories make it).
        var node = JsonSerializer.SerializeToNode(document, Json)!.AsObject();
        if (!node.ContainsKey("baseCommit")
            && (await Ok<JsonElement>(await client.GetAsync($"/api/projects/{projectId}/model"))).GetProperty("document").TryGetProperty("baseCommit", out var head)
            && head.ValueKind == JsonValueKind.String)
            node["baseCommit"] = head.GetString();
        var saved = await Ok<JsonElement>(await client.PutAsJsonAsync($"/api/projects/{projectId}/model", new { document = node, confirmed = true }, Json));
        await RunSucceedsAsync(client, projectId, saved);
    }

    /// <summary>Saves the project's File Categories (File-Storage-Plan S6b): a file type model needs one.</summary>
    public static async Task SaveFileCategoriesAsync(HttpClient client, string projectId, params string[] names)
        => await Ok<JsonElement>(await client.PutAsJsonAsync($"/api/projects/{projectId}/file-categories",
            new { categories = names.Select(n => new { name = n }).ToArray() }, Json));

    /// <summary>Waits for the run in a <c>{ run: { id } }</c> response to finish, and asserts it succeeded.</summary>
    public static async Task<JsonElement> RunSucceedsAsync(HttpClient client, string projectId, JsonElement started)
    {
        var runId = started.GetProperty("run").GetProperty("id").GetString();
        JsonElement run;
        do
        {
            await Task.Delay(1000);
            run = await Ok<JsonElement>(await client.GetAsync($"/api/projects/{projectId}/builds/{runId}"));
        }
        while (run.GetProperty("status").GetString() is "Running" or "Queued");
        Assert.True(run.GetProperty("status").GetString() == "Succeeded", run.GetProperty("log").GetString());
        return run;
    }

    /// <summary>Asserts a problem response with this status and error code.</summary>
    public static async Task Problem(HttpResponseMessage response, int status, string error)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        // This app's files only: the Gears database, and environments' as Gears names them.
        // ClearAllPools would close the connections of tests running beside this one.
        if (Directory.Exists(_folder))
            foreach (var file in Directory.EnumerateFiles(_folder, "*.db", SearchOption.AllDirectories))
            {
                Ternary.Gears.Data.SqlitePools.Release($"Data Source={file}");
                Ternary.Gears.Data.SqlitePools.Release($"Data Source={file.Replace('\\', '/')};Foreign Keys=True");
            }
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
