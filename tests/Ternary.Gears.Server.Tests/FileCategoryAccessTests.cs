using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 4a: File Category grants enforced on Gears' file routes (the
/// Studio's Files page and pages' file components). HR's files are Finance's, and a Viewer's to
/// see; Legal has no grants, so roles decide. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileCategoryAccessTests
{
    [Fact]
    public async Task Gears_file_routes_follow_the_category_grants()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Guarded files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveFileCategoriesAsync(owner, id, "HR", "Legal");
        static object Fields() => new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } };
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Review", fileType = true, fileCategory = "HR", properties = Fields() },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = Fields() }
            }
        });
        var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
        var groups = $"/api/projects/{id}/environments/development/groups";
        var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync(groups, new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"{groups}/{group}/members/{members["finance@example.com"]}", null));

        // Files of each kind, classified by the owner.
        var files = $"/api/projects/{id}/environments/development/files";
        async Task<string> UploadAsync(HttpClient client, string name, string? type)
        {
            var file = (await Ok<JsonElement>(await client.PostAsync($"{files}?fileName={name}", new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("id").GetString()!;
            if (type is not null)
                await Ok<JsonElement>(await client.PutAsJsonAsync($"{files}/{file}/type", new { type }, Json));
            return file;
        }
        var review = await UploadAsync(owner, "review.pdf", "Review");
        var contract = await UploadAsync(owner, "contract.pdf", "Contract");
        var loose = await UploadAsync(owner, "loose.txt", null);

        // HR: Finance sees, adds and changes; every Viewer sees. Nothing else is granted.
        object Grant(string grantee, string kind, bool add = false, bool change = false)
            => new { grantee, kind, permissions = new { see = true, add, change, move = false, delete = false, manageHolds = false } };
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/file-grants/HR",
            new { grants = new[] { Grant("Finance", "Group", add: true, change: true), Grant("Viewer", "Role") } }, Json));

        static async Task<string?[]> NamesAsync(HttpClient client, string files)
            => [.. (await Ok<JsonElement>(await client.GetAsync(files))).EnumerateArray().Select(f => f.GetProperty("fileName").GetString()).Order()];
        Assert.Equal(["contract.pdf", "loose.txt", "review.pdf"], await NamesAsync(finance, files));
        Assert.Equal(["contract.pdf", "loose.txt", "review.pdf"], await NamesAsync(viewer, files));
        Assert.Equal(["contract.pdf", "loose.txt", "review.pdf"], await NamesAsync(builder, files));
        Assert.Equal(["contract.pdf", "loose.txt"], await NamesAsync(editor, files));
        Assert.Equal(2, (await Ok<JsonElement>(await editor.GetAsync($"{files}/totals"))).GetProperty("files").GetInt32());

        // An Editor outside Finance: HR's file is no file at all for them.
        await Problem(await editor.GetAsync($"{files}/{review}/content"), 404, "not_found");
        await Problem(await editor.GetAsync($"{files}/{review}/type"), 404, "not_found");
        await Problem(await editor.DeleteAsync($"{files}/{review}"), 404, "not_found");
        await Problem(await editor.PutAsJsonAsync($"{files}/{loose}/type", new { type = "Review" }, Json), 403, "forbidden");
        // Legal has no grants: Editors do as their role lets them.
        await Ok<JsonElement>(await editor.PutAsJsonAsync($"{files}/{contract}/tags", new { tags = new[] { "Signed" } }, Json));

        // Finance: reads and changes HR's files, and classifies into HR, but wasn't given Delete.
        Assert.Equal("review.pdf", await (await finance.GetAsync($"{files}/{review}/content")).Content.ReadAsStringAsync());
        await Ok<JsonElement>(await finance.PutAsJsonAsync($"{files}/{review}/tags", new { tags = new[] { "2026" } }, Json));
        await Problem(await finance.DeleteAsync($"{files}/{review}"), 403, "forbidden");
        Assert.Equal("Review", (await Ok<JsonElement>(await finance.PutAsJsonAsync($"{files}/{loose}/type", new { type = "Review" }, Json))).GetProperty("type").GetString());
        // The type's record wasn't touched by the refused classification earlier: the file is now Finance's Review.
        Assert.Equal(["contract.pdf"], await NamesAsync(editor, files));

        // A Viewer sees HR's files by the role's grant, and still never writes.
        Assert.Equal("review.pdf", await (await viewer.GetAsync($"{files}/{review}/content")).Content.ReadAsStringAsync());
        // Builders aren't limited.
        Assert.Equal(System.Net.HttpStatusCode.OK, (await builder.DeleteAsync($"{files}/{review}")).StatusCode);

        // Grants cleared: roles alone decide again.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/file-grants/HR", new { grants = Array.Empty<object>() }, Json));
        Assert.Equal(["contract.pdf", "loose.txt"], await NamesAsync(editor, files));
    }
}
