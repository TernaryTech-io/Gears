using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Export-Plan step 7, the exit test: a project with models (a relation, a file type in a
/// category), a shared query and a page reading it, a storage with a folder rule and a page's
/// Record files on it, a page limited to a group, a theme and a logo, and workflows (one listing
/// the storage's files, one with a secret) is exported, made into a new project (built on SQLite),
/// given what it needs in Development (its secret, its storage's location, its group), and
/// works: its page reads, its workflow runs on the new location, and importing it again changes
/// nothing. Through the routes the Studio uses. Real builds; needs the local package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ProjectExportExitTests
{
    // A 128×128 grey PNG (the smallest logo there may be): IHDR, one IDAT, IEND.
    private static byte[] Logo()
    {
        static uint Crc(byte[] data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }
        static void Chunk(Stream png, string type, byte[] data)
        {
            var body = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            png.Write([.. BitConverter.GetBytes(data.Length).Reverse()]);
            png.Write(body);
            png.Write([.. BitConverter.GetBytes(Crc(body)).Reverse()]);
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var size = BitConverter.GetBytes(128).Reverse().ToArray();
        Chunk(png, "IHDR", [.. size, .. size, 8, 0, 0, 0, 0]);
        using var pixels = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(pixels, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            for (var row = 0; row < 128; row++)
                z.Write([0, .. Enumerable.Repeat((byte)128, 128)]);
        Chunk(png, "IDAT", pixels.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    [Fact]
    public async Task A_project_exported_and_imported_as_a_new_one_builds_reads_and_runs()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-export-exit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();

            // ---- The project to export ----
            var source = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Field Office", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            await SaveFileCategoriesAsync(owner, source, "Agreements");
            await SaveModelAsync(owner, source, new
            {
                models = new object[]
                {
                    new { name = "Client", properties = new object[] { new { name = "Name", type = "String", maxLength = 100 } } },
                    new
                    {
                        name = "Engagement",
                        properties = new object[] { new { name = "Title", type = "String", maxLength = 100 }, new { name = "Budget", type = "Decimal", nullable = true } },
                        relations = new object[] { new { name = "Client", target = "Client", kind = "HasOne" } }
                    },
                    new { name = "Agreement", fileType = true, fileCategory = "Agreements", properties = new object[] { new { name = "Party", type = "String", maxLength = 100, nullable = true } } }
                }
            });
            var query = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{source}/queries", new
            {
                name = "All engagements", shared = true, mode = "Builder", definition = JsonSerializer.Serialize(new { source = "Engagement", columns = new[] { "Title" } }, Json)
            }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{source}/storages", new { name = "Archive", kind = "Path", managed = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{source}/storages/Archive",
                new { name = "Archive", kind = "Path", managed = true, rules = new[] { new { path = "/contracts", fileType = "Agreement" } } }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{source}/pages/Engagements", new
            {
                page = new
                {
                    name = "Engagements",
                    data = new[] { new { id = "d-all", name = "all", query, filters = Array.Empty<object>() } },
                    components = new object[]
                    {
                        new { id = "t", type = "table", name = "engagements", layout = new { x = 0, y = 0, w = 12, h = 30 }, props = new { data = new { item = "all", pageSize = 25 } } },
                        new { id = "f", type = "recordFiles", name = "files", layout = new { x = 0, y = 30, w = 12, h = 20 }, props = new { model = "Engagement", storage = "Archive" } }
                    }
                }
            }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{source}/pages/Ledger", new { page = new { name = "Ledger" } }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{source}/app-builder/navigation",
                new { menu = new[] { new { name = "Engagements", children = Array.Empty<object>() }, new { name = "Ledger", children = Array.Empty<object>() } }, hidden = Array.Empty<string>(),
                    access = new Dictionary<string, string[]> { ["Ledger"] = ["Finance"] }, breadcrumbs = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{source}/app-builder/theme", new { accent = "teal", density = "compact" }, Json));
            using (var logo = new ByteArrayContent(Logo()))
            {
                logo.Headers.ContentType = new("image/png");
                await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{source}/app-builder/logo", logo));
            }
            object Node(string id, string type, object settings) => new { id, type, settings };
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{source}/workflows", new
            {
                workflow = new
                {
                    name = "inventory",
                    nodes = new[] { Node("start", "ManualTrigger", new { }), Node("list", "ListFiles", new { storage = "Archive" }) },
                    connections = new[] { new { from = "start", output = "Success", to = "list" } }
                }
            }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{source}/workflows", new
            {
                workflow = new
                {
                    name = "notify",
                    nodes = new[] { Node("start", "ManualTrigger", new { }), Node("call", "HttpRequest", new { url = "https://example.com/hook", auth = "bearer", secret = "Hook.Token" }) },
                    connections = new[] { new { from = "start", output = "Success", to = "call" } }
                }
            }, Json));

            // ---- Exported: one file, naming what it needs ----
            var download = await owner.GetAsync($"/api/projects/{source}/export");
            var export = JsonDocument.Parse(await download.Content.ReadAsStringAsync()).RootElement;
            var needs = export.GetProperty("needs");
            Assert.Equal("Hook.Token", needs.GetProperty("secrets")[0].GetProperty("name").GetString());
            Assert.Equal("Archive", needs.GetProperty("storages")[0].GetProperty("name").GetString());
            Assert.Equal("Finance", needs.GetProperty("groups")[0].GetString());
            Assert.Equal("All engagements", export.GetProperty("savedQueries")[0].GetProperty("name").GetString());

            // ---- A new project from it, built ----
            var plan = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/imports/plan", new { export, provider = "SqlLite" }, Json));
            Assert.Empty(plan.GetProperty("warnings").EnumerateArray());
            Assert.All(plan.GetProperty("items").EnumerateArray(), i => Assert.Equal("New", i.GetProperty("status").GetString()));
            var created = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/imports", new { export, name = "Field Office Copy", provider = "SqlLite", build = true }, Json));
            var copy = created.GetProperty("project").GetString()!;
            await RunSucceedsAsync(owner, copy, created);
            var env = $"/api/projects/{copy}/environments/development";
            Assert.NotNull((await Ok<JsonElement>(await owner.GetAsync(env))).GetProperty("appliedCommit").GetString());

            // What it needs, in Development: its secret, its storage's location, its group.
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Hook.Token", new { description = (string?)null, value = "token-1" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Archive/location", new { settings = new { root = share } }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json));
            Assert.True((await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Archive/test", null))).GetProperty("succeeded").GetBoolean());

            // It has the design: the models (the relation, the file type's category), the menu, the theme, the logo.
            var model = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{copy}/model"))).GetProperty("document");
            var engagement = model.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Engagement");
            Assert.Equal("Client", engagement.GetProperty("relations")[0].GetProperty("target").GetString());
            Assert.Equal("Agreements", model.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Agreement").GetProperty("fileCategory").GetString());
            var builder = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{copy}/app-builder"));
            Assert.True(builder.GetProperty("navigation").GetProperty("breadcrumbs").GetBoolean());
            Assert.Equal("Finance", builder.GetProperty("navigation").GetProperty("access").GetProperty("Ledger")[0].GetString());
            Assert.Equal("teal", builder.GetProperty("theme").GetProperty("accent").GetString());
            Assert.True(builder.GetProperty("logo").GetBoolean());

            // Its page reads, through its own copy of the query.
            var read = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/page-data", new { page = "Engagements", item = "all", skip = 0, take = 25 }, Json));
            Assert.Equal(0, read.GetProperty("total").GetInt32());
            var runtime = await Ok<JsonElement>(await owner.GetAsync($"{env}/runtime"));
            Assert.Contains(runtime.GetProperty("pages").EnumerateArray(), p => p.GetProperty("name").GetString() == "Engagements");

            // A file uploaded to its storage, in the folder its rule types: it's an Agreement, in the new location.
            var folder = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/explorer/folders", new { drive = "Archive", name = "contracts" }, Json))).GetProperty("id").GetString()!;
            var uploaded = await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName=lease.pdf&storage=Archive&folder={Uri.EscapeDataString(folder)}",
                new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("lease"))));
            Assert.True(File.Exists(Path.Combine(share, "contracts", "lease.pdf")));
            var listed = (await Ok<JsonElement>(await owner.GetAsync($"{env}/files"))).EnumerateArray().Single(f => f.GetProperty("id").GetString() == uploaded.GetProperty("id").GetString());
            Assert.Equal("Agreement", listed.GetProperty("fileType").GetString());

            // Its workflow runs, listing it.
            var inventory = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{copy}/workflows/inventory"))).GetProperty("pipeline");
            var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{copy}/workflows/run", new { workflow = inventory }, Json));
            Assert.True(run.GetProperty("status").GetString() == "Completed", run.GetRawText());
            Assert.Contains("lease.pdf", run.GetProperty("trace").GetRawText());

            // Importing it again changes nothing: everything is the same.
            var again = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{copy}/import/plan", new { export }, Json));
            Assert.All(again.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("status").GetString() == "Same",
                $"{i.GetProperty("kind").GetString()} {i.GetProperty("name").GetString()} is {i.GetProperty("status").GetString()}"));
        }
        finally
        {
            try { Directory.Delete(share, recursive: true); } catch (IOException) { }
        }
    }
}
