using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 5: classifying at upload. The file types someone may add (by their
/// categories' grants), and uploads that carry a type and its fields: checked first, so a refused or
/// wrong one keeps nothing. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileClassifyTests
{
    [Fact]
    public async Task Uploads_carry_their_type_and_fields()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Sorted files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveFileCategoriesAsync(owner, id, "HR", "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[]
                    {
                        new { name = "Counterparty", type = "String", maxLength = 100, nullable = false },
                        new { name = "Pages", type = "Int", nullable = true }
                    }
                },
                new { name = "Review", fileType = true, fileCategory = "HR", properties = new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } } }
            }
        });
        var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
        var env = $"/api/projects/{id}/environments/development";
        var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}", null));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/HR", new
        {
            grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = true, change = false, move = false, delete = false, manageHolds = false } } }
        }, Json));

        // What each may add: HR's Review only for Finance; nothing for a Viewer.
        var files = $"{env}/files";
        static async Task<string?[]> TypesAsync(HttpClient client, string files)
            => [.. (await Ok<JsonElement>(await client.GetAsync($"{files}/types"))).EnumerateArray().Select(t => t.GetProperty("name").GetString())];
        Assert.Equal(["Contract", "Review"], await TypesAsync(finance, files));
        Assert.Equal(["Contract"], await TypesAsync(editor, files));
        Assert.Empty(await TypesAsync(viewer, files));
        var contract = (await Ok<JsonElement>(await editor.GetAsync($"{files}/types"))).EnumerateArray().Single();
        Assert.Equal("Legal", contract.GetProperty("category").GetString());
        Assert.Equal(["Counterparty", "Pages"], contract.GetProperty("properties").EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        // One request: the file with its type and fields.
        HttpContent Body(string text) => new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        string Typed(string name, string type, object values) => $"{files}?fileName={name}&fileType={type}&values={Uri.EscapeDataString(JsonSerializer.Serialize(values, Json))}";
        var lease = (await Ok<JsonElement>(await editor.PostAsync(Typed("lease.pdf", "Contract", new { counterparty = "Acme", pages = 4 }), Body("lease")))).GetProperty("id").GetString()!;
        var type = await Ok<JsonElement>(await editor.GetAsync($"{files}/{lease}/type"));
        Assert.Equal(("Contract", "Acme", 4), (type.GetProperty("type").GetString(), type.GetProperty("values").GetProperty("Counterparty").GetString(),
            type.GetProperty("values").GetProperty("Pages").GetInt32()));

        // Refused or wrong, nothing is kept: a category they may not add to, a value that doesn't fit, a system type.
        await Problem(await editor.PostAsync(Typed("review.pdf", "Review", new { }), Body("review")), 403, "forbidden");
        await Problem(await editor.PostAsync(Typed("bad.pdf", "Contract", new { pages = "many" }), Body("bad")), 400, "validation");
        await Problem(await editor.PostAsync($"{files}?fileName=source.csv&fileType=DataSourceFile", Body("a;b")), 400, "validation");
        await Problem(await viewer.PostAsync(Typed("seen.pdf", "Contract", new { counterparty = "X" }), Body("seen")), 403, "forbidden");
        Assert.Equal(["lease.pdf"], (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Select(f => f.GetProperty("fileName").GetString()));
        // Finance adds to HR.
        Assert.Equal(System.Net.HttpStatusCode.OK, (await finance.PostAsync(Typed("review.pdf", "Review", new { note = "Annual" }), Body("review"))).StatusCode);

        // In parts: the type at the start, its fields at the finish.
        var content = Encoding.UTF8.GetBytes("a large deed");
        var session = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{files}/uploads", new { fileName = "deed.pdf", length = content.Length, fileType = "Contract" }, Json));
        var sessionId = session.GetProperty("id").GetString()!;
        Assert.Equal("Contract", session.GetProperty("fileType").GetString());
        await Ok<JsonElement>(await editor.PutAsync($"{files}/uploads/{sessionId}?offset=0", new ByteArrayContent(content)));
        await Problem(await editor.PostAsJsonAsync($"{files}/uploads/{sessionId}/finish", new { values = new { pages = "x" } }, Json), 400, "validation");
        var deed = (await Ok<JsonElement>(await editor.PostAsJsonAsync($"{files}/uploads/{sessionId}/finish", new { values = new { counterparty = "Bold" } }, Json)))
            .GetProperty("id").GetString()!;
        Assert.Equal("Bold", (await Ok<JsonElement>(await editor.GetAsync($"{files}/{deed}/type"))).GetProperty("values").GetProperty("Counterparty").GetString());
        await Problem(await editor.PostAsJsonAsync($"{files}/uploads", new { fileName = "r.pdf", length = 3, fileType = "Review" }, Json), 403, "forbidden");
    }
}
