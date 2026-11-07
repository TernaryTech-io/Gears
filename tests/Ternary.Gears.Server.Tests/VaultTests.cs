using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The vault end to end on SQLite: unavailable before the database exists; Builders add, reveal,
/// change and delete secrets, others see names only; values are stored encrypted; the running app
/// reads them through <c>IGearsVault</c>; a recreate keeps them; promotion brings the names to the
/// next environment without values. Real builds and an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class VaultTests
{
    [Fact]
    public async Task Secrets_are_kept_encrypted_read_by_the_app_kept_through_a_recreate_and_promoted_without_values()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Vaulted", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");
        var vault = $"/api/projects/{id}/environments/development/vault";

        // Before the database exists there's no vault.
        var listing = await Ok<JsonElement>(await owner.GetAsync(vault));
        Assert.False(listing.GetProperty("available").GetBoolean());
        Assert.Contains("no database yet", listing.GetProperty("message").GetString());
        await Problem(await owner.PutAsJsonAsync($"{vault}/Stripe.ApiKey", new { value = "x" }, Json), 400, "validation");

        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");

        // Builders and up add secrets; a name is checked.
        var added = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{vault}/Stripe.ApiKey", new { description = "Payments", value = "sk_live_1" }, Json));
        Assert.True(added.GetProperty("hasValue").GetBoolean());
        Assert.False(added.TryGetProperty("value", out _));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{vault}/Mail.Password", new { description = "SMTP", value = "" }, Json));
        await Problem(await owner.PutAsJsonAsync($"{vault}/1bad", new { value = "x" }, Json), 400, "validation");
        await Problem(await editor.PutAsJsonAsync($"{vault}/Editor.Secret", new { value = "x" }, Json), 403, "forbidden");

        // Everyone on the project sees the names, never the values; Builders reveal them.
        listing = await Ok<JsonElement>(await editor.GetAsync(vault));
        Assert.True(listing.GetProperty("available").GetBoolean());
        var secrets = listing.GetProperty("secrets").EnumerateArray().ToList();
        Assert.Equal(["Mail.Password", "Stripe.ApiKey"], secrets.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal([false, true], secrets.Select(s => s.GetProperty("hasValue").GetBoolean()));
        Assert.DoesNotContain("sk_live_1", listing.GetRawText());
        await Problem(await editor.GetAsync($"{vault}/Stripe.ApiKey/value"), 403, "forbidden");
        Assert.Equal("sk_live_1", await RevealAsync(owner, vault, "stripe.apikey"));

        // Changing the description keeps the value.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{vault}/Stripe.ApiKey", new { description = "Payments (live)" }, Json));
        Assert.Equal("sk_live_1", await RevealAsync(owner, vault, "Stripe.ApiKey"));

        // The value isn't in the database in plain text.
        foreach (var file in Directory.EnumerateFiles(app.DataPath, "*.db", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Assert.DoesNotContain("sk_live_1", await reader.ReadToEndAsync());
        }

        // The app reads the vault: a controller of the project's own, in its API project.
        var api = Directory.EnumerateDirectories(Path.Combine(app.DataPath), "Vaulted.Api", SearchOption.AllDirectories).First();
        Assert.True(File.Exists(Path.Combine(api, "GearsVault.cs")));
        Assert.True(File.Exists(Path.Combine(api, "GearsVault.Data.cs")));
        await File.WriteAllTextAsync(Path.Combine(api, "VaultCheckController.cs"), """
            using Microsoft.AspNetCore.Mvc;

            namespace Vaulted.Api;

            [ApiController, Route("api/vault-check")]
            public class VaultCheckController(IGearsVault vault) : ControllerBase
            {
                [HttpGet("{name}")]
                public IActionResult Get(string name) => Ok(new { names = vault.Names(), value = vault.Get(name) });
            }
            """);
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        var read = await Ok<JsonElement>(await editor.GetAsync($"/apps/{id}/development/api/vault-check/Stripe.ApiKey"));
        Assert.Equal("sk_live_1", read.GetProperty("value").GetString());
        Assert.Equal(["Mail.Password", "Stripe.ApiKey"], read.GetProperty("names").EnumerateArray().Select(n => n.GetString()));
        // A change is read at once.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{vault}/Stripe.ApiKey", new { description = "Payments (live)", value = "sk_live_2" }, Json));
        read = await Ok<JsonElement>(await editor.GetAsync($"/apps/{id}/development/api/vault-check/Stripe.ApiKey"));
        Assert.Equal("sk_live_2", read.GetProperty("value").GetString());
        read = await Ok<JsonElement>(await editor.GetAsync($"/apps/{id}/development/api/vault-check/Mail.Password"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("value").ValueKind);
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/stop", null));

        // A recreate empties the database, but keeps the vault.
        var run = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/database/recreate",
            new { confirmed = true }, Json)));
        Assert.Contains("Wrote back 2 secrets", run.GetProperty("log").GetString());
        Assert.Equal("sk_live_2", await RevealAsync(owner, vault, "Stripe.ApiKey"));

        // Promotion brings the names and descriptions, not the values.
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        run = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        Assert.Contains("Added 2 secrets to the Testing vault, without values: Mail.Password, Stripe.ApiKey", run.GetProperty("log").GetString());
        var testing = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing/vault"))).GetProperty("secrets").EnumerateArray().ToList();
        Assert.Equal(["Mail.Password", "Stripe.ApiKey"], testing.Select(s => s.GetProperty("name").GetString()));
        Assert.All(testing, s => Assert.False(s.GetProperty("hasValue").GetBoolean()));
        Assert.Equal("Payments (live)", testing[1].GetProperty("description").GetString());
        Assert.Null(await RevealAsync(owner, $"/api/projects/{id}/environments/testing/vault", "Stripe.ApiKey"));

        // Deleted.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{vault}/Mail.Password")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{vault}/Mail.Password/value")).StatusCode);
        Assert.Single((await Ok<JsonElement>(await owner.GetAsync(vault))).GetProperty("secrets").EnumerateArray());
    }

    private static async Task<string?> RevealAsync(HttpClient client, string vault, string name)
        => (await Ok<JsonElement>(await client.GetAsync($"{vault}/{name}/value"))).GetProperty("value").GetString();
}
