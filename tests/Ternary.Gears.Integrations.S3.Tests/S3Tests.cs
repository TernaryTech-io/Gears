using System.Text.Json.Nodes;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.DependencyInjection;
using DotNet.Testcontainers.Builders;
using Ternary.Data;
#if HAS_SHARED_STORAGE_CONTRACT
using Ternary.Data.Tests;
#endif
using Ternary.Gears.Integrations.S3;
using Ternary.Gears.Integrations.Testing;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Integrations.S3.Tests;

/// <summary>
/// The S3 service the tests use: <c>TERNARY_S3</c> (<c>address|access key|secret</c>), or a RustFS
/// container (an S3-compatible server; MinIO no longer publishes images) started once for the run
/// and removed after it. Without either, the tests are skipped.
/// </summary>
public static class TestS3
{
    private const string Image = "rustfs/rustfs:1.0.6";
    private const string AccessKey = "gears-test";
    private const string SecretKey = "gears-test-secret";

    private static readonly Lazy<Task<S3Credentials?>> Service = new(StartAsync);
    private static string? _whyNot;

    /// <summary>Credentials for the service, skipping the test when there's none.</summary>
    public static async Task<S3Credentials> CredentialsAsync()
    {
        var credentials = await Service.Value;
        Assert.SkipWhen(credentials is null, $"No S3 service: {_whyNot}");
        return credentials!;
    }

    /// <summary>A new, empty bucket's name.</summary>
    public static string NewBucket() => "gears-test-" + Guid.NewGuid().ToString("N")[..20];

    private static async Task<S3Credentials?> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("TERNARY_S3") is { Length: > 0 } given)
        {
            var parts = given.Split('|');
            return new S3Credentials { ServiceUrl = parts[0], AccessKeyId = parts[1], SecretAccessKey = parts[2], ForcePathStyle = true };
        }
        try
        {
            var container = new ContainerBuilder()
                .WithImage(Image)
                .WithEnvironment("RUSTFS_ACCESS_KEY", AccessKey)
                .WithEnvironment("RUSTFS_SECRET_KEY", SecretKey)
                .WithPortBinding(9000, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(9000))
                .Build();
            await container.StartAsync();
            var credentials = new S3Credentials
            {
                ServiceUrl = $"http://{container.Hostname}:{container.GetMappedPublicPort(9000)}",
                AccessKeyId = AccessKey, SecretAccessKey = SecretKey, ForcePathStyle = true
            };
            // The port opens a moment before the service answers.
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
            _whyNot = e.Message;
            return null;
        }
    }

    /// <summary>Removes a bucket and everything in it, uploads in parts too.</summary>
    public static async Task RemoveBucketAsync(IAmazonS3 client, string bucket)
    {
        try
        {
            foreach (var upload in (await client.ListMultipartUploadsAsync(bucket)).MultipartUploads ?? [])
                await client.AbortMultipartUploadAsync(bucket, upload.Key, upload.UploadId);
            string? next = null;
            do
            {
                var page = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, ContinuationToken = next });
                foreach (var item in page.S3Objects ?? [])
                    await client.DeleteObjectAsync(bucket, item.Key);
                next = page.IsTruncated == true ? page.NextContinuationToken : null;
            }
            while (next != null);
            await client.DeleteBucketAsync(bucket);
        }
        catch (AmazonS3Exception)
        {
        }
    }
}

/// <summary>The storage contract on a whole bucket.</summary>
#if HAS_SHARED_STORAGE_CONTRACT
public class S3StorageContractTests : StorageProviderTestsBase
{
    private readonly string _bucket = TestS3.NewBucket();
    private S3StorageProvider? _storage;
    private IAmazonS3? _client;

    /// <summary>The folder of the bucket the storage keeps to.</summary>
    protected virtual string? Prefix => null;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    /// <inheritdoc/>
    protected override string UnknownId => "/nothing-here.bin";

    private S3StorageProvider Make()
    {
        var credentials = TestS3.CredentialsAsync().GetAwaiter().GetResult();
        _client = S3Clients.Create(credentials);
        return new S3StorageProvider(S3Clients.Create(credentials), _bucket, Prefix, createBucket: true);
    }

    [Fact]
    public async Task Listings_LeaveOutUploadsInParts_AndKeepToThePrefix()
    {
        var uploads = (IStorageUploads)Storage;
        var upload = await uploads.StartUploadAsync(null, "coming.bin", 10, Token);
        await uploads.SendPartAsync(upload.Id, 0, new MemoryStream(Content(10)), Token);
        await Write(Content(10), "here.bin");

        Assert.Equal(["here.bin"], (await ListAll()).Select(e => e.Name));
        if (Prefix is { } prefix)
        {
            var keys = (await _client!.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, Prefix = "" }, Token)).S3Objects ?? [];
            Assert.All(keys, k => Assert.StartsWith(prefix + "/", k.Key));
        }
        await uploads.AbortUploadAsync(upload.Id, Token);
    }

    [Fact]
    public async Task Entries_CarryS3sDetails()
    {
        var entry = await Storage.WriteAsync(null, "page.html", new MemoryStream("<p>hi</p>"u8.ToArray()), new StorageWriteOptions { ContentType = "text/html" }, Token);
        var found = (await Storage.GetAsync(entry.Id, Token))!;

        Assert.Equal("text/html", found.ContentType);
        Assert.False(string.IsNullOrEmpty(found.ETag));
        Assert.DoesNotContain("\"", found.ETag);
        Assert.NotNull(found.ModifiedAt);
        Assert.Equal(StorageHash.Sha256, entry.Hash!.Algorithm);
    }

    [Fact]
    public async Task ALargeWrite_GoesInParts()
    {
        var content = Content(20 * 1024 * 1024 + 17, 9);

        var entry = await Storage.WriteAsync(null, "large.bin", new ForwardOnlyStream(content), null, Token);

        Assert.Equal(content.Length, entry.Size);
        Assert.Equal(content, await Read(entry));
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (_client is not null)
        {
            TestS3.RemoveBucketAsync(_client, _bucket).GetAwaiter().GetResult();
            _client.Dispose();
        }
        _storage?.Dispose();
        base.Dispose();
    }
}

/// <summary>The storage contract on a folder of a bucket (a prefix).</summary>
public class S3PrefixedStorageContractTests : S3StorageContractTests
{
    /// <inheritdoc/>
    protected override string? Prefix => "archive/2026";
}
#endif

/// <summary>The S3 integration as Gears finds and uses it: its registry entry, storages from credentials, the bucket picker, the credential test.</summary>
public class S3IntegrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IntegrationRegistry Registry => IntegrationRegistry.FromAssemblies(typeof(S3StorageCapability).Assembly);

    [Fact]
    public void TheRegistry_FindsTheIntegration()
    {
        var integration = Registry.Find("s3")!;

        Assert.Equal("S3", integration.Name);
        Assert.Equal(["s3"], integration.Credentials);
        Assert.Equal(["S3"], integration.Storages);
        Assert.Equal(["s3.buckets"], integration.Options);
        Assert.Equal(["S3CreateBucket"], integration.NodeTypes);
        var kind = Registry.StorageKind("S3")!;
        Assert.Equal("s3", kind.Credentials);
        Assert.Equal("s3.buckets", kind.Settings.Single(f => f.Name == "bucket").Source);
        Assert.True(Registry.Shape("s3")!.Fields.Single(f => f.Name == "secretAccessKey").Secret);
        Assert.Equal("s3", NodeTypeRegistry.FromAssemblies(typeof(S3StorageCapability).Assembly).Find("S3CreateBucket")!.Integration);
    }

    [Fact]
    public async Task AStorage_IsMadeFromItsLocation_AndAVaultCredential()
    {
        var credentials = await TestS3.CredentialsAsync();
        var bucket = TestS3.NewBucket();
        using var services = IntegrationTestKit.Services(new MemorySecrets().SetCredential("archive", credentials));
        using var client = S3Clients.Create(credentials);
        try
        {
            var storage = Registry.CreateStorage("S3", new JsonObject { ["bucket"] = bucket, ["createBucket"] = true }, "archive", services);
            var entry = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);

            Assert.Equal("/a.txt", entry.Id);
            var picked = await Registry.OptionsAsync("s3.buckets", new OptionsRequest(new JsonObject { ["credential"] = "archive" }, bucket[..15]), services, Token);
            Assert.Contains(picked.Items, i => i.Value == bucket);
        }
        finally
        {
            await TestS3.RemoveBucketAsync(client, bucket);
        }
    }

    [Fact]
    public async Task TheCredentialTest_SignsIn_OrSaysWhyNot()
    {
        var credentials = await TestS3.CredentialsAsync();
        using var services = IntegrationTestKit.Services(new MemorySecrets());
        var test = new S3CredentialTest();

        var good = await test.TestAsync(credentials, services, Token);
        var bad = await test.TestAsync(new S3Credentials
        {
            ServiceUrl = credentials.ServiceUrl, AccessKeyId = credentials.AccessKeyId, SecretAccessKey = "wrong", ForcePathStyle = true
        }, services, Token);

        Assert.True(good.Succeeded, good.Message);
        Assert.False(bad.Succeeded);
        Assert.StartsWith("The service refused the key", bad.Message);
    }

    [Fact]
    public async Task ARefusedKey_SaysWhatToCheck_InWritesAndTheStorageTest()
    {
        var credentials = await TestS3.CredentialsAsync();
        var bucket = TestS3.NewBucket();
        var wrong = new S3Credentials { ServiceUrl = credentials.ServiceUrl, AccessKeyId = credentials.AccessKeyId, SecretAccessKey = "wrong", ForcePathStyle = true };
        using var services = IntegrationTestKit.Services(new MemorySecrets().SetCredential("wrong", wrong));
        using var client = S3Clients.Create(credentials);
        try
        {
            await client.PutBucketAsync(bucket, Token);
            using var storage = new S3StorageProvider(S3Clients.Create(wrong), bucket);

            // A write's first request is a HEAD, whose refusal has no message of its own.
            var refused = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token));
            Assert.StartsWith($"The S3 service refused access to bucket {bucket}", refused.Message);
            Assert.IsAssignableFrom<Amazon.Runtime.AmazonServiceException>(refused.InnerException);

            var tested = await Registry.TestStorageAsync("S3", new JsonObject { ["bucket"] = bucket }, "wrong", services, Token);
            Assert.False(tested.Succeeded);
            Assert.StartsWith("The S3 service refused access", tested.Message);
        }
        finally
        {
            await TestS3.RemoveBucketAsync(client, bucket);
        }
    }

    [Fact]
    public async Task AMissingBucket_IsSaidSo()
    {
        var credentials = await TestS3.CredentialsAsync();
        using var storage = new S3StorageProvider(S3Clients.Create(credentials), TestS3.NewBucket());

        var missing = await Assert.ThrowsAsync<FileStorageException>(() => storage.ListAsync(null, null, 10, Token));

        Assert.StartsWith("There's no bucket", missing.Message);
    }
}
