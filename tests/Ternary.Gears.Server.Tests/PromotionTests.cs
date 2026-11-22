using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Phase 6, milestone 1: a SQLite project promoted Development → Testing → Production, each with
/// its own database. Promoting needs a preview (the migration SQL) and confirmation; Testing's data
/// stays out of Development; a model change reaches Testing as a migration that keeps its rows.
/// Real builds and migrations; needs the local package feed. A couple of minutes.
/// </summary>
[Trait("Category", "Integration")]
public class PromotionTests
{
    [Fact]
    public async Task Changes_move_through_the_environments()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing", "Production");
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Product", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });

        var environments = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments"));
        Assert.Equal(["Development", "Testing", "Production"], environments.EnumerateArray().Select(e => e.GetProperty("name").GetString()));
        var development = environments[0].GetProperty("appliedCommit").GetString();
        Assert.NotNull(development);

        // Testing: what would move, refused before a preview.
        var plan = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing/promotion"));
        Assert.Equal(development, plan.GetProperty("commit").GetString());
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("migrations").ValueKind);
        Assert.Contains(plan.GetProperty("commits").EnumerateArray(), c => c.GetProperty("subject").GetString()!.Length > 0);
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = development, confirmed = true }, Json), 409, "conflict");

        // The preview shows the SQL; promoting a database change needs confirmation.
        await PreviewAsync(owner, id, "testing");
        plan = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing/promotion"));
        Assert.True(plan.GetProperty("changesDatabase").GetBoolean());
        Assert.Contains("CREATE TABLE \"Product\"", plan.GetProperty("migrations")[0].GetProperty("script").GetString());
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = development, confirmed = false }, Json), 409, "conflict");
        await PromoteAsync(owner, id, "testing", development!);
        var testing = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing"));
        Assert.Equal(development, testing.GetProperty("appliedCommit").GetString());

        // A row added to Testing's database doesn't show in Development.
        var testingConnection = Connection(app, id, new EnvironmentSlug("testing"));
        await using (var connection = new SqliteConnection(testingConnection))
        {
            await connection.OpenAsync();
            await using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO \"Product\" (\"Id\", \"Name\", \"Version\") VALUES (randomblob(12), 'Testing only', '1')";
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }
        Ternary.Gears.Data.SqlitePools.Release(testingConnection);
        var query = new { source = "Product", columns = Array.Empty<string>(), sort = Array.Empty<object>(), skip = 0, take = 10 };
        Assert.Equal(0, (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", query, Json))).GetProperty("result").GetProperty("total").GetInt32());
        var inTesting = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run?environment=Testing", query, Json));
        Assert.Equal("Testing only", inTesting.GetProperty("result").GetProperty("rows")[0][1].GetString());
        // Queries don't change Testing's data, even an owner's.
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new { text = "DELETE FROM \"Product\"", allowWrites = true, environment = "Testing" }, Json), 403, "forbidden");

        // On to Production.
        await PreviewAsync(owner, id, "production");
        await PromoteAsync(owner, id, "production", development!);

        // A model change: Development moves ahead, and Testing gets it as a migration that keeps its rows.
        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var document = JsonNode.Parse(model.GetProperty("document").GetRawText())!;
        document["models"]![0]!["properties"]!.AsArray()
            .Add(new JsonObject { ["name"] = "Color", ["type"] = "String", ["nullable"] = true });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);
        plan = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing/promotion"));
        var next = plan.GetProperty("commit").GetString()!;
        Assert.NotEqual(development, next);
        Assert.Equal(1, plan.GetProperty("commits").GetArrayLength());

        await PreviewAsync(owner, id, "testing");
        plan = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing/promotion"));
        var script = plan.GetProperty("migrations")[0].GetProperty("script").GetString()!;
        Assert.Contains("\"Color\"", script);
        Assert.DoesNotContain("CREATE TABLE \"Product\"", script);
        await PromoteAsync(owner, id, "testing", next);

        var after = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run?environment=Testing",
            new { source = "Product", columns = new[] { "Name", "Color" }, sort = Array.Empty<object>(), skip = 0, take = 10 }, Json));
        Assert.Equal(["Name", "Color"], after.GetProperty("result").GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal("Testing only", after.GetProperty("result").GetProperty("rows")[0][0].GetString());

        // Production stays where it was until it's promoted again.
        var production = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/production"));
        Assert.Equal(development, production.GetProperty("appliedCommit").GetString());
    }

    private static async Task PreviewAsync(HttpClient client, string id, string environment)
        => await RunSucceedsAsync(client, id, await Ok<JsonElement>(await client.PostAsync($"/api/projects/{id}/environments/{environment}/promotion/preview", null)));

    private static async Task PromoteAsync(HttpClient client, string id, string environment, string commit)
        => await RunSucceedsAsync(client, id, await Ok<JsonElement>(await client.PostAsJsonAsync($"/api/projects/{id}/environments/{environment}/promotion", new { commit, confirmed = true }, Json)));

    private static string Connection(GearsApp app, string id, EnvironmentSlug kind)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Ternary.Data.IDataSourceProvider<IGearsRecord, Ternary.Data.Key>>();
        var project = db.Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        return scope.ServiceProvider.GetRequiredService<EnvironmentService>().ConnectionString(project, kind)!;
    }
}
