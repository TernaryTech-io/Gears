using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Ternary.Data;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>
/// A Google Drive folder (a drive's top, or a folder in it) as a storage. Entries' ids are
/// Drive's file ids; their paths are worked out from their folders, up to the storage's folder.
/// </summary>
/// <remarks>
/// <para>
/// Drive lets several files in a folder have one name; the storage doesn't make them (a write,
/// move or copy onto a taken name is refused, or replaces the file with Overwrite), and lists
/// what's there.
/// </para>
/// <para>
/// Google's own files (Docs, Sheets, Slides, Drawings) are listed and read as their Office or PDF
/// export, with no size. Shortcuts and Google's other kinds (Forms, Sites) are left out.
/// </para>
/// <para>
/// Deleting moves to Drive's trash unless the location says to delete for good; what's in the
/// trash is gone, as far as the storage is concerned.
/// </para>
/// </remarks>
public sealed class DriveStorageProvider : IStorageProvider, IDisposable
{
    /// <summary>The property holding an entry's page in Drive.</summary>
    public const string WebViewLinkProperty = "webViewLink";

    /// <summary>The property holding a Google file's own type (a Doc's <c>application/vnd.google-apps.document</c>).</summary>
    public const string GoogleTypeProperty = "googleType";

    private static readonly Dictionary<string, string> Exports = new(StringComparer.Ordinal)
    {
        ["application/vnd.google-apps.document"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["application/vnd.google-apps.spreadsheet"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["application/vnd.google-apps.presentation"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ["application/vnd.google-apps.drawing"] = "application/pdf"
    };

    private readonly GoogleDriveClient _client;
    private readonly DriveLocation _location;
    private readonly ConcurrentDictionary<string, (string Name, string? Parent)> _folders = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _rootReady = new(1, 1);
    private string? _root;
    private string? _driveId;

    /// <summary>A storage over a Drive location.</summary>
    /// <param name="client">The client, signed in; the storage disposes it.</param>
    /// <param name="location">The drive and folder.</param>
    public DriveStorageProvider(GoogleDriveClient client, DriveLocation location)
    {
        _client = client;
        _location = location;
        _driveId = string.IsNullOrWhiteSpace(location.Drive) ? null : location.Drive.Trim();
    }

    /// <inheritdoc/>
    public string Kind => GoogleDriveConnector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.ServerCopy | StorageCapabilities.Changes | StorageCapabilities.ProviderMetadata | StorageCapabilities.RangeReads;

    /// <summary>The Drive client.</summary>
    public GoogleDriveClient Client => _client;

    #region Reading
    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        return await GuardAsync(async () =>
        {
            var (folderId, folderPath) = await FolderAsync(folder, token);
            var page = await _client.ChildrenAsync(folderId, await DriveIdAsync(token), cursor, Math.Min(pageSize, 1000), token);
            List<StorageEntry> entries = [];
            foreach (var file in page.Files)
                if (Listed(file))
                {
                    if (file.IsFolder)
                        _folders[file.Id] = (file.Name, folderId);
                    entries.Add(Entry(file, $"{folderPath}/{file.Name}"));
                }
            return new StoragePage(entries, page.NextPageToken);
        });
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (!GoogleDriveClient.ValidId(id))
            return null;
        return await GuardAsync(async () =>
        {
            if (id == await RootAsync(token))
                return null;
            var file = await _client.GetAsync(id, token);
            if (file is null || file.Trashed || !Listed(file))
                return null;
            var path = await PathOfAsync(file, token);
            return path is null ? null : Entry(file, path);
        });
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        var file = await GuardAsync(() => LiveAsync(entry.Id, token));
        if (file.IsFolder)
            throw new FileStorageException($"{file.Name} is a folder: it has no content.");
        if (file.IsGoogleFile)
        {
            // An export has no size or ranges of its own: it's read whole (Drive exports up to 10 MB), then cut.
            var copy = new MemoryStream();
            await GuardAsync(async () =>
            {
                await using var export = await _client.ExportAsync(file.Id, Exports[file.MimeType], token);
                await export.CopyToAsync(copy, token);
                return true;
            });
            copy.Position = 0;
            return range is { } part ? StorageStreams.Range(copy, part.Offset, part.Length) : copy;
        }
        var total = file.Size ?? 0;
        if (range is { } wanted)
        {
            var (start, length) = StorageStreams.Clamp(total, wanted.Offset, wanted.Length);
            if (length == 0)
                return new MemoryStream([], writable: false);
            if (start != 0 || length != total)
                return await GuardAsync(() => _client.DownloadAsync(file.Id, start, length, token));
        }
        if (total == 0)
            return new MemoryStream([], writable: false);
        var stream = await GuardAsync(() => _client.DownloadAsync(file.Id, token: token));
        return file.Sha256Checksum is { Length: > 0 } sha256 ? StorageStreams.VerifySha256(stream, sha256.ToLowerInvariant(), total, file.Name) : stream;
    }
    #endregion

    #region Writing
    /// <inheritdoc/>
    public async Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
    {
        CheckName(name);
        var (folderId, folderPath) = await GuardAsync(() => FolderAsync(folder, token));
        var taken = await GuardAsync(async () => (await _client.NamedAsync(folderId, name, await DriveIdAsync(token), token)).FirstOrDefault());
        DriveFile written;
        if (taken != null)
        {
            if (options?.Overwrite != true)
                throw new FileStorageException($"{name} is already there.");
            if (taken.IsFolder || taken.IsGoogleFile)
                throw new FileStorageException($"{name} is {(taken.IsFolder ? "a folder" : "one of Google's own files")}: it can't be replaced with content.");
            var metadata = new JsonObject();
            if (options.Properties is { Count: > 0 } replaced)
                metadata["properties"] = Properties(replaced);
            written = await GuardAsync(() => _client.UploadAsync(taken.Id, metadata, content, options.ContentType, options.Length, token));
        }
        else
        {
            var metadata = new JsonObject { ["name"] = name, ["parents"] = new JsonArray(folderId) };
            if (options?.ContentType is { Length: > 0 } type)
                metadata["mimeType"] = type;
            if (options?.Properties is { Count: > 0 } properties)
                metadata["properties"] = Properties(properties);
            written = await GuardAsync(() => _client.UploadAsync(null, metadata, content, options?.ContentType, options?.Length, token));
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
            if ((await _client.NamedAsync(folderId, name, await DriveIdAsync(token), token)).Count > 0)
                throw new FileStorageException($"{name} is already there.");
            var made = await _client.CreateFolderAsync(folderId, name, token);
            _folders[made.Id] = (made.Name, folderId);
            return Entry(made, $"{folderPath}/{made.Name}");
        });
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        await GuardAsync(async () =>
        {
            if (entry.Id == await RootAsync(token))
                throw new FileStorageException("The storage's folder can't be deleted.");
            if (!GoogleDriveClient.ValidId(entry.Id) || await _client.GetAsync(entry.Id, token) is not { Trashed: false } file)
                return true;
            if (await PathOfAsync(file, token) is null)
                throw new FileStorageException($"{entry.Id} isn't in this storage.");
            if (_location.DeletePermanently)
                await _client.DeleteAsync(file.Id, token);
            else
                await _client.UpdateAsync(file.Id, new JsonObject { ["trashed"] = true }, token: token);
            _folders.TryRemove(file.Id, out _);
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
            var file = await LiveAsync(entry.Id, token);
            var (folderId, folderPath) = await FolderAsync(folder, token);
            var newName = name ?? file.Name;
            var current = file.Parents?.FirstOrDefault();
            if (current == folderId && newName == file.Name)
                return Entry(file, $"{folderPath}/{file.Name}");
            if (file.IsFolder && await WithinAsync(folderId, file.Id, token))
                throw new FileStorageException($"{file.Name} can't go inside itself.");
            if ((await _client.NamedAsync(folderId, newName, await DriveIdAsync(token), token)).Any(f => f.Id != file.Id))
                throw new FileStorageException($"{newName} is already there.");
            var moving = current != folderId;
            var moved = await _client.UpdateAsync(file.Id, newName == file.Name ? null : new JsonObject { ["name"] = newName },
                moving ? folderId : null, moving ? current : null, token);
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
            var file = await LiveAsync(entry.Id, token);
            if (file.IsFolder)
                throw new FileStorageException($"{file.Name} is a folder: Google Drive copies files, not folders.");
            var (folderId, folderPath) = await FolderAsync(folder, token);
            var newName = name ?? file.Name;
            if ((await _client.NamedAsync(folderId, newName, await DriveIdAsync(token), token)).Count > 0)
                throw new FileStorageException($"{newName} is already there.");
            var copy = await _client.CopyAsync(file.Id, folderId, newName, token);
            return Entry(copy, $"{folderPath}/{copy.Name}");
        });
    }
    #endregion

    #region Changes
    /// <inheritdoc/>
    /// <remarks>
    /// Drive's feed covers the whole drive, and doesn't say whether a file is new: each one under
    /// the storage's folder comes as Changed. A file that's gone, in the trash, or outside the
    /// folder (moved out, or never in it) comes as Removed, which a catalog that doesn't have it
    /// passes over.
    /// </remarks>
    public async Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => await GuardAsync(async () =>
        {
            var driveId = await DriveIdAsync(token);
            if (string.IsNullOrEmpty(since))
                return new StorageChangeSet([], await _client.StartPageTokenAsync(driveId, token), false);
            var page = await _client.ChangesAsync(since, driveId, 1000, token);
            List<StorageChange> changes = [];
            foreach (var change in page.Changes)
            {
                if (change.ChangeType is "drive" || change.FileId is not { } id)
                    continue;
                if (change.Removed || change.File is not { Trashed: false } file || !Listed(file))
                {
                    _folders.TryRemove(id, out _);
                    changes.Add(new StorageChange(StorageChangeKind.Removed, id, null));
                    continue;
                }
                if (file.IsFolder)
                    _folders.TryRemove(file.Id, out _);
                var path = await PathOfAsync(file, token);
                changes.Add(path is null
                    ? new StorageChange(StorageChangeKind.Removed, id, null)
                    : new StorageChange(StorageChangeKind.Changed, id, Entry(file, path)));
            }
            var next = page.NextPageToken ?? page.NewStartPageToken
                ?? throw new FileStorageException("Google Drive's change feed gave no token to go on with.");
            return new StorageChangeSet(changes, next, page.NextPageToken != null);
        });
    #endregion

    #region Helpers
    /// <summary>The storage's folder's id: the location's folder, else the shared drive, else My Drive's top.</summary>
    private async Task<string> RootAsync(CancellationToken token)
    {
        if (_root != null)
            return _root;
        await _rootReady.WaitAsync(token);
        try
        {
            if (_root != null)
                return _root;
            string root;
            if (!string.IsNullOrWhiteSpace(_location.Folder))
            {
                var folder = (GoogleDriveClient.ValidId(_location.Folder.Trim()) ? await _client.GetAsync(_location.Folder.Trim(), token) : null)
                    ?? throw new FileStorageException($"Google Drive has no folder {_location.Folder}, or the credential can't see it.");
                if (!folder.IsFolder || folder.Trashed)
                    throw new FileStorageException($"{folder.Name} ({folder.Id}) isn't a folder{(folder.Trashed ? " outside the trash" : "")}.");
                _driveId ??= folder.DriveId;
                root = folder.Id;
            }
            else if (_driveId != null)
            {
                if (!GoogleDriveClient.ValidId(_driveId) || await _client.GetAsync(_driveId, token) is null)
                    throw new FileStorageException($"Google Drive has no shared drive {_driveId}, or the credential isn't a member of it.");
                root = _driveId;
            }
            else
                root = (await _client.GetAsync("root", token))?.Id ?? throw new FileStorageException("Google Drive gave no My Drive for the credential.");
            _folders[root] = ("", null);
            return _root = root;
        }
        finally
        {
            _rootReady.Release();
        }
    }

    private async Task<string?> DriveIdAsync(CancellationToken token)
    {
        await RootAsync(token);
        return _driveId;
    }

    /// <summary>A folder of the storage, by id (null for its own), with its path ("" for its own).</summary>
    private async Task<(string Id, string Path)> FolderAsync(string? folder, CancellationToken token)
    {
        var root = await RootAsync(token);
        if (string.IsNullOrEmpty(folder) || folder == root)
            return (root, "");
        var path = GoogleDriveClient.ValidId(folder) ? await FolderPathAsync(folder, token) : null;
        return path is null ? throw new FileStorageException($"There's no folder {folder}.") : (folder, path);
    }

    /// <summary>A folder's path from the storage's folder ("" for it), or null when it isn't in it (or isn't a folder, or is in the trash).</summary>
    private async Task<string?> FolderPathAsync(string id, CancellationToken token)
    {
        var root = await RootAsync(token);
        List<string> names = [];
        var current = id;
        for (var depth = 0; depth < 100; depth++)
        {
            if (current == root)
            {
                names.Reverse();
                return names.Count == 0 ? "" : "/" + string.Join('/', names);
            }
            if (!_folders.TryGetValue(current, out var known))
            {
                var folder = await _client.GetAsync(current, token);
                if (folder is null || !folder.IsFolder || folder.Trashed)
                    return null;
                known = (folder.Name, folder.Parents?.FirstOrDefault());
                _folders[current] = known;
            }
            if (known.Parent is null)
                return null;
            names.Add(known.Name);
            current = known.Parent;
        }
        return null;
    }

    /// <summary>A file's path in the storage, or null when it isn't in it.</summary>
    private async Task<string?> PathOfAsync(DriveFile file, CancellationToken token)
    {
        if (file.Parents?.FirstOrDefault() is not { } parent)
            return null;
        var folder = await FolderPathAsync(parent, token);
        return folder is null ? null : $"{folder}/{file.Name}";
    }

    /// <summary>Whether <paramref name="folderId"/> is <paramref name="ancestorId"/> or inside it.</summary>
    private async Task<bool> WithinAsync(string folderId, string ancestorId, CancellationToken token)
    {
        var root = await RootAsync(token);
        var current = folderId;
        for (var depth = 0; depth < 100 && current != root; depth++)
        {
            if (current == ancestorId)
                return true;
            if (await FolderPathAsync(current, token) is null || !_folders.TryGetValue(current, out var known) || known.Parent is null)
                return false;
            current = known.Parent;
        }
        return false;
    }

    /// <summary>A file of the storage that's there and out of the trash.</summary>
    private async Task<DriveFile> LiveAsync(string id, CancellationToken token)
    {
        if (id == await RootAsync(token))
            throw new FileStorageException("That's the storage's own folder.");
        var file = (GoogleDriveClient.ValidId(id) ? await _client.GetAsync(id, token) : null) is { Trashed: false } found && Listed(found) ? found
            : throw new FileStorageException($"{id} is gone.");
        if (await PathOfAsync(file, token) is null)
            throw new FileStorageException($"{file.Name} isn't in this storage.");
        return file;
    }

    /// <summary>Whether the storage shows a file: folders, files with content, and Google's own files it can export.</summary>
    private static bool Listed(DriveFile file) => file.IsFolder || !file.IsGoogleFile || Exports.ContainsKey(file.MimeType);

    private static StorageEntry Entry(DriveFile file, string path)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal);
        if (file.Properties is { } own)
            foreach (var (key, value) in own)
                properties[key] = value;
        if (file.WebViewLink is { } link)
            properties[WebViewLinkProperty] = link;
        if (file.IsGoogleFile)
            properties[GoogleTypeProperty] = file.MimeType;
        return new StorageEntry
        {
            Id = file.Id,
            Path = path,
            Name = file.Name,
            IsFolder = file.IsFolder,
            Size = file.IsFolder || file.IsGoogleFile ? null : file.Size ?? 0,
            ContentType = file.IsFolder ? null : file.IsGoogleFile ? Exports.GetValueOrDefault(file.MimeType) : file.MimeType,
            CreatedAt = file.CreatedTime?.ToUniversalTime(),
            ModifiedAt = file.ModifiedTime?.ToUniversalTime(),
            CreatedBy = file.Owners?.FirstOrDefault() is { } owner ? owner.EmailAddress ?? owner.DisplayName : null,
            ModifiedBy = file.LastModifyingUser is { } user ? user.EmailAddress ?? user.DisplayName : null,
            ETag = file.IsFolder ? null : file.HeadRevisionId ?? file.Md5Checksum ?? file.Version?.ToString(),
            Hash = file.Sha256Checksum is { Length: > 0 } sha ? new StorageHash(StorageHash.Sha256, sha.ToLowerInvariant())
                : file.Md5Checksum is { Length: > 0 } md5 ? new StorageHash("md5", md5.ToLowerInvariant()) : null,
            Properties = properties
        };
    }

    private static JsonObject Properties(IReadOnlyDictionary<string, string> properties)
    {
        var json = new JsonObject();
        foreach (var (key, value) in properties)
            json[key] = value;
        return json;
    }

    /// <summary>Whether a name can be a file's or folder's here: no slashes (paths use them) or control characters, and not <c>.</c> or <c>..</c>.</summary>
    public static bool ValidName(string? name)
        => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.Length <= 1000 && !name.Any(c => c is '/' || char.IsControl(c));

    private static void CheckName(string name)
    {
        if (!ValidName(name))
            throw new FileStorageException($"'{name}' can't be a file or folder name here: no slashes or control characters, and not '.' or '..'.");
    }

    /// <summary>Drive's refusals (and not answering) as <see cref="FileStorageException"/>s.</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (GoogleDriveException e)
        {
            throw new FileStorageException(e.Message, e);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        {
            throw new FileStorageException($"Google Drive couldn't be reached: {e.Message}", e);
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
        _rootReady.Dispose();
    }
}
