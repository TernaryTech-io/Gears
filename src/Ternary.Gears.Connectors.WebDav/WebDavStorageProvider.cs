using System.Globalization;
using Ternary.Data;

namespace Ternary.Gears.Connectors.WebDav;

/// <summary>
/// A folder on a WebDAV server as a storage. It keeps to <see cref="PathStorageProvider"/>'s
/// rules: entry ids are paths from the storage's folder, <c>/</c>-separated; names are what
/// Windows and Linux both accept; writes go to a hidden working file beside the target
/// (<c>.~{id}.gears-upload</c>) that's moved into place when complete; a file's ETag is the
/// server's; and writes give a SHA-256, which the server doesn't keep.
/// </summary>
/// <remarks>Listing pages are offsets into the folder sorted by name. Moves and copies happen on the server.</remarks>
public sealed class WebDavStorageProvider : IStorageProvider, IDisposable
{
    private readonly WebDavClient _client;
    private readonly IReadOnlyList<string> _folder;
    private readonly bool _create;
    private readonly SemaphoreSlim _checking = new(1, 1);
    private bool _checked;

    /// <summary>A storage over <paramref name="location"/>, signed in with <paramref name="credentials"/>. Nothing's sent until it's used.</summary>
    public WebDavStorageProvider(IWebDavCredentials credentials, WebDavLocation location)
        : this(new WebDavClient(credentials), location)
    {
    }

    internal WebDavStorageProvider(WebDavClient client, WebDavLocation location)
    {
        _client = client;
        _folder = WebDavLocation.Segments(location.Folder);
        _create = location.CreateFolder;
    }

    /// <inheritdoc/>
    public string Kind => WebDavConnector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.ServerCopy | StorageCapabilities.RangeReads;

    #region Reading

    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        var skip = Skip(cursor);
        var id = FolderId(folder);
        await ReadyAsync(token);
        var listing = await _client.PropfindAsync(Address(id, folder: true), children: true, token);
        if (listing is not { Item.IsFolder: true })
            throw new FileStorageException($"There's no folder {folder}.");
        var page = listing.Children.Where(Listed).OrderBy(i => i.Name, StringComparer.Ordinal).Skip(skip).Take(pageSize + 1).Select(i => Entry(id, i)).ToList();
        var more = page.Count > pageSize;
        return new StoragePage([.. page.Take(pageSize)], more ? (skip + pageSize).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (id is "" or "/" || !TrySegments(id, out _))
            return null;
        await ReadyAsync(token);
        var item = await FindAsync(id, token);
        return item is null || !Listed(item) ? null : Entry(ParentId(id), item);
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        await ReadyAsync(token);
        long offset = 0;
        long? length = null;
        if (range is { } part && (part.Offset != 0 || part.Length is not null))
        {
            if (entry.Size is { } size)
            {
                (offset, var count) = StorageStreams.Clamp(size, part.Offset, part.Length);
                if (count == 0)
                    return new MemoryStream([], writable: false);
                length = count;
            }
            else
                (offset, length) = (part.Offset, part.Length);
        }
        return await _client.GetAsync(Address(entry.Id, folder: false), offset, length, token);
    }

    #endregion

    #region Writing

    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        token.ThrowIfCancellationRequested();
        PathStorageProvider.CheckName(name);
        var folderId = FolderId(folder);
        await ReadyAsync(token);
        await RequireFolderAsync(folderId, folder, token);
        var id = folderId + "/" + name;
        var overwrite = options?.Overwrite == true;
        if (await FindAsync(id, token) is { } taken && (taken.IsFolder || !overwrite))
            throw new FileStorageException($"{name} is already there.");

        var working = WorkingAddress(folderId, folder: false);
        var kept = false;
        try
        {
            string hash;
            long written;
            using (var hashing = new Sha256ReadStream(content))
            {
                await _client.PutAsync(working, hashing, options?.Length, token);
                hash = hashing.Sha256;
                written = hashing.BytesRead;
            }
            if (options?.Length is { } expected && expected != written)
                throw new FileStorageException($"{name} was {written} bytes, not the {expected} it was said to be, so it wasn't kept.");
            token.ThrowIfCancellationRequested();
            // Moved into place: a reader never sees half a file.
            if (!await _client.MoveAsync(working, Address(id, folder: false), replace: overwrite, CancellationToken.None))
                throw new FileStorageException($"{name} is already there.");
            kept = true;
            var item = await FindAsync(id, CancellationToken.None) ?? throw new FileStorageException($"{name} was written, but isn't there now.");
            return Entry(folderId, item) with { Hash = new StorageHash(StorageHash.Sha256, hash), ContentType = options?.ContentType ?? item.ContentType };
        }
        finally
        {
            if (!kept)
                try
                {
                    await _client.DeleteAsync(working, CancellationToken.None);
                }
                catch (FileStorageException)
                {
                }
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        PathStorageProvider.CheckName(name);
        var folderId = FolderId(folder);
        await ReadyAsync(token);
        await RequireFolderAsync(folderId, folder, token);
        var id = folderId + "/" + name;
        if (await FindAsync(id, token) is not null || !await _client.MakeFolderAsync(Address(id, folder: true), token))
            throw new FileStorageException($"{name} is already there.");
        var item = await FindAsync(id, token) ?? throw new FileStorageException($"{name} was made, but isn't there now.");
        return Entry(folderId, item);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        if (entry.Id is "" or "/")
            throw new FileStorageException("The storage's folder can't be deleted.");
        if (!TrySegments(entry.Id, out _))
            return;
        await ReadyAsync(token);
        if (await FindAsync(entry.Id, token) is { } item)
            await _client.DeleteAsync(Address(entry.Id, item.IsFolder), token);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        await ReadyAsync(token);
        var item = await FindAsync(entry.Id, token) ?? throw new FileStorageException($"{entry.Id} is gone.");
        var folderId = FolderId(folder);
        var newName = PathStorageProvider.CheckName(name ?? item.Name);
        await RequireFolderAsync(folderId, folder, token);
        var target = folderId + "/" + newName;
        var source = Resolve(entry.Id);
        if (string.Equals(source, Resolve(target), StringComparison.Ordinal))
            return Entry(folderId, item);
        if (item.IsFolder && Resolve(target).StartsWith(source + "/", StringComparison.Ordinal))
            throw new FileStorageException($"{entry.Id} can't go inside itself.");
        var caseOnly = string.Equals(source, Resolve(target), StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && await FindAsync(target, token) is not null)
            throw new FileStorageException($"{newName} is already there.");
        var from = Address(entry.Id, item.IsFolder);
        if (caseOnly)
        {
            // Through a working name, for a server that ignores case and so sees one entry.
            var step = WorkingAddress(folderId, item.IsFolder);
            if (!await _client.MoveAsync(from, step, replace: false, token))
                throw new FileStorageException($"{newName} is already there.");
            from = step;
        }
        if (!await _client.MoveAsync(from, Address(target, item.IsFolder), replace: false, token))
            throw new FileStorageException($"{newName} is already there.");
        var moved = await FindAsync(target, token) ?? throw new FileStorageException($"{newName} was moved, but isn't there now.");
        return Entry(folderId, moved);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        await ReadyAsync(token);
        var item = await FindAsync(entry.Id, token) ?? throw new FileStorageException($"{entry.Id} is gone.");
        var folderId = FolderId(folder);
        var newName = PathStorageProvider.CheckName(name ?? item.Name);
        await RequireFolderAsync(folderId, folder, token);
        var target = folderId + "/" + newName;
        if (item.IsFolder && (Resolve(target) + "/").StartsWith(Resolve(entry.Id) + "/", StringComparison.Ordinal))
            throw new FileStorageException($"{entry.Id} can't be copied inside itself.");
        if (await FindAsync(target, token) is not null || !await _client.CopyAsync(Address(entry.Id, item.IsFolder), Address(target, item.IsFolder), token))
            throw new FileStorageException($"{newName} is already there.");
        var copied = await FindAsync(target, token) ?? throw new FileStorageException($"{newName} was copied, but isn't there now.");
        return Entry(folderId, copied);
    }

    /// <inheritdoc/>
    public Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => throw new StorageNotSupportedException("A WebDAV storage has no change feed: it's walked (StorageChanges.Compare).");

    #endregion

    #region The folder

    /// <summary>Checks the storage's folder is there, making it when it's to be made, once.</summary>
    private async Task ReadyAsync(CancellationToken token)
    {
        if (_checked)
            return;
        await _checking.WaitAsync(token);
        try
        {
            if (_checked)
                return;
            if (!await EnsureFolderAsync(_client, _folder, _create, token)
                && (await _client.PropfindAsync(_client.At(_folder, folder: true), children: false, token))?.Item is not { IsFolder: true })
                throw new FileStorageException($"There's no folder {string.Join('/', _folder)} on {_client.Host}.");
            _checked = true;
        }
        finally
        {
            _checking.Release();
        }
    }

    /// <summary>Makes the folder <paramref name="segments"/> name and the folders above it that aren't there, when <paramref name="create"/>. Returns whether it made any.</summary>
    internal static async Task<bool> EnsureFolderAsync(WebDavClient client, IReadOnlyList<string> segments, bool create, CancellationToken token)
    {
        if ((await client.PropfindAsync(client.At(segments, folder: true), children: false, token))?.Item is { } there)
            return there.IsFolder ? false : throw new FileStorageException($"{string.Join('/', segments)} is a file, not a folder.");
        if (!create)
            return false;
        var made = false;
        for (var depth = 1; depth <= segments.Count; depth++)
        {
            var address = client.At(segments.Take(depth), folder: true);
            var item = (await client.PropfindAsync(address, children: false, token))?.Item;
            if (item is { IsFolder: true })
                continue;
            if (item is not null)
                throw new FileStorageException($"{string.Join('/', segments.Take(depth))} is a file, not a folder.");
            made |= await client.MakeFolderAsync(address, token);
        }
        return made;
    }

    private async Task<DavItem?> FindAsync(string id, CancellationToken token)
        => (await _client.PropfindAsync(Address(id, folder: false), children: false, token))?.Item;

    private async Task RequireFolderAsync(string folderId, string? folder, CancellationToken token)
    {
        if (folderId.Length > 0 && await FindAsync(folderId, token) is not { IsFolder: true })
            throw new FileStorageException($"There's no folder {folder}.");
    }

    #endregion

    #region Ids and paths

    private static string FolderId(string? folder) => string.IsNullOrEmpty(folder) || folder == "/" ? "" : folder;

    private static string ParentId(string id)
    {
        var at = id.LastIndexOf('/');
        return at <= 0 ? "" : id[..at];
    }

    private static bool TrySegments(string? id, out string[] segments)
    {
        segments = [];
        if (string.IsNullOrEmpty(id) || id == "/")
            return true;
        if (id[0] != '/')
            return false;
        segments = id[1..].Split('/');
        return segments.All(PathStorageProvider.ValidName);
    }

    /// <summary>An id's path from the server's address, for comparing.</summary>
    private string Resolve(string id)
        => TrySegments(id, out var segments)
            ? string.Join('/', _folder.Concat(segments))
            : throw new FileStorageException($"'{id}' isn't a path in this storage (paths start with '/', with no '..').");

    /// <summary>An id's address on the server.</summary>
    private Uri Address(string? id, bool folder)
        => TrySegments(id, out var segments)
            ? _client.At(_folder.Concat(segments), folder)
            : throw new FileStorageException($"'{id}' isn't a path in this storage (paths start with '/', with no '..').");

    /// <summary>A new working name's address in a folder (<c>.~{id}.gears-upload</c>, which isn't a name an entry may have).</summary>
    private Uri WorkingAddress(string folderId, bool folder)
        => TrySegments(folderId, out var segments)
            ? _client.At([.. _folder, .. segments, $".~{Guid.NewGuid():N}{PathStorageProvider.WorkingSuffix}"], folder)
            : throw new FileStorageException($"'{folderId}' isn't a path in this storage (paths start with '/', with no '..').");

    private static int Skip(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
            return 0;
        return int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var skip)
            ? skip
            : throw new ArgumentException($"'{cursor}' isn't a cursor this listing gave.", nameof(cursor));
    }

    /// <summary>Whether an entry is listed: not a working file.</summary>
    private static bool Listed(DavItem item)
        => !(item.Name.StartsWith(".~", StringComparison.Ordinal) && item.Name.EndsWith(PathStorageProvider.WorkingSuffix, StringComparison.Ordinal));

    private static StorageEntry Entry(string folderId, DavItem item)
    {
        var id = folderId + "/" + item.Name;
        return new StorageEntry
        {
            Id = id,
            Path = id,
            Name = item.Name,
            IsFolder = item.IsFolder,
            Size = item.IsFolder ? null : item.Size,
            ModifiedAt = item.ModifiedAt?.UtcDateTime,
            ContentType = item.ContentType,
            ETag = item.IsFolder ? null : item.ETag ?? string.Create(CultureInfo.InvariantCulture, $"{item.Size ?? 0:x}-{item.ModifiedAt?.UtcTicks ?? 0:x}")
        };
    }

    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _client.Dispose();
        _checking.Dispose();
    }
}
