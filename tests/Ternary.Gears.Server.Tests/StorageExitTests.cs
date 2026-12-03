using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using DotNet.Testcontainers.Builders;
using Ternary.Gears.Integrations.S3;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of File-Storage-Plan S3 (connected storage in Gears), end to end on SQLite with a real
/// S3-compatible server (RustFS in a container, or <c>TERNARY_S3</c>):
/// <list type="bullet">
/// <item>an S3 credential and a managed S3 storage are set in Development through the API, tested,
/// and made (the bucket);</item>
/// <item>a File property is given the storage on its Form tab;</item>
/// <item>a file goes to the bucket in parts through the server (as pages upload), and another
/// through the app's own REST API; both read back in ranges, are in the bucket under their names,
/// and are in the catalog with their storage;</item>
/// <item>a read-only connected storage on another bucket refuses a write, by both routes.</item>
/// </list>
/// Real builds, a running app and an S3 service; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class StorageExitTests
{
    [Fact]
    public async Task Files_of_a_property_go_to_an_S3_storage_in_parts_and_read_back_by_both_routes()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Integrations.S3.*.nupkg").Any(),
            "No Ternary.Gears.Integrations.S3 in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var s3 = await S3ServiceAsync();
        using var client = S3Clients.Create(s3);
        var bucket = "gears-store-" + Guid.NewGuid().ToString("N")[..12];
        var shared = "gears-shared-" + Guid.NewGuid().ToString("N")[..12];
        await client.PutBucketAsync(new PutBucketRequest { BucketName = shared });
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Cold Store", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var development = $"/api/projects/{id}/environments/development";

            // The credential, a managed storage on a new bucket, and a read-only one on a bucket that's there.
            await SaveModelAsync(owner, id, new
            {
                models = new[]
                {
                    new { name = "Order", properties = new object[]
                    {
                        new { name = "Number", type = "String", maxLength = 20 },
                        new { name = "Scan", type = "String", nullable = true, file = true, form = new { storage = "Cold", maxSize = 500 } }
                    } }
                }
            });
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/vault/Cold.S3/credential", new
            {
                shape = "s3", fields = new { accessKeyId = s3.AccessKeyId, secretAccessKey = s3.SecretAccessKey, serviceUrl = s3.ServiceUrl, forcePathStyle = true }
            }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Cold", kind = "S3", managed = true, credential = "Cold.S3", maxUploadMb = 500 }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Cold/location", new { settings = new { bucket, prefix = "orders" } }, Json));
            var missing = await Ok<JsonElement>(await owner.PostAsync($"{development}/storages/Cold/test", null));
            Assert.False(missing.GetProperty("succeeded").GetBoolean());
            Assert.True((await Ok<JsonElement>(await owner.PostAsync($"{development}/storages/Cold/create", null))).GetProperty("created").GetBoolean());
            Assert.True(await AmazonS3Util.DoesS3BucketExistV2Async(client, bucket));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{development}/storages/Cold/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Shared", kind = "S3", readOnly = true, credential = "Cold.S3" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Shared/location", new { settings = new { bucket = shared } }, Json));

            // The property's storage is in the form Gears makes for it.
            var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
            var scan = document.GetProperty("models")[0].GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Scan");
            Assert.Equal("Cold", scan.GetProperty("form").GetProperty("storage").GetString());

            // Through the server, as a page's File input sends it: parts of S3's minimum (5 MB), then the rest.
            var files = $"{development}/files";
            var big = new byte[12 * 1024 * 1024 + 321];
            new Random(5).NextBytes(big);
            var session = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "order-1042.pdf", length = big.Length, storage = "Cold" }, Json));
            var sessionId = session.GetProperty("id").GetString()!;
            Assert.Equal(5 * 1024 * 1024, session.GetProperty("minimumPartSize").GetInt64());
            var part = 5 * 1024 * 1024;
            for (var at = 0; at < big.Length; at += part)
                await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{sessionId}?offset={at}", Bytes(big[at..Math.Min(at + part, big.Length)])));
            var stored = await Ok<JsonElement>(await owner.PostAsync($"{files}/uploads/{sessionId}/finish", null));
            Assert.Equal("Cold", stored.GetProperty("storage").GetString());
            Assert.Equal(big.Length, (await client.GetObjectMetadataAsync(bucket, "orders/order-1042.pdf")).ContentLength);
            var range = new HttpRequestMessage(HttpMethod.Get, $"{files}/{stored.GetProperty("id").GetString()}/content");
            range.Headers.Range = new RangeHeaderValue(6_000_000, 6_000_099);
            var read = await owner.SendAsync(range);
            Assert.Equal(HttpStatusCode.PartialContent, read.StatusCode);
            Assert.Equal(big[6_000_000..6_000_100], await read.Content.ReadAsByteArrayAsync());
            await Problem(await owner.PostAsync($"{files}?fileName=x.txt&storage=Shared", Bytes("x"u8.ToArray())), 403, "forbidden");

            // Through the app's own REST API: in parts, then read back whole.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{development}/app/start", null)));
            var appFiles = $"/apps/{id}/development/api/{Segment(document.GetProperty("interface").GetString()!)}/files";
            var second = new byte[6 * 1024 * 1024 + 5];
            new Random(6).NextBytes(second);
            var appSession = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{appFiles}/uploads", new { fileName = "order-1043.pdf", length = second.Length, storage = "Cold" }, Json)))
                .GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{appFiles}/uploads/{appSession}?offset=0", Bytes(second[..part])));
            await Ok<JsonElement>(await owner.PutAsync($"{appFiles}/uploads/{appSession}?offset={part}", Bytes(second[part..])));
            var finished = await owner.PostAsync($"{appFiles}/uploads/{appSession}/finish", null);
            Assert.True(finished.StatusCode == HttpStatusCode.Created, await finished.Content.ReadAsStringAsync());
            var appStored = await finished.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(second, await owner.GetByteArrayAsync($"{appFiles}/{appStored.GetProperty("id").GetString()}"));
            Assert.Equal(second.Length, (await client.GetObjectMetadataAsync(bucket, "orders/order-1043.pdf")).ContentLength);
            using (var form = new MultipartFormDataContent { { Bytes("x"u8.ToArray()), "file", "x.txt" } })
                Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"{appFiles}?storage=Shared", form)).StatusCode);
            await Ok<JsonElement>(await owner.PostAsync($"{development}/app/stop", null));

            // Both in the catalog, in Cold; nothing was written to the read-only bucket.
            var listed = (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().ToList();
            Assert.Equal(["Cold", "Cold"], listed.Where(f => f.GetProperty("fileName").GetString()!.StartsWith("order-", StringComparison.Ordinal))
                .Select(f => f.GetProperty("storage").GetString()));
            Assert.Empty((await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = shared })).S3Objects ?? []);
        }
        finally
        {
            foreach (var name in new[] { bucket, shared })
                await RemoveBucketAsync(client, name);
        }
    }

    private static string Segment(string recordInterface)
    {
        var name = recordInterface.StartsWith('I') ? recordInterface[1..] : recordInterface;
        return string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
    }

    private static ByteArrayContent Bytes(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    /// <summary><c>TERNARY_S3</c> (<c>address|access key|secret</c>), or a RustFS container (removed after the run); skips without either.</summary>
    internal static async Task<S3Credentials> S3ServiceAsync()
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

    internal static async Task RemoveBucketAsync(IAmazonS3 client, string bucket)
    {
        try
        {
            string? token = null;
            do
            {
                var page = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, ContinuationToken = token });
                foreach (var item in page.S3Objects ?? [])
                    await client.DeleteObjectAsync(bucket, item.Key);
                token = page.IsTruncated == true ? page.NextContinuationToken : null;
            } while (token is not null);
            await client.DeleteBucketAsync(bucket);
        }
        catch (AmazonS3Exception)
        {
        }
    }
}
