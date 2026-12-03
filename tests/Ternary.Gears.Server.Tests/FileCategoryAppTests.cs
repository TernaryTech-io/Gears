using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 4b: File Category grants in the app's own catalog (its <c>files</c>
/// routes, through the proxy). The app reads the categories and grants from its Project Database,
/// so a category saved or renamed in the Studio is in step there without a build. Real builds and
/// an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileCategoryAppTests
{
    [Fact]
    public async Task The_apps_files_follow_the_category_grants()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Kept files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveFileCategoriesAsync(owner, id, "HR");
        await SaveModelAsync(owner, id, new
        {
            models = new object[] { new { name = "Review", fileType = true, fileCategory = "HR", properties = new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } } } }
        });
        var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
        var groups = $"/api/projects/{id}/environments/development/groups";
        var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync(groups, new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"{groups}/{group}/members/{members["finance@example.com"]}", null));

        // A Review and an Unclassified file, through the Studio's routes.
        var studio = $"/api/projects/{id}/environments/development/files";
        async Task<string> UploadAsync(string name, string? type)
        {
            var file = (await Ok<JsonElement>(await owner.PostAsync($"{studio}?fileName={name}", new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("id").GetString()!;
            if (type is not null)
                await Ok<JsonElement>(await owner.PutAsJsonAsync($"{studio}/{file}/type", new { type }, Json));
            return file;
        }
        var review = await UploadAsync("review.pdf", "Review");
        var loose = await UploadAsync("loose.txt", null);
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/file-grants/HR", new
        {
            grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = true, move = false, delete = false, manageHolds = false } } }
        }, Json));

        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        var document = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var interfaceName = document.GetProperty("document").GetProperty("interface").GetString()!;
        var name = interfaceName.StartsWith('I') ? interfaceName[1..] : interfaceName;
        var files = $"/apps/{id}/development/api/{string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()))}/files";

        // Finance reads HR's file, and was given no Delete.
        Assert.Equal("review.pdf", await finance.GetStringAsync($"{files}/{review}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.DeleteAsync($"{files}/{review}")).StatusCode);
        // An Editor outside Finance: HR's file isn't there for them; Unclassified files follow the role.
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{files}/{review}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{files}/{review}/info")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.DeleteAsync($"{files}/{review}")).StatusCode);
        Assert.Equal("loose.txt", await editor.GetStringAsync($"{files}/{loose}"));
        // The owner isn't limited.
        Assert.Equal("review.pdf", await owner.GetStringAsync($"{files}/{review}"));

        // Renamed in the Studio, without a build: the app follows at once, grants and all.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/file-categories", new { categories = new[] { new { name = "People", originalName = "HR" } } }, Json));
        Assert.Equal("review.pdf", await finance.GetStringAsync($"{files}/{review}"));
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{files}/{review}")).StatusCode);

        // The grants cleared: roles alone decide again.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/file-grants/People", new { grants = Array.Empty<object>() }, Json));
        Assert.Equal("review.pdf", await editor.GetStringAsync($"{files}/{review}"));
    }
}
