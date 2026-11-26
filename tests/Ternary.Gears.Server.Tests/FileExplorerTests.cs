using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S7 step 3: the File Explorer's routes on the Gears server. Drives (App files,
/// a writable share, a read-only one, one with no location), a folder's contents in pages, new
/// folders, renames and moves (in the share's own folders too), deleting, details and history;
/// what each caller may do, by role, by a read-only drive and by the File Category grants. Real
/// builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileExplorerTests
{
    [Fact]
    public async Task The_explorer_browses_and_changes_files_as_each_caller_may()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-explorer-{Guid.NewGuid():N}");
        var archive = Path.Combine(Path.GetTempPath(), $"gears-explorer-archive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        Directory.CreateDirectory(archive);
        File.WriteAllText(Path.Combine(archive, "old.txt"), "old");
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Browsed files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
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
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Bucket", kind = "Path" }, Json));
            var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
            var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
            var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
            var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
                .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
            var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}", null));
            var explorer = $"{env}/explorer";

            // The drives: App files, then the storages, each as it is here.
            var drives = (await Ok<JsonElement>(await viewer.GetAsync($"{explorer}/drives"))).EnumerateArray().ToList();
            Assert.Equal(["", "Archive", "Bucket", "Share"], drives.Select(d => d.GetProperty("id").GetString()).Order());
            Assert.True(drives.Single(d => d.GetProperty("id").GetString() == "Archive").GetProperty("readOnly").GetBoolean());
            Assert.Contains("no location", drives.Single(d => d.GetProperty("id").GetString() == "Bucket").GetProperty("unavailable").GetString());

            async Task<List<JsonElement>> ListAsync(HttpClient client, string drive, string? folder = null)
                => [.. (await Ok<JsonElement>(await client.GetAsync($"{explorer}/list?drive={drive}{(folder is null ? "" : $"&folder={folder}")}"))).GetProperty("items").EnumerateArray()];
            static string?[] Names(List<JsonElement> items) => [.. items.Select(i => i.GetProperty("name").GetString())];
            static JsonElement Named(List<JsonElement> items, string name) => items.Single(i => i.GetProperty("name").GetString() == name);
            async Task<string> UploadAsync(string name, string? storage = null, string? type = null)
                => (await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName={name}{(storage is null ? "" : $"&storage={storage}")}{(type is null ? "" : $"&fileType={type}")}",
                    new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("id").GetString()!;

            // App files: a folder, files moved into it, renames; folders come first.
            var contracts = (await Ok<JsonElement>(await editor.PostAsJsonAsync($"{explorer}/folders", new { drive = "", name = "Contracts" }, Json))).GetProperty("id").GetString()!;
            var lease = await UploadAsync("lease.pdf");
            var memo = await UploadAsync("memo.txt");
            await UploadAsync("about.txt");
            Assert.Equal(["Contracts", "about.txt", "lease.pdf", "memo.txt"], Names(await ListAsync(editor, "")));
            Assert.True(Named(await ListAsync(editor, ""), "Contracts").GetProperty("folder").GetBoolean());
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await editor.PostAsJsonAsync($"{explorer}/move", new { items = new[] { lease, memo }, folder = contracts }, Json)).StatusCode);
            Assert.Equal(["lease.pdf", "memo.txt"], Names(await ListAsync(editor, "", contracts)));
            await Ok<JsonElement>(await editor.PutAsJsonAsync($"{explorer}/items/{lease}/name", new { name = "lease-2026.pdf" }, Json));
            await Ok<JsonElement>(await editor.PutAsJsonAsync($"{explorer}/items/{contracts}/name", new { name = "Agreements" }, Json));
            Assert.Equal(["Agreements", "about.txt"], Names(await ListAsync(editor, "")));
            // Pages.
            var first = await Ok<JsonElement>(await editor.GetAsync($"{explorer}/list?drive=&pageSize=1"));
            Assert.Single(first.GetProperty("items").EnumerateArray());
            var cursor = first.GetProperty("cursor").GetString()!;
            Assert.Equal("about.txt", (await Ok<JsonElement>(await editor.GetAsync($"{explorer}/list?drive=&pageSize=1&cursor={cursor}"))).GetProperty("items")[0].GetProperty("name").GetString());

            // An upload straight into a folder (S7 step 5), and a file's links in its details.
            var draft = (await Ok<JsonElement>(await editor.PostAsync($"{env}/files?fileName=draft.pdf&folder={contracts}", new ByteArrayContent(Encoding.UTF8.GetBytes("draft")))))
                .GetProperty("id").GetString()!;
            Assert.Contains("draft.pdf", Names(await ListAsync(editor, "", contracts)));
            await Ok<JsonElement>(await editor.PostAsJsonAsync($"{env}/files/{draft}/links", new { model = "Deal", record = "42", property = "Draft" }, Json));
            var link = (await Ok<JsonElement>(await viewer.GetAsync($"{explorer}/items/{draft}"))).GetProperty("links").EnumerateArray().Single();
            Assert.Equal(("Deal", "42", "Draft"), (link.GetProperty("model").GetString(), link.GetProperty("record").GetString(), link.GetProperty("property").GetString()));

            // Details and history.
            var details = await Ok<JsonElement>(await viewer.GetAsync($"{explorer}/items/{lease}"));
            Assert.Equal(("lease-2026.pdf", "", false), (details.GetProperty("entry").GetProperty("name").GetString(), details.GetProperty("drive").GetString(),
                details.GetProperty("entry").GetProperty("folder").GetBoolean()));
            Assert.Equal(["uploaded", "moved", "renamed"], (await Ok<JsonElement>(await viewer.GetAsync($"{explorer}/items/{lease}/history"))).EnumerateArray()
                .Select(e => e.GetProperty("action").GetString()));

            // The share: folders and moves on disk too.
            var reports = (await Ok<JsonElement>(await editor.PostAsJsonAsync($"{explorer}/folders", new { drive = "Share", name = "Reports" }, Json))).GetProperty("id").GetString()!;
            Assert.True(Directory.Exists(Path.Combine(share, "Reports")));
            var q1 = await UploadAsync("q1.pdf", "Share");
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await editor.PostAsJsonAsync($"{explorer}/move", new { items = new[] { q1 }, folder = reports }, Json)).StatusCode);
            Assert.True(File.Exists(Path.Combine(share, "Reports", "q1.pdf")));
            Assert.Equal("/Reports/q1.pdf", (await Ok<JsonElement>(await editor.GetAsync($"{explorer}/items/{q1}"))).GetProperty("path").GetString());
            // Not across drives: the folder is in App files.
            await Problem(await editor.PostAsJsonAsync($"{explorer}/move", new { items = new[] { q1 }, folder = contracts }, Json), 400, "validation");

            // The read-only drive: listed after a scan-free look (nothing recorded yet), refusing new folders; a drive with no location can't be listed.
            await Problem(await editor.PostAsJsonAsync($"{explorer}/folders", new { drive = "Archive", name = "New" }, Json), 403, "forbidden");
            await Problem(await editor.GetAsync($"{explorer}/list?drive=Bucket"), 400, "validation");

            // A Viewer browses, and may change nothing.
            var asViewer = Named(await ListAsync(viewer, "", contracts), "lease-2026.pdf").GetProperty("can");
            Assert.Equal((false, false, false), (asViewer.GetProperty("rename").GetBoolean(), asViewer.GetProperty("move").GetBoolean(), asViewer.GetProperty("delete").GetBoolean()));
            await Problem(await viewer.PostAsJsonAsync($"{explorer}/folders", new { drive = "", name = "Mine" }, Json), 403, "forbidden");

            // The File Category grants: HR is Finance's to see and change, not to move or delete.
            var review = await UploadAsync("review.pdf", null, "Review");
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/HR", new
            {
                grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = true, move = false, delete = false, manageHolds = false } } }
            }, Json));
            Assert.DoesNotContain("review.pdf", Names(await ListAsync(editor, "")));
            await Problem(await editor.GetAsync($"{explorer}/items/{review}"), 404, "not_found");
            var asFinance = Named(await ListAsync(finance, ""), "review.pdf").GetProperty("can");
            Assert.Equal((true, false, false), (asFinance.GetProperty("rename").GetBoolean(), asFinance.GetProperty("move").GetBoolean(), asFinance.GetProperty("delete").GetBoolean()));
            await Ok<JsonElement>(await finance.PutAsJsonAsync($"{explorer}/items/{review}/name", new { name = "annual-review.pdf" }, Json));
            await Problem(await finance.PostAsJsonAsync($"{explorer}/move", new { items = new[] { review }, folder = contracts }, Json), 403, "forbidden");
            await Problem(await finance.PostAsJsonAsync($"{explorer}/delete", new { items = new[] { review } }, Json), 403, "forbidden");

            // Deleting: an editor deletes a folder, and it's gone from the listing.
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await editor.PostAsJsonAsync($"{explorer}/delete", new { items = new[] { contracts } }, Json)).StatusCode);
            Assert.DoesNotContain("Agreements", Names(await ListAsync(editor, "")));
        }
        finally
        {
            foreach (var dir in new[] { share, archive })
                try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
