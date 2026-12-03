using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 2: File Categories (<c>.gears/file-categories.json</c>). Every file
/// type model is in one of the project's categories, chosen in the Model Builder; the categories
/// page names them, keeps a renamed one's file types, and won't remove one that holds any. The
/// reserved categories hold the system's own types: the data sources' files are Data source files,
/// and keep that type. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileCategoryTests
{
    [Fact]
    public async Task Every_file_type_is_in_one_category_and_data_source_files_in_theirs()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Filed", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var categories = $"/api/projects/{id}/file-categories";
        static string?[] Names(JsonElement list) => [.. list.EnumerateArray().Select(c => c.GetProperty("name").GetString())];
        static object Fields() => new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } };

        // Only the reserved ones at first.
        var state = await Ok<JsonElement>(await owner.GetAsync(categories));
        Assert.Equal(["Unclassified", "Data Sources"], Names(state.GetProperty("reserved")));
        Assert.Empty(state.GetProperty("categories").EnumerateArray());

        // A file type needs a category.
        var refused = await owner.PutAsJsonAsync($"/api/projects/{id}/model",
            new { document = new { models = new object[] { new { name = "Contract", fileType = true, properties = Fields() } } }, confirmed = true }, Json);
        Assert.Equal(400, (int)refused.StatusCode);
        Assert.Contains("needs a File Category", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Names: a category's, not a reserved one's, once each (case aside); Builders save them.
        object Save(params object[] list) => new { categories = list };
        await Problem(await owner.PutAsJsonAsync(categories, Save(new { name = "unclassified" }), Json), 400, "invalid_categories");
        await Problem(await owner.PutAsJsonAsync(categories, Save(new { name = "Le,gal" }), Json), 400, "invalid_categories");
        await Problem(await owner.PutAsJsonAsync(categories, Save(new { name = "Legal" }, new { name = "legal" }), Json), 400, "invalid_categories");
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        await Problem(await editor.PutAsJsonAsync(categories, Save(new { name = "Legal" }), Json), 403, "forbidden");
        await Ok<JsonElement>(await owner.PutAsJsonAsync(categories, Save(new { name = "Legal", description = "Contracts and NDAs" }, new { name = "HR" }), Json));

        // Each file type model chooses its category (by any case), and the categories file says so.
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Contract", fileType = true, fileCategory = "legal", properties = Fields() },
                new { name = "Review", fileType = true, fileCategory = "HR", properties = Fields() }
            }
        });
        async Task<Dictionary<string, string?[]>> HoldsAsync()
            => (await Ok<JsonElement>(await editor.GetAsync(categories))).GetProperty("categories").EnumerateArray()
                .ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("fileTypes").EnumerateArray().Select(t => t.GetString()).ToArray());
        Assert.Equal(["Contract"], (await HoldsAsync())["Legal"]);
        Assert.Equal(["Review"], (await HoldsAsync())["HR"]);
        async Task<JsonNode> DocumentAsync() => JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!;
        JsonNode ModelOf(JsonNode document, string name) => document["models"]!.AsArray().Single(m => m!["name"]!.GetValue<string>() == name)!;
        Assert.Equal("Legal", ModelOf(await DocumentAsync(), "Contract")["fileCategory"]!.GetValue<string>());

        // A category holding file types stays; a renamed one keeps them.
        var held = await owner.PutAsJsonAsync(categories, Save(new { name = "HR", originalName = "HR" }), Json);
        Assert.Equal(400, (int)held.StatusCode);
        Assert.Contains("Legal still holds Contract", await held.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await Ok<JsonElement>(await owner.PutAsJsonAsync(categories, Save(new { name = "Agreements", originalName = "Legal" }, new { name = "HR", originalName = "HR" }), Json));
        Assert.Equal(["Contract"], (await HoldsAsync())["Agreements"]);
        Assert.Equal("Agreements", ModelOf(await DocumentAsync(), "Contract")["fileCategory"]!.GetValue<string>());

        // A renamed model moves with its category; a file type can't be in a reserved one, nor named as a system type.
        var document = await DocumentAsync();
        ModelOf(document, "Contract")["name"] = "Lease";
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);
        Assert.Equal(["Lease"], (await HoldsAsync())["Agreements"]);
        document = await DocumentAsync();
        ModelOf(document, "Review")["fileCategory"] = "Data Sources";
        var reserved = await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = true }, Json);
        Assert.Contains("reserved for the system", await reserved.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        document = await DocumentAsync();
        ModelOf(document, "Review")["name"] = "DataSourceFile";
        var system = await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = true }, Json);
        Assert.Contains("system file type's name", await system.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // The data sources' files are Data source files, and keep that type; no other file takes it.
        var files = $"/api/projects/{id}/environments/development/files";
        var uploaded = await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes("Name;City\nAda;London\n"))));
        var sourceFile = uploaded.GetProperty("file").GetProperty("id").GetString()!;
        Assert.Equal("DataSourceFile", (await Ok<JsonElement>(await owner.GetAsync($"{files}/{sourceFile}/type"))).GetProperty("type").GetString());
        await Problem(await owner.PutAsJsonAsync($"{files}/{sourceFile}/type", new { type = "Lease" }, Json), 400, "validation");
        var plain = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=lease.pdf", new ByteArrayContent(Encoding.UTF8.GetBytes("lease"))))).GetProperty("id").GetString()!;
        await Problem(await owner.PutAsJsonAsync($"{files}/{plain}/type", new { type = "DataSourceFile" }, Json), 400, "validation");
        Assert.Equal("Lease", (await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{plain}/type", new { type = "Lease" }, Json))).GetProperty("type").GetString());
    }
}
