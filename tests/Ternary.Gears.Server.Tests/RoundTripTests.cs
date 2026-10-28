using System.Net.Http.Json;
using System.Text.Json;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Phase 4's round trip through the real CLI workflows against an in-memory server: a Studio
/// save, gears clone, a property added in code and pushed, a Studio edit pulled back down, and a
/// stale push refused. Real git and dotnet builds; needs the local package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class RoundTripTests
{
    private const string Server = "http://localhost";

    [Fact]
    public async Task CodeAndStudio_RoundTrip()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var project = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json));
        var id = project.GetProperty("id").GetString()!;
        var token = (await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;

        // The Studio saves the first model.
        await SaveAsync(admin, id, new
        {
            baseCommit = (string?)null,
            categories = new[] { new { name = "Online Shop", originalName = (string?)null, models = new[] { new
            {
                name = "Product", originalName = (string?)null, relations = Array.Empty<object>(),
                properties = new object[]
                {
                    new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 },
                    new { name = "Price", type = "Decimal", nullable = false, precision = 18, scale = 2 }
                }
            } } } }
        });

        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
        var config = new CliConfig { DefaultServer = Server, Servers = { [Server] = new ServerCredential(token, "dev@ternary.local") } };
        var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
        var folder = Path.Combine(Path.GetTempPath(), "ternary-gears-roundtrip", Guid.NewGuid().ToString("N"));
        var clone = Path.Combine(folder, "shop");
        var cancel = TestContext.Current.CancellationToken;

        // 1. Clone, add a property in the generated file, commit, push.
        Assert.Equal(0, await cli.CloneAsync("online-shop", clone, null, cancel));
        var product = Path.Combine(clone, "src", "OnlineShop.Models", "Models", "Generated", "Product.g.cs");
        await File.WriteAllTextAsync(product, (await File.ReadAllTextAsync(product, cancel))
            .Replace("public decimal Price { get; set; }", "public decimal Price { get; set; }\n\n    public string? Color { get; set; }"), cancel);
        await CommitAsync(clone, "Add Color in code");
        var pushed = await cli.PushAsync(clone, confirm: false, [], null, compile: false, cancel);
        Assert.True(pushed == 0, output.ToString());

        // The Studio sees it, and the server committed a migration for it.
        var model = await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{id}/model", cancel));
        var properties = model.GetProperty("document").GetProperty("categories")[0].GetProperty("models")[0].GetProperty("properties");
        Assert.Contains(properties.EnumerateArray(), p => p.GetProperty("name").GetString() == "Color");
        var migrations = Directory.GetFiles(Path.Combine(clone, "src", "OnlineShop.Models", "Migrations", "OnlineShop"), "*_OnlineShop_Gears*.cs")
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, migrations.Count);
        Assert.Contains(migrations, f => File.ReadAllText(f).Contains("name: \"Color\"", StringComparison.Ordinal));

        // 2. A Studio edit comes back with gears pull.
        var document = model.GetProperty("document");
        await SaveAsync(admin, id, AddProperty(document, "Weight"));
        Assert.Equal(0, await cli.PullAsync(clone, cancel));
        Assert.Contains("Weight", await File.ReadAllTextAsync(product, cancel));

        // A method body in a generated file can't be read back: refused, and the server is untouched.
        using (var direct = new GearsClient(new Uri(Server), token, app.CreateClient()))
        {
            var before = (await direct.RepositoryAsync(id, cancel)).Head!;
            await File.WriteAllTextAsync(product, (await File.ReadAllTextAsync(product, cancel))
                .Replace("public string? Color { get; set; }", "public string? Color { get; set; }\n\n    public string Describe() => Name;"), cancel);
            await CommitAsync(clone, "Add behavior in the wrong file");
            var invalid = Path.Combine(folder, "invalid.bundle");
            Assert.True((await Processes.RunAsync("git", ["bundle", "create", "-q", invalid, $"{before}..HEAD"], clone)).Succeeded);
            var error = await Assert.ThrowsAsync<GearsApiException>(() => direct.PushAsync(id, invalid, before, false, [], null, cancel));
            Assert.Equal((400, "invalid_push"), (error.Status, error.Code));
            Assert.Equal(before, (await direct.RepositoryAsync(id, cancel)).Head);
            Assert.True((await Processes.RunAsync("git", ["reset", "-q", "--hard", "HEAD~1"], clone)).Succeeded);
        }

        // 3. A push from a stale clone is refused: the Studio moved on after the last pull.
        await File.WriteAllTextAsync(product, (await File.ReadAllTextAsync(product, cancel))
            .Replace("public string? Color { get; set; }", "public string? Color { get; set; }\n\n    public string? Size { get; set; }"), cancel);
        await CommitAsync(clone, "Add Size in code");
        var latest = await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{id}/model", cancel));
        await SaveAsync(admin, id, AddProperty(latest.GetProperty("document"), "Height"));
        var refused = await Assert.ThrowsAsync<CliException>(() => cli.PushAsync(clone, confirm: false, [], null, compile: false, cancel));
        Assert.Contains("changed on the server", refused.Message);

        // The server refuses it too, not just the CLI's check.
        var bundle = Path.Combine(folder, "stale.bundle");
        var @base = (await Processes.RunAsync("git", ["config", "--get", "gears.base"], clone)).Text.Trim();
        Assert.True((await Processes.RunAsync("git", ["bundle", "create", "-q", bundle, $"{@base}..HEAD"], clone)).Succeeded);
        using var client = new GearsClient(new Uri(Server), token, app.CreateClient());
        var stale = await Assert.ThrowsAsync<GearsApiException>(() => client.PushAsync(id, bundle, @base, false, [], null, cancel));
        Assert.Equal(409, stale.Status);
    }

    private static async Task SaveAsync(HttpClient admin, string id, object document)
    {
        var saved = await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = true }, Json));
        var runId = saved.GetProperty("run").GetProperty("id").GetString();
        JsonElement run;
        do
        {
            await Task.Delay(1000);
            run = await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{id}/builds/{runId}"));
        }
        while (run.GetProperty("status").GetString() is "Running" or "Queued");
        Assert.True(run.GetProperty("status").GetString() == "Succeeded", run.GetProperty("log").GetString());
    }

    /// <summary>The document with a nullable string property added to the first model.</summary>
    private static JsonElement AddProperty(JsonElement document, string name)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(document.GetRawText())!;
        node["categories"]![0]!["models"]![0]!["properties"]!.AsArray()
            .Add(new System.Text.Json.Nodes.JsonObject { ["name"] = name, ["type"] = "String", ["nullable"] = true });
        return JsonDocument.Parse(node.ToJsonString()).RootElement;
    }

    private static async Task CommitAsync(string repo, string message)
    {
        var result = await Processes.RunAsync("git", ["-c", "user.name=Dev", "-c", "user.email=dev@example.com", "commit", "-q", "-am", message], repo);
        Assert.True(result.Succeeded, result.Text);
    }
}
