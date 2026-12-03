using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The Application's footer (App-Footer-Plan, step 3): a Builder saves it (components only, its
/// links checked against the pages), Viewers read it but can't save it, the app runtime has it, and
/// it can be deleted. Real builds; needs the local package feed. About a minute.
/// </summary>
[Trait("Category", "Integration")]
public class FooterTests
{
    [Fact]
    public async Task The_footer_is_saved_checked_and_read_by_the_app()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var footerPath = $"/api/projects/{id}/footer";
        object Footer(params object[] components) => new { footer = new { name = "Footer", components } };
        object Link(string name, object target) => new { id = name, type = "link", name, props = new { text = name, target } };

        // Before the first model save there's no footer, and nothing to save it into.
        var none = await Ok<JsonElement>(await owner.GetAsync(footerPath));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("footer").ValueKind);
        await Problem(await owner.PutAsJsonAsync(footerPath, Footer(), Json), 409, "conflict");

        await SaveModelAsync(owner, id, new
        {
            models = new object[] { new { name = "Product", relations = Array.Empty<object>(), properties = new[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 } } } }
        });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Products", new { page = new { name = "Products" } }, Json));
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // Components only; its links go to pages there are.
        await Problem(await owner.PutAsJsonAsync(footerPath, Footer(new { id = "t", type = "table", name = "orders" }), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(footerPath, Footer(Link("gone", new { to = "page", page = "Nowhere" })), Json), 400, "validation");
        var text = new { id = "c", type = "text", name = "copyright", props = new { value = "© Online Shop" } };
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync(footerPath, Footer(text, Link("shop", new { to = "page", page = "Products" })), Json));
        Assert.Equal(["copyright", "shop"], saved.GetProperty("footer").GetProperty("components").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Empty(saved.GetProperty("issues").EnumerateArray());
        await Problem(await viewer.PutAsJsonAsync(footerPath, Footer(text), Json), 403, "forbidden");
        Assert.Equal("Footer", (await Ok<JsonElement>(await viewer.GetAsync(footerPath))).GetProperty("footer").GetProperty("name").GetString());

        // The app runtime has it, beside the pages (which it isn't one of).
        var runtime = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        Assert.Equal("copyright", runtime.GetProperty("footer").GetProperty("components")[0].GetProperty("name").GetString());
        Assert.Equal(["Products"], runtime.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        // Deleted, it's gone from the runtime.
        var deleted = await Ok<JsonElement>(await owner.DeleteAsync(footerPath));
        Assert.Equal(JsonValueKind.Null, deleted.GetProperty("footer").ValueKind);
        await Problem(await owner.DeleteAsync(footerPath), 404, "not_found");
        runtime = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        Assert.False(runtime.TryGetProperty("footer", out var gone) && gone.ValueKind != JsonValueKind.Null);
    }
}
