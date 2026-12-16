using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;

namespace Ternary.Gears.Connectors.Box;

/// <summary>Someone Box names: the signed-in account, who made or changed an item.</summary>
public sealed record BoxUser
{
    /// <summary>Their id.</summary>
    public string? Id { get; init; }

    /// <summary>Their name.</summary>
    public string? Name { get; init; }

    /// <summary>Their login (email).</summary>
    public string? Login { get; init; }
}

/// <summary>A folder in an item's path, or its parent.</summary>
public sealed record BoxFolderRef
{
    /// <summary>Its id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its name.</summary>
    public string? Name { get; init; }
}

/// <summary>The folders above an item, from All Files down to its parent.</summary>
public sealed record BoxPathCollection
{
    /// <summary>The folders, top first.</summary>
    public List<BoxFolderRef> Entries { get; init; } = [];
}

/// <summary>A file's current version.</summary>
public sealed record BoxFileVersion
{
    /// <summary>Its id: it changes with each new version.</summary>
    public string? Id { get; init; }
}

/// <summary>A shared link.</summary>
public sealed record BoxSharedLink
{
    /// <summary>The link.</summary>
    public string? Url { get; init; }

    /// <summary>Who it lets in: <c>open</c>, <c>company</c> or <c>collaborators</c>.</summary>
    public string? Access { get; init; }
}

/// <summary>A file, folder or web link, with the fields the connector asks for (<see cref="BoxClient.ItemFields"/>).</summary>
public sealed record BoxItem
{
    /// <summary><c>file</c>, <c>folder</c> or <c>web_link</c>.</summary>
    public string Type { get; init; } = "";

    /// <summary>Its id, which stays the same when it moves.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its name.</summary>
    public string Name { get; init; } = "";

    /// <summary>A file's size, or what a folder holds.</summary>
    public long? Size { get; init; }

    /// <summary>A file's SHA-1, as hex.</summary>
    public string? Sha1 { get; init; }

    /// <summary>Changes with each change to the item.</summary>
    public string? Etag { get; init; }

    /// <summary>A file's current version.</summary>
    public BoxFileVersion? FileVersion { get; init; }

    /// <summary>When it was made.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset? ModifiedAt { get; init; }

    /// <summary>Who made it.</summary>
    public BoxUser? CreatedBy { get; init; }

    /// <summary>Who changed it last.</summary>
    public BoxUser? ModifiedBy { get; init; }

    /// <summary>The folder it's in; none for All Files.</summary>
    public BoxFolderRef? Parent { get; init; }

    /// <summary>The folders above it.</summary>
    public BoxPathCollection? PathCollection { get; init; }

    /// <summary><c>active</c>, <c>trashed</c> or <c>deleted</c>.</summary>
    public string? ItemStatus { get; init; }

    /// <summary>Its shared link, when it has one.</summary>
    public BoxSharedLink? SharedLink { get; init; }

    /// <summary>Its metadata, as asked for (<c>metadata.global.properties</c>).</summary>
    public JsonObject? Metadata { get; init; }

    /// <summary>Whether it's a folder.</summary>
    [JsonIgnore]
    public bool IsFolder => Type == "folder";

    /// <summary>Whether it's a file.</summary>
    [JsonIgnore]
    public bool IsFile => Type == "file";

    /// <summary>Whether it's there: not in the trash, not deleted.</summary>
    [JsonIgnore]
    public bool IsActive => ItemStatus is null or "active";

    /// <summary>Its custom properties: the <c>global/properties</c> metadata, without Box's own <c>$</c> keys.</summary>
    [JsonIgnore]
    public IEnumerable<KeyValuePair<string, string>> Properties
        => Metadata?["global"]?["properties"] is JsonObject properties
            ? properties.Where(p => !p.Key.StartsWith('$') && p.Value is JsonValue).Select(p => new KeyValuePair<string, string>(p.Key, p.Value!.ToString()))
            : [];
}

/// <summary>A page of a folder's items.</summary>
public sealed record BoxItemPage
{
    /// <summary>The items.</summary>
    public List<BoxItem> Entries { get; init; } = [];

    /// <summary>What to ask with for the next page; null or empty on the last.</summary>
    public string? NextMarker { get; init; }
}

/// <summary>A page of what a search finds.</summary>
public sealed record BoxSearchPage
{
    /// <summary>The items.</summary>
    public List<BoxItem> Entries { get; init; } = [];

    /// <summary>How many there are in all.</summary>
    public int TotalCount { get; init; }

    /// <summary>Where this page starts.</summary>
    public int Offset { get; init; }
}

/// <summary>One event from Box's event stream.</summary>
public sealed record BoxEvent
{
    /// <summary>What happened: <c>ITEM_UPLOAD</c>, <c>ITEM_MOVE</c>, <c>ITEM_TRASH</c>….</summary>
    public string? EventType { get; init; }

    /// <summary>The item it happened to, as it was then.</summary>
    public BoxItem? Source { get; init; }
}

/// <summary>A page of events.</summary>
public sealed record BoxEventPage
{
    /// <summary>The events.</summary>
    public List<BoxEvent> Entries { get; init; } = [];

    /// <summary>Where to read from next.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long NextStreamPosition { get; init; }
}

/// <summary>Box refused a request, or answered with an error.</summary>
/// <param name="status">The HTTP status.</param>
/// <param name="code">Box's code (<c>not_found</c>, <c>item_name_in_use</c>), when it gave one.</param>
/// <param name="message">What happened, for people.</param>
/// <param name="conflict">The item that holds the name, when Box refused a name as taken.</param>
public sealed class BoxException(HttpStatusCode status, string? code, string message, BoxItem? conflict = null) : Exception(message)
{
    /// <summary>The HTTP status.</summary>
    public HttpStatusCode Status { get; } = status;

    /// <summary>Box's code, when it gave one.</summary>
    public string? Code { get; } = code;

    /// <summary>The item that holds the name, when Box refused a name as taken (<c>item_name_in_use</c>).</summary>
    public BoxItem? Conflict { get; } = conflict;
}

/// <summary>
/// Every call the connector makes to Box's REST API (2.0), over <see cref="ConnectorHttp"/>:
/// signed in with a Box credential, retried and logged. Uploads go through a client that doesn't
/// retry, so content streams instead of being held; downloads follow Box's signed address without
/// the credential.
/// </summary>
public sealed class BoxClient : IDisposable
{
    /// <summary>The fields asked for on every item.</summary>
    public const string ItemFields = "type,id,name,size,sha1,etag,file_version,created_at,modified_at,created_by,modified_by,parent,path_collection,item_status,shared_link,metadata.global.properties";

    /// <summary>The most a file can be to go up in one request; Box takes upload sessions from 20 MB.</summary>
    public const long SessionThreshold = 20_000_000;

    /// <summary>What's held in memory before a write of unknown length goes to a temporary file.</summary>
    public const int MemoryLimit = 4 * 1024 * 1024;

    private static readonly SocketsHttpHandler Network = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };

    /// <summary>How Box's JSON is read and written.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly HttpClient _upload;
    private readonly HttpClient _plain;
    private readonly Uri _uploadBase;

    /// <summary>Box's API address the client uses.</summary>
    public Uri Api { get; }

    /// <summary>A client for a Box credential.</summary>
    /// <param name="credentials">The credential.</param>
    /// <param name="logger">Where requests are logged.</param>
    /// <param name="inner">What sends the requests (a test's fake), token requests included; null for the network.</param>
    public BoxClient(IBoxCredentials credentials, ILogger? logger = null, HttpMessageHandler? inner = null)
    {
        var authentication = BoxAuthentication.For(inner);
        var api = Api = new Uri(credentials.ApiUrl.EndsWith('/') ? credentials.ApiUrl : credentials.ApiUrl + "/");
        _uploadBase = new Uri(credentials.UploadUrl.EndsWith('/') ? credentials.UploadUrl : credentials.UploadUrl + "/");
        _http = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = api }, logger, inner ?? Network);
        // A retried upload would have to hold its content to send it again: uploads are tried once.
        _upload = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = _uploadBase, MaxAttempts = 1, Timeout = TimeSpan.FromHours(1) },
            logger, inner ?? Network);
        _plain = ConnectorHttp.Create(null, new ConnectorHttpOptions { Timeout = TimeSpan.FromMinutes(10) }, logger, inner ?? Network);
    }

    /// <summary>A client for a credential, with a run's or the Studio's services: their HTTP handler (a test's) and logging.</summary>
    public static BoxClient For(IBoxCredentials credentials, IServiceProvider services)
        => new(credentials, services.GetService<ILoggerFactory>()?.CreateLogger("Ternary.Gears.Connectors.Box"), services.GetService<HttpMessageHandler>());

    /// <summary>Who the credential signs in (or acts) as.</summary>
    public Task<BoxUser> MeAsync(CancellationToken token = default) => GetRequiredAsync<BoxUser>("users/me?fields=id,name,login", token);

    #region Items
    /// <summary>A file; null when there's none (or the credential can't see it).</summary>
    public Task<BoxItem?> FileAsync(string id, CancellationToken token = default)
        => ValidId(id) ? GetOrNullAsync<BoxItem>($"files/{id}?fields={ItemFields}", token) : Task.FromResult<BoxItem?>(null);

    /// <summary>A folder; null when there's none (or the credential can't see it).</summary>
    public Task<BoxItem?> FolderAsync(string id, CancellationToken token = default)
        => ValidId(id) ? GetOrNullAsync<BoxItem>($"folders/{id}?fields={ItemFields}", token) : Task.FromResult<BoxItem?>(null);

    /// <summary>A file or a folder, whichever the id is; null when it's neither.</summary>
    public async Task<BoxItem?> ItemAsync(string id, CancellationToken token = default)
        => await FileAsync(id, token) ?? await FolderAsync(id, token);

    /// <summary>A page of a folder's items.</summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="marker">The previous page's <see cref="BoxItemPage.NextMarker"/>.</param>
    /// <param name="limit">At most this many (Box gives at most 1000).</param>
    /// <param name="token">A token to cancel the call.</param>
    public Task<BoxItemPage> ItemsAsync(string folderId, string? marker, int limit, CancellationToken token = default)
        => GetRequiredAsync<BoxItemPage>($"folders/{folderId}/items?fields={ItemFields}&usemarker=true&limit={Math.Clamp(limit, 1, 1000)}"
            + (string.IsNullOrEmpty(marker) ? "" : $"&marker={Uri.EscapeDataString(marker)}"), token);

    /// <summary>A page of the folders a search by name finds.</summary>
    public Task<BoxSearchPage> SearchFoldersAsync(string text, int offset, int limit, CancellationToken token = default)
        => GetRequiredAsync<BoxSearchPage>($"search?query={Uri.EscapeDataString(text)}&type=folder&content_types=name&fields={ItemFields}&limit={Math.Clamp(limit, 1, 200)}&offset={offset}", token);

    /// <summary>A file's content, or a range of it. Box answers with a signed download address, which is read without the credential.</summary>
    /// <exception cref="BoxException">It's gone.</exception>
    public async Task<Stream> DownloadAsync(string id, long? offset = null, long? length = null, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"files/{id}/content");
        Range(request, offset, length);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect && response.Headers.Location is { } location)
            {
                var target = location.IsAbsoluteUri ? location : new Uri(request.RequestUri!, location);
                response.Dispose();
                using var download = new HttpRequestMessage(HttpMethod.Get, target);
                Range(download, offset, length);
                response = await _plain.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, token);
            }
            await EnsureAsync(response, token);
            var stream = await response.Content.ReadAsStreamAsync(token);
            if (offset is { } start && response.StatusCode == HttpStatusCode.OK && (start > 0 || length != null))
                stream = new PartStream(stream, start, length);
            return StorageStreams.OwnedBy(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static void Range(HttpRequestMessage request, long? offset, long? length)
    {
        if (offset is { } start)
            request.Headers.Range = new RangeHeaderValue(start, length is { } count ? start + count - 1 : null);
    }

    /// <summary>
    /// What holds a name in a folder (Box's preflight check, which doesn't upload anything): null
    /// when it's free, else the file or folder that has it. Box compares names ignoring case.
    /// </summary>
    public async Task<BoxItem?> NameTakenAsync(string folderId, string name, long? size, CancellationToken token = default)
    {
        var body = new JsonObject { ["name"] = name, ["parent"] = new JsonObject { ["id"] = folderId } };
        if (size is { } length)
            body["size"] = length;
        using var request = new HttpRequestMessage(HttpMethod.Options, "files/content") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, token);
        if (response.IsSuccessStatusCode)
            return null;
        try
        {
            await EnsureAsync(response, token);
            return null;
        }
        catch (BoxException e) when (e.Code == "item_name_in_use" && e.Conflict != null)
        {
            return e.Conflict;
        }
    }

    /// <summary>Makes a folder; a taken name is refused (<c>item_name_in_use</c>).</summary>
    public Task<BoxItem> CreateFolderAsync(string parentId, string name, CancellationToken token = default)
        => SendItemAsync(HttpMethod.Post, $"folders?fields={ItemFields}", new JsonObject { ["name"] = name, ["parent"] = new JsonObject { ["id"] = parentId } }, token);

    /// <summary>Renames or moves a file or folder (<c>name</c>, <c>parent</c>), or changes what else Box lets change (<c>shared_link</c>).</summary>
    public Task<BoxItem> UpdateAsync(BoxItem item, JsonObject changes, CancellationToken token = default)
        => SendItemAsync(HttpMethod.Put, $"{Kind(item)}/{item.Id}?fields={ItemFields}", changes, token);

    /// <summary>Copies a file or a folder (with what's in it) into a folder.</summary>
    public Task<BoxItem> CopyAsync(BoxItem item, string parentId, string name, CancellationToken token = default)
        => SendItemAsync(HttpMethod.Post, $"{Kind(item)}/{item.Id}/copy?fields={ItemFields}",
            new JsonObject { ["parent"] = new JsonObject { ["id"] = parentId }, ["name"] = name }, token);

    /// <summary>Moves a file or a folder (with what's in it) to the trash, and, <paramref name="forGood"/>, out of it. What's gone already is fine.</summary>
    public async Task DeleteAsync(BoxItem item, bool forGood, CancellationToken token = default)
    {
        using (var response = await _http.DeleteAsync($"{Kind(item)}/{item.Id}{(item.IsFolder ? "?recursive=true" : "")}", token))
            if (response.StatusCode != HttpStatusCode.NotFound)
                await EnsureAsync(response, token);
        if (!forGood)
            return;
        using var purged = await _http.DeleteAsync($"{Kind(item)}/{item.Id}/trash", token);
        if (purged.StatusCode != HttpStatusCode.NotFound)
            await EnsureAsync(purged, token);
    }

    /// <summary>
    /// Sets a file's or folder's metadata of a template (<c>global</c> <c>properties</c> for
    /// free-form keys): a new instance, or the keys changed in the one that's there. Returns the
    /// instance as it is now.
    /// </summary>
    /// <exception cref="BoxException">The template isn't there, or a value doesn't fit it.</exception>
    public async Task<JsonObject> SetMetadataAsync(BoxItem item, string scope, string template, IReadOnlyDictionary<string, JsonNode?> values, CancellationToken token = default)
    {
        var address = $"{Kind(item)}/{item.Id}/metadata/{Uri.EscapeDataString(scope)}/{Uri.EscapeDataString(template)}";
        var body = new JsonObject();
        foreach (var (key, value) in values)
            body[key] = value?.DeepClone();
        using (var created = await _http.PostAsync(address, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            if (created.StatusCode != HttpStatusCode.Conflict)
            {
                await EnsureAsync(created, token);
                return await created.Content.ReadFromJsonAsync<JsonObject>(Json, token) ?? [];
            }
        }
        // There's an instance: change its keys (JSON Patch), adding the ones it hasn't.
        var current = await GetRequiredAsync<JsonObject>(address, token);
        var operations = new JsonArray();
        foreach (var (key, value) in values)
            operations.Add(new JsonObject
            {
                ["op"] = value is null ? "remove" : current.ContainsKey(key) ? "replace" : "add",
                ["path"] = "/" + key.Replace("~", "~0").Replace("/", "~1"),
                ["value"] = value?.DeepClone()
            });
        foreach (var operation in operations.OfType<JsonObject>().Where(o => o["op"]!.GetValue<string>() == "remove").ToList())
            if (!current.ContainsKey(operation["path"]!.GetValue<string>()[1..]))
                operations.Remove(operation);
        using var request = new HttpRequestMessage(HttpMethod.Put, address)
        {
            Content = new StringContent(operations.ToJsonString(), Encoding.UTF8, "application/json-patch+json")
        };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<JsonObject>(Json, token) ?? [];
    }

    /// <summary>The event stream's position for now: events after it are what <see cref="EventsAsync"/> gives.</summary>
    public async Task<long> StreamPositionAsync(CancellationToken token = default)
        => (await GetRequiredAsync<BoxEventPage>("events?stream_type=changes&stream_position=now", token)).NextStreamPosition;

    /// <summary>A page of the account's events after a position.</summary>
    public Task<BoxEventPage> EventsAsync(long position, int limit, CancellationToken token = default)
        => GetRequiredAsync<BoxEventPage>($"events?stream_type=changes&stream_position={position}&limit={Math.Clamp(limit, 1, 500)}", token);
    #endregion

    #region Uploads
    /// <summary>
    /// Uploads a new file into a folder, or a new version of a file (<paramref name="fileId"/>):
    /// in one request up to <see cref="SessionThreshold"/>, else in an upload session, a part at a
    /// time with each part's SHA-1. The content is read once and streams; only a stream of unknown
    /// length over <see cref="MemoryLimit"/> goes to a temporary file first, since Box needs the
    /// length up front. Nothing is kept unless all of it arrives (and, when
    /// <paramref name="length"/> is given, it's that long).
    /// </summary>
    /// <exception cref="FileStorageException">The content wasn't <paramref name="length"/> bytes.</exception>
    public async Task<BoxItem> UploadAsync(string folderId, string? fileId, string name, Stream content, long? length, CancellationToken token = default)
    {
        var first = new byte[MemoryLimit + 1];
        var read = await content.ReadAtLeastAsync(first, first.Length, throwOnEndOfStream: false, token);
        if (read <= MemoryLimit)
        {
            if (length is { } expected && read != expected)
                throw new FileStorageException($"The content was {read} bytes, not the {expected} it was said to be, so it wasn't kept.");
            return await DirectAsync(folderId, fileId, name, new MemoryStream(first, 0, read, writable: false), read, token);
        }
        FileStream? spool = null;
        try
        {
            Stream source;
            long total;
            if (length is { } known)
            {
                if (read > known)
                    throw new FileStorageException($"The content was more than {known} bytes, the length it was said to be, so it wasn't kept.");
                source = new PrefixStream(first.AsMemory(0, read), content);
                total = known;
            }
            else
            {
                spool = new FileStream(Path.Combine(Path.GetTempPath(), $"gears-upload-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
                await spool.WriteAsync(first.AsMemory(0, read), token);
                await content.CopyToAsync(spool, token);
                spool.Position = 0;
                source = spool;
                total = spool.Length;
            }
            return total < SessionThreshold
                ? await DirectAsync(folderId, fileId, name, source, total, token)
                : await SessionAsync(folderId, fileId, name, source, total, token);
        }
        finally
        {
            if (spool != null)
                await spool.DisposeAsync();
        }
    }

    /// <summary>One multipart request: the attributes, then exactly <paramref name="total"/> bytes of content (a stream of another length aborts it).</summary>
    private async Task<BoxItem> DirectAsync(string folderId, string? fileId, string name, Stream source, long total, CancellationToken token)
    {
        var attributes = fileId is null
            ? new JsonObject { ["name"] = name, ["parent"] = new JsonObject { ["id"] = folderId } }
            : new JsonObject { ["name"] = name };
        using var form = new MultipartFormDataContent
        {
            { new StringContent(attributes.ToJsonString(), Encoding.UTF8), "attributes" },
            { new ExactContent(source, total), "file", name }
        };
        using var response = await _upload.PostAsync(fileId is null ? $"files/content?fields={ItemFields}" : $"files/{fileId}/content?fields={ItemFields}", form, token);
        await EnsureAsync(response, token);
        return await FirstEntryAsync(response, token);
    }

    private async Task<BoxItem> SessionAsync(string folderId, string? fileId, string name, Stream source, long total, CancellationToken token)
    {
        var start = fileId is null
            ? new JsonObject { ["folder_id"] = folderId, ["file_size"] = total, ["file_name"] = name }
            : new JsonObject { ["file_size"] = total, ["file_name"] = name };
        JsonObject session;
        using (var started = await _upload.PostAsync(fileId is null ? "files/upload_sessions" : $"files/{fileId}/upload_sessions",
            new StringContent(start.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            await EnsureAsync(started, token);
            session = await started.Content.ReadFromJsonAsync<JsonObject>(Json, token) ?? throw new BoxException(started.StatusCode, null, "Box started no upload session.");
        }
        var id = session["id"]?.GetValue<string>() is { } sessionId && sessionId.All(char.IsAsciiLetterOrDigit) ? sessionId
            : throw new BoxException(HttpStatusCode.OK, null, "Box started an upload session without an id.");
        var partSize = session["part_size"]?.GetValue<long>() is > 0 and <= int.MaxValue and var size ? (int)size
            : throw new BoxException(HttpStatusCode.OK, null, "Box started an upload session without a part size.");
        var finished = false;
        try
        {
            using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            var parts = new JsonArray();
            var buffer = new byte[partSize];
            long sent = 0;
            while (sent < total)
            {
                var want = (int)Math.Min(partSize, total - sent);
                var read = await source.ReadAtLeastAsync(buffer.AsMemory(0, want), want, throwOnEndOfStream: false, token);
                if (read < want)
                    throw new FileStorageException($"The content was {sent + read} bytes, not the {total} it was said to be, so it wasn't kept.");
                var chunk = buffer.AsMemory(0, read);
                whole.AppendData(chunk.Span);
                using var part = new HttpRequestMessage(HttpMethod.Put, $"files/upload_sessions/{id}") { Content = new ReadOnlyMemoryContent(chunk) };
                part.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                part.Content.Headers.ContentRange = new ContentRangeHeaderValue(sent, sent + read - 1, total);
                part.Headers.TryAddWithoutValidation("Digest", "sha=" + Convert.ToBase64String(SHA1.HashData(chunk.Span)));
                using var response = await _upload.SendAsync(part, token);
                await EnsureAsync(response, token);
                var uploaded = await response.Content.ReadFromJsonAsync<JsonObject>(Json, token);
                parts.Add(uploaded?["part"]?.DeepClone() ?? throw new BoxException(response.StatusCode, null, "Box didn't say which part it received."));
                sent += read;
            }
            if (await source.ReadAsync(new byte[1], token) > 0)
                throw new FileStorageException($"The content was more than {total} bytes, the length it was said to be, so it wasn't kept.");
            var digest = "sha=" + Convert.ToBase64String(whole.GetHashAndReset());
            var body = new JsonObject { ["parts"] = parts }.ToJsonString();
            for (var attempt = 0; ; attempt++)
            {
                using var commit = new HttpRequestMessage(HttpMethod.Post, $"files/upload_sessions/{id}/commit?fields={ItemFields}")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                commit.Headers.TryAddWithoutValidation("Digest", digest);
                using var committed = await _upload.SendAsync(commit, token);
                // Box may still be putting the parts together: it says when to ask again.
                if (committed.StatusCode == HttpStatusCode.Accepted && attempt < 30)
                {
                    await Task.Delay(committed.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1), token);
                    continue;
                }
                await EnsureAsync(committed, token);
                finished = true;
                return await FirstEntryAsync(committed, token);
            }
        }
        finally
        {
            if (!finished)
                await AbortAsync(id);
        }
    }

    private async Task AbortAsync(string session)
    {
        try
        {
            using var response = await _upload.DeleteAsync($"files/upload_sessions/{session}", CancellationToken.None);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or TaskCanceledException or OAuth2Exception or GearsException)
        {
            // An abandoned session expires on its own.
        }
    }

    private static async Task<BoxItem> FirstEntryAsync(HttpResponseMessage response, CancellationToken token)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(Json, token);
        return (json?["entries"] as JsonArray)?.FirstOrDefault()?.Deserialize<BoxItem>(Json)
            ?? throw new BoxException(response.StatusCode, null, "Box answered the upload with no file.");
    }
    #endregion

    #region Requests
    private static string Kind(BoxItem item) => item.IsFolder ? "folders" : "files";

    private async Task<BoxItem> SendItemAsync(HttpMethod method, string address, JsonObject body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, address) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<BoxItem>(Json, token) ?? throw new BoxException(response.StatusCode, null, "Box answered with no item.");
    }

    private async Task<T?> GetOrNullAsync<T>(string address, CancellationToken token) where T : class
    {
        using var response = await _http.GetAsync(address, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<T>(Json, token);
    }

    private async Task<T> GetRequiredAsync<T>(string address, CancellationToken token) where T : class
    {
        using var response = await _http.GetAsync(address, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<T>(Json, token) ?? throw new BoxException(response.StatusCode, null, "Box answered with nothing.");
    }

    /// <summary>Throws <see cref="BoxException"/> with Box's own message when the request failed.</summary>
    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
            return;
        string? code = null, message = null;
        BoxItem? conflict = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(token);
            if (body.Length > 0 && JsonNode.Parse(body) is JsonObject json)
            {
                code = json["code"] is JsonValue c && c.TryGetValue<string>(out var text) ? text : null;
                message = json["message"] is JsonValue m && m.TryGetValue<string>(out var said) ? said : null;
                // A taken name: Box says what has it (one item, or a list of them).
                var conflicts = json["context_info"]?["conflicts"];
                if (conflicts is JsonArray list)
                    conflicts = list.FirstOrDefault();
                if (conflicts is JsonObject item && item["id"] is not null)
                    conflict = item.Deserialize<BoxItem>(Json);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
        }
        var status = (int)response.StatusCode;
        throw new BoxException(response.StatusCode, code, response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => $"Box refused the credential ({status}): {message ?? "sign in again."}",
            HttpStatusCode.Forbidden => $"Box refused it ({code ?? status.ToString()}): {message ?? "the credential may not do this."}"
                + " An app's service account sees only what's shared with it; the app also needs the scope for it (Read and write all files and folders).",
            HttpStatusCode.NotFound => $"Box has no such item, or the credential can't see it{(message is null ? "." : $": {message}")}",
            HttpStatusCode.Conflict when code == "item_name_in_use" => $"{conflict?.Name ?? "The name"} is already there.",
            HttpStatusCode.PreconditionFailed => $"It changed in the meantime{(message is null ? "." : $": {message}")}",
            _ => $"Box answered {status} {response.ReasonPhrase}{(message is null ? "." : $": {message}")}"
        }, conflict);
    }

    /// <summary>Whether a text can be a Box id: digits only.</summary>
    public static bool ValidId(string? id) => !string.IsNullOrEmpty(id) && id.Length <= 30 && id.All(char.IsAsciiDigit);
    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _http.Dispose();
        _upload.Dispose();
        _plain.Dispose();
    }
}

/// <summary>
/// Exactly <c>length</c> bytes of a stream, as a request's content: a stream that ends early or
/// runs long throws while it's sent, so the request is cut off and the server keeps nothing.
/// </summary>
internal sealed class ExactContent(Stream source, long length) : HttpContent
{
    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long left = length;
        while (left > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken);
            if (read == 0)
                throw new FileStorageException($"The content was {length - left} bytes, not the {length} it was said to be, so it wasn't kept.");
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            left -= read;
        }
        if (await source.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) > 0)
            throw new FileStorageException($"The content was more than {length} bytes, the length it was said to be, so it wasn't kept.");
    }

    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override bool TryComputeLength(out long length2)
    {
        length2 = length;
        return true;
    }
}

/// <summary>What's already been read of a stream, then the rest of it.</summary>
internal sealed class PrefixStream(ReadOnlyMemory<byte> prefix, Stream rest) : Stream
{
    private ReadOnlyMemory<byte> _prefix = prefix;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) => _prefix.Length > 0 ? Take(buffer) : rest.Read(buffer);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => _prefix.Length > 0 ? Take(buffer.Span) : await rest.ReadAsync(buffer, cancellationToken);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Take(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, _prefix.Length);
        _prefix.Span[..count].CopyTo(buffer);
        _prefix = _prefix[count..];
        return count;
    }
}

/// <summary>A part of a forward-only stream: what's before it is read and dropped, and reading stops at its end.</summary>
internal sealed class PartStream(Stream inner, long offset, long? length) : Stream
{
    private long _skip = offset;
    private long? _left = length;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_skip > 0)
        {
            var drop = new byte[81920];
            while (_skip > 0)
            {
                var read = await inner.ReadAsync(drop.AsMemory(0, (int)Math.Min(drop.Length, _skip)), cancellationToken);
                if (read == 0)
                    return 0;
                _skip -= read;
            }
        }
        if (_left is 0)
            return 0;
        var wanted = _left is { } left ? (int)Math.Min(buffer.Length, left) : buffer.Length;
        var got = await inner.ReadAsync(buffer[..wanted], cancellationToken);
        if (_left != null)
            _left -= got;
        return got;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// A stream that checks what's read against a SHA-1 (Box's hash): when the last byte has been
/// read, a mismatch throws <see cref="FileStorageException"/> instead of returning it.
/// </summary>
internal sealed class Sha1CheckStream(Stream inner, string sha1, string name) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
    private bool _checked;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        if (read > 0)
            _hash.AppendData(buffer.Span[..read]);
        else if (!_checked && buffer.Length > 0)
        {
            _checked = true;
            var got = Convert.ToHexStringLower(_hash.GetHashAndReset());
            if (!string.Equals(got, sha1, StringComparison.OrdinalIgnoreCase))
                throw new FileStorageException($"{name}'s content didn't match its SHA-1 ({got}, not {sha1.ToLowerInvariant()}): it may have changed while it was read.");
        }
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            _hash.Dispose();
        }
        base.Dispose(disposing);
    }
}
