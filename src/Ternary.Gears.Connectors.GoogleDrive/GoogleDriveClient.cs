using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>Someone Drive names: a file's owner, who last changed it, who's signed in.</summary>
public sealed record DriveUser
{
    /// <summary>Their name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Their email.</summary>
    public string? EmailAddress { get; init; }
}

/// <summary>A file or folder, with the fields the connector asks for (<see cref="GoogleDriveClient.FileFields"/>).</summary>
public sealed record DriveFile
{
    /// <summary>Its id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its name (Drive allows several of one name in a folder; the storage doesn't make them).</summary>
    public string Name { get; init; } = "";

    /// <summary>Its MIME type: <see cref="GoogleDriveClient.FolderType"/> for a folder, <c>application/vnd.google-apps.*</c> for Google's own files.</summary>
    public string MimeType { get; init; } = "";

    /// <summary>The folder it's in (Drive gives one now).</summary>
    public List<string>? Parents { get; init; }

    /// <summary>Its content's size; none for folders and Google's own files.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public long? Size { get; init; }

    /// <summary>The content's MD5, as hex.</summary>
    public string? Md5Checksum { get; init; }

    /// <summary>The content's SHA-256, as hex.</summary>
    public string? Sha256Checksum { get; init; }

    /// <summary>The content's current revision: it changes when the content does.</summary>
    public string? HeadRevisionId { get; init; }

    /// <summary>A number that goes up with every change, to the content or not.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public long? Version { get; init; }

    /// <summary>When it was made.</summary>
    public DateTime? CreatedTime { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTime? ModifiedTime { get; init; }

    /// <summary>Whether it's in the trash.</summary>
    public bool Trashed { get; init; }

    /// <summary>The shared drive it's on; none for My Drive.</summary>
    public string? DriveId { get; init; }

    /// <summary>Its page in Drive.</summary>
    public string? WebViewLink { get; init; }

    /// <summary>Its custom properties (Drive's public <c>properties</c>).</summary>
    public Dictionary<string, string>? Properties { get; init; }

    /// <summary>Who changed it last.</summary>
    public DriveUser? LastModifyingUser { get; init; }

    /// <summary>Who owns it (My Drive files).</summary>
    public List<DriveUser>? Owners { get; init; }

    /// <summary>Whether it's a folder.</summary>
    [JsonIgnore]
    public bool IsFolder => MimeType == GoogleDriveClient.FolderType;

    /// <summary>Whether it's one of Google's own files (a Doc, a Sheet): no content of its own, only exports.</summary>
    [JsonIgnore]
    public bool IsGoogleFile => MimeType.StartsWith(GoogleDriveClient.GoogleTypes, StringComparison.Ordinal) && !IsFolder;
}

/// <summary>A page of files.</summary>
public sealed record DriveFileList
{
    /// <summary>The files.</summary>
    public List<DriveFile> Files { get; init; } = [];

    /// <summary>What to ask with for the next page; null on the last.</summary>
    public string? NextPageToken { get; init; }
}

/// <summary>A shared drive.</summary>
public sealed record SharedDrive
{
    /// <summary>Its id: also its top folder's.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its name.</summary>
    public string Name { get; init; } = "";
}

/// <summary>A page of shared drives.</summary>
public sealed record SharedDriveList
{
    /// <summary>The drives.</summary>
    public List<SharedDrive> Drives { get; init; } = [];

    /// <summary>What to ask with for the next page; null on the last.</summary>
    public string? NextPageToken { get; init; }
}

/// <summary>One change from Drive's change feed.</summary>
public sealed record DriveChange
{
    /// <summary><c>file</c> or <c>drive</c>.</summary>
    public string? ChangeType { get; init; }

    /// <summary>Whether the file is gone, or no longer visible to the credential.</summary>
    public bool Removed { get; init; }

    /// <summary>The file's id.</summary>
    public string? FileId { get; init; }

    /// <summary>The file as it is now; none when it was removed.</summary>
    public DriveFile? File { get; init; }
}

/// <summary>A page of changes.</summary>
public sealed record DriveChangeList
{
    /// <summary>The changes, oldest first.</summary>
    public List<DriveChange> Changes { get; init; } = [];

    /// <summary>What to ask with for more changes now; null when there are no more.</summary>
    public string? NextPageToken { get; init; }

    /// <summary>What to ask with next time, once there are no more now.</summary>
    public string? NewStartPageToken { get; init; }
}

/// <summary>Drive refused a request, or answered with an error.</summary>
/// <param name="status">The HTTP status.</param>
/// <param name="reason">Drive's reason (<c>notFound</c>, <c>storageQuotaExceeded</c>), when it gave one.</param>
/// <param name="message">What happened, for people.</param>
public sealed class GoogleDriveException(HttpStatusCode status, string? reason, string message) : Exception(message)
{
    /// <summary>The HTTP status.</summary>
    public HttpStatusCode Status { get; } = status;

    /// <summary>Drive's reason, when it gave one.</summary>
    public string? Reason { get; } = reason;
}

/// <summary>
/// Every call the connector makes to Drive's REST API (v3), over <see cref="ConnectorHttp"/>:
/// signed in with a Google credential, retried and logged. Shared drives are always included.
/// </summary>
public sealed class GoogleDriveClient : IDisposable
{
    /// <summary>A folder's MIME type.</summary>
    public const string FolderType = "application/vnd.google-apps.folder";

    /// <summary>A shortcut's MIME type: the storage leaves shortcuts out.</summary>
    public const string ShortcutType = "application/vnd.google-apps.shortcut";

    /// <summary>What Google's own files' MIME types start with.</summary>
    public const string GoogleTypes = "application/vnd.google-apps.";

    /// <summary>The fields asked for on every file.</summary>
    public const string FileFields = "id,name,mimeType,parents,size,md5Checksum,sha256Checksum,headRevisionId,version,createdTime,modifiedTime,trashed,driveId,webViewLink,properties,lastModifyingUser(displayName,emailAddress),owners(displayName,emailAddress)";

    /// <summary>How much of an upload goes in one request: a multiple of 256 KiB, as Drive asks.</summary>
    public const int UploadChunk = 8 * 1024 * 1024;

    private static readonly SocketsHttpHandler Network = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };

    /// <summary>How Drive's JSON is read and written.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;

    /// <summary>A client for a Google credential.</summary>
    /// <param name="credentials">The credential.</param>
    /// <param name="logger">Where requests are logged.</param>
    /// <param name="inner">What sends the requests (a test's fake), token requests included; null for the network.</param>
    public GoogleDriveClient(IGoogleCredentials credentials, ILogger? logger = null, HttpMessageHandler? inner = null)
    {
        var authentication = GoogleAuthentication.For(inner);
        var api = credentials.ApiUrl.EndsWith('/') ? credentials.ApiUrl : credentials.ApiUrl + "/";
        _http = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = new Uri(api) }, logger, inner ?? Network);
    }

    /// <summary>A client for a credential, with a run's or the Studio's services: their HTTP handler (a test's) and logging.</summary>
    public static GoogleDriveClient For(IGoogleCredentials credentials, IServiceProvider services)
        => new(credentials, services.GetService<ILoggerFactory>()?.CreateLogger("Ternary.Gears.Connectors.GoogleDrive"), services.GetService<HttpMessageHandler>());

    /// <summary>Who the credential signs in as.</summary>
    public async Task<DriveUser> AboutAsync(CancellationToken token = default)
    {
        var about = await GetJsonAsync<JsonObject>("drive/v3/about?fields=user(displayName,emailAddress)", token);
        return about?["user"]?.Deserialize<DriveUser>(Json) ?? new DriveUser();
    }

    /// <summary>A page of the shared drives the credential sees, those whose name has <paramref name="filter"/> in it.</summary>
    public Task<SharedDriveList> ListDrivesAsync(string? filter, string? pageToken, int pageSize = 100, CancellationToken token = default)
    {
        var query = Query(("pageSize", pageSize.ToString()), ("pageToken", pageToken),
            ("q", string.IsNullOrWhiteSpace(filter) ? null : $"name contains '{Escape(filter)}'"));
        return GetRequiredAsync<SharedDriveList>($"drive/v3/drives{query}", token);
    }

    /// <summary>A file or folder; null when there's none (or the credential can't see it).</summary>
    public async Task<DriveFile?> GetAsync(string id, CancellationToken token = default)
    {
        if (!ValidId(id))
            return null;
        using var response = await _http.GetAsync($"drive/v3/files/{id}{Query(("fields", FileFields), ("supportsAllDrives", "true"))}", token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<DriveFile>(Json, token);
    }

    /// <summary>A page of the files a Drive query finds.</summary>
    /// <param name="q">The query, in Drive's language (<c>'id' in parents and trashed = false</c>).</param>
    /// <param name="driveId">The shared drive to look in; null for what the credential sees outside shared drives (My Drive, shared with it).</param>
    /// <param name="pageToken">The previous page's <see cref="DriveFileList.NextPageToken"/>.</param>
    /// <param name="pageSize">At most this many (Drive gives at most 1000).</param>
    /// <param name="orderBy">How to sort (<c>folder,name</c>).</param>
    /// <param name="token">A token to cancel the call.</param>
    public Task<DriveFileList> ListAsync(string q, string? driveId, string? pageToken, int pageSize, string? orderBy = "folder,name", CancellationToken token = default)
    {
        var query = Query(("q", q), ("fields", $"nextPageToken,files({FileFields})"), ("pageSize", Math.Clamp(pageSize, 1, 1000).ToString()),
            ("pageToken", pageToken), ("orderBy", orderBy), ("supportsAllDrives", "true"), ("includeItemsFromAllDrives", "true"),
            ("corpora", string.IsNullOrEmpty(driveId) ? "user" : "drive"), ("driveId", string.IsNullOrEmpty(driveId) ? null : driveId));
        return GetRequiredAsync<DriveFileList>($"drive/v3/files{query}", token);
    }

    /// <summary>The files and folders in a folder that aren't in the trash, folders first.</summary>
    public Task<DriveFileList> ChildrenAsync(string folderId, string? driveId, string? pageToken, int pageSize, CancellationToken token = default)
        => ListAsync($"'{Escape(folderId)}' in parents and trashed = false", driveId, pageToken, pageSize, "folder,name", token);

    /// <summary>What's called <paramref name="name"/> in a folder, not in the trash.</summary>
    public async Task<List<DriveFile>> NamedAsync(string folderId, string name, string? driveId, CancellationToken token = default)
        => (await ListAsync($"'{Escape(folderId)}' in parents and name = '{Escape(name)}' and trashed = false", driveId, null, 100, null, token)).Files;

    /// <summary>A file's content, or a range of it.</summary>
    /// <exception cref="GoogleDriveException">It's gone.</exception>
    public async Task<Stream> DownloadAsync(string id, long? offset = null, long? length = null, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"drive/v3/files/{id}?alt=media&supportsAllDrives=true");
        if (offset is { } start)
            request.Headers.Range = new RangeHeaderValue(start, length is { } count ? start + count - 1 : null);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            await EnsureAsync(response, token);
            return StorageStreams.OwnedBy(await response.Content.ReadAsStreamAsync(token), response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>One of Google's own files exported as <paramref name="mimeType"/> (Drive exports up to 10 MB).</summary>
    public async Task<Stream> ExportAsync(string id, string mimeType, CancellationToken token = default)
    {
        var response = await _http.GetAsync($"drive/v3/files/{id}/export{Query(("mimeType", mimeType))}", HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            await EnsureAsync(response, token);
            return StorageStreams.OwnedBy(await response.Content.ReadAsStreamAsync(token), response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Makes a folder.</summary>
    public Task<DriveFile> CreateFolderAsync(string parentId, string name, CancellationToken token = default)
        => SendJsonAsync(HttpMethod.Post, $"drive/v3/files{Query(("fields", FileFields), ("supportsAllDrives", "true"))}",
            new JsonObject { ["name"] = name, ["mimeType"] = FolderType, ["parents"] = new JsonArray(parentId) }, token);

    /// <summary>Renames or moves a file or folder, or changes other metadata.</summary>
    /// <param name="id">The file.</param>
    /// <param name="metadata">What to change (<c>name</c>, <c>trashed</c>); null for nothing but its folder.</param>
    /// <param name="addParent">The folder to move it to.</param>
    /// <param name="removeParent">The folder to take it out of.</param>
    /// <param name="token">A token to cancel the call.</param>
    public Task<DriveFile> UpdateAsync(string id, JsonObject? metadata, string? addParent = null, string? removeParent = null, CancellationToken token = default)
        => SendJsonAsync(HttpMethod.Patch, $"drive/v3/files/{id}{Query(("fields", FileFields), ("supportsAllDrives", "true"), ("addParents", addParent), ("removeParents", removeParent))}",
            metadata ?? [], token);

    /// <summary>Copies a file (Drive copies files, not folders).</summary>
    public Task<DriveFile> CopyAsync(string id, string parentId, string name, CancellationToken token = default)
        => SendJsonAsync(HttpMethod.Post, $"drive/v3/files/{id}/copy{Query(("fields", FileFields), ("supportsAllDrives", "true"))}",
            new JsonObject { ["name"] = name, ["parents"] = new JsonArray(parentId) }, token);

    /// <summary>Deletes a file or folder for good (a folder with what's in it). What's gone already is fine.</summary>
    public async Task DeleteAsync(string id, CancellationToken token = default)
    {
        using var response = await _http.DeleteAsync($"drive/v3/files/{id}?supportsAllDrives=true", token);
        if (response.StatusCode != HttpStatusCode.NotFound)
            await EnsureAsync(response, token);
    }

    /// <summary>Gives someone access to a file or folder.</summary>
    /// <param name="id">The file or folder.</param>
    /// <param name="email">Their email.</param>
    /// <param name="role"><c>reader</c>, <c>commenter</c> or <c>writer</c>.</param>
    /// <param name="notify">Whether Google emails them.</param>
    /// <param name="message">The email's message.</param>
    /// <param name="token">A token to cancel the call.</param>
    /// <returns>The permission's id.</returns>
    public async Task<string> ShareAsync(string id, string email, string role, bool notify, string? message, CancellationToken token = default)
    {
        var query = Query(("supportsAllDrives", "true"), ("sendNotificationEmail", notify ? "true" : "false"),
            ("emailMessage", notify && !string.IsNullOrWhiteSpace(message) ? message : null));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"drive/v3/files/{id}/permissions{query}")
        {
            Content = JsonContent.Create(new JsonObject { ["type"] = "user", ["role"] = role, ["emailAddress"] = email })
        };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(Json, token);
        return json?["id"]?.GetValue<string>() ?? "";
    }

    /// <summary>The change feed's token for now: changes after it are what <see cref="ChangesAsync"/> gives.</summary>
    public async Task<string> StartPageTokenAsync(string? driveId, CancellationToken token = default)
    {
        var json = await GetJsonAsync<JsonObject>($"drive/v3/changes/startPageToken{Query(("supportsAllDrives", "true"), ("driveId", string.IsNullOrEmpty(driveId) ? null : driveId))}", token);
        return json?["startPageToken"]?.GetValue<string>() ?? throw new GoogleDriveException(HttpStatusCode.OK, null, "Drive gave no start page token.");
    }

    /// <summary>A page of changes since a token.</summary>
    public Task<DriveChangeList> ChangesAsync(string pageToken, string? driveId, int pageSize = 1000, CancellationToken token = default)
    {
        var query = Query(("pageToken", pageToken), ("pageSize", pageSize.ToString()), ("supportsAllDrives", "true"), ("includeItemsFromAllDrives", "true"),
            ("includeRemoved", "true"), ("driveId", string.IsNullOrEmpty(driveId) ? null : driveId),
            ("fields", $"nextPageToken,newStartPageToken,changes(changeType,removed,fileId,file({FileFields}))"));
        return GetRequiredAsync<DriveChangeList>($"drive/v3/changes{query}", token);
    }

    /// <summary>
    /// Uploads a new file, or new content for one, as a resumable upload sent
    /// <see cref="UploadChunk"/> at a time: the stream is read once, and never held whole.
    /// Nothing is kept unless all of it arrives (and, when <paramref name="length"/> is given,
    /// it's that long).
    /// </summary>
    /// <param name="fileId">The file whose content it replaces; null for a new file.</param>
    /// <param name="metadata">The new file's name and folder (<c>parents</c>); for a replaced file, what else changes.</param>
    /// <param name="content">The content.</param>
    /// <param name="contentType">Its MIME type.</param>
    /// <param name="length">Its length, when it's known; a stream of another length isn't kept.</param>
    /// <param name="token">A token to cancel it: a cancelled upload keeps nothing.</param>
    /// <exception cref="FileStorageException">The content wasn't <paramref name="length"/> bytes.</exception>
    public async Task<DriveFile> UploadAsync(string? fileId, JsonObject metadata, Stream content, string? contentType, long? length, CancellationToken token = default)
    {
        var session = await StartUploadAsync(fileId, metadata, contentType, length, token);
        var finished = false;
        try
        {
            var buffer = new byte[UploadChunk];
            long sent = 0;
            while (true)
            {
                var read = await content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token);
                var last = read < buffer.Length;
                var total = sent + read;
                if (length is { } expected && (total > expected || (last && total != expected)))
                    throw new FileStorageException($"The content was {(last ? total.ToString() : $"more than {expected}")} bytes, not the {expected} it was said to be, so it wasn't kept.");
                var done = await SendChunkAsync(session, buffer.AsMemory(0, read), sent, last ? total : null, token);
                sent = total;
                if (last)
                {
                    finished = true;
                    return done ?? throw new GoogleDriveException(HttpStatusCode.OK, null, "Drive didn't say the upload was complete.");
                }
            }
        }
        finally
        {
            if (!finished)
                await CancelUploadAsync(session);
        }
    }

    private async Task<Uri> StartUploadAsync(string? fileId, JsonObject metadata, string? contentType, long? length, CancellationToken token)
    {
        var address = fileId is null
            ? $"upload/drive/v3/files{Query(("uploadType", "resumable"), ("supportsAllDrives", "true"), ("fields", FileFields))}"
            : $"upload/drive/v3/files/{fileId}{Query(("uploadType", "resumable"), ("supportsAllDrives", "true"), ("fields", FileFields))}";
        using var request = new HttpRequestMessage(fileId is null ? HttpMethod.Post : HttpMethod.Patch, address)
        {
            Content = new StringContent(metadata.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("X-Upload-Content-Type", contentType ?? "application/octet-stream");
        if (length is { } total)
            request.Headers.TryAddWithoutValidation("X-Upload-Content-Length", total.ToString());
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        var session = response.Headers.Location ?? throw new GoogleDriveException(response.StatusCode, null, "Drive started no upload session.");
        return session.IsAbsoluteUri ? session : new Uri(_http.BaseAddress!, session);
    }

    /// <summary>Sends a part of an upload; the file once Drive has all of it, else null.</summary>
    private async Task<DriveFile?> SendChunkAsync(Uri session, ReadOnlyMemory<byte> chunk, long offset, long? total, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ReadOnlyMemoryContent(chunk) };
        request.Content.Headers.ContentRange = chunk.Length == 0
            ? new ContentRangeHeaderValue(total ?? offset)
            : total is { } size ? new ContentRangeHeaderValue(offset, offset + chunk.Length - 1, size) : new ContentRangeHeaderValue(offset, offset + chunk.Length - 1);
        using var response = await _http.SendAsync(request, token);
        if ((int)response.StatusCode == 308)
        {
            // Resume Incomplete: Drive says what it has; it must be everything sent.
            var has = response.Headers.TryGetValues("Range", out var ranges) && ranges.FirstOrDefault() is { } range
                ? long.Parse(range[(range.IndexOf('-') + 1)..]) + 1 : 0;
            if (has != offset + chunk.Length)
                throw new GoogleDriveException(response.StatusCode, null, $"Drive received {has} bytes of the upload, not the {offset + chunk.Length} sent.");
            return null;
        }
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<DriveFile>(Json, token);
    }

    /// <summary>Abandons an upload: nothing of it is kept.</summary>
    private async Task CancelUploadAsync(Uri session)
    {
        try
        {
            using var response = await _http.DeleteAsync(session, CancellationToken.None);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or GearsException or OAuth2Exception)
        {
            // An abandoned session expires on its own within a week.
        }
    }

    private async Task<DriveFile> SendJsonAsync(HttpMethod method, string address, JsonObject body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, address) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<DriveFile>(Json, token) ?? throw new GoogleDriveException(response.StatusCode, null, "Drive answered with no file.");
    }

    private async Task<T?> GetJsonAsync<T>(string address, CancellationToken token)
    {
        using var response = await _http.GetAsync(address, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<T>(Json, token);
    }

    private async Task<T> GetRequiredAsync<T>(string address, CancellationToken token)
        => await GetJsonAsync<T>(address, token) ?? throw new GoogleDriveException(HttpStatusCode.OK, null, "Drive answered with nothing.");

    /// <summary>Throws <see cref="GoogleDriveException"/> with Drive's own message when the request failed.</summary>
    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
            return;
        string? reason = null, message = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(token);
            if (JsonNode.Parse(body) is JsonObject json && json["error"] is JsonObject error)
            {
                message = error["message"]?.GetValue<string>();
                reason = (error["errors"] as JsonArray)?.FirstOrDefault()?["reason"]?.GetValue<string>() ?? error["status"]?.GetValue<string>();
            }
        }
        catch (JsonException)
        {
        }
        var status = (int)response.StatusCode;
        throw new GoogleDriveException(response.StatusCode, reason, response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => $"Google refused the credential ({status}): {message ?? "sign in again."}",
            HttpStatusCode.Forbidden => $"Google Drive refused it ({reason ?? status.ToString()}): {message ?? "the credential may not do this."}",
            HttpStatusCode.NotFound => $"Google Drive has no such file, or the credential can't see it: {message}",
            _ => $"Google Drive answered {status} {response.ReasonPhrase}{(message is null ? "." : $": {message}")}"
        });
    }

    /// <summary>Whether a text can be a Drive id (letters, digits, <c>-</c> and <c>_</c>), so it goes in an address unescaped.</summary>
    public static bool ValidId(string? id) => !string.IsNullOrEmpty(id) && id.Length <= 200 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>A value as Drive's query language quotes it: backslashes and quotes escaped.</summary>
    public static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    private static string Query(params (string Name, string? Value)[] values)
    {
        var parts = values.Where(v => v.Value != null).Select(v => $"{v.Name}={Uri.EscapeDataString(v.Value!)}").ToList();
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();
}
