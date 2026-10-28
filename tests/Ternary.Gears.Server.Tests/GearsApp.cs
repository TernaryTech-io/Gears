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

/// <summary>The Gears server on a temp SQLite database and data folder, with the dev licensing stub.</summary>
public sealed class GearsApp(Edition edition = Edition.Community) : WebApplicationFactory<Program>
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ternary-gears-server-tests", Guid.NewGuid().ToString("N"));

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_folder);
        builder.UseEnvironment("Testing");
        // Host settings, so Program sees them while it registers services.
        builder.UseSetting("Gears:DataPath", _folder);
        builder.UseSetting("Gears:Licensing:Mode", "Dev");
        builder.UseSetting("Gears:Licensing:DevEdition", edition.ToString());
        builder.UseSetting("TernaryData:DataSources:Gears:Provider", "SqlLite");
        builder.UseSetting("TernaryData:DataSources:Gears:ConnectionString", $"Data Source={Path.Combine(_folder, "gears.db")}");
        builder.UseSetting("TernaryData:DataSources:Gears:Mode", "NewDatabase");
        builder.UseSetting("Gears:Workspaces:PackageFeed", Path.Combine(GearsRoot, "artifacts", "packages"));
    }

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

    /// <summary>Activates through the dev stub; returns a client signed in as the first admin.</summary>
    public async Task<HttpClient> ActivateAsync()
    {
        var client = CreateClient();
        var device = await Ok<JsonElement>(await client.PostAsJsonAsync("/api/setup/activate", new { setupCode = SetupCode, instanceName = "Test" }, Json));
        var poll = await Ok<JsonElement>(await client.PostAsJsonAsync("/api/setup/activate/complete",
            new { setupCode = SetupCode, deviceCode = device.GetProperty("deviceCode").GetString() }, Json));
        Assert.Equal("Approved", poll.GetProperty("status").GetString());
        return client;
    }

    /// <summary>A new client signed in with a password.</summary>
    public async Task<HttpClient> LoginAsync(string email, string password)
    {
        var client = CreateClient();
        await Ok<JsonElement>(await client.PostAsJsonAsync("/api/auth/login", new { email, password }, Json));
        return client;
    }

    /// <summary>Asserts success and reads the body.</summary>
    public static async Task<T> Ok<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    /// <summary>Saves a model document (confirming risky changes) and waits for its build run to succeed.</summary>
    public static async Task SaveModelAsync(HttpClient client, string projectId, object document)
    {
        var saved = await Ok<JsonElement>(await client.PutAsJsonAsync($"/api/projects/{projectId}/model", new { document, confirmed = true }, Json));
        var runId = saved.GetProperty("run").GetProperty("id").GetString();
        JsonElement run;
        do
        {
            await Task.Delay(1000);
            run = await Ok<JsonElement>(await client.GetAsync($"/api/projects/{projectId}/builds/{runId}"));
        }
        while (run.GetProperty("status").GetString() is "Running" or "Queued");
        Assert.True(run.GetProperty("status").GetString() == "Succeeded", run.GetProperty("log").GetString());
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
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
