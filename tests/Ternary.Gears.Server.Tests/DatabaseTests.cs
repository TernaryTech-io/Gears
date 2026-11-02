using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Recreating a database: refused unconfirmed and for non-Owners; a Development database that's
/// gone (here, its SQLite file deleted) comes back with its schema. Real builds; needs the local
/// package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class DatabaseTests
{
    [Fact]
    public async Task A_missing_database_is_recreated_with_its_schema()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var recreate = $"/api/projects/{id}/environments/development/database/recreate";

        // Before the first save there's no schema to create.
        await Problem(await owner.PostAsJsonAsync(recreate, new { confirmed = true }, Json), 409, "conflict");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Product", relations = Array.Empty<object>(), properties = new[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 } } }
            }
        });

        var development = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"));
        var file = development.GetProperty("connectionString").GetString()!.Split(';')[0]["Data Source=".Length..];
        Assert.True(File.Exists(file));
        File.Delete(file);

        await Problem(await owner.PostAsJsonAsync(recreate, new { confirmed = false }, Json), 400, "validation");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        await Problem(await builder.PostAsJsonAsync(recreate, new { confirmed = true }, Json), 403, "forbidden");

        var run = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync(recreate, new { confirmed = true }, Json)));
        Assert.Contains("Recreating the Development database", run.GetProperty("log").GetString());
        Assert.True(new FileInfo(file).Length > 0);
    }
}
