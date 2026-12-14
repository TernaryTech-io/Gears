using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Ternary.Data;

namespace Ternary.Gears.Integrations.S3;

/// <summary>
/// An S3 bucket (or a folder of one, its prefix) as a storage. Entry ids are paths from the
/// storage's root (<c>/Invoices/march.pdf</c> is the key <c>{prefix}Invoices/march.pdf</c>), and
/// folders are key prefixes: an empty <c>name/</c> object marks a folder with nothing in it yet,
/// as the S3 console does.
/// </summary>
/// <remarks>
/// <para>
/// Moves, renames and copies are done by S3 itself (a copy, then a delete; objects over 5 GB in
/// parts). A file's <see cref="StorageEntry.ETag"/> is S3's; its SHA-256 is known after Gears
/// writes it, not after a listing (S3's ETag isn't one).
/// </para>
/// <para>
/// Uploads in parts are S3 multipart uploads to a working key under <c>.gears-uploads/</c>, which
/// listings leave out: every part but the last must be at least 5 MB
/// (<see cref="MinimumPartSize"/>), and each part is written to a temp file first, since S3 needs
/// its length. On completing, the hash (when one's given) is checked and the target's name is
/// checked before the work is copied into place, so a mismatch or a refused overwrite leaves the
/// target as it was. A hash mismatch ends the upload.
/// </para>
/// </remarks>
public sealed class S3StorageProvider : IStorageProvider, IStorageUploads, IDisposable
{
    /// <summary>The <see cref="Kind"/> of an S3 storage.</summary>
    public const string StorageKindName = S3Integration.StorageKind;

    /// <summary>The folder uploads in parts work in, under the storage's prefix.</summary>
    public const string WorkingFolder = ".gears-uploads";

    /// <summary>The <see cref="StorageEntry.Properties"/> key of an object's storage class.</summary>
    public const string StorageClassProperty = "storageClass";

    /// <summary>S3's smallest part but the last: 5 MiB.</summary>
    public const long MinimumPart = 5L * 1024 * 1024;

    private const long MaximumCopy = 5L * 1024 * 1024 * 1024;
    private const long CopyPart = 512L * 1024 * 1024;
    private const int WritePart = 8 * 1024 * 1024;

    private readonly IAmazonS3 _client;
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly bool _createBucket;
    private readonly SemaphoreSlim _bucketReady = new(1, 1);
    private bool _bucketChecked;

    /// <summary>A storage over a bucket.</summary>
    /// <param name="client">The client, which the storage disposes.</param>
    /// <param name="bucket">The bucket.</param>
    /// <param name="prefix">A folder of the bucket to keep to (<c>archive/2026</c>); empty for the whole bucket.</param>
    /// <param name="createBucket">Make the bucket the first time it's used, when it isn't there.</param>
    public S3StorageProvider(IAmazonS3 client, string bucket, string? prefix = null, bool createBucket = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);
        _client = client;
        _bucket = bucket.Trim();
        var trimmed = (prefix ?? "").Trim().Trim('/');
        _prefix = trimmed.Length == 0 ? "" : trimmed + "/";
        _createBucket = createBucket;
    }

    /// <summary>The bucket.</summary>
    public string Bucket => _bucket;

    /// <summary>The key prefix the storage keeps to ("" or ending with <c>/</c>).</summary>
    public string Prefix => _prefix;

    /// <inheritdoc/>
    public string Kind => StorageKindName;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.ServerCopy | StorageCapabilities.RangeReads | StorageCapabilities.Multipart | StorageCapabilities.ProviderMetadata;

    /// <inheritdoc/>
    public long MinimumPartSize => MinimumPart;

    #region Reading
    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        try
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
            var prefix = FolderPrefix(folder);
            await ReadyAsync(token);
            if (prefix != _prefix && !await FolderExistsAsync(prefix, token))
                throw new FileStorageException($"There's no folder {folder}.");
            var response = await _client.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = _bucket,
                Prefix = prefix,
                Delimiter = "/",
                MaxKeys = Math.Min(pageSize, 1000),
                ContinuationToken = string.IsNullOrEmpty(cursor) ? null : cursor
            }, token);
            List<StorageEntry> entries = [];
            foreach (var common in response.CommonPrefixes ?? [])
                if (common != prefix + WorkingFolder + "/")
                    entries.Add(FolderEntry(common));
            foreach (var item in response.S3Objects ?? [])
                if (item.Key != prefix)
                    entries.Add(FileEntry(item.Key, item.Size ?? 0, item.LastModified, item.ETag, null, item.StorageClass?.Value));
            entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return new StoragePage(entries, response.IsTruncated == true ? response.NextContinuationToken : null);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        try
        {
            if (!TryKey(id, out var key) || key.Length == 0)
                return null;
            await ReadyAsync(token);
            if (await HeadAsync(key, token) is { } head)
                return FileEntry(key, head.ContentLength, head.LastModified, head.ETag, head.Headers.ContentType, head.StorageClass?.Value);
            return await FolderExistsAsync(key + "/", token) ? FolderEntry(key + "/") : null;
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, Ternary.Data.ByteRange? range = null, CancellationToken token = default)
    {
        try
        {
            var key = RequireKey(entry.Id);
            var request = new GetObjectRequest { BucketName = _bucket, Key = key };
            // Its size from the entry when it's known: no HEAD first. A HEAD has no body to say why it's refused, and some
            // proxies before an S3 service (a CDN, a tunnel) pass one on as a GET, which breaks its signature: a 403 for nothing.
            if (range is { } part)
            {
                var total = entry.Size ?? (await HeadAsync(key, token) ?? throw new FileStorageException($"{entry.Id} is gone.")).ContentLength;
                var (start, length) = StorageStreams.Clamp(total, part.Offset, part.Length);
                if (length == 0)
                    return new MemoryStream([], writable: false);
                if (start != 0 || length != total)
                    request.ByteRange = new Amazon.S3.Model.ByteRange(start, start + length - 1);
            }
            GetObjectResponse response;
            try
            {
                response = await _client.GetObjectAsync(request, token);
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                throw new FileStorageException($"{entry.Id} is gone.");
            }
            return StorageStreams.OwnedBy(response.ResponseStream, response);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }
    #endregion

    #region Writing
    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(content);
            token.ThrowIfCancellationRequested();
            var key = await TargetAsync(folder, name, options?.Overwrite == true, token);
            using var hashing = new Sha256ReadStream(content);
            var first = new byte[WritePart];
            var read = await hashing.ReadAtLeastAsync(first, first.Length, throwOnEndOfStream: false, token);
            if (read < first.Length)
            {
                // Small enough for one request.
                CheckLength(options, read, name);
                await _client.PutObjectAsync(new PutObjectRequest
                {
                    BucketName = _bucket, Key = key, InputStream = new MemoryStream(first, 0, read), ContentType = options?.ContentType, AutoCloseStream = false
                }, token);
            }
            else
                await WriteInPartsAsync(key, first, hashing, options, name, token);
            var head = await HeadAsync(key, token) ?? throw new FileStorageException($"{name} wasn't there once it was written.");
            return FileEntry(key, head.ContentLength, head.LastModified, head.ETag, head.Headers.ContentType, head.StorageClass?.Value)
                with { Hash = new StorageHash(StorageHash.Sha256, hashing.Sha256) };
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    private async Task WriteInPartsAsync(string key, byte[] first, Sha256ReadStream content, StorageWriteOptions? options, string name, CancellationToken token)
    {
        var upload = await _client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = _bucket, Key = key, ContentType = options?.ContentType }, token);
        try
        {
            List<PartETag> parts = [];
            var buffer = first;
            var count = first.Length;
            var next = new byte[WritePart];
            while (count > 0)
            {
                var part = await _client.UploadPartAsync(new UploadPartRequest
                {
                    BucketName = _bucket, Key = key, UploadId = upload.UploadId, PartNumber = parts.Count + 1,
                    InputStream = new MemoryStream(buffer, 0, count), PartSize = count
                }, token);
                parts.Add(new PartETag(parts.Count + 1, part.ETag));
                count = await content.ReadAtLeastAsync(next, next.Length, throwOnEndOfStream: false, token);
                (buffer, next) = (next, buffer);
            }
            CheckLength(options, content.BytesRead, name);
            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = _bucket, Key = key, UploadId = upload.UploadId, PartETags = parts
            }, token);
        }
        catch
        {
            await AbortQuietlyAsync(key, upload.UploadId);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        try
        {
            var key = await TargetAsync(folder, name, overwrite: false, token);
            await _client.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = key + "/", InputStream = new MemoryStream([]) }, token);
            return FolderEntry(key + "/");
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        try
        {
            if (!TryKey(entry.Id, out var key))
                return;
            if (key.Length == 0)
                throw new FileStorageException("The storage's root can't be deleted.");
            await ReadyAsync(token);
            if (await HeadAsync(key, token) is not null)
                await _client.DeleteObjectAsync(_bucket, key, token);
            await DeleteManyAsync(await KeysUnderAsync(key + "/", token), token);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        try
        {
            var source = RequireKey(entry.Id);
            var target = KeyIn(FolderPrefix(folder), name ?? NameOf(source));
            if (target == source)
                return await GetAsync(entry.Id, token) ?? throw new FileStorageException($"{entry.Id} is gone.");
            await ReadyAsync(token);
            if (!await FolderExistsAsync(FolderPrefix(folder), token))
                throw new FileStorageException($"There's no folder {folder}.");
            if (await HeadAsync(source, token) is { } head)
            {
                await RequireFreeAsync(target, token);
                await CopyObjectAsync(source, target, head.ContentLength, token);
                await _client.DeleteObjectAsync(_bucket, source, token);
                return FileEntry(target, head.ContentLength, DateTime.UtcNow, head.ETag, head.Headers.ContentType, head.StorageClass?.Value);
            }
            var keys = await KeysUnderAsync(source + "/", token);
            if (keys.Count == 0)
                throw new FileStorageException($"{entry.Id} is gone.");
            if (target.StartsWith(source + "/", StringComparison.Ordinal))
                throw new FileStorageException($"{entry.Id} can't go inside itself.");
            await RequireFreeAsync(target, token);
            foreach (var (key, size) in keys)
                await CopyObjectAsync(key, target + key[source.Length..], size, token);
            await DeleteManyAsync(keys, token);
            return FolderEntry(target + "/");
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Files only: a folder can't be copied.</remarks>
    public async Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        try
        {
            var source = RequireKey(entry.Id);
            var head = await HeadAsync(source, token);
            if (head is null)
            {
                if (await FolderExistsAsync(source + "/", token))
                    throw new StorageNotSupportedException("An S3 storage copies files, not folders.");
                throw new FileStorageException($"{entry.Id} is gone.");
            }
            var target = await TargetAsync(folder, name ?? NameOf(source), overwrite: false, token);
            await CopyObjectAsync(source, target, head.ContentLength, token);
            return FileEntry(target, head.ContentLength, DateTime.UtcNow, head.ETag, head.Headers.ContentType, head.StorageClass?.Value);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => throw new StorageNotSupportedException("An S3 storage has no change feed: it's walked (StorageChanges.Compare). Bucket notifications come later.");
    #endregion

    #region Uploads in parts
    /// <summary>What an upload's id holds: its target key, S3's upload id, its working key, and the whole length.</summary>
    private sealed record UploadState(string Target, string Work, string Upload, long? Length);

    /// <inheritdoc/>
    public async Task<StorageUpload> StartUploadAsync(string? folder, string name, long? length = null, CancellationToken token = default)
    {
        try
        {
            var target = await TargetAsync(folder, name, overwrite: true, token);
            var work = $"{_prefix}{WorkingFolder}/{Guid.NewGuid():N}";
            var upload = await _client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = _bucket, Key = work }, token);
            return new StorageUpload(Encode(new UploadState(target, work, upload.UploadId, length)), 0);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageUpload> SendPartAsync(string uploadId, long offset, Stream part, CancellationToken token = default)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(part);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            var state = Decode(uploadId);
            var parts = await PartsAsync(state, token) ?? throw new FileStorageException("The upload is gone: it was completed or aborted.");
            var received = parts.Sum(p => p.Size ?? 0);
            if (offset > received)
                throw new FileStorageException($"The part starts at {offset}, but only {received} bytes have been received.");
            // The part goes to a temp file first: S3 needs its length, and bytes already received are read past.
            await using var buffer = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920,
                FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            var skip = received - offset;
            var chunk = new byte[81920];
            int read;
            while ((read = await part.ReadAsync(chunk, token)) > 0)
            {
                var from = (int)Math.Min(skip, read);
                skip -= from;
                if (read > from)
                    await buffer.WriteAsync(chunk.AsMemory(from, read - from), token);
            }
            var size = buffer.Length;
            if (size == 0)
                return new StorageUpload(uploadId, received);
            if (size < MinimumPart && state.Length is { } total && received + size != total)
                throw new FileStorageException($"S3 takes parts of at least 5 MB, but for the last: this one is {size} bytes.");
            buffer.Position = 0;
            await _client.UploadPartAsync(new UploadPartRequest
            {
                BucketName = _bucket, Key = state.Work, UploadId = state.Upload, PartNumber = parts.Count + 1, InputStream = buffer, PartSize = size
            }, token);
            return new StorageUpload(uploadId, received + size);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageUpload?> GetUploadAsync(string uploadId, CancellationToken token = default)
    {
        try
        {
            if (!TryDecode(uploadId, out var state))
                return null;
            return await PartsAsync(state, token) is { } parts ? new StorageUpload(uploadId, parts.Sum(p => p.Size ?? 0)) : null;
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CompleteUploadAsync(string uploadId, StorageWriteOptions? options = null, string? sha256 = null, CancellationToken token = default)
    {
        try
        {
            var state = Decode(uploadId);
            var parts = await PartsAsync(state, token) ?? throw new FileStorageException("The upload is gone: it was completed or aborted.");
            var received = parts.Sum(p => p.Size ?? 0);
            if (options?.Length is { } expected && expected != received)
                throw new FileStorageException($"The upload has received {received} bytes, not the {expected} it's for.");
            if (options?.Overwrite != true && await HeadAsync(state.Target, token) is not null)
                throw new FileStorageException($"{NameOf(state.Target)} is already there.");
            if (parts.Count == 0)
            {
                // S3 can't complete an upload of no parts: an empty file is written instead.
                await AbortQuietlyAsync(state.Work, state.Upload);
                await _client.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = state.Work, InputStream = new MemoryStream([]) }, token);
            }
            else
                await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                {
                    BucketName = _bucket, Key = state.Work, UploadId = state.Upload,
                    PartETags = [.. parts.Select(p => new PartETag(p.PartNumber ?? 0, p.ETag))]
                }, token);
            try
            {
                string actual;
                using (var work = await _client.GetObjectAsync(_bucket, state.Work, token))
                    actual = Convert.ToHexString(await SHA256.HashDataAsync(work.ResponseStream, token)).ToLowerInvariant();
                if (sha256 != null && !string.Equals(actual, sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new FileStorageException($"{NameOf(state.Target)} doesn't have the SHA-256 it was sent with, so it wasn't kept.");
                await CopyObjectAsync(state.Work, state.Target, received, token, options?.ContentType);
                var head = await HeadAsync(state.Target, token) ?? throw new FileStorageException($"{NameOf(state.Target)} wasn't there once it was written.");
                return FileEntry(state.Target, head.ContentLength, head.LastModified, head.ETag, head.Headers.ContentType, head.StorageClass?.Value)
                    with { Hash = new StorageHash(StorageHash.Sha256, actual) };
            }
            finally
            {
                await _client.DeleteObjectAsync(_bucket, state.Work, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <inheritdoc/>
    public async Task AbortUploadAsync(string uploadId, CancellationToken token = default)
    {
        try
        {
            if (!TryDecode(uploadId, out var state))
                return;
            await AbortQuietlyAsync(state.Work, state.Upload);
            await _client.DeleteObjectAsync(_bucket, state.Work, token);
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException)
        {
            throw Refused(e);
        }
    }

    /// <summary>An upload's parts so far, in order; null when it's gone.</summary>
    private async Task<List<PartDetail>?> PartsAsync(UploadState state, CancellationToken token)
    {
        List<PartDetail> parts = [];
        int? marker = null;
        try
        {
            while (true)
            {
                var page = await _client.ListPartsAsync(new ListPartsRequest
                {
                    BucketName = _bucket, Key = state.Work, UploadId = state.Upload, PartNumberMarker = marker?.ToString()
                }, token);
                parts.AddRange(page.Parts ?? []);
                if (page.IsTruncated != true)
                    break;
                marker = page.NextPartNumberMarker;
            }
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound || e.ErrorCode == "NoSuchUpload")
        {
            return null;
        }
        return [.. parts.OrderBy(p => p.PartNumber)];
    }

    private static string Encode(UploadState state)
        => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private bool TryDecode(string uploadId, out UploadState state)
    {
        state = null!;
        try
        {
            var text = (uploadId ?? "").Replace('-', '+').Replace('_', '/');
            text = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
            state = JsonSerializer.Deserialize<UploadState>(Convert.FromBase64String(text))!;
            return state is not null && state.Work.StartsWith(_prefix + WorkingFolder + "/", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return false;
        }
    }

    private UploadState Decode(string uploadId)
        => TryDecode(uploadId, out var state) ? state : throw new FileStorageException($"'{uploadId}' isn't an upload to this storage.");

    private async Task AbortQuietlyAsync(string key, string uploadId)
    {
        try
        {
            await _client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = _bucket, Key = key, UploadId = uploadId });
        }
        catch (AmazonS3Exception)
        {
        }
    }
    #endregion

    #region Keys, names and S3
    /// <summary>
    /// What the service's refusal (or not answering) means, as a <see cref="FileStorageException"/>
    /// that says what to check. A HEAD request's refusal has no body, so S3's own message is only
    /// "Forbidden"; most often the key or secret is wrong, the key may not use the bucket, or the
    /// service needs path-style addresses.
    /// </summary>
    internal FileStorageException Refused(Exception e)
    {
        if (e is HttpRequestException)
            return new FileStorageException($"The S3 service couldn't be reached: {e.Message} Check the credential's service address.", e);
        var service = (AmazonServiceException)e;
        var code = string.IsNullOrEmpty(service.ErrorCode) || service.ErrorCode == service.StatusCode.ToString() ? null : service.ErrorCode;
        if (code == "NoSuchBucket")
            return new FileStorageException($"There's no bucket {_bucket} on the S3 service. Make it, or turn on Make the bucket in the storage's location.", e);
        if (service.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            || code is "AccessDenied" or "InvalidAccessKeyId" or "SignatureDoesNotMatch" or "RequestTimeTooSkewed")
        {
            var why = code switch
            {
                "InvalidAccessKeyId" => "The service doesn't know the credential's access key id.",
                "SignatureDoesNotMatch" => "The credential's secret access key is wrong, or its region isn't the one the service signs for.",
                "RequestTimeTooSkewed" => "This server's clock is too far from the service's.",
                _ => "Check the credential's access key, secret and region, and that the key may list, read and write the bucket. For MinIO and most services on premises, turn on Path-style addresses."
            };
            return new FileStorageException($"The S3 service refused access to bucket {_bucket} ({code ?? $"{(int)service.StatusCode} {service.StatusCode}"}). {why}", e);
        }
        return new FileStorageException($"The S3 service failed ({code ?? $"{(int)service.StatusCode} {service.StatusCode}"}): {service.Message}", e);
    }

    /// <summary>Makes the bucket the first time, for a storage that's to make it.</summary>
    private async Task ReadyAsync(CancellationToken token)
    {
        if (!_createBucket || _bucketChecked)
            return;
        await _bucketReady.WaitAsync(token);
        try
        {
            if (!_bucketChecked && !await AmazonS3Util.DoesS3BucketExistV2Async(_client, _bucket))
                await _client.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, token);
            _bucketChecked = true;
        }
        finally
        {
            _bucketReady.Release();
        }
    }

    /// <summary>The key a path id names (without a trailing slash), or false when it isn't a well-formed path.</summary>
    private bool TryKey(string? id, out string key)
    {
        key = _prefix.TrimEnd('/');
        if (string.IsNullOrEmpty(id) || id == "/")
        {
            key = "";
            return true;
        }
        if (id[0] != '/')
            return false;
        var segments = id[1..].Split('/');
        if (segments.Any(s => !ValidName(s)))
            return false;
        key = _prefix + string.Join('/', segments);
        return true;
    }

    private string RequireKey(string? id)
        => TryKey(id, out var key) && key.Length > 0 ? key : throw new FileStorageException($"'{id}' isn't a path in this storage (paths start with '/').");

    /// <summary>The key prefix of a folder id: the storage's prefix for the root, else the folder's key and a slash.</summary>
    private string FolderPrefix(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || folder == "/")
            return _prefix;
        return RequireKey(folder) + "/";
    }

    private static string KeyIn(string prefix, string name) => prefix + CheckName(name);

    /// <summary>The key a new entry gets in a folder that must be there, refusing a taken name unless a file may be overwritten.</summary>
    private async Task<string> TargetAsync(string? folder, string name, bool overwrite, CancellationToken token)
    {
        await ReadyAsync(token);
        var prefix = FolderPrefix(folder);
        if (prefix != _prefix && !await FolderExistsAsync(prefix, token))
            throw new FileStorageException($"There's no folder {folder}.");
        var key = KeyIn(prefix, name);
        if (await FolderExistsAsync(key + "/", token) || (!overwrite && await HeadAsync(key, token) is not null))
            throw new FileStorageException($"{name} is already there.");
        return key;
    }

    private async Task RequireFreeAsync(string key, CancellationToken token)
    {
        if (await HeadAsync(key, token) is not null || await FolderExistsAsync(key + "/", token))
            throw new FileStorageException($"{NameOf(key)} is already there.");
    }

    private async Task<GetObjectMetadataResponse?> HeadAsync(string key, CancellationToken token)
    {
        try
        {
            return await _client.GetObjectMetadataAsync(_bucket, key, token);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<bool> FolderExistsAsync(string prefix, CancellationToken token)
    {
        if (prefix == _prefix)
            return true;
        var response = await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix, MaxKeys = 1 }, token);
        return (response.S3Objects?.Count ?? 0) > 0;
    }

    /// <summary>Every key under a prefix, with its size.</summary>
    private async Task<List<(string Key, long Size)>> KeysUnderAsync(string prefix, CancellationToken token)
    {
        List<(string, long)> keys = [];
        string? next = null;
        do
        {
            var page = await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix, ContinuationToken = next }, token);
            keys.AddRange((page.S3Objects ?? []).Select(o => (o.Key, o.Size ?? 0)));
            next = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (next != null);
        return keys;
    }

    private async Task DeleteManyAsync(List<(string Key, long Size)> keys, CancellationToken token)
    {
        foreach (var batch in keys.Chunk(1000))
            await _client.DeleteObjectsAsync(new DeleteObjectsRequest
            {
                BucketName = _bucket,
                Objects = [.. batch.Select(k => new KeyVersion { Key = k.Key })]
            }, token);
    }

    /// <summary>Copies an object inside the bucket: in one request up to 5 GB, else in parts.</summary>
    private async Task CopyObjectAsync(string source, string target, long size, CancellationToken token, string? contentType = null)
    {
        if (size <= MaximumCopy)
        {
            var request = new CopyObjectRequest { SourceBucket = _bucket, SourceKey = source, DestinationBucket = _bucket, DestinationKey = target };
            if (contentType != null)
            {
                request.ContentType = contentType;
                request.MetadataDirective = S3MetadataDirective.REPLACE;
            }
            await _client.CopyObjectAsync(request, token);
            return;
        }
        var upload = await _client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = _bucket, Key = target, ContentType = contentType }, token);
        try
        {
            List<PartETag> parts = [];
            for (long first = 0; first < size; first += CopyPart)
            {
                var copied = await _client.CopyPartAsync(new CopyPartRequest
                {
                    SourceBucket = _bucket, SourceKey = source, DestinationBucket = _bucket, DestinationKey = target, UploadId = upload.UploadId,
                    PartNumber = parts.Count + 1, FirstByte = first, LastByte = Math.Min(first + CopyPart, size) - 1
                }, token);
                parts.Add(new PartETag(parts.Count + 1, copied.ETag));
            }
            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = _bucket, Key = target, UploadId = upload.UploadId, PartETags = parts }, token);
        }
        catch
        {
            await AbortQuietlyAsync(target, upload.UploadId);
            throw;
        }
    }

    private static void CheckLength(StorageWriteOptions? options, long length, string name)
    {
        if (options?.Length is { } expected && expected != length)
            throw new FileStorageException($"{name} was {length} bytes, not the {expected} it was said to be, so it wasn't kept.");
    }

    /// <summary>Whether a name can be a file's or folder's here: not empty, no slashes or control characters, not <c>.</c>, <c>..</c> or the working folder, and short enough.</summary>
    public static bool ValidName(string? name)
        => !string.IsNullOrEmpty(name) && name is not ("." or ".." or WorkingFolder) && name.Length <= 255
           && name.IndexOfAny(['/', '\\']) < 0 && !name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(name) <= 1024;

    private static string CheckName(string name)
        => ValidName(name) ? name : throw new FileStorageException($"'{name}' can't be a file or folder name here: no slashes or control characters, and not '.' or '..'.");

    private static string NameOf(string key) => key[(key.TrimEnd('/').LastIndexOf('/') + 1)..].TrimEnd('/');

    /// <summary>A key's id: its path from the storage's prefix.</summary>
    private string IdOf(string key) => "/" + key[_prefix.Length..].TrimEnd('/');

    private StorageEntry FolderEntry(string prefix)
    {
        var id = IdOf(prefix);
        return new StorageEntry { Id = id, Path = id, Name = NameOf(prefix), IsFolder = true };
    }

    private StorageEntry FileEntry(string key, long size, DateTime? modified, string? etag, string? contentType, string? storageClass)
    {
        var id = IdOf(key);
        Dictionary<string, string> properties = [];
        if (!string.IsNullOrEmpty(storageClass))
            properties[StorageClassProperty] = storageClass;
        var at = modified is { } value ? value.ToUniversalTime() : (DateTime?)null;
        return new StorageEntry
        {
            Id = id,
            Path = id,
            Name = NameOf(key),
            Size = size,
            ContentType = contentType,
            CreatedAt = at,
            ModifiedAt = at,
            ETag = etag?.Trim('"'),
            Properties = properties
        };
    }
    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _client.Dispose();
        _bucketReady.Dispose();
    }
}
