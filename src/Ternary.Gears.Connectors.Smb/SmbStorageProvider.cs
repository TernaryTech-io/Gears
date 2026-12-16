using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using Ternary.Data;

namespace Ternary.Gears.Connectors.Smb;

/// <summary>
/// A folder on an SMB share as a storage, spoken to in-process with the credential's account, so
/// nothing is mounted. It keeps to <see cref="PathStorageProvider"/>'s rules: entry ids are paths
/// from the storage's folder, <c>/</c>-separated (<c>/Invoices/2026/march.pdf</c>); names are what
/// Windows and Linux both accept; writes go to a hidden working file beside the target
/// (<c>.~{id}.gears-upload</c>) that's renamed into place when complete; a file's ETag is its
/// length and last write time; and writes give a SHA-256, which the share doesn't keep.
/// </summary>
/// <remarks>
/// Shares mostly ignore case in names (Windows always, Samba by default), so a name that differs
/// only in case is the same entry. Listing pages are offsets into the folder sorted by name.
/// </remarks>
public sealed class SmbStorageProvider : IStorageProvider, IDisposable
{
    private readonly SmbConnection _connection;
    private readonly string _share;
    private readonly string[] _root;
    private readonly bool _createFolder;
    private bool _ready;

    /// <summary>A storage over <paramref name="location"/>, signed in with <paramref name="credentials"/>. Nothing's sent until it's used.</summary>
    public SmbStorageProvider(SmbCredentials credentials, SmbLocation location)
        : this(new SmbConnection(credentials), location)
    {
    }

    internal SmbStorageProvider(SmbConnection connection, SmbLocation location)
    {
        _connection = connection;
        _share = SmbLocation.ShareName(location.Share);
        _root = SmbLocation.FolderSegments(location.Folder);
        _createFolder = location.CreateFolder;
    }

    /// <inheritdoc/>
    public string Kind => SmbConnector.StorageKind;

    /// <inheritdoc/>
    public StorageCapabilities Capabilities => StorageCapabilities.Folders | StorageCapabilities.Rename | StorageCapabilities.ServerMove
        | StorageCapabilities.RangeReads | StorageCapabilities.ProviderMetadata;

    #region Reading

    /// <inheritdoc/>
    public async Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, IStorageProvider.MaxPageSize);
        var skip = Skip(cursor);
        var id = FolderId(folder);
        var path = Resolve(id);
        var items = await RunAsync(() => _connection.List(path), token)
            ?? throw new FileStorageException($"There's no folder {folder}.");
        var page = items.Where(Listed).OrderBy(i => i.Name, StringComparer.Ordinal).Skip(skip).Take(pageSize + 1).Select(i => Entry(id, i)).ToList();
        var more = page.Count > pageSize;
        return new StoragePage([.. page.Take(pageSize)], more ? (skip + pageSize).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry?> GetAsync(string id, CancellationToken token = default)
    {
        if (!TryResolve(id, out var path) || id is "" or "/")
            return null;
        var item = await RunAsync(() => _connection.Find(path), token);
        return item is null || !Listed(item) ? null : Entry(ParentId(id), item);
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default)
    {
        var path = Resolve(entry.Id);
        var (handle, size) = await RunAsync(() =>
        {
            var item = _connection.Find(path);
            if (item is null || item.IsFolder)
                throw new FileStorageException($"{entry.Id} is gone.");
            return (_connection.OpenRead(path), item.Size);
        }, token);
        Stream stream = new SmbReadStream(_connection, handle, size);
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
        var directory = Resolve(folderId);
        var target = Join(directory, name);
        var overwrite = options?.Overwrite == true;
        var working = Join(directory, $".~{Guid.NewGuid():N}{PathStorageProvider.WorkingSuffix}");

        var handle = await RunAsync(() =>
        {
            if (!_connection.IsFolder(directory))
                throw new FileStorageException($"There's no folder {folder}.");
            if (_connection.Find(target) is { } taken && (taken.IsFolder || !overwrite))
                throw new FileStorageException($"{name} is already there.");
            return _connection.CreateFile(working);
        }, token);

        var kept = false;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(_connection.WriteChunk, 81920));
            long written = 0;
            try
            {
                int read;
                while ((read = await content.ReadAtLeastAsync(buffer.AsMemory(0, _connection.WriteChunk), _connection.WriteChunk, throwOnEndOfStream: false, token)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    var offset = written;
                    await RunAsync(() => _connection.Write(handle, offset, buffer.AsSpan(0, read)), token);
                    written += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            if (options?.Length is { } expected && expected != written)
                throw new FileStorageException($"{name} was {written} bytes, not the {expected} it was said to be, so it wasn't kept.");
            token.ThrowIfCancellationRequested();
            var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            // Named into place, then closed: a reader never sees half a file.
            await RunAsync(() => _connection.Rename(handle, target, overwrite), CancellationToken.None);
            kept = true;
            var item = await RunAsync(() =>
            {
                _connection.Close(handle);
                return _connection.Find(target);
            }, CancellationToken.None) ?? throw new FileStorageException($"{name} was written, but isn't there now.");
            return Entry(folderId, item) with { Hash = new StorageHash(StorageHash.Sha256, hash), ContentType = options?.ContentType };
        }
        finally
        {
            if (!kept)
                await RunAsync(() =>
                {
                    try
                    {
                        _connection.DeleteOnClose(handle);
                    }
                    catch (FileStorageException)
                    {
                    }
                    _connection.Close(handle);
                }, CancellationToken.None);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default)
    {
        PathStorageProvider.CheckName(name);
        var folderId = FolderId(folder);
        var directory = Resolve(folderId);
        var target = Join(directory, name);
        var item = await RunAsync(() =>
        {
            if (!_connection.IsFolder(directory))
                throw new FileStorageException($"There's no folder {folder}.");
            _connection.CreateFolder(target);
            return _connection.Find(target);
        }, token) ?? throw new FileStorageException($"{name} was made, but isn't there now.");
        return Entry(folderId, item);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(StorageEntry entry, CancellationToken token = default)
    {
        if (entry.Id is "" or "/")
            throw new FileStorageException("The storage's folder can't be deleted.");
        if (!TryResolve(entry.Id, out var path))
            return;
        var item = await RunAsync(() => _connection.Find(path), token);
        if (item is null)
            return;
        if (item.IsFolder)
            await DeleteFolderAsync(path, token);
        else
            await RunAsync(() => _connection.Delete(path, folder: false), token);
    }

    private async Task DeleteFolderAsync(string path, CancellationToken token)
    {
        foreach (var child in await RunAsync(() => _connection.List(path), token) ?? [])
        {
            var childPath = Join(path, child.Name);
            if (child.IsFolder)
                await DeleteFolderAsync(childPath, token);
            else
                await RunAsync(() => _connection.Delete(childPath, folder: false), token);
        }
        await RunAsync(() => _connection.Delete(path, folder: true), token);
    }

    /// <inheritdoc/>
    public async Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
    {
        var source = Resolve(entry.Id);
        var folderId = FolderId(folder);
        var directory = Resolve(folderId);
        var item = await RunAsync(() => _connection.Find(source), token) ?? throw new FileStorageException($"{entry.Id} is gone.");
        var newName = PathStorageProvider.CheckName(name ?? item.Name);
        var target = Join(directory, newName);
        if (string.Equals(source, target, StringComparison.Ordinal))
            return Entry(folderId, item);
        if (item.IsFolder && target.StartsWith(source + '\\', StringComparison.OrdinalIgnoreCase))
            throw new FileStorageException($"{entry.Id} can't go inside itself.");
        var caseOnly = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
        var moved = await RunAsync(() =>
        {
            if (!_connection.IsFolder(directory))
                throw new FileStorageException($"There's no folder {folder}.");
            if (!caseOnly && _connection.Find(target) is not null)
                throw new FileStorageException($"{newName} is already there.");
            var handle = _connection.OpenToChange(source, item.IsFolder) ?? throw new FileStorageException($"{entry.Id} is gone.");
            try
            {
                if (caseOnly)
                {
                    // A rename that only changes case: through a working name, for a share that sees one entry.
                    _connection.Rename(handle, Join(directory, $".~{Guid.NewGuid():N}{PathStorageProvider.WorkingSuffix}"), replace: false);
                }
                _connection.Rename(handle, target, replace: false);
            }
            finally
            {
                _connection.Close(handle);
            }
            return _connection.Find(target);
        }, token) ?? throw new FileStorageException($"{newName} was moved, but isn't there now.");
        return Entry(folderId, moved);
    }

    /// <inheritdoc/>
    public Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default)
        => throw new StorageNotSupportedException("An SMB storage doesn't copy on the server: Gears copies through itself.");

    /// <inheritdoc/>
    public Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default)
        => throw new StorageNotSupportedException("An SMB storage has no change feed: it's walked (StorageChanges.Compare).");

    #endregion

    #region The share and its folder

    /// <summary>Runs work on the share, opening it (and the storage's folder, made if it's to be) the first time.</summary>
    private Task<T> RunAsync<T>(Func<T> work, CancellationToken token) => _connection.RunAsync(() =>
    {
        _connection.Open(_share);
        if (!_ready)
        {
            EnsureFolder();
            _ready = true;
        }
        return work();
    }, token);

    private Task RunAsync(Action work, CancellationToken token) => RunAsync(() => { work(); return true; }, token);

    private void EnsureFolder()
    {
        var path = "";
        foreach (var segment in _root)
        {
            path = Join(path, segment);
            var item = _connection.Find(path);
            if (item is { IsFolder: true })
                continue;
            if (item is not null)
                throw new FileStorageException($@"\\{_connection.Server}\{_share}\{path} is a file, not a folder.");
            if (!_createFolder)
                throw new FileStorageException($@"There's no folder \\{_connection.Server}\{_share}\{string.Join('\\', _root)}.");
            _connection.CreateFolder(path);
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

    /// <summary>The share's path for an id, or false when it isn't a well-formed id.</summary>
    private bool TryResolve(string? id, out string path)
    {
        path = string.Join('\\', _root);
        if (string.IsNullOrEmpty(id) || id == "/")
            return true;
        if (id[0] != '/')
            return false;
        var segments = id[1..].Split('/');
        if (!segments.All(PathStorageProvider.ValidName))
            return false;
        path = string.Join('\\', [.. _root, .. segments]);
        return true;
    }

    private string Resolve(string? id)
        => TryResolve(id, out var path) ? path : throw new FileStorageException($"'{id}' isn't a path in this storage (paths start with '/', with no '..').");

    private static string Join(string folder, string name) => folder.Length == 0 ? name : folder + '\\' + name;

    private static int Skip(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
            return 0;
        return int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var skip)
            ? skip
            : throw new ArgumentException($"'{cursor}' isn't a cursor this listing gave.", nameof(cursor));
    }

    /// <summary>Whether an entry is listed: not a working file.</summary>
    private static bool Listed(SmbItem item)
        => !(item.Name.StartsWith(".~", StringComparison.Ordinal) && item.Name.EndsWith(PathStorageProvider.WorkingSuffix, StringComparison.Ordinal));

    private static StorageEntry Entry(string folderId, SmbItem item)
    {
        var id = folderId + "/" + item.Name;
        Dictionary<string, string> properties = [];
        if (item.ReadOnly)
            properties[PathStorageProvider.ReadOnlyProperty] = "true";
        if (item.Hidden)
            properties[PathStorageProvider.HiddenProperty] = "true";
        return new StorageEntry
        {
            Id = id,
            Path = id,
            Name = item.Name,
            IsFolder = item.IsFolder,
            Size = item.IsFolder ? null : item.Size,
            CreatedAt = item.CreatedAt,
            ModifiedAt = item.ModifiedAt,
            ETag = item.IsFolder ? null : string.Create(CultureInfo.InvariantCulture, $"{item.Size:x}-{item.ModifiedAt?.Ticks ?? 0:x}"),
            Properties = properties
        };
    }

    #endregion

    /// <inheritdoc/>
    public void Dispose() => _connection.Dispose();
}

/// <summary>A file on a share, read in the server's chunks: seekable, since its length is known.</summary>
internal sealed class SmbReadStream(SmbConnection connection, object handle, long length) : Stream
{
    private long _position;
    private bool _closed;

    public override bool CanRead => !_closed;
    public override bool CanSeek => !_closed;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var wanted = Wanted(buffer.Length);
        if (wanted == 0)
            return 0;
        var data = connection.Run(() => connection.Read(handle, _position, wanted));
        return Took(data, buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var wanted = Wanted(buffer.Length);
        if (wanted == 0)
            return 0;
        var position = _position;
        var data = await connection.RunAsync(() => connection.Read(handle, position, wanted), cancellationToken);
        return Took(data, buffer.Span);
    }

    private int Wanted(int room)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return (int)Math.Min(Math.Min(room, connection.ReadChunk), Math.Max(0, length - _position));
    }

    private int Took(byte[] data, Span<byte> buffer)
    {
        var count = Math.Min(data.Length, buffer.Length);
        data.AsSpan(0, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        ArgumentOutOfRangeException.ThrowIfNegative(target, nameof(offset));
        return _position = target;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_closed && disposing)
        {
            _closed = true;
            connection.Run(() => { connection.Close(handle); return true; });
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_closed)
        {
            _closed = true;
            await connection.RunAsync(() => connection.Close(handle), CancellationToken.None);
        }
        GC.SuppressFinalize(this);
    }
}
