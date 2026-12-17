using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Ternary.Data;

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>
/// A OneDrive or a SharePoint document library (its root, or a folder in it) as a storage.
/// Entries' ids are Graph's item ids, which stay the same when an item moves; their paths are
/// worked out from their folders, up to the storage's folder.
/// </summary>
/// <remarks>
/// <para>
/// OneDrive and SharePoint compare names ignoring case: a write, move or copy onto a name that's
/// taken in any case is refused (or, for a write with Overwrite, replaces that file, which keeps
/// its id).
/// </para>
/// <para>
/// Packages (OneNote notebooks) are left out. Deleting moves to the recycle bin unless the
/// location says to delete for good; what's in the recycle bin is gone, as far as the storage
/// is concerned.
/// </para>
/// <para>
/// Writing with properties sets the SharePoint columns of those names, which must be in the
/// library; a personal OneDrive has none.
/// </para>
/// </remarks>
public sealed class GraphStorageProvider : IStorageProvider, IDisposable
{
    /// <summary>The property holding an entry's page in OneDrive or SharePoint.</summary>
    public const string WebUrlProperty = "webUrl";

    /// <summary>The property holding an entry's drive id, which the nodes take.</summary>
    public const string DriveIdProperty = "driveId";

    /// <summary>The name of OneDrive's and SharePoint's own hash (Base64), in <see cref="StorageEntry.Hash"/>.</summary>
    public const string QuickXorHash = "quickxor";

    private readonly GraphClient _client;
    private readonly GraphLocation _location;
    private readonly bool _app;
    private readonly bool _personal;
    private readonly ConcurrentDictionary<string, (string Name, string? Parent)> _folders = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _ready = new(1, 1);
    private string? _driveId;
    private string? _root;

    /// <summary>A storage over a OneDrive or SharePoint location.</summary>
    /// <param name="client">The client, signed in; the storage disposes it.</param>
    /// <param name="location">The drive and folder.</param>
    /// <param name="app">Whether the credential is an app (which has no OneDrive of its own), for messages.</param>
    /// <param name="personal">Whether the credential is a personal account's sign-in (which has no SharePoint), for messages.</param>
    public GraphStorageProvider(GraphClient client, GraphLocation location, bool app = false, bool personal = false)
    {
        _client = client;
        _location = location;
        _app = app;
        _personal = personal;
    }

    /// <inheritdoc/>
    public string Kind => Microsoft365Connector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.ServerCopy | StorageCapabilities.Changes | StorageCapabilities.ProviderMetadata | StorageCapabilities.RangeReads;

    /// <summary>The Graph client.</summary>
    public GraphClient Client => _client;

    #region Reading
    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        return await GuardAsync(async () =>
        {
            var (folderId, folderPath) = await FolderAsync(folder, token);
            var page = await _client.ChildrenAsync(_driveId!, folderId, cursor, Math.Min(pageSize, 1000), token);
            List<StorageEntry> entries = [];
            foreach (var item in page.Value.Where(Listed))
            {
                if (item.IsFolder)
                    _folders[item.Id] = (item.Name, folderId);
                entries.Add(Entry(item, $"{folderPath}/{item.Name}"));
            }
            return new StoragePage(entries, page.NextLink);
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (!GraphClient.ValidId(id))
            return null;
        return await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (id == _root)
                return null;
            var item = await _client.GetAsync(_driveId!, id, token);
            if (item is null || !Listed(item))
                return null;
            var path = await PathOfAsync(item, token);
            return path is null ? null : Entry(item, path);
        });
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        var item = await GuardAsync(() => LiveAsync(entry.Id, token));
        if (item.IsFolder)
            throw new FileStorageException($"{item.Name} is a folder: it has no content.");
        var total = item.Size ?? 0;
        if (range is { } wanted)
        {
            var (start, length) = StorageStreams.Clamp(total, wanted.Offset, wanted.Length);
            if (length == 0)
                return new MemoryStream([], writable: false);
            if (start != 0 || length != total)
                return await GuardAsync(() => _client.DownloadAsync(_driveId!, item.Id, start, length, token: token));
        }
        if (total == 0)
            return new MemoryStream([], writable: false);
        var stream = await GuardAsync(() => _client.DownloadAsync(_driveId!, item.Id, token: token));
        return item.File?.Hashes?.Sha256Hash is { Length: 64 } sha256
            ? StorageStreams.VerifySha256(stream, sha256.ToLowerInvariant(), total, item.Name)
            : stream;
    }
    #endregion

    #region Writing
    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
    {
        CheckName(name);
        var (folderId, folderPath) = await GuardAsync(() => FolderAsync(folder, token));
        var taken = await GuardAsync(() => _client.ChildAsync(_driveId!, folderId, name, token));
        if (taken != null)
        {
            if (options?.Overwrite != true)
                throw new FileStorageException($"{taken.Name} is already there.");
            if (!taken.IsFile)
                throw new FileStorageException($"{taken.Name} is {(taken.IsFolder ? "a folder" : "a package, such as a OneNote notebook")}: it can't be replaced with content.");
        }
        var written = await GuardAsync(() => _client.UploadAsync(_driveId!, folderId, taken?.Name ?? name, content, options?.Length, taken != null, token));
        if (options?.Properties is { Count: > 0 } properties)
        {
            var fields = new JsonObject();
            foreach (var (key, value) in properties)
                fields[key] = value;
            try
            {
                await _client.SetFieldsAsync(_driveId!, written.Id, fields, token);
            }
            catch (GraphException e)
            {
                if (taken is null)
                    await GuardAsync(async () => { await _client.TakeBackAsync(_driveId!, written.Id, CancellationToken.None); return true; });
                throw new FileStorageException($"{name} wasn't kept: its SharePoint columns ({string.Join(", ", properties.Keys)}) couldn't be set. "
                    + $"They must be columns of the library; a personal OneDrive has none. ({e.Message})", e);
            }
        }
        return Entry(written, $"{folderPath}/{written.Name}");
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        CheckName(name);
        return await GuardAsync(async () =>
        {
            var (folderId, folderPath) = await FolderAsync(folder, token);
            if (await _client.ChildAsync(_driveId!, folderId, name, token) is { } there)
                throw new FileStorageException($"{there.Name} is already there.");
            var made = await _client.CreateFolderAsync(_driveId!, folderId, name, token);
            _folders[made.Id] = (made.Name, folderId);
            return Entry(made, $"{folderPath}/{made.Name}");
        });
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (entry.Id == _root)
                throw new FileStorageException("The storage's folder can't be deleted.");
            if (!GraphClient.ValidId(entry.Id) || await _client.GetAsync(_driveId!, entry.Id, token) is not { } item || item.Root != null)
                return true;
            if (await PathOfAsync(item, token) is null)
                throw new FileStorageException($"{entry.Id} isn't in this storage.");
            if (_location.DeletePermanently)
                await _client.DeleteForGoodAsync(_driveId!, item.Id, token);
            else
                await _client.DeleteAsync(_driveId!, item.Id, token);
            _folders.TryRemove(item.Id, out _);
            return true;
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        if (name != null)
            CheckName(name);
        return await GuardAsync(async () =>
        {
            var item = await LiveAsync(entry.Id, token);
            var (folderId, folderPath) = await FolderAsync(folder, token);
            var newName = name ?? item.Name;
            var current = item.ParentReference?.Id;
            if (current == folderId && newName == item.Name)
                return Entry(item, $"{folderPath}/{item.Name}");
            if (item.IsFolder && await WithinAsync(folderId, item.Id, token))
                throw new FileStorageException($"{item.Name} can't go inside itself.");
            if (await _client.ChildAsync(_driveId!, folderId, newName, token) is { } there && there.Id != item.Id)
                throw new FileStorageException($"{there.Name} is already there.");
            var changes = new JsonObject();
            if (newName != item.Name)
                changes["name"] = newName;
            if (current != folderId)
                changes["parentReference"] = new JsonObject { ["id"] = folderId };
            var moved = await _client.UpdateAsync(_driveId!, item.Id, changes, token);
            if (moved.IsFolder)
                _folders[moved.Id] = (moved.Name, folderId);
            return Entry(moved, $"{folderPath}/{moved.Name}");
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        if (name != null)
            CheckName(name);
        return await GuardAsync(async () =>
        {
            var item = await LiveAsync(entry.Id, token);
            var (folderId, folderPath) = await FolderAsync(folder, token);
            var newName = name ?? item.Name;
            if (item.IsFolder && await WithinAsync(folderId, item.Id, token))
                throw new FileStorageException($"{item.Name} can't be copied inside itself.");
            if (await _client.ChildAsync(_driveId!, folderId, newName, token) is { } there)
                throw new FileStorageException($"{there.Name} is already there.");
            var copy = await _client.CopyAsync(_driveId!, item.Id, folderId, newName, token);
            if (copy.IsFolder)
                _folders[copy.Id] = (copy.Name, folderId);
            return Entry(copy, $"{folderPath}/{copy.Name}");
        });
    }
    #endregion

    #region Changes
    /// <inheritdoc/>
    /// <remarks>
    /// The feed is the drive's delta, which business drives give only from their root: what's
    /// under the storage's folder comes as Changed (Graph doesn't say what's new), and what's gone,
    /// in the recycle bin, or outside the folder (moved out, or never in it) as Removed, which a
    /// catalog that doesn't have it passes over.
    /// </remarks>
    public async Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (string.IsNullOrEmpty(since))
            {
                var start = await _client.DeltaAsync(_driveId!, null, token);
                var link = start.DeltaLink ?? start.NextLink ?? throw new FileStorageException("Microsoft Graph's delta gave no token to start from.");
                return new StorageChangeSet([], link, false);
            }
            GraphPage<GraphItem> page;
            try
            {
                page = await _client.DeltaAsync(_driveId!, since, token);
            }
            catch (GraphException e) when (e.Status == HttpStatusCode.Gone)
            {
                throw new FileStorageException("Microsoft Graph's change token has expired: the storage has to be scanned again.", e);
            }
            List<StorageChange> changes = [];
            foreach (var item in page.Value)
            {
                if (item.Root != null || item.Id == _root)
                    continue;
                if (item.Deleted != null || !Listed(item))
                {
                    _folders.TryRemove(item.Id, out _);
                    changes.Add(new StorageChange(StorageChangeKind.Removed, item.Id, null));
                    continue;
                }
                if (item.IsFolder)
                    _folders[item.Id] = (item.Name, item.ParentReference?.Id);
                var path = await PathOfAsync(item, token);
                changes.Add(path is null
                    ? new StorageChange(StorageChangeKind.Removed, item.Id, null)
                    : new StorageChange(StorageChangeKind.Changed, item.Id, Entry(item, path)));
            }
            var next = page.NextLink ?? page.DeltaLink ?? throw new FileStorageException("Microsoft Graph's delta gave no token to go on with.");
            return new StorageChangeSet(changes, next, page.NextLink != null);
        });
    #endregion

    #region Helpers
    /// <summary>Finds the drive and the storage's folder, once.</summary>
    private async Task ReadyAsync(CancellationToken token)
    {
        if (_root != null)
            return;
        await _ready.WaitAsync(token);
        try
        {
            if (_root != null)
                return;
            var drive = await FindDriveAsync(token);
            string root;
            if (!string.IsNullOrWhiteSpace(_location.Folder))
            {
                var folderId = _location.Folder.Trim();
                var folder = await _client.GetAsync(drive, folderId, token)
                    ?? throw new FileStorageException($"The drive has no folder {folderId}, or the credential can't see it.");
                if (!folder.IsFolder)
                    throw new FileStorageException($"{folder.Name} ({folder.Id}) isn't a folder.");
                root = folder.Id;
            }
            else
                root = (await _client.RootAsync(drive, token)).Id;
            _folders[root] = ("", null);
            _driveId = drive;
            _root = root;
        }
        finally
        {
            _ready.Release();
        }
    }

    /// <summary>The drive's id: the location's library, else the site's Documents; or the user's OneDrive (a library left from SharePoint is ignored).</summary>
    private async Task<string> FindDriveAsync(CancellationToken token)
    {
        if (_location.Where == MicrosoftDriveSource.SharePoint && !string.IsNullOrWhiteSpace(_location.Drive))
        {
            var id = _location.Drive.Trim();
            return (await _client.DriveAsync(id, token))?.Id
                ?? throw new FileStorageException($"There's no drive {id}, or the credential can't see it.");
        }
        if (_location.Where == MicrosoftDriveSource.SharePoint)
        {
            if (_personal)
                throw new FileStorageException(PickerForm.PersonalHasNoSharePoint);
            if (string.IsNullOrWhiteSpace(_location.Site))
                throw new FileStorageException("Name the SharePoint site: pick it, or paste its address.");
            var site = await _client.SiteAsync(_location.Site, token)
                ?? throw new FileStorageException($"SharePoint has no site {_location.Site.Trim()}, or the credential can't see it.");
            return (await _client.DefaultDriveAsync($"sites/{site.Id}", token))?.Id
                ?? throw new FileStorageException($"{site.DisplayName ?? site.Id} has no Documents library: pick one of its libraries.");
        }
        if (_app && string.IsNullOrWhiteSpace(_location.User))
            throw new FileStorageException("An app has no OneDrive of its own: give the user whose OneDrive it is, by email.");
        return (await _client.DefaultDriveAsync(GraphClient.UserPath(_location.User), token))?.Id
            ?? throw new FileStorageException(string.IsNullOrWhiteSpace(_location.User)
                ? "The signed-in person has no OneDrive."
                : $"{_location.User.Trim()} has no OneDrive, or the credential can't see it.");
    }

    /// <summary>A folder of the storage, by id (null for its own), with its path ("" for its own).</summary>
    private async Task<(string Id, string Path)> FolderAsync(string? folder, CancellationToken token)
    {
        await ReadyAsync(token);
        if (string.IsNullOrEmpty(folder) || folder == _root)
            return (_root!, "");
        var path = GraphClient.ValidId(folder) ? await FolderPathAsync(folder, token) : null;
        return path is null ? throw new FileStorageException($"There's no folder {folder}.") : (folder, path);
    }

    /// <summary>A folder's path from the storage's folder ("" for it), or null when it isn't in it (or isn't a folder, or is gone).</summary>
    private async Task<string?> FolderPathAsync(string id, CancellationToken token)
    {
        await ReadyAsync(token);
        List<string> names = [];
        var current = id;
        for (var depth = 0; depth < 200; depth++)
        {
            if (current == _root)
            {
                names.Reverse();
                return names.Count == 0 ? "" : "/" + string.Join('/', names);
            }
            if (!_folders.TryGetValue(current, out var known))
            {
                var folder = await _client.GetAsync(_driveId!, current, token);
                if (folder is null || !folder.IsFolder)
                    return null;
                known = (folder.Name, folder.Root != null ? null : folder.ParentReference?.Id);
                _folders[current] = known;
            }
            if (known.Parent is null)
                return null;
            names.Add(known.Name);
            current = known.Parent;
        }
        return null;
    }

    /// <summary>An item's path in the storage, or null when it isn't in it.</summary>
    private async Task<string?> PathOfAsync(GraphItem item, CancellationToken token)
    {
        if (item.ParentReference?.Id is not { } parent)
            return null;
        var folder = await FolderPathAsync(parent, token);
        return folder is null ? null : $"{folder}/{item.Name}";
    }

    /// <summary>Whether <paramref name="folderId"/> is <paramref name="ancestorId"/> or inside it.</summary>
    private async Task<bool> WithinAsync(string folderId, string ancestorId, CancellationToken token)
    {
        var current = folderId;
        for (var depth = 0; depth < 200 && current != _root; depth++)
        {
            if (current == ancestorId)
                return true;
            if (await FolderPathAsync(current, token) is null || !_folders.TryGetValue(current, out var known) || known.Parent is null)
                return false;
            current = known.Parent;
        }
        return false;
    }

    /// <summary>An item of the storage that's there.</summary>
    private async Task<GraphItem> LiveAsync(string id, CancellationToken token)
    {
        await ReadyAsync(token);
        if (id == _root)
            throw new FileStorageException("That's the storage's own folder.");
        var item = (GraphClient.ValidId(id) ? await _client.GetAsync(_driveId!, id, token) : null) is { } found && Listed(found) ? found
            : throw new FileStorageException($"{id} is gone.");
        if (await PathOfAsync(item, token) is null)
            throw new FileStorageException($"{item.Name} isn't in this storage.");
        return item;
    }

    /// <summary>Whether the storage shows an item: folders and files, not packages (OneNote notebooks).</summary>
    private static bool Listed(GraphItem item) => item.Root is null && (item.IsFolder || item.IsFile);

    private StorageEntry Entry(GraphItem item, string path)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal);
        if (item.WebUrl is { } link)
            properties[WebUrlProperty] = link;
        if ((item.ParentReference?.DriveId ?? _driveId) is { } drive)
            properties[DriveIdProperty] = drive;
        var hashes = item.File?.Hashes;
        return new StorageEntry
        {
            Id = item.Id,
            Path = path,
            Name = item.Name,
            IsFolder = item.IsFolder,
            Size = item.IsFolder ? null : item.Size ?? 0,
            ContentType = item.IsFolder ? null : item.File?.MimeType,
            CreatedAt = item.CreatedDateTime?.UtcDateTime,
            ModifiedAt = item.LastModifiedDateTime?.UtcDateTime,
            CreatedBy = item.CreatedBy?.Who,
            ModifiedBy = item.LastModifiedBy?.Who,
            ETag = item.IsFolder ? null : item.CTag ?? item.ETag,
            Hash = hashes?.Sha256Hash is { Length: 64 } sha256 ? new StorageHash(StorageHash.Sha256, sha256.ToLowerInvariant())
                : hashes?.QuickXorHash is { Length: > 0 } quick ? new StorageHash(QuickXorHash, quick)
                : hashes?.Sha1Hash is { Length: > 0 } sha1 ? new StorageHash("sha1", sha1.ToLowerInvariant()) : null,
            Properties = properties
        };
    }

    /// <summary>
    /// Whether a name can be a file's or folder's in OneDrive and SharePoint: none of
    /// <c>" * : &lt; &gt; ? / \ |</c> or control characters, no space at either end, and not
    /// <c>.</c> or <c>..</c>.
    /// </summary>
    public static bool ValidName(string? name)
        => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.Length <= 400 && name.Trim() == name
            && !name.Any(c => c is '"' or '*' or ':' or '<' or '>' or '?' or '/' or '\\' or '|' || char.IsControl(c));

    private static void CheckName(string name)
    {
        if (!ValidName(name))
            throw new FileStorageException($"'{name}' can't be a file or folder name in OneDrive or SharePoint: none of \" * : < > ? / \\ |, no space at either end, and not '.' or '..'.");
    }

    /// <summary>Graph's refusals (and not answering) as <see cref="FileStorageException"/>s.</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (GraphException e)
        {
            throw new FileStorageException(e.Message, e);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        {
            throw new FileStorageException($"Microsoft Graph couldn't be reached: {e.Message}", e);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException)
        {
            throw new FileStorageException(e.Message, e);
        }
    }
    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _client.Dispose();
        _ready.Dispose();
    }
}
