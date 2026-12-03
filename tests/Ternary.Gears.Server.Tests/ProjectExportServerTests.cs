using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Sharing;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Export-Plan step 1 on a real project: its export holds its design (the model as the
/// Model Builder has it, the other .gears files, the logo, its shared queries) and names what it
/// needs; importing it back into itself would change nothing. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class ProjectExportServerTests
{
    // A 128×128 grey PNG (the smallest logo there may be).
    private static readonly byte[] Png = GreyPng(128);

    private static byte[] GreyPng(int size)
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
        var size4 = BitConverter.GetBytes(size).Reverse().ToArray();
        Chunk(png, "IHDR", [.. size4, .. size4, 8, 0, 0, 0, 0]);
        using var pixels = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(pixels, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            for (var row = 0; row < size; row++)
                z.Write([0, .. Enumerable.Repeat((byte)128, size)]);
        Chunk(png, "IDAT", pixels.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static bool HasFeed => Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 };

    /// <summary>
    /// A project to export: a model (Ticket), a shared query and a page reading it, a storage, a
    /// workflow with a secret and email, and a logo. Gives its id and the query's.
    /// </summary>
    private static async Task<(string Id, string Query)> SourceAsync(HttpClient owner)
    {
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Tracker", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Ticket", properties = new[] { new { name = "Title", type = "String", maxLength = 100 } } } } });

        var query = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Open tickets", shared = true, mode = "Builder", definition = JsonSerializer.Serialize(new { source = "Ticket", columns = new[] { "Title" } }, Json)
        }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Tickets", new
        {
            page = new { name = "Tickets", data = new[] { new { id = "d-open", name = "open", query, filters = Array.Empty<object>() } } }
        }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Archive", kind = "Path", managed = true }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "notify",
                nodes = new object[]
                {
                    new { id = "start", type = "ManualTrigger", settings = new { } },
                    new { id = "call", type = "HttpRequest", settings = (object)new { url = "https://example.com/hook", auth = "bearer", secret = "Hook.Token" } },
                    new { id = "mail", type = "Email", settings = (object)new { to = "team@example.com", subject = "Done", body = "Done" } }
                },
                connections = new[] { new { from = "start", output = "Success", to = "call" }, new { from = "call", output = "Success", to = "mail" } }
            }
        }, Json));
        using (var logo = new ByteArrayContent(Png))
        {
            logo.Headers.ContentType = new("image/png");
            await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/app-builder/logo", logo));
        }

        return (id, query);
    }

    [Fact]
    public async Task A_projects_export_holds_its_design_and_names_what_it_needs()
    {
        Assert.SkipUnless(HasFeed, "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var (id, query) = await SourceAsync(owner);

        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var export = await app.Services.GetRequiredService<ProjectExport>().ExportAsync(project);

        // The design: the model as the Model Builder edits it, not the generated code.
        Assert.Equal(("Tracker", "SqlLite"), (export.Name, export.Provider));
        Assert.Contains(export.Model!.Models, m => m.Name == "Ticket");
        Assert.Null(export.Model.Interface);
        Assert.DoesNotContain(".gears/model.json", export.Files.Keys);
        Assert.Contains(".gears/pages/Tickets.json", export.Files.Keys);
        Assert.Contains(".gears/workflows/notify.json", export.Files.Keys);
        Assert.Contains(".gears/storage.json", export.Files.Keys);
        Assert.Equal(Png, Convert.FromBase64String(Assert.Single(export.Assets, a => a.Key.StartsWith(".gears/assets/logo.")).Value));
        // The page's data item names the query it carries.
        var carried = Assert.Single(export.SavedQueries);
        Assert.Equal(("Open tickets", query), (carried.Name, carried.Id));
        Assert.Equal(query, export.Files[".gears/pages/Tickets.json"]!["data"]![0]!["query"]!.GetValue<string>());
        // What it needs, by name only.
        Assert.Equal("Hook.Token", Assert.Single(export.Needs.Secrets).Name);
        Assert.True(export.Needs.Mail);
        Assert.Equal("Archive", Assert.Single(export.Needs.Storages).Name);

        // A piece: the page offers its query and the query's model; exporting what's ticked keeps only that.
        var exports = app.Services.GetRequiredService<ProjectExport>();
        var offered = await exports.DependenciesAsync(project, [new ItemRef("page", "tickets")]);
        Assert.Contains(offered, d => (d.Kind, d.Name, d.UsedBy) == ("query", "Open tickets", "Page Tickets"));
        Assert.Contains(offered, d => (d.Kind, d.Name) == ("model", "Ticket"));
        var piece = await exports.ExportPieceAsync(project, [new ItemRef("page", "Tickets"), new ItemRef("query", "Open tickets")]);
        Assert.Equal((ExportKind.Piece, "Tracker: Tickets"), (piece.Kind, piece.Name));
        Assert.Equal([".gears/pages/Tickets.json"], piece.Files.Keys);
        Assert.Null(piece.Model);
        await Assert.ThrowsAsync<GearsException>(() => exports.ExportPieceAsync(project, [new ItemRef("page", "Nope")]));

        // Read back, it plans as the same everywhere into itself, and as new into a new project.
        var imports = app.Services.GetRequiredService<ProjectImport>();
        var read = ProjectImport.Read(export.ToJson());
        var plan = await imports.PlanAsync(read, project);
        Assert.NotEmpty(plan.Items);
        Assert.All(plan.Items, i => Assert.True(i.Status == ImportItemStatus.Same, $"{i.Kind} {i.Name} is {i.Status}"));
        var fresh = await imports.PlanAsync(read, null, "PgSql");
        Assert.All(fresh.Items, i => Assert.Equal(ImportItemStatus.New, i.Status));
        Assert.Contains(fresh.Warnings, w => w.Contains("designed on SqlLite, and goes on PgSql"));
    }

    [Fact]
    public async Task An_import_lands_as_one_commit_by_the_answers_and_makes_a_new_project()
    {
        Assert.SkipUnless(HasFeed, "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var (source, _) = await SourceAsync(owner);
        var download = await owner.GetAsync($"/api/projects/{source}/export");
        Assert.Equal("application/json", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Tracker.gears.json", download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var export = JsonDocument.Parse(await download.Content.ReadAsStringAsync()).RootElement;

        // A project with its own Tickets page and theme, and a model of its own.
        var target = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, target, new { models = new[] { new { name = "Agent", properties = new[] { new { name = "Name", type = "String", maxLength = 100 } } } } });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{target}/pages/Tickets", new { page = new { name = "Tickets", props = new { title = "Ours" } } }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{target}/pages/Agents", new { page = new { name = "Agents" } }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{target}/workflows", new
        {
            workflow = new { name = "notify", nodes = new[] { new { id = "begin", type = "ManualTrigger", settings = new { } } }, connections = Array.Empty<object>() }
        }, Json));

        // The plan: the Tickets page and the notify workflow clash; the model, query, storage and logo are new.
        var plan = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{target}/import/plan", new { export }, Json));
        string StatusOf(string kind, string name) => plan.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("kind").GetString() == kind && i.GetProperty("name").GetString() == name).GetProperty("status").GetString()!;
        Assert.Equal("Clash", StatusOf("page", "Tickets"));
        Assert.Equal("New", StatusOf("model", "Ticket"));
        Assert.Equal("New", StatusOf("query", "Open tickets"));
        Assert.Equal("Clash", StatusOf("workflow", "notify"));
        Assert.Equal("New", StatusOf("storage", "Archive"));

        // Keep both needs a new name, one neither the project nor the import has.
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{target}/import", new { export, answers = new[] { new { kind = "page", name = "Tickets", choice = "KeepBoth" } } }, Json),
            400, "validation");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{target}/import",
            new { export, answers = new[] { new { kind = "page", name = "Tickets", choice = "KeepBoth", newName = "agents" } } }, Json), 409, "conflict");

        // Imported, the page replaced and both workflows kept (the import's renamed): one commit, saved (not built).
        var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
        var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        var desk = db.Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == target);
        var before = await workspace.HeadAsync(desk);
        var imported = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{target}/import",
            new { export, answers = new object[] { new { kind = "page", name = "Tickets", choice = "Replace" }, new { kind = "workflow", name = "notify", choice = "KeepBoth", newName = "notify-imported" } } }, Json));
        await RunSucceedsAsync(owner, target, imported);
        var head = await workspace.HeadAsync(desk);
        Assert.Equal([before], (await workspace.LogAsync(desk, 2)).Skip(1).Select(c => c.Commit));
        Assert.Contains("Import Tracker", (await workspace.LogAsync(desk, 1))[0].Subject);

        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{target}/model"));
        Assert.Equal(["Agent", "Ticket"], model.GetProperty("document").GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()).Order());
        // The page is the import's, reading the query by its id here.
        var here = db.Find<SavedQuery>(q => q.ToList()).Single(q => q.ProjectId == desk.Id && q.Name == "Open tickets");
        var page = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString((await workspace.ReadBytesAtAsync(desk, head, ".gears/pages/Tickets.json"))!)).RootElement;
        Assert.Equal(here.Id.ToString(), page.GetProperty("data")[0].GetProperty("query").GetString());
        Assert.False(page.TryGetProperty("props", out _));
        Assert.NotNull(await workspace.ReadBytesAtAsync(desk, head, ".gears/pages/Agents.json"));
        var ours = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString((await workspace.ReadBytesAtAsync(desk, head, ".gears/workflows/notify.json"))!)).RootElement;
        Assert.Equal("begin", ours.GetProperty("nodes")[0].GetProperty("id").GetString());
        var kept = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString((await workspace.ReadBytesAtAsync(desk, head, ".gears/workflows/notify-imported.json"))!)).RootElement;
        Assert.Equal("notify-imported", kept.GetProperty("name").GetString());
        Assert.Equal(3, kept.GetProperty("nodes").GetArrayLength());
        Assert.NotNull(await workspace.ReadBytesAtAsync(desk, head, ".gears/assets/logo.png"));
        var storages = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString((await workspace.ReadBytesAtAsync(desk, head, ".gears/storage.json"))!)).RootElement;
        Assert.Equal("Archive", storages.GetProperty("storages")[0].GetProperty("name").GetString());

        // Again, nothing is new: the import's items are the same here now, but notify, which kept the project's own.
        var again = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{target}/import/plan", new { export }, Json));
        Assert.All(again.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("status").GetString() == (i.GetProperty("name").GetString() == "notify" ? "Clash" : "Same"),
            $"{i.GetProperty("kind").GetString()} {i.GetProperty("name").GetString()} is {i.GetProperty("status").GetString()}"));

        // A new project from it, by an administrator, saved for Development.
        var fresh = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/imports/plan", new { export, provider = "SqlLite" }, Json));
        Assert.All(fresh.GetProperty("items").EnumerateArray(), i => Assert.Equal("New", i.GetProperty("status").GetString()));
        var created = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/imports", new { export, name = "Tracker copy", provider = "SqlLite" }, Json));
        var copy = created.GetProperty("project").GetString()!;
        await RunSucceedsAsync(owner, copy, created);
        var copied = db.Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == copy);
        Assert.Equal("Tracker copy", copied.Name);
        Assert.NotNull(await workspace.ReadBytesAtAsync(copied, await workspace.HeadAsync(copied), ".gears/pages/Tickets.json"));
        Assert.Contains((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{copy}/model"))).GetProperty("document").GetProperty("models").EnumerateArray(),
            m => m.GetProperty("name").GetString() == "Ticket");
    }

    /// <summary>A node package's file, as the CLI packs one.</summary>
    private static byte[] NodePackage(string id, string version)
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), System.Text.Encoding.UTF8);
                writer.Write(text);
            }
            Add($"{id}.nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata><id>{id}</id><version>{version}</version><dependencies><group targetFramework="net10.0"><dependency id="Ternary.Gears.Core" version="1.0.0-dev.1" /></group></dependencies></metadata>
                </package>
                """);
            Add($"lib/net10.0/{id}.dll", "assembly");
        }
        return stream.ToArray();
    }

    [Fact]
    public async Task A_node_package_comes_from_a_feed_and_an_import_fetches_it_by_id()
    {
        Assert.SkipUnless(HasFeed, "Run build/pack-local.ps1 first.");
        var folder = Directory.CreateTempSubdirectory("gears-node-feed-").FullName;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "Acme.Nodes.1.2.0.nupkg"), NodePackage("Acme.Nodes", "1.2.0"));
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            // The feeds: the folder, by an administrator; anyone signed in reads them, never a password.
            await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/package-feeds", new { feeds = new[] { new { name = "Local", source = folder, userName = "ci", password = "token-1" } } }, Json));
            var feeds = await Ok<JsonElement>(await owner.GetAsync("/api/package-feeds"));
            Assert.Equal("Local", feeds[0].GetProperty("name").GetString());
            Assert.True(feeds[0].GetProperty("hasPassword").GetBoolean());
            Assert.DoesNotContain("token-1", feeds.GetRawText());

            // Added to a project by id: the newest, with its record of where it came from.
            var (source, _) = await SourceAsync(owner);
            var added = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{source}/node-packages", new { id = "acme.nodes" }, Json));
            Assert.Equal(("Acme.Nodes", "1.2.0", "Local"), (added.GetProperty("id").GetString(), added.GetProperty("version").GetString(), added.GetProperty("feed").GetString()));
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{source}/node-packages", new { id = "Acme.Missing" }, Json), 404, "not_found");

            // Its export names it, and its feed; a new project from it fetches it into its one commit.
            var export = JsonDocument.Parse(await (await owner.GetAsync($"/api/projects/{source}/export")).Content.ReadAsStringAsync()).RootElement;
            var needed = export.GetProperty("needs").GetProperty("nodePackages")[0];
            Assert.Equal(("Acme.Nodes", "1.2.0", "Local"), (needed.GetProperty("id").GetString(), needed.GetProperty("version").GetString(), needed.GetProperty("feed").GetString()));
            Assert.False(export.GetProperty("files").TryGetProperty(".gears/nodes/packages.json", out _));
            var created = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/imports", new { export, name = "With nodes", provider = "SqlLite" }, Json));
            var copy = created.GetProperty("project").GetString()!;
            await RunSucceedsAsync(owner, copy, created);
            var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
            var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == copy);
            var head = await workspace.HeadAsync(project);
            Assert.NotNull(await workspace.ReadBytesAtAsync(project, head, ".gears/nodes/Acme.Nodes.nupkg"));
            Assert.Contains("\"Local\"", System.Text.Encoding.UTF8.GetString((await workspace.ReadBytesAtAsync(project, head, ".gears/nodes/packages.json"))!));

            // One no feed has stops an import before anything's written.
            var missing = JsonNode.Parse(export.GetRawText())!;
            missing["needs"]!["nodePackages"]![0]!["id"] = "Acme.Missing";
            var before = await workspace.HeadAsync(project);
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{copy}/import", new { export = missing }, Json), 404, "not_found");
            Assert.Equal(before, await workspace.HeadAsync(project));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
