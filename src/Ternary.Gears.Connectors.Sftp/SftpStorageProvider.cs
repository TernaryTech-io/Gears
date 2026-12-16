using System.Globalization;
using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using Ternary.Data;

namespace Ternary.Gears.Connectors.Sftp;

/// <summary>
/// A folder on an SSH server as a storage, over SFTP, with the server's host key checked against
/// the credential's. It keeps to <see cref="PathStorageProvider"/>'s rules: entry ids are paths
/// from the storage's folder, <c>/</c>-separated; names are what Windows and Linux both accept;
/// writes go to a hidden working file beside the target (<c>.~{id}.gears-upload</c>) that's
/// renamed into place when complete; a file's ETag is its length and last write time; writes give
/// a SHA-256, which the server doesn't keep; and links are left out.
/// </summary>
/// <remarks>Servers mostly tell case apart in names (Linux does). Listing pages are offsets into the folder sorted by name.</remarks>
public sealed class SftpStorageProvider : IStorageProvider, IDisposable
{
    private readonly ISftpCredentials _credentials;
    private readonly SftpLocation _location;
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private SftpClient? _client;
    private string? _root;

    /// <summary>A storage over <paramref name="location"/>, signed in with <paramref name="credentials"/>. Nothing's sent until it's used.</summary>
    public SftpStorageProvider(ISftpCredentials credentials, SftpLocation location)
    {
        _credentials = credentials;
        _location = location;
    }

    /// <inheritdoc/>
    public string Kind => SftpConnector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.RangeReads;

    #region Reading

    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        var skip = Skip(cursor);
        var id = FolderId(folder);
        var (client, root) = await ConnectAsync(token);
        var path = Resolve(root, id);
        List<ISftpFile> items = [];
        await GuardAsync(async () =>
        {
            await foreach (var item in client.ListDirectoryAsync(path, token))
                if (Listed(item))
                    items.Add(item);
        }, $"There's no folder {folder}.");
        var page = items.OrderBy(i => i.Name, StringComparer.Ordinal).Skip(skip).Take(pageSize + 1).Select(i => Entry(id, i)).ToList();
        var more = page.Count > pageSize;
        return new StoragePage([.. page.Take(pageSize)], more ? (skip + pageSize).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (id is "" or "/" || !TryResolve("", id, out _))
            return null;
        var (client, root) = await ConnectAsync(token);
        var item = await FindAsync(client, Resolve(root, id), token);
        return item is null || !Listed(item) ? null : Entry(ParentId(id), item);
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        var (client, root) = await ConnectAsync(token);
        var path = Resolve(root, entry.Id);
        Stream stream = await GuardAsync(() => client.OpenAsync(path, FileMode.Open, FileAccess.Read, token), $"{entry.Id} is gone.");
        try
        {
            if (range is { } part && (part.Offset != 0 || part.Length is not null))
                stream = StorageStreams.Range(stream, part.Offset, part.Length);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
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
        var (client, root) = await ConnectAsync(token);
        var directory = await RequireFolderAsync(client, root, folderId, folder, token);
        var target = directory.TrimEnd('/') + "/" + name;
        var overwrite = options?.Overwrite == true;
        if (await FindAsync(client, target, token) is { } taken && (taken.IsDirectory || !overwrite))
            throw new FileStorageException($"{name} is already there.");

        var working = directory.TrimEnd('/') + $"/.~{Guid.NewGuid():N}{PathStorageProvider.WorkingSuffix}";
        var kept = false;
        try
        {
            string hash;
            long written;
            await using (var file = await GuardAsync(() => client.OpenAsync(working, FileMode.CreateNew, FileAccess.Write, token), $"{name} couldn't be made"))
            using (var hashing = new Sha256ReadStream(content))
            {
                await hashing.CopyToAsync(file, 256 * 1024, token);
                hash = hashing.Sha256;
                written = hashing.BytesRead;
            }
            if (options?.Length is { } expected && expected != written)
                throw new FileStorageException($"{name} was {written} bytes, not the {expected} it was said to be, so it wasn't kept.");
            token.ThrowIfCancellationRequested();
            // Named into place: a reader never sees half a file. Replacing one is the POSIX rename (OpenSSH's), atomic.
            await Task.Run(() => Rename(client, working, target, replace: overwrite), CancellationToken.None);
            kept = true;
            var item = await FindAsync(client, target, CancellationToken.None) ?? throw new FileStorageException($"{name} was written, but isn't there now.");
            return Entry(folderId, item) with { Hash = new StorageHash(StorageHash.Sha256, hash), ContentType = options?.ContentType };
        }
        finally
        {
            if (!kept)
                try
                {
                    await client.DeleteFileAsync(working, CancellationToken.None);
                }
                catch (Exception e) when (e is SshException or SocketException or ObjectDisposedException)
                {
                }
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        PathStorageProvider.CheckName(name);
        var folderId = FolderId(folder);
        var (client, root) = await ConnectAsync(token);
        var directory = await RequireFolderAsync(client, root, folderId, folder, token);
        var target = directory.TrimEnd('/') + "/" + name;
        if (await FindAsync(client, target, token) is not null)
            throw new FileStorageException($"{name} is already there.");
        await GuardAsync(() => client.CreateDirectoryAsync(target, token), $"{name} couldn't be made");
        var item = await FindAsync(client, target, token) ?? throw new FileStorageException($"{name} was made, but isn't there now.");
        return Entry(folderId, item);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        if (entry.Id is "" or "/")
            throw new FileStorageException("The storage's folder can't be deleted.");
        if (!TryResolve("", entry.Id, out _))
            return;
        var (client, root) = await ConnectAsync(token);
        var path = Resolve(root, entry.Id);
        var item = await FindAsync(client, path, token);
        if (item is null)
            return;
        if (item.IsDirectory)
            await DeleteFolderAsync(client, path, token);
        else
            await DeleteFileAsync(client, path, token);
    }

    private static async Task DeleteFolderAsync(SftpClient client, string path, CancellationToken token)
    {
        List<ISftpFile> children = [];
        await GuardAsync(async () =>
        {
            await foreach (var child in client.ListDirectoryAsync(path, token))
                if (child.Name is not ("." or ".."))
                    children.Add(child);
        }, null);
        foreach (var child in children)
            if (child.IsDirectory && !child.IsSymbolicLink)
                await DeleteFolderAsync(client, child.FullName, token);
            else
                await DeleteFileAsync(client, child.FullName, token);
        await GuardAsync(() => client.DeleteDirectoryAsync(path, token), null);
    }

    private static Task DeleteFileAsync(SftpClient client, string path, CancellationToken token) => GuardAsync(() => client.DeleteFileAsync(path, token), null);

    /// <inheritdoc/>
    public async Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        var (client, root) = await ConnectAsync(token);
        var source = Resolve(root, entry.Id);
        var folderId = FolderId(folder);
        var item = await FindAsync(client, source, token) ?? throw new FileStorageException($"{entry.Id} is gone.");
        var newName = PathStorageProvider.CheckName(name ?? item.Name);
        var directory = await RequireFolderAsync(client, root, folderId, folder, token);
        var target = directory.TrimEnd('/') + "/" + newName;
        if (string.Equals(source, target, StringComparison.Ordinal))
            return Entry(folderId, item);
        if (item.IsDirectory && target.StartsWith(source + "/", StringComparison.Ordinal))
            throw new FileStorageException($"{entry.Id} can't go inside itself.");
        var caseOnly = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && await FindAsync(client, target, token) is not null)
            throw new FileStorageException($"{newName} is already there.");
        await Task.Run(() =>
        {
            if (caseOnly)
            {
                // Through a working name, for a server that ignores case and so sees one entry.
                var step = directory.TrimEnd('/') + $"/.~{Guid.NewGuid():N}{PathStorageProvider.WorkingSuffix}";
                Rename(client, source, step, replace: false);
                Rename(client, step, target, replace: false);
            }
            else
                Rename(client, source, target, replace: false);
        }, token);
        var moved = await FindAsync(client, target, token) ?? throw new FileStorageException($"{newName} was moved, but isn't there now.");
        return Entry(folderId, moved);
    }

    /// <inheritdoc/>
    public Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
        => throw new StorageNotSupportedException("SFTP doesn't copy on the server: Gears copies through itself.");

    /// <inheritdoc/>
    public Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => throw new StorageNotSupportedException("An SFTP storage has no change feed: it's walked (StorageChanges.Compare).");

    /// <summary>Renames on the server: the POSIX rename (replacing what's there) when it's to replace, else one that refuses a taken name.</summary>
    private static void Rename(SftpClient client, string source, string target, bool replace)
    {
        try
        {
            client.RenameFile(source, target, isPosix: replace);
        }
        catch (SftpPathNotFoundException)
        {
            throw new FileStorageException($"{Name(source)} is gone.");
        }
        catch (SshException) when (!replace && client.Exists(target))
        {
            throw new FileStorageException($"{Name(target)} is already there.");
        }
        catch (SftpPermissionDeniedException)
        {
            throw new FileStorageException($"The user may not rename {Name(source)}.");
        }
    }

    #endregion

    #region The connection and the folder

    private async Task<(SftpClient Client, string Root)> ConnectAsync(CancellationToken token)
    {
        if (_client is { IsConnected: true } ready && _root is { } known)
            return (ready, known);
        await _connecting.WaitAsync(token);
        try
        {
            if (_client is { IsConnected: true } again && _root is { } root)
                return (again, root);
            _client?.Dispose();
            _client = null;
            var (client, _) = await SftpConnection.ConnectAsync(_credentials, learn: false, token);
            try
            {
                root = SftpLocation.FolderPath(_location.Folder, client.WorkingDirectory);
                if (_root is null && !await EnsureFolderAsync(client, root, _location.CreateFolder, token) && await FindAsync(client, root, token) is not { IsDirectory: true })
                    throw new FileStorageException($"There's no folder {root} on {_credentials.Host.Trim()}.");
            }
            catch
            {
                client.Dispose();
                throw;
            }
            _client = client;
            return (client, _root = root);
        }
        finally
        {
            _connecting.Release();
        }
    }

    /// <summary>Makes <paramref name="path"/> and the folders above it that aren't there, when <paramref name="create"/>. Returns whether it made any.</summary>
    internal static async Task<bool> EnsureFolderAsync(SftpClient client, string path, bool create, CancellationToken token)
    {
        if (await FindAsync(client, path, token) is { } there)
            return there.IsDirectory ? false : throw new FileStorageException($"{path} is a file, not a folder.");
        if (!create)
            return false;
        var current = "";
        var made = false;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + segment;
            var item = await FindAsync(client, current, token);
            if (item is { IsDirectory: true })
                continue;
            if (item is not null)
                throw new FileStorageException($"{current} is a file, not a folder.");
            await GuardAsync(() => client.CreateDirectoryAsync(current, token), $"{current} couldn't be made");
            made = true;
        }
        return made;
    }

    private static async Task<ISftpFile?> FindAsync(SftpClient client, string path, CancellationToken token)
    {
        try
        {
            return await client.GetAsync(path, token);
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
        catch (SftpPermissionDeniedException)
        {
            throw new FileStorageException($"The user may not see {path}.");
        }
    }

    private async Task<string> RequireFolderAsync(SftpClient client, string root, string folderId, string? folder, CancellationToken token)
    {
        var path = Resolve(root, folderId);
        if (folderId.Length > 0 && await FindAsync(client, path, token) is not { IsDirectory: true })
            throw new FileStorageException($"There's no folder {folder}.");
        return path;
    }

    /// <summary>Runs an SFTP call, saying what went wrong in the storage's words: <paramref name="missing"/> for a path that isn't there (null: nothing's wrong).</summary>
    private static async Task GuardAsync(Func<Task> work, string? missing)
        => await GuardAsync(async () => { await work(); return true; }, missing);

    private static async Task<T> GuardAsync<T>(Func<Task<T>> work, string? missing)
    {
        try
        {
            return await work();
        }
        catch (SftpPathNotFoundException) when (missing is null)
        {
            return default!;
        }
        catch (SftpPathNotFoundException e)
        {
            throw new FileStorageException(missing!, e);
        }
        catch (SftpPermissionDeniedException e)
        {
            throw new FileStorageException($"The user isn't allowed: {e.Message}", e);
        }
        catch (SshException e) when (e is not SshConnectionException)
        {
            throw new FileStorageException(missing is null ? e.Message : $"{missing}: {e.Message}", e);
        }
    }

    #endregion

    #region Ids and paths

    private static string FolderId(string? folder) => string.IsNullOrEmpty(folder) || folder == "/" ? "" : folder;

    private static string ParentId(string id)
    {
        var at = id.LastIndexOf('/');
        return at <= 0 ? "" : id[..at];
    }

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static bool TryResolve(string root, string? id, out string path)
    {
        path = root;
        if (string.IsNullOrEmpty(id) || id == "/")
            return true;
        if (id[0] != '/')
            return false;
        var segments = id[1..].Split('/');
        if (!segments.All(PathStorageProvider.ValidName))
            return false;
        path = root.TrimEnd('/') + id;
        return true;
    }

    private static string Resolve(string root, string? id)
        => TryResolve(root, id, out var path) ? path : throw new FileStorageException($"'{id}' isn't a path in this storage (paths start with '/', with no '..').");

    private static int Skip(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
            return 0;
        return int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var skip)
            ? skip
            : throw new ArgumentException($"'{cursor}' isn't a cursor this listing gave.", nameof(cursor));
    }

    /// <summary>Whether an entry is listed: a file or folder (not a link), and not a working file.</summary>
    private static bool Listed(ISftpFile item)
        => item.Name is not ("." or "..") && (item.IsDirectory || item.IsRegularFile) && !item.IsSymbolicLink
           && !(item.Name.StartsWith(".~", StringComparison.Ordinal) && item.Name.EndsWith(PathStorageProvider.WorkingSuffix, StringComparison.Ordinal));

    private static StorageEntry Entry(string folderId, ISftpFile item)
    {
        var id = folderId + "/" + item.Name;
        return new StorageEntry
        {
            Id = id,
            Path = id,
            Name = item.Name,
            IsFolder = item.IsDirectory,
            Size = item.IsDirectory ? null : item.Length,
            ModifiedAt = item.LastWriteTimeUtc,
            ETag = item.IsDirectory ? null : string.Create(CultureInfo.InvariantCulture, $"{item.Length:x}-{item.LastWriteTimeUtc.Ticks:x}")
        };
    }

    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _client?.Dispose();
        _client = null;
        _connecting.Dispose();
    }
}
