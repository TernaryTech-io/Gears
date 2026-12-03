using System.ComponentModel.DataAnnotations;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Integrations;
using Ternary.Gears.Integrations.S3;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;

[assembly: GearsIntegration("S3", Key = S3Integration.Key, Icon = "bucket",
    Description = "S3-compatible buckets: AWS S3, MinIO, Wasabi, Cloudflare R2, Backblaze B2.",
    DocsUrl = "https://docs.aws.amazon.com/AmazonS3/latest/userguide/Welcome.html")]

namespace Ternary.Gears.Integrations.S3;

/// <summary>The S3 integration's names.</summary>
public static class S3Integration
{
    /// <summary>The integration's key.</summary>
    public const string Key = "s3";

    /// <summary>The credential shape's key.</summary>
    public const string Credential = "s3";

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "S3";

    /// <summary>The bucket picker's key.</summary>
    public const string Buckets = "s3.buckets";
}

/// <summary>An S3 access key, with where the service is: AWS by region, or another service by its address.</summary>
[CredentialShape(S3Integration.Credential, "S3 access key", Description = "An access key for AWS S3 or an S3-compatible service (MinIO, Wasabi, Cloudflare R2, Backblaze B2).")]
public sealed class S3Credentials
{
    /// <summary>The access key's id.</summary>
    [Required, Display(Name = "Access key id")]
    public string AccessKeyId { get; set; } = "";

    /// <summary>The access key's secret.</summary>
    [Required, Display(Name = "Secret access key"), CredentialField(Secret = true)]
    public string SecretAccessKey { get; set; } = "";

    /// <summary>The region (AWS), or the one the service signs for.</summary>
    [Required, Display(Name = "Region", Description = "us-east-1 for most S3-compatible services.")]
    public string Region { get; set; } = "us-east-1";

    /// <summary>The service's address, for a service that isn't AWS; empty for AWS.</summary>
    [Display(Name = "Service address", Description = "For a service that isn't AWS: https://s3.wasabisys.com, http://minio:9000. Empty for AWS.")]
    public string ServiceUrl { get; set; } = "";

    /// <summary>Address buckets in the path (<c>service/bucket</c>) rather than the host name: what MinIO and most services on premises need.</summary>
    [Display(Name = "Path-style addresses", Description = "Address buckets as service/bucket rather than bucket.service: MinIO and most services on premises need it.")]
    public bool ForcePathStyle { get; set; }
}

/// <summary>Makes S3 clients from credentials.</summary>
public static class S3Clients
{
    /// <summary>A client for the credentials. It only sends checksums a request needs, which every S3-compatible service accepts.</summary>
    public static IAmazonS3 Create(S3Credentials credentials)
    {
        var config = new AmazonS3Config
        {
            ForcePathStyle = credentials.ForcePathStyle,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };
        if (string.IsNullOrWhiteSpace(credentials.ServiceUrl))
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(credentials.Region);
        else
        {
            config.ServiceURL = credentials.ServiceUrl;
            config.AuthenticationRegion = credentials.Region;
        }
        return new AmazonS3Client(new BasicAWSCredentials(credentials.AccessKeyId, credentials.SecretAccessKey), config);
    }
}

/// <summary>A bucket's location as a storage.</summary>
public sealed class S3StorageSettings
{
    /// <summary>The bucket.</summary>
    [Required, Display(Name = "Bucket"), Picks(SettingPicks.Option, Source = S3Integration.Buckets)]
    public string Bucket { get; set; } = "";

    /// <summary>A folder in the bucket the storage keeps to; empty for the whole bucket.</summary>
    [Display(Name = "Folder in the bucket", Description = "Keep to one folder (a key prefix) of the bucket; empty for all of it.")]
    public string Prefix { get; set; } = "";

    /// <summary>Make the bucket when it isn't there (a managed storage).</summary>
    [Display(Name = "Make the bucket", Description = "Make it when it isn't there, for a storage the app manages.")]
    public bool CreateBucket { get; set; }
}

/// <summary>S3 buckets as a kind of connected storage.</summary>
public sealed class S3StorageCapability : StorageCapability<S3StorageSettings, S3Credentials>
{
    /// <inheritdoc/>
    public override string Kind => S3Integration.StorageKind;

    /// <inheritdoc/>
    public override string Name => "S3-compatible bucket";

    /// <inheritdoc/>
    public override string? Description => "A bucket on AWS S3 or an S3-compatible service.";

    /// <inheritdoc/>
    public override IStorageProvider Create(S3StorageSettings settings, S3Credentials credentials, IServiceProvider services)
        => new S3StorageProvider(S3Clients.Create(credentials), settings.Bucket, settings.Prefix, settings.CreateBucket);

    /// <inheritdoc/>
    public override bool CanCreate => true;

    /// <inheritdoc/>
    public override async Task<bool> CreateLocationAsync(S3StorageSettings settings, S3Credentials credentials, IServiceProvider services, CancellationToken token = default)
    {
        using var client = S3Clients.Create(credentials);
        if (await AmazonS3Util.DoesS3BucketExistV2Async(client, settings.Bucket))
            return false;
        await client.PutBucketAsync(new PutBucketRequest { BucketName = settings.Bucket }, token);
        return true;
    }
}

/// <summary>The buckets a credential can see, for the bucket picker.</summary>
public sealed class S3BucketOptions : IIntegrationOptions
{
    /// <inheritdoc/>
    public string Key => S3Integration.Buckets;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var name = request.Settings["credential"]?.GetValue<string>() ?? "";
        var credentials = services.GetRequiredService<IIntegrationCredentials>().Get<S3Credentials>(name);
        using var client = S3Clients.Create(credentials);
        var buckets = (await client.ListBucketsAsync(token)).Buckets ?? [];
        return new OptionsPage([.. buckets
            .Where(b => request.Filter is null || b.BucketName.Contains(request.Filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => b.BucketName, StringComparer.Ordinal)
            .Select(b => new OptionItem(b.BucketName, b.BucketName))]);
    }
}

/// <summary>Tests an S3 access key by listing its buckets.</summary>
public sealed class S3CredentialTest : ICredentialTest<S3Credentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(S3Credentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = S3Clients.Create(credentials);
            var buckets = (await client.ListBucketsAsync(token)).Buckets ?? [];
            return CredentialTestResult.Success($"Signed in: the key sees {buckets.Count} bucket{(buckets.Count == 1 ? "" : "s")}.");
        }
        catch (AmazonServiceException e)
        {
            return CredentialTestResult.Failure($"The service refused the key: {e.Message}");
        }
        catch (Exception e) when (e is HttpRequestException or AmazonClientException)
        {
            return CredentialTestResult.Failure($"The service couldn't be reached: {e.Message}");
        }
    }
}

/// <summary>The Create bucket node's settings.</summary>
public sealed class CreateBucketSettings
{
    /// <summary>The S3 credential to use.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = S3Integration.Credential)]
    public string Credential { get; set; } = "";

    /// <summary>The bucket's name.</summary>
    [Required, Display(Name = "Bucket")]
    public string Bucket { get; set; } = "";
}

/// <summary>Makes a bucket, unless it's there already.</summary>
[NodeType("S3: Create bucket", Key = "S3CreateBucket", Category = "S3", Description = "Makes a bucket, unless it's there already.")]
public sealed class S3CreateBucketNode(IIntegrationCredentials credentials, NodeRunOptions? options = null) : Node<CreateBucketSettings>
{
    /// <inheritdoc/>
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        using var client = S3Clients.Create(credentials.Get<S3Credentials>(Settings.Credential));
        if (await AmazonS3Util.DoesS3BucketExistV2Async(client, Settings.Bucket))
            return Success($"{Settings.Bucket} is there already.");
        if (options?.DryRun == true)
            return Success($"{Settings.Bucket} would be made (an Execute step makes nothing).");
        await client.PutBucketAsync(new PutBucketRequest { BucketName = Settings.Bucket });
        return Success($"Made {Settings.Bucket}.");
    }
}
