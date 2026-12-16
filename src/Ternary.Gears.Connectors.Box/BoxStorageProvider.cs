using System.Globalization;
using Ternary.Data;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Connectors.Box;

/// <summary>
/// A Box folder (or All Files) as a storage. Entries' ids are Box's file and folder ids, which
/// stay the same when an item moves; their paths come from the folders Box says are above them,
/// up to the storage's folder.
/// </summary>
/// <remarks>
/// <para>
/// Box compares names ignoring case: a write, move or copy onto a name that's taken in any case
/// is refused (or, for a write with Overwrite, makes a new version of that file, which keeps its
/// id and name).
/// </para>
/// <para>
/// Web links (bookmarks) are left out. Deleting moves to the trash unless the location says to
/// delete for good; what's in the trash is gone, as far as the storage is concerned.
/// </para>
/// <para>
/// Writing with properties sets them in the item's free-form metadata (<c>global</c>
/// <c>properties</c>), and entries carry what's there. Box ids name a file or a folder: an id
/// alone is looked up as a file first.
/// </para>
/// </remarks>
public sealed class BoxStorageProvider : IStorageProvider, IDisposable
{
    /// <summary>The property holding an entry's page in Box, when the storage talks to Box itself.</summary>
    public const string WebUrlProperty = "webUrl";

    /// <summary>The name of Box's hash (SHA-1, as hex), in <see cref="StorageEntry.Hash"/>.</summary>
    public const string Sha1 = "sha1";

    /// <summary>The metadata scope and template properties go to: Box's free-form one.</summary>
    public const string PropertiesScope = "global", PropertiesTemplate = "properties";


    private readonly BoxClient _client;
    private readonly BoxLocation _location;
    private readonly string _root;
    private readonly SemaphoreSlim _ready = new(1, 1);
    private bool _checked;

    /// <summary>A storage over a Box folder.</summary>
    /// <param name="client">The client, signed in; the storage disposes it.</param>
    /// <param name="location">The folder.</param>
    public BoxStorageProvider(BoxClient client, BoxLocation location)
    {
        _client = client;
        _location = location;
        _root = string.IsNullOrWhiteSpace(location.Folder) ? BoxConnector.AllFiles : location.Folder.Trim();
    }

    /// <inheritdoc/>
    public string Kind => BoxConnector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.ServerCopy | StorageCapabilities.Changes | StorageCapabilities.ProviderMetadata | StorageCapabilities.RangeReads;

    /// <summary>The Box client.</summary>
    public BoxClient Client => _client;

    /// <summary>How many events are read at a time (Box gives at most 500).</summary>
    internal int EventPageSize { get; set; } = 500;

    /// <summary>The storage's folder's id ("0" for All Files).</summary>
    public string Root => _root;

    #region Reading
    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        return await GuardAsync(async () =>
        {
            // A page after the first goes on from a marker Box gave for that folder.
            var folderId = string.IsNullOrEmpty(cursor) ? (await FolderAsync(folder, token)).Id : FolderId(folder);
            var page = await _client.ItemsAsync(folderId, cursor, Math.Min(pageSize, 1000), token);
            List<StorageEntry> entries = [];
            foreach (var item in page.Entries.Where(Listed))
                if (PathOf(item) is { } path)
                    entries.Add(Entry(item, path));
            return new StoragePage(entries, string.IsNullOrEmpty(page.NextMarker) ? null : page.NextMarker);
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (!BoxClient.ValidId(id) || id == _root)
            return null;
        return await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            var item = await _client.ItemAsync(id, token);
            return item is not null && Listed(item) && PathOf(item) is { } path ? Entry(item, path) : null;
        });
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        var item = await GuardAsync(() => LiveAsync(entry.Id, entry.IsFolder, token));
        if (item.IsFolder)
            throw new FileStorageException($"{item.Name} is a folder: it has no content.");
        var total = item.Size ?? 0;
        if (range is { } wanted)
        {
            var (start, length) = StorageStreams.Clamp(total, wanted.Offset, wanted.Length);
            if (length == 0)
                return new MemoryStream([], writable: false);
            if (start != 0 || length != total)
                return await GuardAsync(() => _client.DownloadAsync(item.Id, start, length, token));
        }
        if (total == 0)
            return new MemoryStream([], writable: false);
        var stream = await GuardAsync(() => _client.DownloadAsync(item.Id, token: token));
        return item.Sha1 is { Length: 40 } sha1 ? new Sha1CheckStream(stream, sha1, item.Name) : stream;
    }
    #endregion

    #region Writing
    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
    {
        CheckName(name);
        if (options?.Properties?.Keys.FirstOrDefault(k => !ValidPropertyKey(k)) is { } badKey)
            throw new FileStorageException($"'{badKey}' can't be a Box metadata key: give 1 to 256 characters, not starting with $.");
        var (folderId, _) = await GuardAsync(() => FolderAsync(folder, token));
        var taken = await GuardAsync(() => _client.NameTakenAsync(folderId, name, options?.Length, token));
        if (taken != null)
        {
            if (options?.Overwrite != true)
                throw new FileStorageException($"{taken.Name} is already there.");
            if (!taken.IsFile)
                throw new FileStorageException($"{taken.Name} is {(taken.IsFolder ? "a folder" : "a web link")}: it can't be replaced with content.");
        }
        // A new version keeps the file's name, in the case it has.
        var written = await GuardAsync(() => _client.UploadAsync(folderId, taken?.Id, taken?.Name ?? name, content, options?.Length, token));
        if (options?.Properties is { Count: > 0 } properties)
        {
            try
            {
                await _client.SetMetadataAsync(written, PropertiesScope, PropertiesTemplate,
                    properties.ToDictionary(p => p.Key, p => (JsonNode?)JsonValue.Create(p.Value)), token);
                written = await _client.FileAsync(written.Id, token) ?? written;
            }
            catch (Exception e) when (e is BoxException or HttpRequestException or TimeoutException)
            {
                if (taken is null)
                    await GuardAsync(async () => { await _client.DeleteAsync(written, forGood: true, CancellationToken.None); return true; });
                throw new FileStorageException($"{name} wasn't kept: its metadata ({string.Join(", ", properties.Keys)}) couldn't be set. ({e.Message})", e);
            }
        }
        return Entry(written, PathOf(written) ?? throw new FileStorageException($"{written.Name} was written outside the storage."));
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        CheckName(name);
        return await GuardAsync(async () =>
        {
            var (folderId, _) = await FolderAsync(folder, token);
            var made = await _client.CreateFolderAsync(folderId, name, token);
            return Entry(made, PathOf(made) ?? throw new FileStorageException($"{made.Name} was made outside the storage."));
        });
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        if (entry.Id == _root)
            throw new FileStorageException("The storage's folder can't be deleted.");
        await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (!BoxClient.ValidId(entry.Id) || await FindAsync(entry.Id, entry.IsFolder, token) is not { } item || !Listed(item))
                return true;
            if (PathOf(item) is null)
                throw new FileStorageException($"{entry.Id} isn't in this storage.");
            await _client.DeleteAsync(item, _location.DeletePermanently, token);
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
            var item = await LiveAsync(entry.Id, entry.IsFolder, token);
            var (folderId, target) = await FolderAsync(folder, token);
            var newName = name ?? item.Name;
            var current = item.Parent?.Id;
            if (current == folderId && newName == item.Name)
                return Entry(item, PathOf(item)!);
            if (item.IsFolder && Within(target, item.Id))
                throw new FileStorageException($"{item.Name} can't go inside itself.");
            var changes = new JsonObject();
            if (newName != item.Name)
                changes["name"] = newName;
            if (current != folderId)
                changes["parent"] = new JsonObject { ["id"] = folderId };
            var moved = await _client.UpdateAsync(item, changes, token);
            return Entry(moved, PathOf(moved) ?? throw new FileStorageException($"{moved.Name} was moved outside the storage."));
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        if (name != null)
            CheckName(name);
        return await GuardAsync(async () =>
        {
            var item = await LiveAsync(entry.Id, entry.IsFolder, token);
            var (folderId, target) = await FolderAsync(folder, token);
            if (item.IsFolder && Within(target, item.Id))
                throw new FileStorageException($"{item.Name} can't be copied inside itself.");
            var copy = await _client.CopyAsync(item, folderId, name ?? item.Name, token);
            return Entry(copy, PathOf(copy) ?? throw new FileStorageException($"{copy.Name} was copied outside the storage."));
        });
    }
    #endregion

    #region Changes
    /// <inheritdoc/>
    /// <remarks>
    /// The feed is the account's event stream (<c>changes</c>): each file or folder an event
    /// names is looked up as it is now, and comes as Changed when it's in the storage, or Removed
    /// when it's gone, in the trash, or outside the storage's folder (which a catalog that doesn't
    /// have it passes over). Box names only the folder when a folder moves, is renamed, copied or
    /// restored, so what's in it is read and comes too (Removed, when the folder left the
    /// storage); when a folder goes to the trash, only the folder comes. The cursor is Box's
    /// stream position; Box keeps events for a few weeks.
    /// </remarks>
    public async Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (string.IsNullOrEmpty(since))
                return new StorageChangeSet([], (await _client.StreamPositionAsync(token)).ToString(CultureInfo.InvariantCulture), false);
            if (!long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var position))
                throw new FileStorageException($"'{since}' isn't a Box stream position: the storage has to be scanned again.");
            var page = await _client.EventsAsync(position, EventPageSize, token);
            // Each item once, as it is now; a folder that moved (or came back) also brings what's in it.
            Dictionary<(string Type, string Id), bool> named = [];
            foreach (var e in page.Entries)
            {
                if (e.Source is not { } source || !(source.IsFile || source.IsFolder) || !BoxClient.ValidId(source.Id) || source.Id == _root)
                    continue;
                var key = (source.Type, source.Id);
                named[key] = named.GetValueOrDefault(key) || (source.IsFolder && e.EventType is { } type && Carries(type));
            }
            List<StorageChange> changes = [];
            foreach (var ((type, id), walk) in named)
            {
                var item = type == "folder" ? await _client.FolderAsync(id, token) : await _client.FileAsync(id, token);
                changes.Add(Change(item, id));
                if (walk && item is not null && item.IsActive)
                    await foreach (var below in BelowAsync(item.Id, token))
                        changes.Add(Change(below, below.Id));
            }
            var next = page.NextStreamPosition > 0 ? page.NextStreamPosition : position;
            return new StorageChangeSet(changes, next.ToString(CultureInfo.InvariantCulture), page.Entries.Count >= EventPageSize);
        });

    /// <summary>The events after which what's in a folder has a new path, or is back: Box names only the folder.</summary>
    private static bool Carries(string type) => type is "ITEM_MOVE" or "ITEM_RENAME" or "ITEM_UNDELETE_VIA_TRASH" or "ITEM_COPY";

    /// <summary>An item as a change: Changed when it's in the storage, else Removed.</summary>
    private StorageChange Change(BoxItem? item, string id)
        => item is not null && Listed(item) && PathOf(item) is { } path
            ? new StorageChange(StorageChangeKind.Changed, item.Id, Entry(item, path))
            : new StorageChange(StorageChangeKind.Removed, id, null);

    /// <summary>Everything under a folder, folders before what's in them.</summary>
    private async IAsyncEnumerable<BoxItem> BelowAsync(string folderId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var folders = new Queue<string>([folderId]);
        while (folders.TryDequeue(out var current))
        {
            string? marker = null;
            do
            {
                var page = await _client.ItemsAsync(current, marker, 1000, token);
                foreach (var item in page.Entries.Where(Listed))
                {
                    yield return item;
                    if (item.IsFolder)
                        folders.Enqueue(item.Id);
                }
                marker = string.IsNullOrEmpty(page.NextMarker) ? null : page.NextMarker;
            }
            while (marker != null);
        }
    }
    #endregion

    #region Helpers
    /// <summary>Checks the storage's folder once: it's there, and it's a folder.</summary>
    private async Task ReadyAsync(CancellationToken token)
    {
        if (_checked)
            return;
        await _ready.WaitAsync(token);
        try
        {
            if (_checked)
                return;
            if (_root != BoxConnector.AllFiles)
            {
                if (!BoxClient.ValidId(_root))
                    throw new FileStorageException($"'{_root}' isn't a Box folder id: pick the folder.");
                _ = await _client.FolderAsync(_root, token)
                    ?? throw new FileStorageException($"Box has no folder {_root}, or the credential can't see it (an app's service account sees only what's shared with it).");
            }
            _checked = true;
        }
        finally
        {
            _ready.Release();
        }
    }

    /// <summary>The id of a folder argument: the storage's for none.</summary>
    private string FolderId(string? folder) => string.IsNullOrEmpty(folder) ? _root
        : BoxClient.ValidId(folder) ? folder : throw new FileStorageException($"There's no folder {folder}.");

    /// <summary>A folder of the storage, by id (null for its own), with the folders from it down to the folder.</summary>
    private async Task<(string Id, IReadOnlyList<string> Ids)> FolderAsync(string? folder, CancellationToken token)
    {
        await ReadyAsync(token);
        var id = FolderId(folder);
        if (id == _root)
            return (_root, [_root]);
        var item = await _client.FolderAsync(id, token);
        if (item is null || !item.IsActive || Chain(item) is not { } chain)
            throw new FileStorageException($"There's no folder {folder}.");
        return (id, chain);
    }

    /// <summary>The ids from the storage's folder down to <paramref name="item"/> (itself included), or null when it isn't in the storage.</summary>
    private List<string>? Chain(BoxItem item)
    {
        var above = item.PathCollection?.Entries ?? [];
        var at = above.FindIndex(f => f.Id == _root);
        return at < 0 ? null : [.. above.Skip(at).Select(f => f.Id), item.Id];
    }

    /// <summary>An item's path from the storage's folder, or null when it isn't in it.</summary>
    private string? PathOf(BoxItem item)
    {
        if (item.Id == _root)
            return null;
        var above = item.PathCollection?.Entries ?? [];
        var at = above.FindIndex(f => f.Id == _root);
        return at < 0 ? null : string.Concat(above.Skip(at + 1).Select(f => "/" + f.Name)) + "/" + item.Name;
    }

    /// <summary>Whether a folder (by its chain from the storage's folder) is <paramref name="ancestorId"/> or inside it.</summary>
    private static bool Within(IReadOnlyList<string> chain, string ancestorId) => chain.Contains(ancestorId);

    /// <summary>A file or folder by id, trying the kind it was first.</summary>
    private async Task<BoxItem?> FindAsync(string id, bool folder, CancellationToken token)
        => folder ? await _client.FolderAsync(id, token) ?? await _client.FileAsync(id, token)
            : await _client.FileAsync(id, token) ?? await _client.FolderAsync(id, token);

    /// <summary>An item of the storage that's there.</summary>
    private async Task<BoxItem> LiveAsync(string id, bool folder, CancellationToken token)
    {
        await ReadyAsync(token);
        if (id == _root)
            throw new FileStorageException("That's the storage's own folder.");
        var item = (BoxClient.ValidId(id) ? await FindAsync(id, folder, token) : null) is { } found && Listed(found) ? found
            : throw new FileStorageException($"{id} is gone.");
        if (PathOf(item) is null)
            throw new FileStorageException($"{item.Name} isn't in this storage.");
        return item;
    }

    /// <summary>Whether the storage shows an item: folders and files that aren't in the trash, not web links.</summary>
    private static bool Listed(BoxItem item) => (item.IsFolder || item.IsFile) && item.IsActive;

    private StorageEntry Entry(BoxItem item, string path)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal);
        foreach (var (key, value) in item.Properties)
            properties[key] = value;
        if (_client.Api.Host == "api.box.com")
            properties[WebUrlProperty] = $"https://app.box.com/{(item.IsFolder ? "folder" : "file")}/{item.Id}";
        return new StorageEntry
        {
            Id = item.Id,
            Path = path,
            Name = item.Name,
            IsFolder = item.IsFolder,
            Size = item.IsFolder ? null : item.Size ?? 0,
            CreatedAt = item.CreatedAt?.UtcDateTime,
            ModifiedAt = item.ModifiedAt?.UtcDateTime,
            CreatedBy = item.CreatedBy?.Login ?? item.CreatedBy?.Name,
            ModifiedBy = item.ModifiedBy?.Login ?? item.ModifiedBy?.Name,
            ETag = item.IsFolder ? null : item.FileVersion?.Id ?? item.Etag,
            Hash = item.Sha1 is { Length: 40 } sha1 ? new StorageHash(Sha1, sha1.ToLowerInvariant()) : null,
            Properties = properties
        };
    }

    /// <summary>
    /// Whether a name can be a file's or folder's in Box: 1 to 255 characters, no <c>/</c> or
    /// <c>\</c> or control characters, no space at either end, and not <c>.</c> or <c>..</c>.
    /// </summary>
    public static bool ValidName(string? name)
        => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.Length <= 255 && name.Trim() == name
            && !name.Any(c => c is '/' or '\\' || char.IsControl(c));

    /// <summary>Whether a key can be a Box metadata key: 1 to 256 characters, not starting with <c>$</c> (Box's own).</summary>
    public static bool ValidPropertyKey(string? key) => !string.IsNullOrEmpty(key) && key.Length <= 256 && !key.StartsWith('$');

    private static void CheckName(string name)
    {
        if (!ValidName(name))
            throw new FileStorageException($"'{name}' can't be a file or folder name in Box: 1 to 255 characters, no / or \\, no space at either end, and not '.' or '..'.");
    }

    /// <summary>Box's refusals (and not answering) as <see cref="FileStorageException"/>s.</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (BoxException e)
        {
            throw new FileStorageException(e.Message, e);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        {
            throw new FileStorageException($"Box couldn't be reached: {e.Message}", e);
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
