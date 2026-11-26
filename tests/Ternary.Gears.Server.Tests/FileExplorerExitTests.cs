using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S7 step 7, the exit test: the File Explorer's routes in Development and in
/// Testing, each with its own Finance (different members), its own HR grants and its own folder
/// for the Share storage. Through the Studio's explorer routes and the app's own (through the
/// proxy) alike: folders, uploads into them, renames and moves on a Path storage and App files;
/// what each caller sees (an HR review only for that environment's Finance and Builders) and may
/// do with it (Finance may change it, but not move or delete it). Each environment's share holds only
/// its own files. Real builds and two app processes; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileExplorerExitTests
{
    [Fact]
    public async Task The_explorer_follows_each_environments_grants_on_app_files_and_a_path_storage()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        var roots = new Dictionary<string, string>
        {
            ["development"] = Path.Combine(Path.GetTempPath(), $"gears-explorer-exit-dev-{Guid.NewGuid():N}"),
            ["testing"] = Path.Combine(Path.GetTempPath(), $"gears-explorer-exit-test-{Guid.NewGuid():N}")
        };
        foreach (var root in roots.Values)
            Directory.CreateDirectory(root);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Drives", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            await AddEnvironmentsAsync(owner, id, "Testing");
            await SaveFileCategoriesAsync(owner, id, "HR");
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await SaveModelAsync(owner, id, new
            {
                models = new object[] { new { name = "Review", fileType = true, fileCategory = "HR", properties = new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } } } }
            });
            var alice = await MemberAsync(app, owner, id, "alice@example.com", "Editor");
            var bob = await MemberAsync(app, owner, id, "bob@example.com", "Editor");
            var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
            var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
                .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);

            // Testing gets Development's commit (and so the storage).
            var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
            // Then each environment: the share's own folder, its Finance (Alice in Development, Bob in Testing), and HR's grant to it.
            foreach (var (env, email) in new[] { ("development", "alice@example.com"), ("testing", "bob@example.com") })
            {
                var at = $"/api/projects/{id}/environments/{env}";
                await Ok<JsonElement>(await owner.PutAsJsonAsync($"{at}/storages/Share/location", new { settings = new { root = roots[env] } }, Json));
                var finance = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{at}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
                await Ok<JsonElement>(await owner.PutAsync($"{at}/groups/{finance}/members/{members[email]}", null));
                await Ok<JsonElement>(await owner.PutAsJsonAsync($"{at}/file-grants/HR", new
                {
                    grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = true, move = false, delete = false, manageHolds = false } } }
                }, Json));
            }

            // Both apps run.
            foreach (var env in roots.Keys)
                await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/{env}/app/start", null)));
            var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
            var name = model.GetProperty("document").GetProperty("interface").GetString()!;
            name = name.StartsWith('I') ? name[1..] : name;
            var segment = string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));

            foreach (var (env, member, other) in new[] { ("development", alice, bob), ("testing", bob, alice) })
            {
                var at = $"/api/projects/{id}/environments/{env}";
                var studio = $"{at}/explorer";
                var ofApp = $"/apps/{id}/{env}/api/{segment}";
                static string Says(string env, string what) => $"{env}: {what}";

                // An HR review and a plain memo in App files, a folder on the share and a report uploaded into it.
                var review = (await Ok<JsonElement>(await owner.PostAsync($"{at}/files?fileName=review-{env}.pdf&fileType=Review", new ByteArrayContent(Encoding.UTF8.GetBytes("review")))))
                    .GetProperty("id").GetString()!;
                var memo = (await Ok<JsonElement>(await member.PostAsync($"{at}/files?fileName=memo.txt", new ByteArrayContent(Encoding.UTF8.GetBytes("memo"))))).GetProperty("id").GetString()!;
                var reports = (await Ok<JsonElement>(await member.PostAsJsonAsync($"{studio}/folders", new { drive = "Share", name = "Reports" }, Json))).GetProperty("id").GetString()!;
                var report = (await Ok<JsonElement>(await member.PostAsync($"{at}/files?fileName=q1.txt&storage=Share&folder={reports}", new ByteArrayContent(Encoding.UTF8.GetBytes("q1")))))
                    .GetProperty("id").GetString()!;
                Assert.True(File.Exists(Path.Combine(roots[env], "Reports", "q1.txt")), Says(env, "the report is in the share's folder"));

                // Through the app: another folder, an upload into it, a move and a rename on the share.
                var archive = (await Ok<JsonElement>(await other.PostAsJsonAsync($"{ofApp}/storage/folders", new { drive = "Share", name = "Archive" }, Json))).GetProperty("id").GetString()!;
                using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("old")), "file", "old.txt" } })
                    await Ok<JsonElement>(await other.PostAsync($"{ofApp}/files?storage=Share&folder={archive}", form));
                Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsJsonAsync($"{ofApp}/storage/move", new { items = new[] { report }, folder = archive }, Json)).StatusCode);
                await Ok<JsonElement>(await member.PutAsJsonAsync($"{studio}/items/{report}/name", new { name = "q1-final.txt" }, Json));
                Assert.True(File.Exists(Path.Combine(roots[env], "Archive", "q1-final.txt")), Says(env, "the move and rename reached the share"));
                Assert.False(File.Exists(Path.Combine(roots[env], "Reports", "q1.txt")), Says(env, "the report left Reports"));

                // Both routes list the same folder, by the same rules.
                async Task<string?[]> NamesAsync(HttpClient client, string list) => [.. (await Ok<JsonElement>(await client.GetAsync(list))).GetProperty("items").EnumerateArray()
                    .Select(i => i.GetProperty("name").GetString()).Order()];
                Assert.Equal(["old.txt", "q1-final.txt"], await NamesAsync(member, $"{studio}/list?drive=Share&folder={archive}"));
                Assert.Equal(["old.txt", "q1-final.txt"], await NamesAsync(other, $"{ofApp}/storage/list?drive=Share&folder={archive}"));

                // The review: this environment's Finance and Builders see it; the other Editor doesn't, by either route.
                foreach (var list in new[] { $"{studio}/list?drive=", $"{ofApp}/storage/list?drive=" })
                {
                    Assert.Contains($"review-{env}.pdf", await NamesAsync(member, list));
                    Assert.Contains($"review-{env}.pdf", await NamesAsync(builder, list));
                    Assert.Equal(["memo.txt"], await NamesAsync(other, list));
                }
                Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{studio}/items/{review}")).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{ofApp}/storage/items/{review}")).StatusCode);

                // Finance may change it (rename), but not move or delete it; what each item says matches.
                var listed = (await Ok<JsonElement>(await member.GetAsync($"{studio}/list?drive="))).GetProperty("items").EnumerateArray()
                    .Single(i => i.GetProperty("id").GetString() == review).GetProperty("can");
                Assert.Equal((true, false, false), (listed.GetProperty("rename").GetBoolean(), listed.GetProperty("move").GetBoolean(), listed.GetProperty("delete").GetBoolean()));
                await Ok<JsonElement>(await member.PutAsJsonAsync($"{ofApp}/storage/items/{review}/name", new { name = $"review-{env}-signed.pdf" }, Json));
                Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"{studio}/move", new { items = new[] { review }, folder = (string?)null }, Json)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"{ofApp}/storage/delete", new { items = new[] { review } }, Json)).StatusCode);
                // A Builder isn't limited.
                Assert.Equal(HttpStatusCode.NoContent, (await builder.PostAsJsonAsync($"{studio}/delete", new { items = new[] { review } }, Json)).StatusCode);
                // The memo is anyone's: the other Editor moves it into a new App files folder.
                var kept = (await Ok<JsonElement>(await other.PostAsJsonAsync($"{studio}/folders", new { drive = "", name = "Kept" }, Json))).GetProperty("id").GetString()!;
                Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsJsonAsync($"{studio}/move", new { items = new[] { memo }, folder = kept }, Json)).StatusCode);
                Assert.Equal(["memo.txt"], await NamesAsync(member, $"{ofApp}/storage/list?drive=&folder={kept}"));
            }

            // Each environment's share has only its own files.
            foreach (var root in roots.Values)
                Assert.Equal(["Archive/old.txt", "Archive/q1-final.txt"], Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order());
        }
        finally
        {
            foreach (var root in roots.Values)
                try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
