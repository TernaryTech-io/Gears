using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Viewer-Plan step 7, the exit test: files opened for the viewer and shared, in the Studio and
/// from the running app, under the File Category grants. A file the app lists and uploads is the
/// file Gears shares; a link never widens access (an HR file stays Finance's, a public link stops
/// with its sharer's access); links expire, are revoked, and stop with the public switch. Real
/// builds and an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileViewerExitTests
{
    [Fact]
    public async Task Files_open_and_are_shared_as_the_plan_says()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-viewer-share-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Expense desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            await SaveFileCategoriesAsync(owner, id, "HR");
            await SaveModelAsync(owner, id, new
            {
                models = new object[] { new { name = "Review", fileType = true, fileCategory = "HR", properties = new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } } } }
            });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));
            var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
            var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
            var outsider = await MemberAsync(app, owner, null, "outsider@example.com", null);
            var anyone = app.CreateClient();
            var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
                .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
            var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}", null));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/HR", new
            {
                grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = true, change = true, move = false, delete = false, manageHolds = false } } }
            }, Json));

            // An HR review (Finance's), a receipt anyone on the project sees, and a CSV in the Share storage.
            async Task<string> UploadAsync(HttpClient client, string query, string text)
                => (await Ok<JsonElement>(await client.PostAsync($"{env}/files?{query}", new ByteArrayContent(Encoding.UTF8.GetBytes(text))))).GetProperty("id").GetString()!;
            var review = await UploadAsync(owner, "fileName=review.md&fileType=Review", "# Review\n\nOn track.");
            var receipt = await UploadAsync(owner, "fileName=receipt.txt", "Taxi 12.50");
            var report = await UploadAsync(owner, "fileName=report.csv&storage=Share", "Item,Amount\nTaxi,12.50\n");

            // The viewer reads each through the Studio's route, as stored, with its type.
            var opened = await owner.GetAsync($"{env}/files/{report}/content");
            Assert.Equal("Item,Amount\nTaxi,12.50\n", await opened.Content.ReadAsStringAsync());
            Assert.Equal("text/csv", opened.Content.Headers.ContentType?.MediaType);
            Assert.Equal("Taxi 12.50", await owner.GetStringAsync($"{env}/files/{receipt}/content"));

            // The running app lists the same files by the same ids, and what it uploads Gears shares.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
            var document = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
            var name = document.GetProperty("document").GetProperty("interface").GetString()!;
            name = name.StartsWith('I') ? name[1..] : name;
            var appApi = $"/apps/{id}/development/api/{string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()))}";
            async Task<Dictionary<string, string>> AppListAsync(HttpClient client, string drive)
                => (await Ok<JsonElement>(await client.GetAsync($"{appApi}/storage/list?drive={drive}"))).GetProperty("items").EnumerateArray()
                    .ToDictionary(i => i.GetProperty("name").GetString()!, i => i.GetProperty("id").GetString()!);
            Assert.Equal(receipt, (await AppListAsync(finance, ""))["receipt.txt"]);
            Assert.Equal(review, (await AppListAsync(finance, ""))["review.md"]);
            Assert.Equal(report, (await AppListAsync(finance, "Share"))["report.csv"]);
            Assert.Equal("Taxi 12.50", await finance.GetStringAsync($"{appApi}/files/{receipt}"));
            string uploaded;
            using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("Hotel 159.00")), "file", "hotel.txt" } })
                uploaded = (await Ok<JsonElement>(await editor.PostAsync($"{appApi}/files", form))).GetProperty("id").GetString()!;

            async Task<string> ShareAsync(HttpClient client, string file, bool isPublic, int? days)
                => (await Ok<JsonElement>(await client.PostAsJsonAsync($"{env}/files/{file}/shares", new { @public = isPublic, expiresInDays = days }, Json))).GetProperty("token").GetString()!;
            static async Task Gone(HttpResponseMessage response)
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Contains("This link no longer works.", await response.Content.ReadAsStringAsync());
            }

            // A public link to the app's upload opens signed out, with nothing about the project.
            var hotel = await ShareAsync(editor, uploaded, true, 7);
            var shown = await Ok<JsonElement>(await anyone.GetAsync($"/api/shares/{hotel}"));
            Assert.Equal(("hotel.txt", 12L), (shown.GetProperty("name").GetString(), shown.GetProperty("size").GetInt64()));
            Assert.DoesNotContain(id, shown.ToString());
            Assert.Equal("Hotel 159.00", await anyone.GetStringAsync($"/api/shares/{hotel}/content"));
            // The storage's CSV, shared by its app id, signed in: the owner opens it, someone off the project can't.
            var csv = await ShareAsync(finance, report, false, null);
            await Problem(await anyone.GetAsync($"/api/shares/{csv}"), 401, "unauthorized");
            await Problem(await outsider.GetAsync($"/api/shares/{csv}"), 403, "forbidden");
            Assert.Equal("Item,Amount\nTaxi,12.50\n", await owner.GetStringAsync($"/api/shares/{csv}/content"));

            // HR's review: Finance shares it; an Editor outside Finance can neither share nor open it signed in.
            await Problem(await editor.PostAsJsonAsync($"{env}/files/{review}/shares", new { @public = false }, Json), 404, "not_found");
            var reviewSigned = await ShareAsync(finance, review, false, null);
            var reviewPublic = await ShareAsync(finance, review, true, 1);
            await Problem(await editor.GetAsync($"/api/shares/{reviewSigned}"), 403, "forbidden");
            Assert.Equal("# Review\n\nOn track.", await finance.GetStringAsync($"/api/shares/{reviewSigned}/content"));
            Assert.Equal("# Review\n\nOn track.", await anyone.GetStringAsync($"/api/shares/{reviewPublic}/content"));
            // Finance leaves the group: their public link to HR's file stops; one to a file they still see doesn't.
            var receiptPublic = await ShareAsync(finance, receipt, true, 30);
            Assert.True((await owner.DeleteAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}")).IsSuccessStatusCode);
            await Gone(await anyone.GetAsync($"/api/shares/{reviewPublic}"));
            Assert.Equal("Taxi 12.50", await anyone.GetStringAsync($"/api/shares/{receiptPublic}/content"));

            // The public switch: off stops every public link (signed-in ones open), on brings them back.
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/sharing", new { publicLinks = false }, Json));
            await Gone(await anyone.GetAsync($"/api/shares/{hotel}"));
            await Problem(await editor.PostAsJsonAsync($"{env}/files/{receipt}/shares", new { @public = true, expiresInDays = 7 }, Json), 403, "forbidden");
            Assert.Equal("Item,Amount\nTaxi,12.50\n", await owner.GetStringAsync($"/api/shares/{csv}/content"));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/sharing", new { publicLinks = true }, Json));
            Assert.Equal("Hotel 159.00", await anyone.GetStringAsync($"/api/shares/{hotel}/content"));

            // Revoked by a Builder (not the Editor who made it), and an expired one.
            var links = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/shares"));
            Assert.Equal(5, links.GetArrayLength());
            var hotelLink = links.EnumerateArray().Single(l => l.GetProperty("fileName").GetString() == "hotel.txt");
            // Opened once: its page counts, not the content it reads, nor a try while public links were off.
            Assert.Equal(1, hotelLink.GetProperty("opens").GetInt32());
            Assert.Equal("Revoked", (await Ok<JsonElement>(await owner.DeleteAsync($"/api/projects/{id}/shares/{hotelLink.GetProperty("id").GetString()}"))).GetProperty("state").GetString());
            await Gone(await anyone.GetAsync($"/api/shares/{hotel}/content"));
            var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
            var receiptLink = db.Find<GearsFileShare>(q => q.ToList()).Single(s => s.ProjectId == id && s.FileName == "receipt.txt");
            receiptLink.Expires = DateTime.UtcNow.AddSeconds(-1);
            db.Update(receiptLink);
            await Gone(await anyone.GetAsync($"/api/shares/{receiptPublic}"));
            Assert.Equal("Expired", (await Ok<JsonElement>(await finance.GetAsync($"{env}/files/{receipt}/shares"))).EnumerateArray().Single().GetProperty("state").GetString());
        }
        finally
        {
            try { Directory.Delete(share, true); } catch (IOException) { }
        }
    }
}
