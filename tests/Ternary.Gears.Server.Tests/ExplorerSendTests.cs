using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S8 step 4: the explorer's Copy to… and Move to…, by the Studio's routes
/// (<c>explorer/copy</c>, <c>explorer/transfer</c>) and the app's (<c>storage/copy</c>,
/// <c>storage/transfer</c>, through the proxy). A copy is a new file with its type and fields;
/// a move keeps the file, now in a Path storage's folder on disk. Real builds and an app
/// process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class ExplorerSendTests
{
    [Fact]
    public async Task Files_are_copied_with_their_fields_and_moved_to_another_drive_by_both_routes()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-send-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Sends", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            await SaveFileCategoriesAsync(owner, id, "Legal");
            await SaveModelAsync(owner, id, new
            {
                models = new object[] { new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } } }
            });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));
            var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
            var files = $"{env}/files";
            async Task<string> UploadAsync(string name, string text, string? type = null)
                => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}{(type is null ? "" : $"&fileType={type}&values={Uri.EscapeDataString("""{"Counterparty":"Acme"}""")}")}",
                    new ByteArrayContent(Encoding.UTF8.GetBytes(text))))).GetProperty("id").GetString()!;
            async Task<string?> CounterpartyAsync(string file)
            {
                var typed = await Ok<JsonElement>(await owner.GetAsync($"{files}/{file}/type"));
                return typed.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object ? values.GetProperty("Counterparty").GetString() : null;
            }
            var explorer = $"{env}/explorer";
            var reports = (await Ok<JsonElement>(await editor.PostAsJsonAsync($"{explorer}/folders", new { drive = "Share", name = "Reports" }, Json))).GetProperty("id").GetString()!;

            // The Studio's routes: a Contract copied to the share's folder, with its fields; a memo moved there.
            var contract = await UploadAsync("lease.pdf", "the lease", "Contract");
            var copy = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{explorer}/copy", new { item = contract, drive = "Share", folder = reports }, Json));
            Assert.NotEqual(contract, copy.GetProperty("id").GetString());
            Assert.Equal("Contract", copy.GetProperty("fileType").GetString());
            Assert.Equal("the lease", await File.ReadAllTextAsync(Path.Combine(share, "Reports", "lease.pdf")));
            Assert.Equal("Acme", await CounterpartyAsync(copy.GetProperty("id").GetString()!));
            var memo = await UploadAsync("memo.txt", "a memo");
            var moved = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{explorer}/transfer", new { item = memo, drive = "Share", folder = reports }, Json));
            Assert.Equal(memo, moved.GetProperty("id").GetString());
            Assert.Equal("a memo", await File.ReadAllTextAsync(Path.Combine(share, "Reports", "memo.txt")));
            Assert.DoesNotContain(memo, (await Ok<JsonElement>(await editor.GetAsync($"{explorer}/list?drive="))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()));
            // A folder doesn't go to another drive; a name the share already has is refused.
            Assert.NotEqual(HttpStatusCode.OK, (await editor.PostAsJsonAsync($"{explorer}/transfer", new { item = reports, drive = "", folder = (string?)null }, Json)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await editor.PostAsJsonAsync($"{explorer}/copy", new { item = contract, drive = "Share", folder = reports }, Json)).StatusCode);

            // The app's routes, through the proxy: the copy back to App files has its fields too.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
            var document = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
            var name = document.GetProperty("document").GetProperty("interface").GetString()!;
            name = name.StartsWith('I') ? name[1..] : name;
            var storage = $"/apps/{id}/development/api/{string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()))}/storage";
            var appCopy = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{storage}/copy", new { item = copy.GetProperty("id").GetString(), drive = "" }, Json));
            Assert.Equal("Acme", await CounterpartyAsync(appCopy.GetProperty("id").GetString()!));
            var back = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{storage}/transfer", new { item = memo, drive = "" }, Json));
            Assert.Equal(memo, back.GetProperty("id").GetString());
            Assert.False(File.Exists(Path.Combine(share, "Reports", "memo.txt")));
            Assert.Contains(memo, (await Ok<JsonElement>(await editor.GetAsync($"{storage}/list?drive="))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()));
        }
        finally
        {
            try { Directory.Delete(share, true); } catch (IOException) { }
        }
    }
}
