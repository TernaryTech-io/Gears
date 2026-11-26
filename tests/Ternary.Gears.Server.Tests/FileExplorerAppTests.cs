using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S7 step 4: the app's own explorer routes (Ternary.Data.Api's
/// <c>api/{interface}/storage/…</c>), through the proxy. The app's catalog has its storages, its
/// rules (a read-only storage, the File Category grants) say what each caller may do, and the
/// shapes are the Studio explorer's. Real builds and an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileExplorerAppTests
{
    [Fact]
    public async Task The_apps_explorer_routes_browse_and_change_files_as_each_caller_may()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-app-explorer-{Guid.NewGuid():N}");
        var archive = Path.Combine(Path.GetTempPath(), $"gears-app-explorer-archive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        Directory.CreateDirectory(archive);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "App drives", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            await SaveFileCategoriesAsync(owner, id, "HR");
            await SaveModelAsync(owner, id, new
            {
                models = new object[] { new { name = "Review", fileType = true, fileCategory = "HR", properties = new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } } } }
            });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Archive", kind = "Path", readOnly = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Archive/location", new { settings = new { root = archive } }, Json));
            var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
            var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
            var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
            var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
                .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
            var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}", null));
            // A review in HR (Finance's to see and change only), and a plain file.
            var review = (await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName=review.pdf&fileType=Review", new ByteArrayContent(Encoding.UTF8.GetBytes("review")))))
                .GetProperty("id").GetString()!;
            var memo = (await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName=memo.txt", new ByteArrayContent(Encoding.UTF8.GetBytes("memo"))))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/HR", new
            {
                grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = true, move = false, delete = false, manageHolds = false } } }
            }, Json));

            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
            var document = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
            var name = document.GetProperty("document").GetProperty("interface").GetString()!;
            name = name.StartsWith('I') ? name[1..] : name;
            var storage = $"/apps/{id}/development/api/{string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()))}/storage";

            // The drives: the database's own, then the storages; read-only as the caller has them (a Viewer adds nothing anywhere).
            var drives = (await Ok<JsonElement>(await editor.GetAsync($"{storage}/drives"))).EnumerateArray().ToList();
            Assert.Equal(["", "Archive", "Share"], drives.Select(d => d.GetProperty("id").GetString()));
            Assert.Equal([false, true, false], drives.Select(d => d.GetProperty("readOnly").GetBoolean()));
            Assert.All((await Ok<JsonElement>(await viewer.GetAsync($"{storage}/drives"))).EnumerateArray(), d => Assert.True(d.GetProperty("readOnly").GetBoolean()));

            async Task<List<JsonElement>> ListAsync(HttpClient client, string drive, string? folder = null)
                => [.. (await Ok<JsonElement>(await client.GetAsync($"{storage}/list?drive={drive}{(folder is null ? "" : $"&folder={folder}")}"))).GetProperty("items").EnumerateArray()];
            static string?[] Names(List<JsonElement> items) => [.. items.Select(i => i.GetProperty("name").GetString())];
            static (bool, bool, bool) Can(List<JsonElement> items, string name)
            {
                var can = items.Single(i => i.GetProperty("name").GetString() == name).GetProperty("can");
                return (can.GetProperty("rename").GetBoolean(), can.GetProperty("move").GetBoolean(), can.GetProperty("delete").GetBoolean());
            }

            // What each sees and may do, by the grants and the role.
            Assert.Equal(["memo.txt"], Names(await ListAsync(editor, "")));
            Assert.Equal(["memo.txt", "review.pdf"], Names(await ListAsync(finance, "")));
            Assert.Equal((true, false, false), Can(await ListAsync(finance, ""), "review.pdf"));
            Assert.Equal((true, true, true), Can(await ListAsync(editor, ""), "memo.txt"));
            Assert.Equal((false, false, false), Can(await ListAsync(viewer, ""), "memo.txt"));

            // A folder, a move into it, renames, details and history.
            var folder = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{storage}/folders", new { drive = "", name = "Notes" }, Json));
            Assert.True(folder.GetProperty("folder").GetBoolean());
            var notes = folder.GetProperty("id").GetString()!;
            Assert.Equal(HttpStatusCode.NoContent, (await editor.PostAsJsonAsync($"{storage}/move", new { items = new[] { memo }, folder = notes }, Json)).StatusCode);
            Assert.Equal(["memo.txt"], Names(await ListAsync(editor, "", notes)));
            await Ok<JsonElement>(await editor.PutAsJsonAsync($"{storage}/items/{memo}/name", new { name = "minutes.txt" }, Json));
            var details = await Ok<JsonElement>(await editor.GetAsync($"{storage}/items/{memo}"));
            Assert.Equal(("minutes.txt", ""), (details.GetProperty("entry").GetProperty("name").GetString(), details.GetProperty("drive").GetString()));
            Assert.Equal(["uploaded", "moved", "renamed"], (await Ok<JsonElement>(await editor.GetAsync($"{storage}/items/{memo}/history"))).EnumerateArray()
                .Select(e => e.GetProperty("action").GetString()));
            // Refused by the rules: Finance moving HR's file, the read-only storage taking a folder; a hidden file isn't there.
            Assert.Equal(HttpStatusCode.Forbidden, (await finance.PostAsJsonAsync($"{storage}/move", new { items = new[] { review }, folder = notes }, Json)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync($"{storage}/folders", new { drive = "Archive", name = "New" }, Json)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{storage}/items/{review}")).StatusCode);
            // The share's own folders.
            await Ok<JsonElement>(await editor.PostAsJsonAsync($"{storage}/folders", new { drive = "Share", name = "Reports" }, Json));
            Assert.True(Directory.Exists(Path.Combine(share, "Reports")));
            // Uploads into a folder: in one request, and in parts.
            using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("agenda")), "file", "agenda.txt" } })
                await Ok<JsonElement>(await editor.PostAsync($"{storage[..^"/storage".Length]}/files?folder={notes}", form));
            var session = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{storage[..^"/storage".Length]}/files/uploads",
                new { fileName = "plan.txt", length = 4, folder = notes }, Json));
            var parts = $"{storage[..^"/storage".Length]}/files/uploads/{session.GetProperty("id").GetString()}";
            await Ok<JsonElement>(await editor.PutAsync($"{parts}?offset=0", new ByteArrayContent(Encoding.UTF8.GetBytes("plan"))));
            Assert.Equal(HttpStatusCode.Created, (await editor.PostAsync($"{parts}/finish", null)).StatusCode);
            Assert.Equal(["agenda.txt", "minutes.txt", "plan.txt"], Names(await ListAsync(editor, "", notes)).Order());

            // The built-in Files page: on, limited to Finance; the runtime gives it, with the app's routes, to Finance only.
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/app-builder/navigation", new
            {
                menu = new[] { new { name = "$files", children = Array.Empty<object>() } }, hidden = Array.Empty<string>(),
                access = new Dictionary<string, string[]> { ["$files"] = ["Finance"] }, files = new { title = "Documents" }
            }, Json));
            async Task<JsonElement?> RuntimeFilesAsync(HttpClient client)
                => (await Ok<JsonElement>(await client.GetAsync($"{env}/runtime"))).TryGetProperty("files", out var f) && f.ValueKind == JsonValueKind.Object ? f : null;
            var files = (await RuntimeFilesAsync(finance))!.Value;
            Assert.Equal(("Documents", "folders"), (files.GetProperty("title").GetString(), files.GetProperty("icon").GetString()));
            Assert.Equal(storage[$"/apps/{id}/development/".Length..^"/storage".Length], files.GetProperty("api").GetString());
            Assert.Null(await RuntimeFilesAsync(editor));
            // Off, it leaves the menu and its limit.
            var off = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/app-builder/navigation", new
            {
                menu = new[] { new { name = "$files", children = Array.Empty<object>() } }, hidden = Array.Empty<string>(),
                access = new Dictionary<string, string[]> { ["$files"] = ["Finance"] }
            }, Json));
            Assert.Empty(off.GetProperty("navigation").GetProperty("menu").EnumerateArray());
            Assert.Empty(off.GetProperty("navigation").GetProperty("access").EnumerateObject());
            Assert.Null(await RuntimeFilesAsync(finance));

            // Deleting.
            Assert.Equal(HttpStatusCode.NoContent, (await editor.PostAsJsonAsync($"{storage}/delete", new { items = new[] { notes } }, Json)).StatusCode);
            Assert.DoesNotContain("Notes", Names(await ListAsync(editor, "")));
        }
        finally
        {
            foreach (var dir in new[] { share, archive })
                try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
