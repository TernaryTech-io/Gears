using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S4 step 4: a connected storage comes with its Index pipeline (in the System
/// group; a managed one doesn't), its scan filters are checked when saved, and the Storages page
/// reads each storage's last scan and starts Scan now in the environment's Worker. The scan here
/// runs in a workflow on the server, on a temp Path storage; the Worker's run is the exit test's.
/// </summary>
public class StorageScanTests
{
    [Fact]
    public async Task A_storages_editor_says_how_it_is_scanned_and_makes_its_index_pipeline_when_asked()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Indexed", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var storages = $"/api/projects/{id}/storages";
        async Task<List<string?>> Pipelines() => [.. (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines")
            .EnumerateArray().Select(p => p.GetProperty("name").GetString())];

        // Connected, with none asked for: nothing scans it, and its view says so.
        var none = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{storages}?index=none", new { name = "Share", kind = "Path" }, Json));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("indexPipeline").ValueKind);
        Assert.Empty(await Pipelines());

        // Saved later with a daily one: it's made, and the view names it.
        var daily = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{storages}/Share?index=daily&at=23:30", new { kind = "Path" }, Json));
        Assert.Equal("index-share", daily.GetProperty("indexPipeline").GetString());
        var index = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines/index-share"))).GetProperty("pipeline");
        Assert.Equal(["daily", "scan-now", "scan", "read", "record"], index.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetString()));
        Assert.Equal("23:30", index.GetProperty("nodes")[0].GetProperty("settings").GetProperty("at").GetString());

        // Asked for again: the one there stays (the Builder changes it on the Pipelines page).
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{storages}/Share?index=hourly", new { kind = "Path", description = "The share" }, Json));
        Assert.Equal("daily", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines/index-share"))).GetProperty("pipeline")
            .GetProperty("nodes")[0].GetProperty("id").GetString());

        // A managed one isn't scanned, whatever's asked; a schedule that isn't one is refused.
        var managed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{storages}?index=hourly", new { name = "Archive", kind = "Path", managed = true }, Json));
        Assert.Equal(JsonValueKind.Null, managed.GetProperty("indexPipeline").ValueKind);
        Assert.Equal(["index-share"], await Pipelines());
        await Problem(await owner.PostAsJsonAsync($"{storages}?index=weekly", new { name = "Other", kind = "Path" }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync($"{storages}?index=daily&at=late", new { name = "Other", kind = "Path" }, Json), 400, "validation");

        // The list names the pipeline that scans each storage.
        var listed = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/storages"))).GetProperty("storages").EnumerateArray()
            .ToDictionary(s => s.GetProperty("storage").GetProperty("name").GetString()!, s => s.GetProperty("indexPipeline").ValueKind == JsonValueKind.Null ? null : s.GetProperty("indexPipeline").GetString());
        Assert.Equal(new Dictionary<string, string?> { ["Share"] = "index-share", ["Archive"] = null }, listed);
    }

    [Fact]
    public async Task A_connected_storage_comes_with_its_index_pipeline_and_its_scans_show()
    {
        var share = Path.Combine(Path.GetTempPath(), $"gears-scans-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(share, "Inbox"));
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Scanned", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var development = $"/api/projects/{id}/environments/development/storages";

            // Connected: its Index pipeline is added with it, in the System group, and checks clean.
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Archive", kind = "Path", managed = true }, Json));
            var pipelines = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines").EnumerateArray()
                .Select(p => p.GetProperty("name").GetString()).ToList();
            Assert.Equal(["index-share"], pipelines);
            var index = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines/index-share"));
            Assert.DoesNotContain(index.GetProperty("issues").EnumerateArray(), i => i.GetProperty("severity").GetString() == "Error");
            Assert.Equal(["hourly", "scan-now", "scan", "read", "record"], index.GetProperty("pipeline").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetString()));
            var system = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/automation-groups/pipelines"))).GetProperty("groups")[0];
            Assert.Equal(("System", "index-share"), (system.GetProperty("name").GetString(), Assert.Single(system.GetProperty("items").EnumerateArray()).GetString()));

            // Its scan filters are kept as saved, and refused when they can't be read.
            var filters = new { folders = new[] { "/Inbox" }, include = Array.Empty<string>(), exclude = new[] { "*.bak" }, skipHidden = true, skipTemporary = true };
            var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Share", new { kind = "Path", scan = filters }, Json));
            Assert.Equal("*.bak", saved.GetProperty("storage").GetProperty("scan").GetProperty("exclude")[0].GetString());
            await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Share", new { kind = "Path", scan = new { folders = 3 } }, Json), 400, "validation");

            // Until it has a location here, its scans can't be read.
            var scans = await Ok<JsonElement>(await owner.GetAsync($"{development}/scans"));
            var before = Assert.Single(scans.EnumerateArray());
            Assert.Equal(("Share", "index-share"), (before.GetProperty("storage").GetString(), before.GetProperty("pipeline").GetString()));
            Assert.Contains("no location", before.GetProperty("unavailable").GetString());
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/Share/location", new { settings = new { root = share } }, Json));
            Assert.Equal(JsonValueKind.Null, Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{development}/scans"))).EnumerateArray()).GetProperty("startedAt").ValueKind);

            // A scan (here, in a workflow on the server) shows its counts, with the filters kept: only /Inbox, not *.bak.
            File.WriteAllBytes(Path.Combine(share, "Inbox", "a.pdf"), [1]);
            File.WriteAllBytes(Path.Combine(share, "Inbox", "old.bak"), [2]);
            File.WriteAllBytes(Path.Combine(share, "elsewhere.txt"), [3]);
            var workflow = new
            {
                name = "scan",
                nodes = new object[]
                {
                    new { id = "start", type = "ManualTrigger" },
                    new { id = "scan", type = "ScanStorage", settings = (object)new { storage = "Share" } },
                    new { id = "record", type = "RecordFiles" }
                },
                connections = new[] { new { from = "start", output = "Success", to = "scan" }, new { from = "scan", output = "Files", to = "record" } }
            };
            Assert.Equal("Completed", (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow }, Json)))
                .GetProperty("status").GetString());
            var after = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{development}/scans"))).EnumerateArray());
            Assert.Equal((4, 1, 0, 0), (after.GetProperty("seen").GetInt32(), after.GetProperty("added").GetInt32(), after.GetProperty("changed").GetInt32(),
                after.GetProperty("removed").GetInt32()));
            Assert.NotEqual(JsonValueKind.Null, after.GetProperty("lastFinishedAt").ValueKind);

            // Scan now runs in the Worker, which isn't running here; a Viewer can't.
            var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
            await Problem(await viewer.PostAsync($"{development}/Share/scan", null), 403, "forbidden");
            Assert.False((await owner.PostAsync($"{development}/Share/scan", null)).IsSuccessStatusCode);
            await Problem(await owner.PostAsync($"{development}/Archive/scan", null), 409, "conflict");

            // Removing the storage leaves its Index pipeline.
            Assert.True((await owner.DeleteAsync($"/api/projects/{id}/storages/Share")).IsSuccessStatusCode);
            Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines").EnumerateArray());
        }
        finally
        {
            try { Directory.Delete(share, recursive: true); } catch (IOException) { }
        }
    }
}
