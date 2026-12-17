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

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>Someone Graph names: who made or changed an item, who owns a drive.</summary>
public sealed record GraphIdentity
{
    /// <summary>Their name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Their email, when Graph gives it.</summary>
    public string? Email { get; init; }
}

/// <summary>Who did something: a user, or an application.</summary>
public sealed record GraphIdentitySet
{
    /// <summary>The user, when a person did it.</summary>
    public GraphIdentity? User { get; init; }

    /// <summary>The application, when an app did it with no person.</summary>
    public GraphIdentity? Application { get; init; }

    /// <summary>Who it was, for people: an email, else a name.</summary>
    [JsonIgnore]
    public string? Who => User?.Email ?? User?.DisplayName ?? Application?.DisplayName;
}

/// <summary>A file's hashes, as Graph gives them: QuickXorHash on business drives; SHA-1 and SHA-256 on some personal ones.</summary>
public sealed record GraphHashes
{
    /// <summary>The QuickXorHash, as Base64.</summary>
    public string? QuickXorHash { get; init; }

    /// <summary>The SHA-1, as hex.</summary>
    public string? Sha1Hash { get; init; }

    /// <summary>The SHA-256, as hex.</summary>
    public string? Sha256Hash { get; init; }
}

/// <summary>What makes an item a file.</summary>
public sealed record GraphFileFacet
{
    /// <summary>Its MIME type.</summary>
    public string? MimeType { get; init; }

    /// <summary>Its hashes.</summary>
    public GraphHashes? Hashes { get; init; }
}

/// <summary>What makes an item a folder.</summary>
public sealed record GraphFolderFacet
{
    /// <summary>How many items it holds.</summary>
    public int? ChildCount { get; init; }
}

/// <summary>Where an item is: its drive, and the folder it's in.</summary>
public sealed record GraphParentReference
{
    /// <summary>The drive's id.</summary>
    public string? DriveId { get; init; }

    /// <summary><c>personal</c>, <c>business</c> or <c>documentLibrary</c>.</summary>
    public string? DriveType { get; init; }

    /// <summary>The folder's id; none for a drive's root.</summary>
    public string? Id { get; init; }
}

/// <summary>A file or folder in a drive (Graph's <c>driveItem</c>).</summary>
public sealed record GraphItem
{
    /// <summary>Its id, which stays the same when it moves.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Changes with any change to the item.</summary>
    public string? ETag { get; init; }

    /// <summary>Changes when the content does.</summary>
    public string? CTag { get; init; }

    /// <summary>Its size: a file's content, or what a folder holds.</summary>
    public long? Size { get; init; }

    /// <summary>When it was made.</summary>
    public DateTimeOffset? CreatedDateTime { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset? LastModifiedDateTime { get; init; }

    /// <summary>Its page in OneDrive or SharePoint.</summary>
    public string? WebUrl { get; init; }

    /// <summary>Who made it.</summary>
    public GraphIdentitySet? CreatedBy { get; init; }

    /// <summary>Who changed it last.</summary>
    public GraphIdentitySet? LastModifiedBy { get; init; }

    /// <summary>Where it is.</summary>
    public GraphParentReference? ParentReference { get; init; }

    /// <summary>Set when it's a file.</summary>
    public GraphFileFacet? File { get; init; }

    /// <summary>Set when it's a folder.</summary>
    public GraphFolderFacet? Folder { get; init; }

    /// <summary>Set when it's a drive's root.</summary>
    public JsonObject? Root { get; init; }

    /// <summary>Set (in the delta) when it's gone.</summary>
    public JsonObject? Deleted { get; init; }

    /// <summary>Set when it's a package, such as a OneNote notebook: neither a file nor a plain folder.</summary>
    public JsonObject? Package { get; init; }

    /// <summary>Whether it's a folder.</summary>
    [JsonIgnore]
    public bool IsFolder => Folder != null && Package is null;

    /// <summary>Whether it's a file.</summary>
    [JsonIgnore]
    public bool IsFile => File != null && Package is null;
}

/// <summary>A page of what Graph lists, with the address of the next one.</summary>
public sealed record GraphPage<T>
{
    /// <summary>What's on the page.</summary>
    [JsonPropertyName("value")]
    public List<T> Value { get; init; } = [];

    /// <summary>The next page's address; null on the last.</summary>
    [JsonPropertyName("@odata.nextLink")]
    public string? NextLink { get; init; }

    /// <summary>A delta's address for next time, on its last page.</summary>
    [JsonPropertyName("@odata.deltaLink")]
    public string? DeltaLink { get; init; }
}

/// <summary>A drive: a person's OneDrive, or a SharePoint document library.</summary>
public sealed record GraphDrive
{
    /// <summary>Its id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its name (a library's, such as Documents).</summary>
    public string? Name { get; init; }

    /// <summary><c>personal</c>, <c>business</c> or <c>documentLibrary</c>.</summary>
    public string? DriveType { get; init; }

    /// <summary>Its page.</summary>
    public string? WebUrl { get; init; }

    /// <summary>Who owns it.</summary>
    public GraphIdentitySet? Owner { get; init; }
}

/// <summary>A SharePoint site.</summary>
public sealed record GraphSite
{
    /// <summary>Its id: <c>host,site collection id,web id</c>.</summary>
    public string Id { get; init; } = "";

    /// <summary>Its title.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Its short name.</summary>
    public string? Name { get; init; }

    /// <summary>Its address.</summary>
    public string? WebUrl { get; init; }
}

/// <summary>A user, as <c>/me</c> gives them.</summary>
public sealed record GraphUser
{
    /// <summary>Their id.</summary>
    public string? Id { get; init; }

    /// <summary>Their name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Their sign-in name.</summary>
    public string? UserPrincipalName { get; init; }

    /// <summary>Their email.</summary>
    public string? Mail { get; init; }
}

/// <summary>Microsoft Graph refused a request, or answered with an error.</summary>
/// <param name="status">The HTTP status.</param>
/// <param name="code">Graph's code (<c>itemNotFound</c>, <c>nameAlreadyExists</c>), when it gave one.</param>
/// <param name="message">What happened, for people.</param>
public sealed class GraphException(HttpStatusCode status, string? code, string message) : Exception(message)
{
    /// <summary>The HTTP status.</summary>
    public HttpStatusCode Status { get; } = status;

    /// <summary>Graph's code, when it gave one.</summary>
    public string? Code { get; } = code;
}

/// <summary>
/// Every call the connector makes to Microsoft Graph (v1.0), over <see cref="ConnectorHttp"/>:
/// signed in with a Microsoft credential, retried and logged. Downloads, upload sessions and
/// copy monitors are addresses Graph hands out that are signed already: they're sent without the
/// credential.
/// </summary>
public sealed class GraphClient : IDisposable
{
    /// <summary>How much of a large upload goes in one request: a multiple of 320 KiB, as Graph asks.</summary>
    public const int UploadChunk = 32 * 320 * 1024;

    /// <summary>The most a file can be to go up in one request; larger ones go in an upload session.</summary>
    public const int SimpleUploadLimit = 4 * 1024 * 1024;

    /// <summary>How long a copy is waited for.</summary>
    public static TimeSpan CopyTimeout { get; set; } = TimeSpan.FromMinutes(30);

    private static readonly SocketsHttpHandler Network = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };

    /// <summary>How Graph's JSON is read and written.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly HttpClient _plain;
    private readonly Uri _api;

    /// <summary>A client for a Microsoft credential.</summary>
    /// <param name="credentials">The credential.</param>
    /// <param name="logger">Where requests are logged.</param>
    /// <param name="inner">What sends the requests (a test's fake), token requests included; null for the network.</param>
    public GraphClient(IMicrosoftCredentials credentials, ILogger? logger = null, HttpMessageHandler? inner = null)
    {
        var authentication = MicrosoftAuthentication.For(inner);
        _api = new Uri(credentials.ApiUrl.EndsWith('/') ? credentials.ApiUrl : credentials.ApiUrl + "/");
        _http = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = _api }, logger, inner ?? Network);
        _plain = ConnectorHttp.Create(null, new ConnectorHttpOptions { Timeout = TimeSpan.FromMinutes(10) }, logger, inner ?? Network);
    }

    /// <summary>A client for a credential, with a run's or the Studio's services: their HTTP handler (a test's) and logging.</summary>
    public static GraphClient For(IMicrosoftCredentials credentials, IServiceProvider services)
        => new(credentials, services.GetService<ILoggerFactory>()?.CreateLogger("Ternary.Gears.Connectors.Microsoft365"), services.GetService<HttpMessageHandler>());

    #region People, sites and drives
    /// <summary>Who's signed in (a sign-in only: an app has no <c>/me</c>).</summary>
    public Task<GraphUser> MeAsync(CancellationToken token = default)
        => GetRequiredAsync<GraphUser>("me?$select=id,displayName,userPrincipalName,mail", token);

    /// <summary>The signed-in person's OneDrive; null when they have none.</summary>
    public Task<GraphDrive?> MyDriveAsync(CancellationToken token = default) => GetOrNullAsync<GraphDrive>("me/drive", token);

    /// <summary>How many sites a search for everything finds (the first page), or null when the credential may not search (as with <c>Sites.Selected</c>).</summary>
    public async Task<(int Count, bool More)?> TrySearchSitesAsync(CancellationToken token = default)
    {
        try
        {
            var page = await SitesAsync(null, null, token);
            return (page.Value.Count, page.NextLink != null);
        }
        catch (GraphException e) when (e.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized && e.Code != "InvalidAuthenticationToken")
        {
            return null;
        }
    }

    /// <summary>A page of the sites whose name or address has <paramref name="filter"/> in it (all of them, for none).</summary>
    /// <param name="filter">What to search for.</param>
    /// <param name="cursor">The previous page's <see cref="GraphPage{T}.NextLink"/>.</param>
    /// <param name="token">A token to cancel the call.</param>
    public Task<GraphPage<GraphSite>> SitesAsync(string? filter, string? cursor, CancellationToken token = default)
        => GetRequiredAsync<GraphPage<GraphSite>>(cursor is null
            ? $"sites?search={Uri.EscapeDataString(string.IsNullOrWhiteSpace(filter) ? "*" : filter.Trim())}&$select=id,displayName,name,webUrl&$top=100"
            : Own(cursor), token);

    /// <summary>A site, by its id or its address (<c>https://contoso.sharepoint.com/sites/team</c>); null when there's none.</summary>
    /// <exception cref="GraphException">It's neither an id nor an address.</exception>
    public Task<GraphSite?> SiteAsync(string site, CancellationToken token = default)
        => GetOrNullAsync<GraphSite>($"{SitePath(site)}?$select=id,displayName,name,webUrl", token);

    /// <summary>A site's path in Graph: <c>sites/{id}</c>, or <c>sites/{host}:{path}:</c> for its address.</summary>
    /// <exception cref="GraphException">It's neither an id nor an address.</exception>
    public static string SitePath(string site)
    {
        site = site.Trim();
        if (Uri.TryCreate(site, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps)
        {
            var path = address.AbsolutePath.TrimEnd('/');
            // A library's or page's address under the site comes in too: keep to the site's own part.
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2 && segments[0] is "sites" or "teams")
                path = $"/{segments[0]}/{segments[1]}";
            else if (segments.Length > 0 && !(segments[0] is "sites" or "teams"))
                path = "";
            return path.Length == 0 ? $"sites/{address.Host}" : $"sites/{address.Host}:{path}:";
        }
        return ValidId(site) ? $"sites/{site}" : throw new GraphException(HttpStatusCode.BadRequest, "invalidSite", $"'{site}' isn't a SharePoint site's id or address.");
    }

    /// <summary>A user's path in Graph: <c>me</c> for none, else <c>users/{email or id}</c>.</summary>
    /// <exception cref="GraphException">It isn't an email or an id.</exception>
    public static string UserPath(string? user)
    {
        if (string.IsNullOrWhiteSpace(user))
            return "me";
        user = user.Trim();
        return user.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or '\'' or '+')
            ? $"users/{Uri.EscapeDataString(user)}"
            : throw new GraphException(HttpStatusCode.BadRequest, "invalidUser", $"'{user}' isn't a user's email or id.");
    }

    /// <summary>A page of the drives an owner has: a site's document libraries (<c>sites/…</c>), or a user's drives (<c>me</c>, <c>users/…</c>).</summary>
    public Task<GraphPage<GraphDrive>> DrivesAsync(string owner, string? cursor, CancellationToken token = default)
        => GetRequiredAsync<GraphPage<GraphDrive>>(cursor is null ? $"{owner}/drives?$select=id,name,driveType,webUrl,owner" : Own(cursor), token);

    /// <summary>An owner's own drive: a site's Documents, or a user's OneDrive; null when there's none.</summary>
    public Task<GraphDrive?> DefaultDriveAsync(string owner, CancellationToken token = default) => GetOrNullAsync<GraphDrive>($"{owner}/drive", token);

    /// <summary>A drive, by id; null when there's none (or the credential can't see it).</summary>
    public Task<GraphDrive?> DriveAsync(string driveId, CancellationToken token = default)
        => ValidId(driveId) ? GetOrNullAsync<GraphDrive>($"drives/{driveId}", token) : Task.FromResult<GraphDrive?>(null);
    #endregion

    #region Items
    /// <summary>A drive's root folder.</summary>
    public Task<GraphItem> RootAsync(string driveId, CancellationToken token = default) => GetRequiredAsync<GraphItem>($"drives/{driveId}/root", token);

    /// <summary>An item; null when there's none (or it's in the recycle bin, or the credential can't see it).</summary>
    public Task<GraphItem?> GetAsync(string driveId, string id, CancellationToken token = default)
        => ValidId(id) ? GetOrNullAsync<GraphItem>($"drives/{driveId}/items/{id}", token) : Task.FromResult<GraphItem?>(null);

    /// <summary>What's called <paramref name="name"/> in a folder (SharePoint and OneDrive compare names ignoring case); null when there's nothing.</summary>
    public Task<GraphItem?> ChildAsync(string driveId, string folderId, string name, CancellationToken token = default)
        => GetOrNullAsync<GraphItem>($"drives/{driveId}/items/{folderId}:/{Uri.EscapeDataString(name)}", token);

    /// <summary>A page of what's in a folder.</summary>
    public Task<GraphPage<GraphItem>> ChildrenAsync(string driveId, string folderId, string? cursor, int top, CancellationToken token = default)
        => GetRequiredAsync<GraphPage<GraphItem>>(cursor is null ? $"drives/{driveId}/items/{folderId}/children?$top={Math.Clamp(top, 1, 1000)}" : Own(cursor), token);

    /// <summary>A page of what a search of a drive finds, by name and content.</summary>
    public Task<GraphPage<GraphItem>> SearchAsync(string driveId, string text, string? cursor, CancellationToken token = default)
        => GetRequiredAsync<GraphPage<GraphItem>>(cursor is null
            ? $"drives/{driveId}/root/search(q='{Uri.EscapeDataString(text.Replace("'", "''"))}')?$top=200"
            : Own(cursor), token);

    /// <summary>
    /// A file's content, or a range of it, or a conversion of it (<paramref name="format"/>
    /// <c>pdf</c>). Graph answers with a signed download address, which is read without the credential.
    /// </summary>
    /// <exception cref="GraphException">It's gone, or can't be converted.</exception>
    public async Task<Stream> DownloadAsync(string driveId, string id, long? offset = null, long? length = null, string? format = null, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"drives/{driveId}/items/{id}/content{(format is null ? "" : $"?format={Uri.EscapeDataString(format)}")}");
        Range(request, offset, length);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
                && response.Headers.Location is { } location)
            {
                var target = location.IsAbsoluteUri ? location : new Uri(request.RequestUri!.IsAbsoluteUri ? request.RequestUri : new Uri(_api, request.RequestUri!), location);
                response.Dispose();
                using var download = new HttpRequestMessage(HttpMethod.Get, target);
                Range(download, offset, length);
                response = await _plain.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, token);
            }
            await EnsureAsync(response, token);
            var stream = await response.Content.ReadAsStreamAsync(token);
            // A server that sends the whole file for a range: keep to the part asked for.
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

    /// <summary>Makes a folder; a taken name is refused (<c>nameAlreadyExists</c>).</summary>
    public Task<GraphItem> CreateFolderAsync(string driveId, string parentId, string name, CancellationToken token = default)
        => SendItemAsync(HttpMethod.Post, $"drives/{driveId}/items/{parentId}/children",
            new JsonObject { ["name"] = name, ["folder"] = new JsonObject(), ["@microsoft.graph.conflictBehavior"] = "fail" }, token);

    /// <summary>Renames or moves an item (<c>name</c>, <c>parentReference</c>), or changes what else Graph lets change.</summary>
    public Task<GraphItem> UpdateAsync(string driveId, string id, JsonObject changes, CancellationToken token = default)
        => SendItemAsync(HttpMethod.Patch, $"drives/{driveId}/items/{id}", changes, token);

    /// <summary>Deletes an item (a folder with what's in it) to the recycle bin. What's gone already is fine.</summary>
    public async Task DeleteAsync(string driveId, string id, CancellationToken token = default)
    {
        using var response = await _http.DeleteAsync($"drives/{driveId}/items/{id}", token);
        if (response.StatusCode != HttpStatusCode.NotFound)
            await EnsureAsync(response, token);
    }

    /// <summary>Deletes an item for good, past the recycle bin (business drives and libraries only). What's gone already is fine.</summary>
    public async Task DeleteForGoodAsync(string driveId, string id, CancellationToken token = default)
    {
        using var response = await _http.PostAsync($"drives/{driveId}/items/{id}/permanentDelete", null, token);
        if (response.StatusCode != HttpStatusCode.NotFound)
            await EnsureAsync(response, token);
    }

    /// <summary>Takes back an item Gears just made: for good where the drive allows it, else to the recycle bin.</summary>
    public async Task TakeBackAsync(string driveId, string id, CancellationToken token = default)
    {
        try
        {
            await DeleteForGoodAsync(driveId, id, token);
        }
        catch (GraphException)
        {
            await DeleteAsync(driveId, id, token);
        }
    }

    /// <summary>
    /// Copies an item (a folder with what's in it) into a folder of the same drive, and waits for
    /// it: Graph copies in the background and gives an address to watch.
    /// </summary>
    /// <exception cref="GraphException">Graph refused it, or the copy failed or took longer than <see cref="CopyTimeout"/>.</exception>
    public async Task<GraphItem> CopyAsync(string driveId, string id, string parentId, string name, CancellationToken token = default)
    {
        var body = new JsonObject { ["parentReference"] = new JsonObject { ["driveId"] = driveId, ["id"] = parentId }, ["name"] = name };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"drives/{driveId}/items/{id}/copy?@microsoft.graph.conflictBehavior=fail")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        Uri monitor;
        using (var response = await _http.SendAsync(request, token))
        {
            await EnsureAsync(response, token);
            monitor = response.Headers.Location ?? throw new GraphException(response.StatusCode, null, "Microsoft Graph started the copy without saying where to watch it.");
        }
        var delay = TimeSpan.FromMilliseconds(250);
        var until = DateTimeOffset.UtcNow + CopyTimeout;
        while (true)
        {
            using var watched = await _plain.GetAsync(monitor, token);
            if (watched.StatusCode == HttpStatusCode.SeeOther && watched.Headers.Location is { } done)
                return await GetAsync(driveId, CopiedId(done), token)
                    ?? throw new GraphException(HttpStatusCode.NotFound, "itemNotFound", "Microsoft Graph finished the copy, but the copy isn't there.");
            await EnsureAsync(watched, token);
            var state = await watched.Content.ReadFromJsonAsync<JsonObject>(Json, token);
            var status = state?["status"]?.GetValue<string>();
            if (status == "completed" && state?["resourceId"]?.GetValue<string>() is { Length: > 0 } copied)
                return await GetAsync(driveId, copied, token) ?? throw new GraphException(HttpStatusCode.NotFound, "itemNotFound", "Microsoft Graph finished the copy, but the copy isn't there.");
            if (status is "failed" or "cancelled" or "deletePending")
                throw new GraphException(HttpStatusCode.Conflict, state?["error"]?["code"]?.GetValue<string>(),
                    $"Microsoft Graph couldn't copy {name}: {state?["error"]?["message"]?.GetValue<string>() ?? status}.");
            if (DateTimeOffset.UtcNow > until)
                throw new GraphException(HttpStatusCode.RequestTimeout, "timeout", $"Copying {name} took longer than {CopyTimeout.TotalMinutes:0} minutes: it may still finish in OneDrive or SharePoint.");
            await Task.Delay(delay, token);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 5000));
        }
    }

    /// <summary>The copy's id, from the address a finished copy's monitor points to (<c>…/items/{id}</c>): that address isn't followed with the credential.</summary>
    private static string CopiedId(Uri address)
    {
        var segments = (address.IsAbsoluteUri ? address.AbsolutePath : address.OriginalString).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.LastIndexOf(segments, "items");
        return at >= 0 && at + 1 < segments.Length ? Uri.UnescapeDataString(segments[at + 1])
            : throw new GraphException(HttpStatusCode.SeeOther, null, "Microsoft Graph finished the copy without saying which item it made.");
    }

    /// <summary>
    /// Uploads a file into a folder: in one request when it's small, else in an upload session,
    /// <see cref="UploadChunk"/> at a time. A taken name is refused, or its content replaced (the
    /// item keeps its id). Nothing is kept unless all of it arrives (and, when
    /// <paramref name="length"/> is given, it's that long).
    /// </summary>
    /// <param name="driveId">The drive.</param>
    /// <param name="parentId">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="content">The content, read once.</param>
    /// <param name="length">Its length, when it's known; a stream of another length isn't kept.</param>
    /// <param name="replace">Whether to replace a file of that name.</param>
    /// <param name="token">A token to cancel it: a cancelled upload keeps nothing.</param>
    /// <exception cref="FileStorageException">The content wasn't <paramref name="length"/> bytes.</exception>
    public async Task<GraphItem> UploadAsync(string driveId, string parentId, string name, Stream content, long? length, bool replace, CancellationToken token = default)
    {
        var behavior = replace ? "replace" : "fail";
        var first = new byte[SimpleUploadLimit + 1];
        var read = await content.ReadAtLeastAsync(first, first.Length, throwOnEndOfStream: false, token);
        if (read <= SimpleUploadLimit)
        {
            if (length is { } expected && read != expected)
                throw new FileStorageException($"The content was {read} bytes, not the {expected} it was said to be, so it wasn't kept.");
            using var request = new HttpRequestMessage(HttpMethod.Put,
                $"drives/{driveId}/items/{parentId}:/{Uri.EscapeDataString(name)}:/content?@microsoft.graph.conflictBehavior={behavior}")
            {
                Content = new ReadOnlyMemoryContent(first.AsMemory(0, read))
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var response = await _http.SendAsync(request, token);
            await EnsureAsync(response, token);
            return await response.Content.ReadFromJsonAsync<GraphItem>(Json, token) ?? throw new GraphException(response.StatusCode, null, "Microsoft Graph answered with no item.");
        }

        // An upload session needs the whole length up front: a stream of unknown length is kept in a temporary file first.
        FileStream? spool = null;
        try
        {
            Stream source;
            long total;
            if (length is { } known)
            {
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
            if (read > total)
                throw new FileStorageException($"The content was more than {total} bytes, the length it was said to be, so it wasn't kept.");
            return await SessionUploadAsync(driveId, parentId, name, behavior, source, total, token);
        }
        finally
        {
            if (spool != null)
                await spool.DisposeAsync();
        }
    }

    private async Task<GraphItem> SessionUploadAsync(string driveId, string parentId, string name, string behavior, Stream source, long total, CancellationToken token)
    {
        Uri session;
        using (var start = new HttpRequestMessage(HttpMethod.Post, $"drives/{driveId}/items/{parentId}:/{Uri.EscapeDataString(name)}:/createUploadSession")
        {
            Content = new StringContent(new JsonObject { ["item"] = new JsonObject { ["@microsoft.graph.conflictBehavior"] = behavior } }.ToJsonString(),
                Encoding.UTF8, "application/json")
        })
        using (var started = await _http.SendAsync(start, token))
        {
            await EnsureAsync(started, token);
            var json = await started.Content.ReadFromJsonAsync<JsonObject>(Json, token);
            session = json?["uploadUrl"]?.GetValue<string>() is { } url ? new Uri(url)
                : throw new GraphException(started.StatusCode, null, "Microsoft Graph started no upload session.");
        }
        var finished = false;
        try
        {
            var buffer = new byte[UploadChunk];
            long sent = 0;
            while (true)
            {
                var want = (int)Math.Min(UploadChunk, total - sent);
                var read = want == 0 ? 0 : await source.ReadAtLeastAsync(buffer.AsMemory(0, want), want, throwOnEndOfStream: false, token);
                if (read < want)
                    throw new FileStorageException($"The content was {sent + read} bytes, not the {total} it was said to be, so it wasn't kept.");
                if (sent + read == total && await source.ReadAsync(new byte[1], token) > 0)
                    throw new FileStorageException($"The content was more than {total} bytes, the length it was said to be, so it wasn't kept.");
                using var part = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ReadOnlyMemoryContent(buffer.AsMemory(0, read)) };
                part.Content.Headers.ContentRange = new ContentRangeHeaderValue(sent, sent + read - 1, total);
                using var response = await _plain.SendAsync(part, token);
                await EnsureAsync(response, token);
                sent += read;
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
                {
                    finished = true;
                    return await response.Content.ReadFromJsonAsync<GraphItem>(Json, token)
                        ?? throw new GraphException(response.StatusCode, null, "Microsoft Graph answered the upload with no item.");
                }
                if (sent >= total)
                    throw new GraphException(response.StatusCode, null, "Microsoft Graph didn't say the upload was complete.");
            }
        }
        finally
        {
            if (!finished)
                await CancelUploadAsync(session);
        }
    }

    /// <summary>Abandons an upload session: nothing of it is kept.</summary>
    private async Task CancelUploadAsync(Uri session)
    {
        try
        {
            using var response = await _plain.DeleteAsync(session, CancellationToken.None);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or TaskCanceledException)
        {
            // An abandoned session expires on its own.
        }
    }

    /// <summary>Sets a SharePoint item's columns (its list item's fields), returning them as they are now.</summary>
    /// <exception cref="GraphException">The drive isn't a SharePoint library, or a column isn't in it.</exception>
    public async Task<JsonObject> SetFieldsAsync(string driveId, string id, JsonObject fields, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"drives/{driveId}/items/{id}/listItem/fields")
        {
            Content = new StringContent(fields.ToJsonString(), Encoding.UTF8, "application/json")
        };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<JsonObject>(Json, token) ?? [];
    }

    /// <summary>Makes a sharing link to an item.</summary>
    /// <param name="driveId">The drive.</param>
    /// <param name="id">The item.</param>
    /// <param name="type"><c>view</c> or <c>edit</c>.</param>
    /// <param name="scope"><c>organization</c>, <c>anonymous</c> (anyone with the link) or <c>users</c>.</param>
    /// <param name="token">A token to cancel the call.</param>
    /// <returns>The link.</returns>
    public async Task<string> CreateLinkAsync(string driveId, string id, string type, string scope, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"drives/{driveId}/items/{id}/createLink")
        {
            Content = new StringContent(new JsonObject { ["type"] = type, ["scope"] = scope }.ToJsonString(), Encoding.UTF8, "application/json")
        };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(Json, token);
        return json?["link"]?["webUrl"]?.GetValue<string>() ?? throw new GraphException(response.StatusCode, null, "Microsoft Graph made no link.");
    }

    /// <summary>
    /// A page of the drive's changes: from <paramref name="link"/> (a page's next or delta
    /// address), or, with none, an empty page whose delta address starts from now.
    /// </summary>
    public Task<GraphPage<GraphItem>> DeltaAsync(string driveId, string? link, CancellationToken token = default)
        => GetRequiredAsync<GraphPage<GraphItem>>(link is null ? $"drives/{driveId}/root/delta?token=latest" : Own(link), token);
    #endregion

    #region Requests
    /// <summary>
    /// A next page's or delta's address Graph gave, checked to be on the credential's API address
    /// (a cursor comes back from outside, and the credential goes wherever it points).
    /// </summary>
    /// <exception cref="GraphException">It points elsewhere.</exception>
    public string Own(string link)
        => Uri.TryCreate(link, UriKind.Absolute, out var address) && address.AbsoluteUri.StartsWith(_api.AbsoluteUri, StringComparison.OrdinalIgnoreCase)
            ? address.AbsoluteUri
            : throw new GraphException(HttpStatusCode.BadRequest, "invalidCursor", "That isn't a page or change token Microsoft Graph gave for this storage.");

    private async Task<GraphItem> SendItemAsync(HttpMethod method, string address, JsonObject body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, address) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, token);
        await EnsureAsync(response, token);
        return await response.Content.ReadFromJsonAsync<GraphItem>(Json, token) ?? throw new GraphException(response.StatusCode, null, "Microsoft Graph answered with no item.");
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
        return await response.Content.ReadFromJsonAsync<T>(Json, token) ?? throw new GraphException(response.StatusCode, null, "Microsoft Graph answered with nothing.");
    }

    /// <summary>Throws <see cref="GraphException"/> with Graph's own message when the request failed.</summary>
    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
            return;
        string? code = null, message = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(token);
            if (body.Length > 0 && JsonNode.Parse(body) is JsonObject json && json["error"] is JsonObject error)
            {
                code = error["code"]?.GetValue<string>();
                message = error["message"]?.GetValue<string>();
            }
        }
        catch (JsonException)
        {
        }
        var status = (int)response.StatusCode;
        throw new GraphException(response.StatusCode, code, response.StatusCode switch
        {
            // A tenant with no SharePoint: a personal account that signed in through a tenant's
            // address is that tenant's guest, and a guest's OneDrive is the tenant's (it has none).
            _ when message?.Contains("SPO license", StringComparison.OrdinalIgnoreCase) == true =>
                $"The signed-in account's tenant has no SharePoint or OneDrive ({message}). For a personal OneDrive, the credential's addresses need consumers "
                + "(or common) in place of a tenant id, and the app registration has to allow personal Microsoft accounts; then sign in again.",
            HttpStatusCode.Unauthorized => $"Microsoft refused the credential ({status}): {message ?? "sign in again."}",
            HttpStatusCode.Forbidden => $"Microsoft Graph refused it ({code ?? status.ToString()}): {message ?? "the credential may not do this."}"
                + " An app needs the Graph permission for it, and with Sites.Selected, access to the site.",
            HttpStatusCode.NotFound => $"OneDrive or SharePoint has no such item, or the credential can't see it{(message is null ? "." : $": {message}")}",
            HttpStatusCode.Locked => $"It's locked: checked out, or open for editing{(message is null ? "." : $" ({message})")}",
            HttpStatusCode.InsufficientStorage => $"The drive is full{(message is null ? "." : $": {message}")}",
            _ => $"Microsoft Graph answered {status} {response.ReasonPhrase}{(message is null ? "." : $": {message}")}"
        });
    }

    /// <summary>Whether a text can be a Graph id (a drive's, an item's, a site's): letters, digits, <c>! - _ . ,</c>, so it goes in an address as it is.</summary>
    public static bool ValidId(string? id)
        => !string.IsNullOrEmpty(id) && id.Length <= 300 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '!' or '-' or '_' or '.' or ',');
    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _http.Dispose();
        _plain.Dispose();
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

    public override int Read(Span<byte> buffer)
    {
        if (_prefix.Length > 0)
            return Take(buffer);
        return rest.Read(buffer);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_prefix.Length > 0)
            return Take(buffer.Span);
        return await rest.ReadAsync(buffer, cancellationToken);
    }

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
