using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Connectors and credentials through the API, on SQLite (File-Storage-Plan S2 step 3a). It
/// covers the credential shapes and connectors an environment knows (the shipped S3 among them),
/// and a credential saved as one Vault secret of its shape's JSON. It's read back without its
/// secrets, and saved again keeping a blank secret. Wrong shapes and fields are refused, and Test
/// runs on the server for a shipped shape. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class CredentialTests
{
    [Fact]
    public async Task Credentials_are_saved_as_their_shape_read_without_secrets_and_tested_on_the_server()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Keyed", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var environment = $"/api/projects/{id}/environments/development";

        // What the environment knows: Gears' own shapes and storages, and the shipped S3.
        var known = await Ok<JsonElement>(await editor.GetAsync($"{environment}/connectors"));
        Assert.Equal(["apiKey", "basic", "bearer", "oauth2Client", "oauth2Code"], known.GetProperty("shapes").EnumerateArray().Select(s => s.GetProperty("key").GetString()).Order());
        Assert.Contains(known.GetProperty("storages").EnumerateArray(), s => s.GetProperty("kind").GetString() == "Path");
        var s3 = Assert.Single(known.GetProperty("connectors").EnumerateArray(), i => i.GetProperty("key").GetString() == "s3");
        Assert.True(s3.GetProperty("shipped").GetBoolean());
        var shape = s3.GetProperty("credentials")[0];
        Assert.True(shape.GetProperty("testable").GetBoolean());
        Assert.True(shape.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "secretAccessKey").GetProperty("secret").GetBoolean());

        // Saved as its shape: the secret never comes back, the defaults fill in.
        var credential = $"{environment}/vault/Archive/credential";
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync(credential, new
        {
            description = "The archive bucket",
            shape = "s3",
            fields = new { accessKeyId = "AK1", secretAccessKey = "SK-secret", serviceUrl = "http://127.0.0.1:9", forcePathStyle = true }
        }, Json));
        Assert.Equal("s3", saved.GetProperty("shape").GetString());
        Assert.Equal("AK1", saved.GetProperty("values").GetProperty("accessKeyId").GetString());
        Assert.Equal("us-east-1", saved.GetProperty("values").GetProperty("region").GetString());
        Assert.Equal(["secretAccessKey"], saved.GetProperty("secretsSet").EnumerateArray().Select(s => s.GetString()));
        Assert.DoesNotContain("SK-secret", saved.GetRawText());
        Assert.DoesNotContain("SK-secret", (await owner.GetStringAsync(credential)));
        var stored = (await Ok<JsonElement>(await owner.GetAsync($"{environment}/vault/Archive/value"))).GetProperty("value").GetString()!;
        Assert.StartsWith("{\"$shape\":\"s3\"", stored);
        Assert.Contains("SK-secret", stored);

        // Saved again with the secret left blank: it's kept.
        await Ok<JsonElement>(await owner.PutAsJsonAsync(credential, new { shape = "s3", fields = new { accessKeyId = "AK2", secretAccessKey = "", serviceUrl = "http://127.0.0.1:9" } }, Json));
        stored = (await Ok<JsonElement>(await owner.GetAsync($"{environment}/vault/Archive/value"))).GetProperty("value").GetString()!;
        Assert.Contains("SK-secret", stored);
        Assert.Contains("AK2", stored);

        // What isn't the shape's, or is missing, or isn't allowed, is refused.
        await Problem(await owner.PutAsJsonAsync(credential, new { shape = "s3", fields = new { bucket = "x" } }, Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"{environment}/vault/New/credential", new { shape = "s3", fields = new { accessKeyId = "AK" } }, Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"{environment}/vault/New/credential", new { shape = "nope", fields = new { } }, Json), 400, "validation");
        await Problem(await editor.PutAsJsonAsync(credential, new { shape = "s3", fields = new { accessKeyId = "AK" } }, Json), 403, "forbidden");
        await Problem(await editor.GetAsync(credential), 403, "forbidden");

        // Test runs the shipped shape's test on the server: here the service can't be reached.
        var tested = await Ok<JsonElement>(await owner.PostAsync($"{credential}/test", null));
        Assert.False(tested.GetProperty("succeeded").GetBoolean());
        Assert.Contains("reached", tested.GetProperty("message").GetString());

        // A shape without a test, and a secret that isn't a credential, can't be tested.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Crm/credential", new { shape = "basic", fields = new { user = "ann", password = "pw" } }, Json));
        await Problem(await owner.PostAsync($"{environment}/vault/Crm/credential/test", null), 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Plain", new { value = "just a password" }, Json));
        await Problem(await owner.GetAsync($"{environment}/vault/Plain/credential"), 400, "validation");

        // The vault's listing says which secrets are credentials, and of what shape (never a value), to anyone on the project.
        var listing = await Ok<JsonElement>(await editor.GetAsync($"{environment}/vault"));
        var shapes = listing.GetProperty("secrets").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!,
            s => s.TryGetProperty("shape", out var shape) && shape.ValueKind == JsonValueKind.String ? shape.GetString() : null);
        Assert.Equal("s3", shapes["Archive"]);
        Assert.Equal("basic", shapes["Crm"]);
        Assert.Null(shapes["Plain"]);
        Assert.DoesNotContain("SK-secret", listing.GetRawText());
    }
}
