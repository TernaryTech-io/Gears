using Ternary.Data;

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>
/// A Dropbox folder (or all of a space) as a storage. Entries' ids are Dropbox's (<c>id:…</c>),
/// which stay the same when an item moves; their paths are Dropbox's, from the storage's folder.
/// </summary>
/// <remarks>
/// <para>
/// Dropbox compares paths ignoring case: a write, move or copy onto a name that's taken in any
/// case is refused (or, for a write with Overwrite, replaces that file, which keeps its id and
/// name).
/// </para>
/// <para>
/// Deleting leaves the file to Dropbox's recovery window, unless the location says to delete for
/// good (Dropbox for teams only). Dropbox has no free-form properties on files: a write's
/// properties aren't kept.
/// </para>
/// </remarks>
public sealed class DropboxStorageProvider : IStorageProvider, IDisposable
{
    /// <summary>The name of Dropbox's content hash (<see cref="DropboxContentHash"/>), in <see cref="StorageEntry.Hash"/>.</summary>
    public const string ContentHash = "dropbox";

    private readonly DropboxClient _client;
    private readonly DropboxLocation _location;
    private readonly SemaphoreSlim _ready = new(1, 1);
    private bool _isReady;
    private string _rootLower = "";
    private string _rootDisplay = "";
    private string? _rootId;

    /// <summary>A storage over a Dropbox folder.</summary>
    /// <param name="client">The client, signed in; the storage disposes it.</param>
    /// <param name="location">The space and folder.</param>
    public DropboxStorageProvider(DropboxClient client, DropboxLocation location)
    {
        _client = client;
        _location = location;
    }

    /// <inheritdoc/>
    public string Kind => DropboxConnector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.ServerCopy | StorageCapabilities.Changes | StorageCapabilities.RangeReads;

    /// <summary>The Dropbox client.</summary>
    public DropboxClient Client => _client;

    /// <summary>The storage's folder as Dropbox takes it: its id, or "" for the top of the space.</summary>
    private string RootPath => _rootId ?? "";

    #region Reading
    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        return await GuardAsync(async () =>
        {
            DropboxListResult page;
            if (string.IsNullOrEmpty(cursor))
            {
                var (path, _) = await FolderAsync(folder, token);
                page = await _client.ListFolderAsync(path, limit: Math.Min(pageSize, 2000), token: token);
            }
            else
            {
                await ReadyAsync(token);
                page = await _client.ContinueAsync(cursor, token);
            }
            List<StorageEntry> entries = [];
            foreach (var item in page.Entries.Where(i => i.IsFile || i.IsFolder))
                if (PathOf(item) is { } relative)
                    entries.Add(Entry(item, relative));
            return new StoragePage(entries, page.HasMore ? page.Cursor : null);
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (!DropboxClient.ValidId(id))
            return null;
        return await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            return id != _rootId && await _client.MetadataAsync(id, token) is { } item && !item.IsDeleted && PathOf(item) is { } path ? Entry(item, path) : null;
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
                return await GuardAsync(() => _client.DownloadAsync(item.Id!, start, length, token));
        }
        if (total == 0)
            return new MemoryStream([], writable: false);
        var stream = await GuardAsync(() => _client.DownloadAsync(item.Id!, token: token));
        return item.ContentHash is { Length: 64 } hash ? new ContentHashCheckStream(stream, hash, item.Name) : stream;
    }
    #endregion

    #region Writing
    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
    {
        CheckName(name);
        var (_, display) = await GuardAsync(() => FolderAsync(folder, token));
        var taken = await GuardAsync(() => _client.MetadataAsync($"{display}/{name}", token));
        if (taken != null)
        {
            if (options?.Overwrite != true)
                throw new FileStorageException($"{taken.Name} is already there.");
            if (!taken.IsFile)
                throw new FileStorageException($"{taken.Name} is a folder: it can't be replaced with content.");
        }
        // A file that's replaced keeps its name, in the case it has.
        var written = await GuardAsync(() => _client.UploadAsync($"{display}/{taken?.Name ?? name}", taken != null, content, options?.Length, token));
        return Entry(written, PathOf(written) ?? throw new FileStorageException($"{written.Name} was written outside the storage."));
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        CheckName(name);
        return await GuardAsync(async () =>
        {
            var (_, display) = await FolderAsync(folder, token);
            if (await _client.MetadataAsync($"{display}/{name}", token) is { } there)
                throw new FileStorageException($"{there.Name} is already there.");
            var made = await _client.CreateFolderAsync($"{display}/{name}", token);
            return Entry(made, PathOf(made) ?? throw new FileStorageException($"{made.Name} was made outside the storage."));
        });
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (entry.Id == _rootId)
                throw new FileStorageException("The storage's folder can't be deleted.");
            if (!DropboxClient.ValidId(entry.Id) || await _client.MetadataAsync(entry.Id, token) is not { IsDeleted: false } item)
                return true;
            if (PathOf(item) is null)
                throw new FileStorageException($"{entry.Id} isn't in this storage.");
            if (_location.DeletePermanently)
            {
                try
                {
                    await _client.DeleteForGoodAsync(item.Id!, token);
                }
                catch (DropboxException e) when (e.Status is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden)
                {
                    throw new FileStorageException($"Dropbox didn't delete {item.Name} for good: only Dropbox for teams allows it. Turn off Delete for good. ({e.Message})", e);
                }
            }
            else
                await _client.DeleteAsync(item.Id!, token);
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
            var (target, display) = await FolderAsync(folder, token);
            var newName = name ?? item.Name;
            var targetLower = await LowerAsync(target, token);
            if (Parent(item.PathLower!) == targetLower && newName == item.Name)
                return Entry(item, PathOf(item)!);
            if (item.IsFolder && Inside(targetLower, item.PathLower!))
                throw new FileStorageException($"{item.Name} can't go inside itself.");
            if (await _client.MetadataAsync($"{display}/{newName}", token) is { } there && there.Id != item.Id)
                throw new FileStorageException($"{there.Name} is already there.");
            var moved = await _client.MoveAsync(item.Id!, $"{display}/{newName}", token);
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
            var item = await LiveAsync(entry.Id, token);
            var (target, display) = await FolderAsync(folder, token);
            var newName = name ?? item.Name;
            if (item.IsFolder && Inside(await LowerAsync(target, token), item.PathLower!))
                throw new FileStorageException($"{item.Name} can't be copied inside itself.");
            if (await _client.MetadataAsync($"{display}/{newName}", token) is { } there)
                throw new FileStorageException($"{there.Name} is already there.");
            var copy = await _client.CopyAsync(item.Id!, $"{display}/{newName}", token);
            return Entry(copy, PathOf(copy) ?? throw new FileStorageException($"{copy.Name} was copied outside the storage."));
        });
    }
    #endregion

    #region Changes
    /// <inheritdoc/>
    /// <remarks>
    /// The feed is a recursive <c>list_folder</c> cursor on the storage's folder: files and folders
    /// come as Changed. Dropbox says only a deleted entry's path, so a deleted file's id is read
    /// from its last revision: it comes as Removed, or as Changed when it was moved within the
    /// storage. A deleted folder has no revisions, so it doesn't come: what was in it leaves the
    /// catalog when the storage is scanned.
    /// </remarks>
    public async Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => await GuardAsync(async () =>
        {
            await ReadyAsync(token);
            if (string.IsNullOrEmpty(since))
                return new StorageChangeSet([], await _client.LatestCursorAsync(RootPath, recursive: true, token), false);
            DropboxListResult page;
            try
            {
                page = await _client.ContinueAsync(since, token);
            }
            catch (DropboxException e) when (e.Is("reset"))
            {
                throw new FileStorageException("Dropbox's change cursor has expired: the storage has to be scanned again.", e);
            }
            List<StorageChange> changes = [];
            foreach (var item in page.Entries)
            {
                if (item.PathLower == _rootLower || (item.Id != null && item.Id == _rootId))
                    continue;
                if (!item.IsDeleted)
                {
                    if (item.Id != null && PathOf(item) is { } path)
                        changes.Add(new StorageChange(StorageChangeKind.Changed, item.Id, Entry(item, path)));
                    continue;
                }
                if (item.PathLower is null || await _client.LastRevisionAsync(item.PathLower, token) is not { File.Id: { } id })
                    continue;
                // A move shows as a deletion where it was: what the id is now says which.
                changes.Add(await _client.MetadataAsync(id, token) is { IsDeleted: false } now && PathOf(now) is { } moved
                    ? new StorageChange(StorageChangeKind.Changed, id, Entry(now, moved))
                    : new StorageChange(StorageChangeKind.Removed, id, null));
            }
            return new StorageChangeSet(changes, page.Cursor, page.HasMore);
        });
    #endregion

    #region Helpers
    /// <summary>Finds where the storage's paths start (its space and folder), once.</summary>
    private async Task ReadyAsync(CancellationToken token)
    {
        if (_isReady)
            return;
        await _ready.WaitAsync(token);
        try
        {
            if (_isReady)
                return;
            if (_location.Space == DropboxSpace.Team)
            {
                var account = await _client.AccountAsync(token);
                if (account.RootInfo is not { Tag: "team", RootNamespaceId: { Length: > 0 } root })
                    throw new FileStorageException($"{account.Email ?? "The signed-in account"} has no team space: pick Personal.");
                _client.PathRoot = root;
            }
            var folder = _location.Folder.Trim();
            if (folder.Length > 0 && folder != "/")
            {
                var found = await _client.MetadataAsync(DropboxClient.ValidId(folder) ? folder : "/" + folder.Trim('/'), token);
                if (found is null || found.IsDeleted)
                    throw new FileStorageException($"Dropbox has no folder {folder}{(_location.Space == DropboxSpace.Team ? " in the team space" : "")}.");
                if (!found.IsFolder)
                    throw new FileStorageException($"{found.Name} isn't a folder.");
                _rootId = found.Id;
                _rootLower = found.PathLower ?? "";
                _rootDisplay = found.PathDisplay ?? _rootLower;
            }
            _isReady = true;
        }
        finally
        {
            _ready.Release();
        }
    }

    /// <summary>A folder of the storage, by id (null for its own): how Dropbox takes it, and its path to put names after.</summary>
    private async Task<(string Path, string Display)> FolderAsync(string? folder, CancellationToken token)
    {
        await ReadyAsync(token);
        if (string.IsNullOrEmpty(folder) || folder == _rootId)
            return (RootPath, _rootDisplay);
        var found = DropboxClient.ValidId(folder) ? await _client.MetadataAsync(folder, token) : null;
        if (found is null || !found.IsFolder || PathOf(found) is null)
            throw new FileStorageException($"There's no folder {folder}.");
        return (found.Id!, found.PathDisplay ?? found.PathLower!);
    }

    /// <summary>A folder's lower-case path ("" for the top of the space).</summary>
    private async Task<string> LowerAsync(string path, CancellationToken token)
        => path == RootPath ? _rootLower : (await _client.MetadataAsync(path, token))?.PathLower ?? throw new FileStorageException($"There's no folder {path}.");

    private static string Parent(string pathLower) => pathLower[..Math.Max(0, pathLower.LastIndexOf('/'))];

    /// <summary>Whether <paramref name="folderLower"/> is <paramref name="ancestorLower"/> or inside it.</summary>
    private static bool Inside(string folderLower, string ancestorLower)
        => folderLower == ancestorLower || folderLower.StartsWith(ancestorLower + "/", StringComparison.Ordinal);

    /// <summary>An item's path from the storage's folder, or null when it isn't in it.</summary>
    private string? PathOf(DropboxMetadata item)
    {
        if (item.PathLower is not { } lower || !lower.StartsWith(_rootLower + "/", StringComparison.Ordinal))
            return null;
        var display = item.PathDisplay;
        // Only the last part of path_display is sure to have its case; Dropbox's lower case can change a length, rarely.
        var relative = display != null && display.Length == lower.Length ? display[_rootLower.Length..] : lower[_rootLower.Length..];
        return relative[..(relative.LastIndexOf('/') + 1)] + item.Name;
    }

    /// <summary>An item of the storage that's there.</summary>
    private async Task<DropboxMetadata> LiveAsync(string id, CancellationToken token)
    {
        await ReadyAsync(token);
        if (id == _rootId)
            throw new FileStorageException("That's the storage's own folder.");
        var item = (DropboxClient.ValidId(id) ? await _client.MetadataAsync(id, token) : null) is { IsDeleted: false } found ? found
            : throw new FileStorageException($"{id} is gone.");
        if (PathOf(item) is null)
            throw new FileStorageException($"{item.Name} isn't in this storage.");
        return item;
    }

    private static StorageEntry Entry(DropboxMetadata item, string path) => new()
    {
        Id = item.Id!,
        Path = path,
        Name = item.Name,
        IsFolder = item.IsFolder,
        Size = item.IsFolder ? null : item.Size ?? 0,
        ModifiedAt = (item.ClientModified ?? item.ServerModified)?.UtcDateTime,
        ETag = item.IsFolder ? null : item.Rev,
        Hash = item.ContentHash is { Length: 64 } hash ? new StorageHash(ContentHash, hash.ToLowerInvariant()) : null
    };

    /// <summary>
    /// Whether a name can be a file's or folder's in Dropbox: 1 to 255 characters, no <c>/</c> or
    /// <c>\</c> or control characters, no space at either end, and not <c>.</c> or <c>..</c>.
    /// </summary>
    public static bool ValidName(string? name)
        => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.Length <= 255 && name.Trim() == name
            && !name.Any(c => c is '/' or '\\' || char.IsControl(c));

    private static void CheckName(string name)
    {
        if (!ValidName(name))
            throw new FileStorageException($"'{name}' can't be a file or folder name in Dropbox: 1 to 255 characters, no / or \\, no space at either end, and not '.' or '..'.");
    }

    /// <summary>Dropbox's refusals (and not answering) as <see cref="FileStorageException"/>s.</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (DropboxException e)
        {
            throw new FileStorageException(e.Message, e);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        {
            throw new FileStorageException($"Dropbox couldn't be reached: {e.Message}", e);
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
