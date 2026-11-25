using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 6: folder rules. A storage's rules (<c>.gears/storage.json</c>) give
/// files that arrive with no type one: uploaded through Gears, or found by a scan in the Worker.
/// Real builds and a running Worker; needs the package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FolderRuleTests
{
    [Fact]
    public async Task Files_arriving_with_no_type_get_their_folders()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-folder-rules-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(share, "Invoices", "2026"));
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ruled files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            await SaveFileCategoriesAsync(owner, id, "Finance");
            static object Fields() => new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } };
            await SaveModelAsync(owner, id, new
            {
                models = new object[]
                {
                    new { name = "Invoice", fileType = true, fileCategory = "Finance", properties = Fields() },
                    new { name = "Memo", fileType = true, fileCategory = "Finance", properties = Fields() }
                }
            });

            // A connected storage, with its rules: a folder, and a pattern. A rule names a file type of the project's.
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));
            object Storage(params object[] rules) => new { name = "Share", kind = "Path", rules };
            await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Share", Storage(new { path = "/Bills", fileType = "Bill" }), Json), 400, "validation");
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Share", Storage(
                new { path = "Invoices", fileType = "Invoice" }, new { path = "/**/*.txt", fileType = "Memo" }), Json));
            var saved = (await Ok<JsonElement>(await owner.GetAsync($"{env}/storages/Share"))).GetProperty("storage").GetProperty("rules");
            Assert.Equal(["/Invoices|Invoice", "/**/*.txt|Memo"], saved.EnumerateArray().Select(r => $"{r.GetProperty("path").GetString()}|{r.GetProperty("fileType").GetString()}"));

            // Uploaded through Gears to the storage's top: a .txt is a Memo; a type given is kept; anything else is Unclassified.
            var files = $"{env}/files";
            async Task<string?> UploadedTypeAsync(string name, string? type = null)
                => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}&storage=Share{(type is null ? "" : $"&fileType={type}")}",
                    new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("fileType") is { ValueKind: JsonValueKind.String } t ? t.GetString() : null;
            Assert.Equal("Memo", await UploadedTypeAsync("minutes.txt"));
            Assert.Equal("Invoice", await UploadedTypeAsync("bill.txt", "Invoice"));
            Assert.Null(await UploadedTypeAsync("photo.png"));

            // Found by a scan in the Worker: under /Invoices, an Invoice.
            File.WriteAllText(Path.Combine(share, "Invoices", "2026", "march.pdf"), "march");
            File.WriteAllText(Path.Combine(share, "readme.md"), "read me");
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
            await WaitForAsync(async () =>
            {
                var worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
                return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
            });
            var started = await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Share/scan", null));
            var runId = started.GetProperty("runId").GetString();
            await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}"))).GetProperty("status").GetString() == "Completed");
            var typed = (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray()
                .ToDictionary(f => f.GetProperty("fileName").GetString()!, f => f.GetProperty("fileType") is { ValueKind: JsonValueKind.String } t ? t.GetString() : null);
            Assert.Equal("Invoice", typed["march.pdf"]);
            Assert.Null(typed["readme.md"]);
            Assert.Equal("Memo", typed["minutes.txt"]);
        }
        finally
        {
            try { Directory.Delete(share, true); } catch (IOException) { }
        }
    }
}
