using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S8 step 3: a node that takes items in sets runs in a workflow on the server.
/// List files sends an item per App file; Gather takes them all at once and sends one on; Zip makes
/// an archive of what was gathered, which Unzip puts back in a folder.
/// </summary>
public class GatherWorkflowTests
{
    [Fact]
    public async Task A_workflow_gathers_its_files_and_zips_them_into_one_archive()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Bundles", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var files = $"/api/projects/{id}/environments/development/files";
        foreach (var (name, text) in new[] { ("a.txt", "alpha"), ("b.txt", "beta"), ("c.txt", "gamma") })
            await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}", new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text))));
        async Task<JsonElement> RunAsync(object workflow, object? values = null)
        {
            var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow, values }, Json));
            return await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{run.GetProperty("id").GetString()}"));
        }
        static JsonElement Step(JsonElement run, string node) => run.GetProperty("trace").EnumerateArray().Single(s => s.GetProperty("node").GetString() == node);

        var bundled = await RunAsync(new
        {
            name = "bundle",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger", settings = new { } },
                new { id = "list", type = "ListFiles", settings = (object)new { storage = "App files" } },
                new { id = "gather", type = "Gather", settings = (object)new { } },
                new { id = "zip", type = "Zip", settings = (object)new { from = "Items", targetFolder = "/Bundles", name = "all-{{ count }}" } }
            },
            connections = new[]
            {
                new { from = "start", output = "Success", to = "list" },
                new { from = "list", output = "Files", to = "gather" },
                new { from = "gather", output = "Success", to = "zip" }
            }
        });
        Assert.Equal(("Completed", (string?)null), (bundled.GetProperty("status").GetString(), bundled.TryGetProperty("error", out var e) ? e.GetString() : null));
        // Three items reached Gather at once; one went on, and Zip ran once.
        var gather = Step(bundled, "gather");
        Assert.Equal(3, gather.GetProperty("inputTotal").GetInt32());
        Assert.All(gather.GetProperty("outcomes").EnumerateArray(), o => Assert.Equal("Skipped", o.GetProperty("outcome").GetString()));
        var zip = Assert.Single(Step(bundled, "zip").GetProperty("outcomes").EnumerateArray());
        Assert.StartsWith("3 files zipped into App files/Bundles/all-3.zip", zip.GetProperty("message").GetString());

        var archive = (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Single(f => f.GetProperty("fileName").GetString() == "all-3.zip");
        var bytes = await (await owner.GetAsync($"{files}/{archive.GetProperty("id").GetString()}/content")).Content.ReadAsByteArrayAsync();
        using (var read = new ZipArchive(new MemoryStream(bytes)))
            Assert.Equal(["a.txt", "b.txt", "c.txt"], read.Entries.Select(e => e.FullName).Order());

        // Unzipped beside itself: a folder named after it, with the three files, sent on each.
        var unzipped = await RunAsync(new
        {
            name = "unbundle",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger", settings = new { } },
                new { id = "unzip", type = "Unzip", settings = (object)new { } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "unzip" } }
        }, new { file = new { id = archive.GetProperty("id").GetString() } });
        var outcome = Assert.Single(Step(unzipped, "unzip").GetProperty("outcomes").EnumerateArray());
        Assert.Equal("3 files unzipped from all-3.zip into App files/Bundles/all-3.", outcome.GetProperty("message").GetString());
        Assert.Equal(4, Step(unzipped, "unzip").GetProperty("total").GetInt32());
    }
}
