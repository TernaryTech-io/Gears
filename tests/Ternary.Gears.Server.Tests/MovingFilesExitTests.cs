using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Amazon.S3.Model;
using Ternary.Gears.Integrations.S3;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S8 step 7, the exit test, on SQLite with a real S3-compatible server
/// (RustFS in a container, or <c>TERNARY_S3</c>), a folder, a running app and a Worker:
/// <list type="bullet">
/// <item>a Contract is copied to the bucket (a new file with its fields, not its links), and moved
/// App files → folder → bucket → App files, keeping its id, links and fields, its content the same
/// at each place and gone from the last;</item>
/// <item>a move whose original is held open on disk stands, and the server deletes the original
/// once it's let go;</item>
/// <item>Copy to… is refused for a group that may only see Contracts, by both routes;</item>
/// <item>each template is built, saved and run: tiering moves Contracts to the bucket, backup
/// copies the bucket's files to the folder (twice, replacing), orphan clean-up holds an orphan
/// for approval and purges it, intake types and links a file that arrives in the folder's Inbox;</item>
/// <item>an Explorer action that starts a pipeline tags the files chosen, in the Worker.</item>
/// </list>
/// Real builds, an app and a Worker, and an S3 service; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class MovingFilesExitTests
{
    [Fact]
    public async Task Files_move_between_drives_and_the_templates_run()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Integrations.S3.*.nupkg").Any(),
            "No Ternary.Gears.Integrations.S3 in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var s3 = await StorageExitTests.S3ServiceAsync();
        using var client = S3Clients.Create(s3);
        var bucket = "gears-moves-" + Guid.NewGuid().ToString("N")[..12];
        var share = Path.Combine(Path.GetTempPath(), $"gears-moves-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Moves", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            var files = $"{env}/files";
            var explorer = $"{env}/explorer";

            // ---- The project: a Note model, Contracts (a file type in Legal), a folder and a bucket ----
            await SaveFileCategoriesAsync(owner, id, "Legal");
            await SaveModelAsync(owner, id, new
            {
                models = new object[]
                {
                    new { name = "Note", properties = new object[] { new { name = "Text", type = "String", maxLength = 100 } } },
                    new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } }
                }
            });
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Cold.S3/credential", new
            {
                shape = "s3", fields = new { accessKeyId = s3.AccessKeyId, secretAccessKey = s3.SecretAccessKey, serviceUrl = s3.ServiceUrl, forcePathStyle = true }
            }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Cold", kind = "S3", managed = true, credential = "Cold.S3" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Cold/location", new { settings = new { bucket } }, Json));
            Assert.True((await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Cold/create", null))).GetProperty("created").GetBoolean());
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));

            // Finance may only see Contracts.
            var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
            var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
                .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
            var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}", null));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/Legal", new
            {
                grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = false, move = false, delete = false, manageHolds = false } } }
            }, Json));

            // ---- The automations: the four templates, and an Explorer action that starts a pipeline ----
            async Task<JsonElement> TemplateAsync(string template, string name, object values)
                => (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/automation-templates/{template}", new { name, values }, Json))).GetProperty("pipeline");
            async Task SavePipelineAsync(JsonElement pipeline) => await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new { pipeline }, Json));
            await SavePipelineAsync(await TemplateAsync("tiering", "to-cold", new { from = "App files", to = "Cold", fileType = "Contract", days = "0" }));
            await SavePipelineAsync(await TemplateAsync("backup", "cold-backup", new { from = "Cold", to = "Share" }));
            await SavePipelineAsync(await TemplateAsync("orphans", "orphans", new { days = "0", purge = "true" }));
            var intake = await TemplateAsync("intake", "intake", new { storage = "Share", folder = "/Inbox", fileType = "Contract", pattern = "NOTE-{Text}_*.pdf", model = "Note" });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow = intake }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
            {
                pipeline = new
                {
                    name = "tag-them",
                    nodes = new object[]
                    {
                        new { id = "picked", type = "ExplorerActionTrigger", settings = (object)new { label = "Tag them", role = "Editor", takes = "Files" } },
                        new { id = "tag", type = "SetTags", settings = (object)new { tags = new[] { "batch" } } }
                    },
                    connections = new[] { new { from = "picked", output = "Success", to = "tag" } }
                }
            }, Json));

            // The app (for its routes and records) and the Worker (for the pipelines), at this commit.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
            await WaitForAsync(async () =>
            {
                var worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
                return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
            });
            var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
            var segment = Segment(document.GetProperty("interface").GetString()!);
            var appApi = $"/apps/{id}/development/api/{segment}";
            var note = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{appApi}/note", new { text = "1042" }, Json))).GetProperty("id").ToString();

            async Task<string> UploadAsync(string name, string text, string? query = null)
                => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}{query}", new ByteArrayContent(Encoding.UTF8.GetBytes(text))))).GetProperty("id").GetString()!;
            async Task<string> ContentAsync(string file) => Encoding.UTF8.GetString(await (await owner.GetAsync($"{files}/{file}/content")).Content.ReadAsByteArrayAsync());
            async Task<JsonElement?> FileAsync(string file) => (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray()
                .Select(f => (JsonElement?)f).FirstOrDefault(f => f!.Value.GetProperty("id").GetString() == file);
            async Task<string?> CounterpartyAsync(string file)
            {
                var typed = await Ok<JsonElement>(await owner.GetAsync($"{files}/{file}/type"));
                return typed.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object && values.TryGetProperty("Counterparty", out var c) ? c.GetString() : null;
            }
            async Task<int> LinksAsync(string file) => (await Ok<JsonElement>(await owner.GetAsync($"{files}/linked?model=Note&record={note}"))).EnumerateArray()
                .Count(l => l.GetProperty("file").GetProperty("id").GetString() == file);
            async Task<bool> InBucketAsync(string key)
            {
                var listed = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = key });
                return (listed.S3Objects ?? []).Any(o => o.Key == key);
            }

            // ---- Copies and moves across App files, the folder and the bucket ----
            var lease = await UploadAsync("lease.pdf", "the lease", $"&fileType=Contract&values={Uri.EscapeDataString("""{"Counterparty":"Acme"}""")}");
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{lease}/links", new { model = "Note", record = note, property = (string?)null }, Json));
            var copies = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Cold", name = "Copies" }, Json))).GetProperty("id").GetString()!;
            var copy = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/copy", new { item = lease, drive = "Cold", folder = copies }, Json))).GetProperty("id").GetString()!;
            Assert.NotEqual(lease, copy);
            Assert.True(await InBucketAsync("Copies/lease.pdf"));
            Assert.Equal(("the lease", "Acme", 0), (await ContentAsync(copy), await CounterpartyAsync(copy), await LinksAsync(copy)));

            foreach (var (drive, check) in new (string, Func<Task>)[]
                     {
                         ("Share", async () => Assert.Equal("the lease", await File.ReadAllTextAsync(Path.Combine(share, "lease.pdf")))),
                         ("Cold", async () => { Assert.True(await InBucketAsync("lease.pdf")); Assert.False(File.Exists(Path.Combine(share, "lease.pdf"))); }),
                         ("", async () => Assert.False(await InBucketAsync("lease.pdf")))
                     })
            {
                var moved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/transfer", new { item = lease, drive, folder = (string?)null }, Json));
                Assert.Equal(lease, moved.GetProperty("id").GetString());
                await check();
                Assert.Equal(("the lease", "Acme", 1), (await ContentAsync(lease), await CounterpartyAsync(lease), await LinksAsync(lease)));
            }

            // ---- A move whose original is held open: it stands, and the original goes once it's let go ----
            var held = await UploadAsync("held.txt", "held open", "&storage=Share");
            var heldPath = Path.Combine(share, "held.txt");
            using (new FileStream(heldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/transfer", new { item = held, drive = "", folder = (string?)null }, Json));
                Assert.True(File.Exists(heldPath));
            }
            Assert.Equal("held open", await ContentAsync(held));
            Assert.Equal(JsonValueKind.Null, (await FileAsync(held))!.Value.GetProperty("storage").ValueKind);
            // The server tries again within a couple of minutes.
            await WaitForAsync(() => Task.FromResult(!File.Exists(heldPath)));

            // ---- Copy to… is refused for Finance, who may only see Contracts, by both routes ----
            await Problem(await finance.PostAsJsonAsync($"{explorer}/copy", new { item = lease, drive = "Share", folder = (string?)null }, Json), 403, "forbidden");
            Assert.Equal(HttpStatusCode.Forbidden, (await finance.PostAsJsonAsync($"{appApi}/storage/copy", new { item = lease, drive = "Share" }, Json)).StatusCode);

            // ---- The templates, run ----
            async Task<JsonElement> RunAsync(string pipeline, Func<JsonElement, bool> done)
            {
                var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/runs", new { pipeline, node = "now" }, Json))).GetProperty("runId").GetString()!;
                JsonElement status = default;
                for (var i = 0; i < 180; i++)
                {
                    status = await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}"));
                    if (status.GetProperty("status").GetString() == "Completed" && done(status))
                        return status;
                    await Task.Delay(1000);
                }
                // What the run did, and what each node said, to see why.
                var said = new List<string>();
                foreach (var node in status.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("nodeId").GetString()).Distinct())
                    said.Add($"{node}: {await owner.GetStringAsync($"{env}/runs/{runId}/items?node={node}&take=5")}");
                Assert.Fail($"{pipeline} didn't finish as expected: {status}\n{string.Join("\n", said)}");
                return status;
            }
            static int Count(JsonElement status, string node, string state) => status.GetProperty("nodes").EnumerateArray()
                .Where(c => c.GetProperty("nodeId").GetString() == node && c.GetProperty("status").GetString() == state).Sum(c => c.GetProperty("count").GetInt32());

            // Tiering: the App files' Contracts go to the bucket, in their folders.
            await RunAsync("to-cold", s => Count(s, "move", "Done") == 1);
            Assert.Equal("Cold", (await FileAsync(lease))!.Value.GetProperty("storage").GetString());
            Assert.True(await InBucketAsync("lease.pdf"));

            // Backup: the bucket's files copied to the folder; again, replacing them.
            for (var pass = 0; pass < 2; pass++)
            {
                var backup = await RunAsync("cold-backup", s => Count(s, "verify", "Done") == 2);
                Assert.Equal(0, Count(backup, "copy", "Failed"));
            }
            Assert.Equal("the lease", await File.ReadAllTextAsync(Path.Combine(share, "lease.pdf")));
            Assert.Equal("the lease", await File.ReadAllTextAsync(Path.Combine(share, "Copies", "lease.pdf")));

            // Orphan clean-up: a file whose last link went is held, approved, and purged.
            var memo = await UploadAsync("memo.txt", "an old memo");
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{memo}/links", new { model = "Note", record = note, property = (string?)null }, Json));
            Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{files}/{memo}/links?model=Note&record={note}")).StatusCode);
            Assert.Contains("Orphaned", (await FileAsync(memo))!.Value.GetProperty("status").GetString());
            var orphanRun = await RunAsync("orphans", s => Count(s, "review", "Review") == 1);
            var runId = orphanRun.GetProperty("runId").GetString();
            var approved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/runs/{runId}/held", new { decision = "approve", node = "review", reason = "Old memo." }, Json));
            Assert.Equal(1, approved.GetProperty("decided").GetInt32());
            await WaitForAsync(async () => await FileAsync(memo) is null);

            // Intake: a file arriving in the folder's Inbox is a Contract, linked to the Note its name names.
            var inbox = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Share", name = "Inbox" }, Json))).GetProperty("id").GetString()!;
            var scan = await UploadAsync("NOTE-1042_scan.pdf", "a scan", $"&storage=Share&folder={inbox}");
            await WaitForAsync(async () => await LinksAsync(scan) == 1);
            Assert.Equal("Contract", (await Ok<JsonElement>(await owner.GetAsync($"{files}/{scan}/type"))).GetProperty("type").GetString());

            // ---- An Explorer action that starts a pipeline: an item per file, tagged in the Worker ----
            var started = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/actions/run", new { kind = "pipeline", name = "tag-them", items = new[] { lease, scan } }, Json));
            var tagRun = started.GetProperty("runs")[0].GetProperty("runId").GetString();
            await WaitForAsync(async () =>
            {
                var status = await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{tagRun}"));
                return status.GetProperty("status").GetString() == "Completed" && Count(status, "tag", "Done") == 2;
            });
            foreach (var file in new[] { lease, scan })
                Assert.Contains("batch", (await FileAsync(file))!.Value.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));

            await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/stop", null));
            await Ok<JsonElement>(await owner.PostAsync($"{env}/app/stop", null));
        }
        finally
        {
            await StorageExitTests.RemoveBucketAsync(client, bucket);
            try { Directory.Delete(share, true); } catch (IOException) { }
        }
    }

    private static string Segment(string recordInterface)
    {
        var name = recordInterface.StartsWith('I') ? recordInterface[1..] : recordInterface;
        return string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
    }
}
