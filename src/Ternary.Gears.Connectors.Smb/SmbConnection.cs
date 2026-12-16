using System.Net;
using System.Net.Sockets;
using SMBLibrary;
using SMBLibrary.Client;
using Ternary.Data;
using SmbFileAttributes = SMBLibrary.FileAttributes;

namespace Ternary.Gears.Connectors.Smb;

/// <summary>An entry as the server describes it: its name, kind, size, times and attributes.</summary>
internal sealed record SmbItem(string Name, bool IsFolder, long Size, DateTime? CreatedAt, DateTime? ModifiedAt, bool ReadOnly, bool Hidden);

/// <summary>
/// A signed-in session on an SMB server (SMBLibrary's <see cref="SMB2Client"/>), and one share on
/// it once <see cref="Open"/>ed. SMBLibrary's calls block and one session takes one request at a
/// time, so every call goes through <see cref="RunAsync{T}"/>: one at a time, on the thread pool.
/// Paths are the share's, backslash-separated and without a leading one (<c>Invoices\2026</c>;
/// empty for the share's root).
/// </summary>
internal sealed class SmbConnection : IDisposable
{
    /// <summary>How long a request may take before the session is given up.</summary>
    private const int ResponseTimeout = 30_000;

    /// <summary>The most a read or write sends at once (the server may allow less).</summary>
    private const int MaxChunk = 4 * 1024 * 1024;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SmbCredentials _credentials;
    private PortClient? _client;
    private ISMBFileStore? _share;
    private string? _shareName;

    public SmbConnection(SmbCredentials credentials) => _credentials = credentials;

    /// <summary>The server, as the credential names it.</summary>
    public string Server => _credentials.Server.Trim();

    /// <summary>The share this connection is on, once opened.</summary>
    public string? ShareName => _shareName;

    /// <summary>How much one read takes.</summary>
    public int ReadChunk => (int)Math.Min(_client?.MaxReadSize ?? 65536, MaxChunk);

    /// <summary>How much one write sends.</summary>
    public int WriteChunk => (int)Math.Min(_client?.MaxWriteSize ?? 65536, MaxChunk);

    /// <summary>Runs <paramref name="work"/> once nothing else is, connecting (again) first when the session isn't up.</summary>
    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await _gate.WaitAsync(token);
        try
        {
            return await Task.Run(() =>
            {
                EnsureConnected();
                return work();
            }, token);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc cref="RunAsync{T}(Func{T}, CancellationToken)"/>
    public Task RunAsync(Action work, CancellationToken token) => RunAsync(() => { work(); return true; }, token);

    /// <summary>The same as <see cref="RunAsync{T}"/>, blocking: for a stream's synchronous reads.</summary>
    public T Run<T>(Func<T> work)
    {
        _gate.Wait();
        try
        {
            EnsureConnected();
            return work();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Opens <paramref name="share"/> for the calls that follow (inside <see cref="RunAsync{T}"/>).</summary>
    /// <exception cref="FileStorageException">There's no such share, or the account may not use it.</exception>
    public void Open(string share)
    {
        if (_share != null && string.Equals(_shareName, share, StringComparison.OrdinalIgnoreCase))
            return;
        _share?.Disconnect();
        _share = null;
        var tree = _client!.TreeConnect(share, out var status);
        if (status != NTStatus.STATUS_SUCCESS || tree is null)
            throw status switch
            {
                NTStatus.STATUS_BAD_NETWORK_NAME => new FileStorageException($"{Server} has no share {share}."),
                NTStatus.STATUS_ACCESS_DENIED => new FileStorageException($"The account may not use the share {share} on {Server}."),
                _ => Failed($"The share {share} on {Server} couldn't be opened", status)
            };
        _share = tree;
        _shareName = share;
    }

    /// <summary>The server's shares, but for its administrative ones (<c>C$</c>, <c>IPC$</c>).</summary>
    public List<string> Shares()
    {
        var shares = _client!.ListShares(out var status);
        if (status != NTStatus.STATUS_SUCCESS)
            throw status == NTStatus.STATUS_ACCESS_DENIED
                ? new FileStorageException($"The account may not list {Server}'s shares: type the share's name.")
                : Failed($"{Server}'s shares couldn't be listed", status);
        return [.. shares.Where(s => !s.EndsWith('$')).Order(StringComparer.OrdinalIgnoreCase)];
    }

    #region Files and folders (on the open share)

    /// <summary>What's in a folder, but <c>.</c> and <c>..</c>; null when there's no such folder.</summary>
    public List<SmbItem>? List(string folder)
    {
        var handle = OpenFolder(folder, AccessMask.GENERIC_READ, CreateDisposition.FILE_OPEN, out var status);
        if (handle is null)
            return Missing(status) ? null : throw Failed($"{Shown(folder)} couldn't be opened", status);
        try
        {
            return Query(handle, "*", folder) ?? [];
        }
        finally
        {
            Store.CloseFile(handle);
        }
    }

    /// <summary>The entry at <paramref name="path"/> (not the root), or null when there's none.</summary>
    public SmbItem? Find(string path)
    {
        var (parent, name) = Split(path);
        var handle = OpenFolder(parent, AccessMask.GENERIC_READ, CreateDisposition.FILE_OPEN, out var status);
        if (handle is null)
            return Missing(status) || status == NTStatus.STATUS_NOT_A_DIRECTORY ? null : throw Failed($"{Shown(parent)} couldn't be opened", status);
        try
        {
            // The name has no wildcards (names are checked), so it finds the entry itself, in the server's case.
            return Query(handle, name, parent)?.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Store.CloseFile(handle);
        }
    }

    /// <summary>Whether <paramref name="path"/> is a folder (the root is).</summary>
    public bool IsFolder(string path) => path.Length == 0 || Find(path) is { IsFolder: true };

    /// <summary>Makes a folder.</summary>
    /// <exception cref="FileStorageException">Its name is taken, or its parent isn't there.</exception>
    public void CreateFolder(string path)
    {
        var handle = OpenFolder(path, AccessMask.GENERIC_READ | AccessMask.GENERIC_WRITE, CreateDisposition.FILE_CREATE, out var status);
        if (handle is null)
            throw status == NTStatus.STATUS_OBJECT_NAME_COLLISION
                ? new FileStorageException($"{Split(path).Name} is already there.")
                : Failed($"{Shown(path)} couldn't be made", status);
        Store.CloseFile(handle);
    }

    /// <summary>Opens a file to read.</summary>
    /// <exception cref="FileStorageException">It's gone.</exception>
    public object OpenRead(string path)
    {
        var status = Store.CreateFile(out var handle, out _, path, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, SmbFileAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        if (status != NTStatus.STATUS_SUCCESS)
            throw Missing(status) ? new FileStorageException($"{Shown(path)} is gone.") : Failed($"{Shown(path)} couldn't be opened", status);
        return handle;
    }

    /// <summary>Up to <paramref name="count"/> bytes from <paramref name="offset"/>; empty at the end.</summary>
    public byte[] Read(object handle, long offset, int count)
    {
        var status = Store.ReadFile(out var data, handle, offset, Math.Min(count, ReadChunk));
        if (status == NTStatus.STATUS_END_OF_FILE)
            return [];
        if (status != NTStatus.STATUS_SUCCESS)
            throw Failed("The file couldn't be read", status);
        return data ?? [];
    }

    /// <summary>Makes a new file to write, open to rename and delete too.</summary>
    /// <exception cref="FileStorageException">The name is taken, or the folder isn't there.</exception>
    public object CreateFile(string path)
    {
        var status = Store.CreateFile(out var handle, out _, path, AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE, SmbFileAttributes.Normal,
            ShareAccess.None, CreateDisposition.FILE_CREATE, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        if (status != NTStatus.STATUS_SUCCESS)
            throw Failed($"{Shown(path)} couldn't be made", status);
        return handle;
    }

    /// <summary>Writes all of <paramref name="data"/> at <paramref name="offset"/>.</summary>
    public void Write(object handle, long offset, ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            var part = data[..Math.Min(data.Length, WriteChunk)].ToArray();
            var status = Store.WriteFile(out var written, handle, offset, part);
            if (status != NTStatus.STATUS_SUCCESS)
                throw Failed("The file couldn't be written", status);
            if (written <= 0)
                throw new FileStorageException($"{Server} took none of a write.");
            offset += written;
            data = data[written..];
        }
    }

    /// <summary>Renames an open file or folder to <paramref name="target"/> (a path from the share's root).</summary>
    /// <exception cref="FileStorageException">The target's name is taken (and isn't to be replaced).</exception>
    public void Rename(object handle, string target, bool replace)
    {
        var status = Store.SetFileInformation(handle, new FileRenameInformationType2 { FileName = target, ReplaceIfExists = replace });
        if (status != NTStatus.STATUS_SUCCESS)
            throw status is NTStatus.STATUS_OBJECT_NAME_COLLISION or NTStatus.STATUS_ACCESS_DENIED && !replace
                ? new FileStorageException($"{Split(target).Name} is already there.")
                : Failed($"{Shown(target)} couldn't be named", status);
    }

    /// <summary>Marks an open entry to be deleted when it's closed.</summary>
    public void DeleteOnClose(object handle)
    {
        var status = Store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
        if (status != NTStatus.STATUS_SUCCESS)
            throw Failed("It couldn't be deleted", status);
    }

    /// <summary>Opens an entry to move or delete it; null when it's gone.</summary>
    public object? OpenToChange(string path, bool folder)
    {
        var status = Store.CreateFile(out var handle, out _, path, AccessMask.DELETE | AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE,
            folder ? SmbFileAttributes.Directory : SmbFileAttributes.Normal, ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
            (folder ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE) | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        if (status == NTStatus.STATUS_SUCCESS)
            return handle;
        if (Missing(status))
            return null;
        throw status == NTStatus.STATUS_SHARING_VIOLATION
            ? new FileStorageException($"{Shown(path)} is open elsewhere, so it can't be changed now.")
            : Failed($"{Shown(path)} couldn't be opened", status);
    }

    /// <summary>Deletes a file, or an empty folder; nothing when it's gone. A read-only file loses that first.</summary>
    public void Delete(string path, bool folder)
    {
        var handle = OpenToChange(path, folder);
        if (handle is null)
            return;
        try
        {
            var status = Store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
            if (status == NTStatus.STATUS_CANNOT_DELETE && !folder)
            {
                Store.CloseFile(handle);
                handle = null;
                ClearReadOnly(path);
                handle = OpenToChange(path, folder);
                if (handle is null)
                    return;
                status = Store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
            }
            if (status is not (NTStatus.STATUS_SUCCESS or NTStatus.STATUS_DELETE_PENDING))
                throw status == NTStatus.STATUS_DIRECTORY_NOT_EMPTY
                    ? new FileStorageException($"{Shown(path)} still has something in it.")
                    : Failed($"{Shown(path)} couldn't be deleted", status);
        }
        finally
        {
            if (handle != null)
                Store.CloseFile(handle);
        }
    }

    /// <summary>Closes a handle, giving up on errors (the session may be gone).</summary>
    public void Close(object handle)
    {
        try
        {
            Store.CloseFile(handle);
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidOperationException)
        {
        }
    }

    private void ClearReadOnly(string path)
    {
        var status = Store.CreateFile(out var handle, out _, path, AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE, SmbFileAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        if (status != NTStatus.STATUS_SUCCESS)
            throw Failed($"{Shown(path)} is read-only and couldn't be made writable", status);
        try
        {
            Store.SetFileInformation(handle, new FileBasicInformation { FileAttributes = SmbFileAttributes.Normal });
        }
        finally
        {
            Store.CloseFile(handle);
        }
    }

    private object? OpenFolder(string path, AccessMask access, CreateDisposition disposition, out NTStatus status)
    {
        status = Store.CreateFile(out var handle, out _, path, access | AccessMask.SYNCHRONIZE, SmbFileAttributes.Directory,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, disposition,
            CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        return status == NTStatus.STATUS_SUCCESS ? handle : null;
    }

    /// <summary>The entries in an open folder matching <paramref name="pattern"/>; null when none match.</summary>
    private List<SmbItem>? Query(object handle, string pattern, string folder)
    {
        var status = Store.QueryDirectory(out var found, handle, pattern, FileInformationClass.FileDirectoryInformation);
        if (status is not (NTStatus.STATUS_SUCCESS or NTStatus.STATUS_NO_MORE_FILES))
            return status == NTStatus.STATUS_NO_SUCH_FILE || Missing(status) ? null : throw Failed($"{Shown(folder)} couldn't be listed", status);
        return [.. found.OfType<FileDirectoryInformation>()
            .Where(i => i.FileName is not ("." or ".."))
            .Select(i => new SmbItem(i.FileName, i.FileAttributes.HasFlag(SmbFileAttributes.Directory), i.EndOfFile,
                Utc(i.CreationTime), Utc(i.LastWriteTime), i.FileAttributes.HasFlag(SmbFileAttributes.ReadOnly), i.FileAttributes.HasFlag(SmbFileAttributes.Hidden)))];
    }

    private static DateTime? Utc(DateTime time) => time == default ? null : time.Kind == DateTimeKind.Utc ? time : DateTime.SpecifyKind(time.ToUniversalTime(), DateTimeKind.Utc);

    private ISMBFileStore Store => _share ?? throw new InvalidOperationException("No share is open.");

    #endregion

    #region The session

    private void EnsureConnected()
    {
        if (_client is { IsConnected: true })
            return;
        var share = _shareName;
        Drop();
        var client = new PortClient();
        var address = Address(Server);
        var port = _credentials.Port is > 0 and <= 65535 ? _credentials.Port : SMB2Client.DirectTCPPort;
        if (!client.ConnectTo(address, port))
            throw new FileStorageException($"{Server} couldn't be reached on port {port}.");
        var status = client.Login(_credentials.Domain?.Trim() ?? "", _credentials.User?.Trim() ?? "", _credentials.Password ?? "");
        if (status != NTStatus.STATUS_SUCCESS)
        {
            client.Disconnect();
            throw status switch
            {
                NTStatus.STATUS_LOGON_FAILURE => new FileStorageException($"{Server} refused the user name or password."),
                NTStatus.STATUS_ACCOUNT_DISABLED or NTStatus.STATUS_ACCOUNT_LOCKED_OUT or NTStatus.STATUS_ACCOUNT_EXPIRED or NTStatus.STATUS_PASSWORD_EXPIRED
                    => new FileStorageException($"{Server} refused the account: {Describe(status)}."),
                _ => Failed($"{Server} didn't sign in", status)
            };
        }
        _client = client;
        // A dropped session is opened again on the share it was on.
        if (share != null)
            Open(share);
    }

    private static IPAddress Address(string server)
    {
        if (string.IsNullOrWhiteSpace(server))
            throw new FileStorageException("Name the server.");
        if (IPAddress.TryParse(server, out var address))
            return address;
        try
        {
            var all = Dns.GetHostAddresses(server);
            return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.First();
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException)
        {
            throw new FileStorageException($"There's no server {server}: {e.Message}");
        }
    }

    private void Drop()
    {
        var client = _client;
        _client = null;
        _share = null;
        if (client is null)
            return;
        try
        {
            if (client.IsConnected)
                client.Logoff();
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidOperationException)
        {
        }
        client.Disconnect();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _gate.Wait();
        try
        {
            try
            {
                _share?.Disconnect();
            }
            catch (Exception e) when (e is IOException or SocketException or InvalidOperationException)
            {
            }
            Drop();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>SMBLibrary's client, with its connect on a port (which it keeps to subclasses).</summary>
    private sealed class PortClient() : SMB2Client(ResponseTimeout)
    {
        public bool ConnectTo(IPAddress address, int port) => Connect(address, SMBTransportType.DirectTCPTransport, port);
    }

    #endregion

    #region Paths and errors

    /// <summary>A path's folder and name.</summary>
    public static (string Folder, string Name) Split(string path)
    {
        var at = path.LastIndexOf('\\');
        return at < 0 ? ("", path) : (path[..at], path[(at + 1)..]);
    }

    /// <summary>Whether a status means there's nothing at the path.</summary>
    public static bool Missing(NTStatus status)
        => status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE
            or NTStatus.STATUS_DELETE_PENDING or NTStatus.STATUS_OBJECT_NAME_INVALID;

    private string Shown(string path) => $@"\\{Server}\{_shareName}{(path.Length > 0 ? @"\" + path : "")}";

    private static FileStorageException Failed(string what, NTStatus status) => new($"{what}: {Describe(status)}.");

    private static string Describe(NTStatus status) => status switch
    {
        NTStatus.STATUS_ACCESS_DENIED => "the account isn't allowed",
        NTStatus.STATUS_SHARING_VIOLATION => "it's open elsewhere",
        NTStatus.STATUS_DISK_FULL => "the share is full",
        NTStatus.STATUS_OBJECT_NAME_COLLISION => "the name is taken",
        NTStatus.STATUS_ACCOUNT_DISABLED => "it's disabled",
        NTStatus.STATUS_ACCOUNT_LOCKED_OUT => "it's locked out",
        NTStatus.STATUS_ACCOUNT_EXPIRED => "it has expired",
        NTStatus.STATUS_PASSWORD_EXPIRED => "its password has expired",
        _ => status.ToString()
    };

    #endregion
}
