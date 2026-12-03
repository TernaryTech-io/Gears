using System.Net.Http.Json;
using System.Text.Json;
using Amazon.S3.Model;
using Ternary.Gears.Integrations.S3;
using Ternary.Gears.Licensing;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of File-Storage-Plan S4 (scans), end to end on SQLite, with a connected Path storage
/// (a temp folder) and a connected S3 storage (RustFS in a container, or <c>TERNARY_S3</c>):
/// <list type="bullet">
/// <item>files are added, changed and removed outside Gears;</item>
/// <item>each storage's Index pipeline, added with it, runs in the environment's Worker (Scan now)
/// and finds them: new records with their <c>source.*</c>, then the changes and the Missing;</item>
/// <item>a file that comes back is no longer Missing;</item>
/// <item>a workflow on each of File arrived, File changed and File missing starts once per event,
/// through the catalog's outbox.</item>
/// </list>
/// Real builds, a running Worker and an S3 service; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ScanExitTests
{
    [Fact]
    public async Task Index_pipelines_find_what_changes_outside_gears_in_folders_and_buckets_and_start_workflows()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Integrations.S3.*.nupkg").Any(),
            "No Ternary.Gears.Integrations.S3 in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var s3 = await StorageExitTests.S3ServiceAsync();
        using var client = S3Clients.Create(s3);
        var bucket = "gears-scan-" + Guid.NewGuid().ToString("N")[..12];
        await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket });
        var share = Path.Combine(Path.GetTempPath(), $"gears-scan-exit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(share, "Reports"));
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Scanned Drives", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });

            // Two connected storages, each with its Index pipeline: a folder, and a bucket.
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Drive.S3/credential", new
            {
                shape = "s3", fields = new { accessKeyId = s3.AccessKeyId, secretAccessKey = s3.SecretAccessKey, serviceUrl = s3.ServiceUrl, forcePathStyle = true }
            }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path", readOnly = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Bucket", kind = "S3", credential = "Drive.S3" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Bucket/location", new { settings = new { bucket } }, Json));
            Assert.Equal(["index-bucket", "index-share"], (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines")
                .EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order());

            // A workflow on each trigger.
            async Task Save(string name, string type, object settings) => await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows",
                new { workflow = new { name, nodes = new object[] { new { id = "on", type, settings } }, connections = Array.Empty<object>() } }, Json));
            async Task<int> Runs(string workflow) => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow={workflow}")))
                .EnumerateArray().Count(r => r.GetProperty("status").GetString() != "Running");
            await Save("share-arrived", "FileArrivedTrigger", new { storage = "Share" });
            await Save("bucket-arrived", "FileArrivedTrigger", new { storage = "Bucket", folder = "/reports" });
            await Save("changed", "FileChangedTrigger", new { });
            await Save("missing", "FileMissingTrigger", new { });

            // Files made outside Gears.
            var report = Path.Combine(share, "Reports", "q1.pdf");
            File.WriteAllBytes(report, Pdf("Quarterly report", "Finance"));
            var notes = Path.Combine(share, "notes.txt");
            File.WriteAllText(notes, "first notes");
            await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "reports/annual.pdf", InputStream = new MemoryStream(Pdf("Annual report", "Board")) });
            await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "readme.txt", ContentBody = "read me" });

            // The Worker, built with both Index pipelines; Scan now runs each to the end.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
            await WaitForAsync(async () =>
            {
                var worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
                return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
            });
            async Task ScanAsync(string storage)
            {
                var started = await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/{storage}/scan", null));
                var runId = started.GetProperty("runId").GetString();
                await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}"))).GetProperty("status").GetString() == "Completed");
            }
            async Task<Dictionary<string, JsonElement>> FilesAsync() => (await Ok<JsonElement>(await owner.GetAsync($"{env}/files"))).EnumerateArray()
                .Where(f => f.GetProperty("storage").ValueKind == JsonValueKind.String)
                .ToDictionary(f => $"{f.GetProperty("storage").GetString()}:{f.GetProperty("path").GetString()}");
            static bool Missing(JsonElement file) => file.GetProperty("status").GetString()!.Contains("Missing");
            await ScanAsync("Share");
            await ScanAsync("Bucket");

            var files = await FilesAsync();
            Assert.Equal(["Bucket:/readme.txt", "Bucket:/reports/annual.pdf", "Share:/Reports/q1.pdf", "Share:/notes.txt"], files.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("Quarterly report", files["Share:/Reports/q1.pdf"].GetProperty("source").GetProperty("pdf.title").GetString());
            Assert.Equal("Board", files["Bucket:/reports/annual.pdf"].GetProperty("source").GetProperty("pdf.author").GetString());
            var scans = (await Ok<JsonElement>(await owner.GetAsync($"{env}/storages/scans"))).EnumerateArray().ToDictionary(s => s.GetProperty("storage").GetString()!);
            Assert.Equal(2, scans["Share"].GetProperty("added").GetInt32());
            Assert.Equal(2, scans["Bucket"].GetProperty("added").GetInt32());
            await WaitForAsync(async () => await Runs("share-arrived") == 2 && await Runs("bucket-arrived") == 1);

            // Changed and removed outside Gears: found the next time.
            File.WriteAllText(notes, "second, longer notes");
            File.SetLastWriteTimeUtc(notes, DateTime.UtcNow.AddMinutes(5));
            await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "readme.txt", ContentBody = "read me again, changed" });
            File.Delete(report);
            await client.DeleteObjectAsync(bucket, "reports/annual.pdf");
            await ScanAsync("Share");
            await ScanAsync("Bucket");

            files = await FilesAsync();
            Assert.Equal(20, files["Share:/notes.txt"].GetProperty("size").GetInt64());
            Assert.Equal(22, files["Bucket:/readme.txt"].GetProperty("size").GetInt64());
            Assert.True(Missing(files["Share:/Reports/q1.pdf"]));
            Assert.True(Missing(files["Bucket:/reports/annual.pdf"]));
            Assert.False(Missing(files["Share:/notes.txt"]));
            await WaitForAsync(async () => await Runs("changed") == 2 && await Runs("missing") == 2);

            // One that comes back is no longer Missing, and arrives again.
            File.WriteAllBytes(report, Pdf("Quarterly report", "Finance"));
            await ScanAsync("Share");
            files = await FilesAsync();
            Assert.False(Missing(files["Share:/Reports/q1.pdf"]));
            await WaitForAsync(async () => await Runs("share-arrived") == 3);

            // Each event started its workflows once.
            await Task.Delay(2 * (int)Automation.FileEventOutbox.Every.TotalMilliseconds);
            Assert.Equal((3, 1, 2, 2), (await Runs("share-arrived"), await Runs("bucket-arrived"), await Runs("changed"), await Runs("missing")));
            await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/stop", null));
        }
        finally
        {
            await StorageExitTests.RemoveBucketAsync(client, bucket);
            try { Directory.Delete(share, recursive: true); } catch (IOException) { }
        }
    }

    private static byte[] Pdf(string title, string author)
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = title;
        builder.DocumentInformation.Author = author;
        builder.AddPage(PageSize.A4);
        return builder.Build();
    }
}
