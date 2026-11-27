using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Sharing;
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

    [Fact]
    public async Task A_projects_export_holds_its_design_and_names_what_it_needs()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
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
}
