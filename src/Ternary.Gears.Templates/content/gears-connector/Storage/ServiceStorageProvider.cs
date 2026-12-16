using MyConnector.Functions;
using Ternary.Data;

namespace MyConnector.Storage;

/// <summary>
/// The service's files through Gears' storage contract. It does the basic operations (list, get,
/// read, write, delete). What else the service can do is a <see cref="StorageCapabilities"/> flag
/// and its member: folders, moving and copying on the service, a change feed (so scans read only
/// what changed), resumable uploads (<see cref="IStorageUploads"/>) for large files.
/// </summary>
/// <param name="client">The service's calls.</param>
/// <param name="root">The folder the storage keeps to; null for the top.</param>
public sealed class ServiceStorageProvider(ServiceClient client, string? root) : IStorageProvider, IDisposable
{
    /// <inheritdoc/>
    public string Kind => ServiceStorage.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.None;

    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        var page = await client.ListAsync(string.IsNullOrEmpty(folder) ? root : folder, cursor, token);
        return new StoragePage([.. page.Items.Select(Entry)], page.Next);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
        => await client.FindAsync(id, token) is { } item ? Entry(item) : null;

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        if (range is not null)
            throw new StorageNotSupportedException("MyConnector reads whole files: set RangeReads when the service reads a byte range.");
        return await client.DownloadAsync(entry.Id, token);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
        => Entry(await client.UploadAsync(string.IsNullOrEmpty(folder) ? root : folder, name, content, options?.ContentType, options?.Overwrite ?? false, token));

    /// <inheritdoc/>
    public Task DeleteAsync(StorageEntry entry, CancellationToken token = default) => client.DeleteAsync(entry.Id, token);

    /// <inheritdoc/>
    public Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
        => throw new StorageNotSupportedException("MyConnector storages have no folders of their own yet.");

    /// <inheritdoc/>
    public Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
        => throw new StorageNotSupportedException("MyConnector doesn't move files itself yet: Gears copies and deletes them.");

    /// <inheritdoc/>
    public Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
        => throw new StorageNotSupportedException("MyConnector doesn't copy files itself yet: Gears reads and writes them.");

    /// <inheritdoc/>
    public Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => throw new StorageNotSupportedException("MyConnector has no change feed yet: scans walk its folders.");

    /// <inheritdoc/>
    public void Dispose() => client.Dispose();

    private static StorageEntry Entry(ServiceItem item) => new()
    {
        Id = item.Id,
        Path = item.Folder is null ? item.Name : $"{item.Folder}/{item.Name}",
        Name = item.Name,
        IsFolder = item.IsFolder,
        Size = item.Size,
        ContentType = item.ContentType,
        ModifiedAt = item.Modified,
        ETag = item.ETag
    };
}
