using System.Net.Http.Json;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using DotNet.Testcontainers.Builders;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Connectors.S3;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of File-Storage-Plan S2 (the connector SDK and S3), end to end on SQLite with a
/// real S3-compatible server (RustFS in a container, or <c>TERNARY_S3</c>):
/// <list type="bullet">
/// <item>an S3 credential is saved through the API and tested on the server, and its buckets
/// are offered to a picker;</item>
/// <item>a developer adds a connector of their own (<c>gears connectors new</c>)
/// and a pipeline using the shipped S3 node, and pushes them;</item>
/// <item>the Worker's catalog describes both connectors, and the pipeline runs in the Worker,
/// which reads the credential from the environment's vault and makes a bucket;</item>
/// <item>the project's own connector's credential is tested through the Worker.</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core and the S3
/// connector (build/pack-local.ps1, or GEARS_PACKAGE_FEED), and Docker or TERNARY_S3. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ConnectorsExitTests
{
    [Fact]
    public async Task A_pipeline_in_the_worker_uses_an_S3_credential_from_the_vault_and_a_projects_connector_is_tested_through_it()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Connectors.S3.*.nupkg").Any(),
            "No Ternary.Gears.Connectors.S3 in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var s3 = await S3ServiceAsync();
        using var client = S3Clients.Create(s3);
        var existing = "gears-exit-" + Guid.NewGuid().ToString("N")[..12];
        var made = "gears-made-" + Guid.NewGuid().ToString("N")[..12];
        await client.PutBucketAsync(new PutBucketRequest { BucketName = existing });
        var root = Path.Combine(Path.GetTempPath(), "ternary-gears-connectors", Guid.NewGuid().ToString("N"), "mill");
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Bucket Mill", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var environment = $"/api/projects/{id}/environments/development";

            // The S3 credential, saved as its shape, tested on the server, and its buckets offered.
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Archive/credential", new
            {
                description = "The archive's access key",
                shape = "s3",
                fields = new { accessKeyId = s3.AccessKeyId, secretAccessKey = s3.SecretAccessKey, serviceUrl = s3.ServiceUrl, forcePathStyle = true }
            }, Json));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{environment}/vault/Archive/credential/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            var buckets = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/connectors/options/s3.buckets",
                new { settings = new { credential = "Archive" }, filter = existing }, Json));
            Assert.Contains(buckets.GetProperty("items").EnumerateArray(), i => i.GetProperty("value").GetString() == existing);

            // The developer adds a connector of their own and a pipeline using the shipped S3 node, and pushes them.
            var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
            var output = new StringWriter();
            var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
            var config = new CliConfig { DefaultServer = "http://localhost", Servers = { ["http://localhost"] = new ServerCredential(token, "dev@ternary.local") } };
            var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
            var cancel = TestContext.Current.CancellationToken;
            Assert.Equal(0, await cli.CloneAsync("bucket-mill", root, null, cancel));
            Assert.True(await cli.ConnectorsNewAsync(root, "BucketMill.Service", new ConnectorOptions(), cancel) == 0, output.ToString());
            Assert.True(File.Exists(Path.Combine(root, "nodes", "BucketMill.Service", "Authentication", "ServiceCredentials.cs")));
            // Its tests are beside it, and not a node project of their own.
            Assert.True(File.Exists(Path.Combine(root, "nodes", "BucketMill.Service", "BucketMill.Service.Tests", "BucketMill.Service.Tests.csproj")));
            var pipelines = Path.Combine(root, ".gears", "pipelines");
            Directory.CreateDirectory(pipelines);
            File.WriteAllText(Path.Combine(pipelines, "buckets.json"), $$"""
                {
                  "name": "buckets",
                  "nodes": [
                    { "id": "make", "type": "S3CreateBucket", "settings": { "credential": "Archive", "bucket": "{{made}}" } }
                  ],
                  "connections": []
                }
                """);
            Assert.True((await Processes.RunAsync("git", ["add", "-A"], root, token: cancel)).Succeeded);
            Assert.True((await Processes.RunAsync("git", ["-c", "user.name=Dev", "-c", "user.email=dev@example.com", "commit", "-q", "-m", "A service and a bucket"], root, token: cancel)).Succeeded);
            output.GetStringBuilder().Clear();
            Assert.True(await cli.PushAsync(root, confirm: false, [], null, compile: false, cancel) == 0, output.ToString());

            // The Worker's build describes both connectors; the environment knows them.
            output.GetStringBuilder().Clear();
            Assert.True(await cli.NodesListAsync(root, "development", refresh: true, cancel) == 0, output.ToString());
            var catalog = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/nodes"));
            var types = catalog.GetProperty("nodeTypes").EnumerateArray().ToList();
            Assert.Contains(types, t => t.GetProperty("key").GetString() == "S3CreateBucket" && t.GetProperty("connector").GetString() == "s3");
            Assert.Contains(types, t => t.GetProperty("key").GetString() == "bucketmill-service.get" && t.GetProperty("connector").GetString() == "bucketmill-service");
            var known = await Ok<JsonElement>(await owner.GetAsync($"{environment}/connectors"));
            var connectors = known.GetProperty("connectors").EnumerateArray().ToList();
            Assert.Contains(connectors, i => i.GetProperty("key").GetString() == "s3" && i.GetProperty("shipped").GetBoolean());
            var own = Assert.Single(connectors, i => i.GetProperty("key").GetString() == "bucketmill-service");
            Assert.False(own.GetProperty("shipped").GetBoolean());
            Assert.Equal("bucketmill-service", own.GetProperty("credentials")[0].GetProperty("key").GetString());

            // The pipeline runs in the Worker, which reads the credential from the vault and makes the bucket.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{environment}/worker/start", null)));
            var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/runs", new { pipeline = "buckets" }, Json))).GetProperty("runId").GetString();
            JsonElement status = default;
            await WaitForAsync(async () =>
            {
                status = await Ok<JsonElement>(await owner.GetAsync($"{environment}/runs/{runId}"));
                return status.GetProperty("status").GetString() is "Completed" or "Failed";
            });
            Assert.True(status.GetProperty("status").GetString() == "Completed", status.GetRawText());
            Assert.True(await AmazonS3Util.DoesS3BucketExistV2Async(client, made), $"The Worker didn't make {made}.");

            // The project's own connector's credential is saved as its shape and tested in the Worker
            // (its service isn't there, so it says so).
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Service/credential", new
            {
                shape = "bucketmill-service",
                fields = new { baseUrl = "http://127.0.0.1:9/", apiKey = "a-key" }
            }, Json));
            var viaWorker = await Ok<JsonElement>(await owner.PostAsync($"{environment}/vault/Service/credential/test", null));
            Assert.False(viaWorker.GetProperty("succeeded").GetBoolean());
            Assert.Contains("couldn't be reached", viaWorker.GetProperty("message").GetString());
        }
        finally
        {
            foreach (var bucket in new[] { existing, made })
                await RemoveBucketAsync(client, bucket);
            try { foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); }
            catch (Exception e) when (e is IOException or DirectoryNotFoundException) { /* a file still in use; the temp folder is cleaned up later */ }
        }
    }

    /// <summary><c>TERNARY_S3</c> (<c>address|access key|secret</c>), or a RustFS container (removed after the run); skips without either.</summary>
    private static async Task<S3Credentials> S3ServiceAsync()
    {
        if (Environment.GetEnvironmentVariable("TERNARY_S3") is { Length: > 0 } given)
        {
            var parts = given.Split('|');
            return new S3Credentials { ServiceUrl = parts[0], AccessKeyId = parts[1], SecretAccessKey = parts[2], ForcePathStyle = true };
        }
        try
        {
            var container = new ContainerBuilder()
                .WithImage("rustfs/rustfs:1.0.6")
                .WithEnvironment("RUSTFS_ACCESS_KEY", "gears-exit")
                .WithEnvironment("RUSTFS_SECRET_KEY", "gears-exit-secret")
                .WithPortBinding(9000, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(9000))
                .Build();
            await container.StartAsync();
            var credentials = new S3Credentials
            {
                ServiceUrl = $"http://{container.Hostname}:{container.GetMappedPublicPort(9000)}",
                AccessKeyId = "gears-exit", SecretAccessKey = "gears-exit-secret", ForcePathStyle = true
            };
            using var client = S3Clients.Create(credentials);
            for (var tries = 0; ; tries++)
            {
                try
                {
                    await client.ListBucketsAsync();
                    return credentials;
                }
                catch (Exception) when (tries < 30)
                {
                    await Task.Delay(500);
                }
            }
        }
        catch (Exception e)
        {
            Assert.Skip($"No S3 service: {e.Message}");
            throw;
        }
    }

    private static async Task RemoveBucketAsync(IAmazonS3 client, string bucket)
    {
        try
        {
            foreach (var item in (await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects ?? [])
                await client.DeleteObjectAsync(bucket, item.Key);
            await client.DeleteBucketAsync(bucket);
        }
        catch (AmazonS3Exception)
        {
        }
    }
}
