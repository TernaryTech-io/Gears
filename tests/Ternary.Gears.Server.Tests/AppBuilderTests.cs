using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The App Builder's settings: an Owner turns the Application off and on; a Builder saves the
/// theme, a logo (refused when it isn't square) and the menu, and the footer; renaming and deleting pages update
/// the menu; Viewers read but can't save; the runtime has the settings, and Testing gets them, logo
/// included, when promoted. Real builds; needs the local package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class AppBuilderTests
{
    [Fact]
    public async Task Theme_logo_and_menu_are_saved_and_promoted()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing", "Production");
        var builderPath = $"/api/projects/{id}/app-builder";

        // Before the first model save there's nothing to save into, but the defaults read.
        var empty = await Ok<JsonElement>(await owner.GetAsync(builderPath));
        Assert.True(empty.GetProperty("hasApplication").GetBoolean());
        await Problem(await owner.PutAsJsonAsync($"{builderPath}/theme", new { accent = "green" }, Json), 409, "conflict");

        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Product", relations = Array.Empty<object>(), properties = new[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 } } },
                new { name = "Customer", relations = Array.Empty<object>(), properties = new[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 } } }
            }
        });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        // Two pages for the menu.
        foreach (var page in new[] { "Products", "Customers" })
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/{page}", new { page = new { name = page } }, Json));

        // Has Application: Owners only.
        var off = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{builderPath}/application", new { hasApplication = false }, Json));
        Assert.False(off.GetProperty("hasApplication").GetBoolean());
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{builderPath}/application", new { hasApplication = true }, Json));
        await Problem(await viewer.PutAsJsonAsync($"{builderPath}/application", new { hasApplication = false }, Json), 403, "forbidden");

        // The theme: checked, saved, read back.
        await Problem(await owner.PutAsJsonAsync($"{builderPath}/theme", new { accent = "chartreuse" }, Json), 400, "validation");
        var themed = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{builderPath}/theme",
            new { accent = "#e8590c", font = "serif", @base = "stone", radius = "2", density = "compact", nav = "top", navSticky = true, container = "boxed" }, Json));
        Assert.Equal(("#e8590c", "top"), (themed.GetProperty("theme").GetProperty("accent").GetString(), themed.GetProperty("theme").GetProperty("nav").GetString()));
        // The menu's and the footer's colors: an empty one is the theme's own; a color must be #rrggbb.
        await Problem(await owner.PutAsJsonAsync($"{builderPath}/theme", new { navColor = "navy" }, Json), 400, "validation");
        var colored = (await Ok<JsonElement>(await owner.PutAsJsonAsync($"{builderPath}/theme",
            new { accent = "#e8590c", font = "serif", @base = "stone", radius = "2", density = "compact", nav = "top", navSticky = true, container = "boxed", navColor = "#1C3D6E", navText = "", footer = true, footerColor = "#0f2a4d", footerText = "#e8eef7" }, Json))).GetProperty("theme");
        Assert.Equal(("#1c3d6e", true, "#0f2a4d", "#e8eef7"), (colored.GetProperty("navColor").GetString(), colored.GetProperty("footer").GetBoolean(),
            colored.GetProperty("footerColor").GetString(), colored.GetProperty("footerText").GetString()));
        Assert.False(colored.TryGetProperty("navText", out var navText) && navText.ValueKind != JsonValueKind.Null);
        await Problem(await viewer.PutAsJsonAsync($"{builderPath}/theme", new { accent = "red" }, Json), 403, "forbidden");

        // The logo: refused when it isn't square; a square PNG is kept and served.
        await Problem(await owner.PutAsync($"{builderPath}/logo", Png(256, 128)), 400, "validation");
        var logo = Png(256, 256);
        var withLogo = await Ok<JsonElement>(await owner.PutAsync($"{builderPath}/logo", Png(256, 256)));
        Assert.True(withLogo.GetProperty("logo").GetBoolean());
        var served = await viewer.GetAsync($"{builderPath}/logo");
        Assert.Equal("image/png", served.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await logo.ReadAsByteArrayAsync(), await served.Content.ReadAsByteArrayAsync());

        // The menu: Customers under Products, then hidden.
        var menu = new { menu = new[] { new { name = "Products", children = new[] { new { name = "Customers", children = Array.Empty<object>() } } } }, hidden = new[] { "Customers" }, access = new { } };
        await Problem(await owner.PutAsJsonAsync($"{builderPath}/navigation", new { menu = new[] { new { name = "Nowhere", children = Array.Empty<object>() } } }, Json), 400, "validation");
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{builderPath}/navigation", menu, Json));
        Assert.Equal("Customers", saved.GetProperty("navigation").GetProperty("menu")[0].GetProperty("children")[0].GetProperty("name").GetString());

        // Renaming a page renames it in the menu; deleting one takes it out.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Customers", new { page = new { name = "Clients" }, originalName = "Customers" }, Json));
        var after = await Ok<JsonElement>(await owner.GetAsync(builderPath));
        Assert.Equal("Clients", after.GetProperty("navigation").GetProperty("menu")[0].GetProperty("children")[0].GetProperty("name").GetString());
        Assert.Equal("Clients", after.GetProperty("navigation").GetProperty("hidden")[0].GetString());
        await Ok<JsonElement>(await owner.DeleteAsync($"/api/projects/{id}/pages/Clients"));
        after = await Ok<JsonElement>(await owner.GetAsync(builderPath));
        Assert.Empty(after.GetProperty("navigation").GetProperty("menu")[0].GetProperty("children").EnumerateArray());
        Assert.Empty(after.GetProperty("navigation").GetProperty("hidden").EnumerateArray());

        // The footer, promoted with the rest.
        after = (await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/footer",
            new { footer = new { components = new[] { new { id = "c", type = "text", name = "copyright", props = new { value = "(c) Online Shop" } } } } }, Json)));

        // The runtime has the settings; Testing gets them, the logo and the footer, when promoted.
        var runtime = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        Assert.Equal("serif", runtime.GetProperty("builder").GetProperty("theme").GetProperty("font").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{builderPath}/logo?environment=testing")).StatusCode);
        var commit = after.GetProperty("commit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        var testing = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/testing/runtime"));
        Assert.Equal("#e8590c", testing.GetProperty("builder").GetProperty("theme").GetProperty("accent").GetString());
        Assert.True(testing.GetProperty("builder").GetProperty("logo").GetBoolean());
        Assert.Equal("copyright", testing.GetProperty("footer").GetProperty("components")[0].GetProperty("name").GetString());
        var testingLogo = await viewer.GetAsync($"{builderPath}/logo?environment=testing");
        Assert.Equal(await logo.ReadAsByteArrayAsync(), await testingLogo.Content.ReadAsByteArrayAsync());
    }

    /// <summary>The start of a PNG of that size: enough for its size to be read.</summary>
    private static ByteArrayContent Png(int width, int height)
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width,
            (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height, 8, 6, 0, 0, 0, 0, 0, 0, 0];
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return content;
    }
}
