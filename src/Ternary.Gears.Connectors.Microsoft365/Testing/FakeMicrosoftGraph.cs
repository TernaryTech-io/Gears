using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace Ternary.Gears.Connectors.Microsoft365.Testing;

/// <summary>A file or folder kept by <see cref="FakeMicrosoftGraph"/>.</summary>
public sealed class FakeGraphItem
{
    /// <summary>Its id.</summary>
    public required string Id { get; init; }

    /// <summary>Its drive.</summary>
    public required string DriveId { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; set; }

    /// <summary>Its folder; null for a drive's root.</summary>
    public string? ParentId { get; set; }

    /// <summary>Whether it's a folder.</summary>
    public bool IsFolder { get; init; }

    /// <summary>Its content; none for folders.</summary>
    public byte[]? Content { get; set; }

    /// <summary>Its MIME type.</summary>
    public string? MimeType { get; set; }

    /// <summary>When it was made.</summary>
    public DateTime Created { get; init; } = DateTime.UtcNow;

    /// <summary>When it last changed.</summary>
    public DateTime Modified { get; set; } = DateTime.UtcNow;

    /// <summary>Its version: up with every change.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Its content's version: up when the content changes.</summary>
    public int ContentVersion { get; set; } = 1;

    /// <summary>Whether it's in the recycle bin.</summary>
    public bool Recycled { get; set; }

    /// <summary>Whether it's deleted for good (kept only so the delta can say so).</summary>
    public bool Purged { get; set; }

    /// <summary>Its SharePoint columns.</summary>
    public Dictionary<string, JsonNode?> Fields { get; } = new(StringComparer.Ordinal);

    /// <summary>The sharing links made to it: type and scope.</summary>
    public List<(string Type, string Scope)> Links { get; } = [];

    /// <summary>Whether it's there: not in the recycle bin, not deleted.</summary>
    public bool Live => !Recycled && !Purged;
}

/// <summary>A drive kept by <see cref="FakeMicrosoftGraph"/>: a OneDrive or a document library.</summary>
public sealed class FakeGraphDrive
{
    /// <summary>Its id.</summary>
    public required string Id { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary><c>business</c>, <c>personal</c> or <c>documentLibrary</c>.</summary>
    public required string DriveType { get; init; }

    /// <summary>Its root folder's id.</summary>
    public required string RootId { get; init; }

    /// <summary>The site it's a library of; null for a OneDrive.</summary>
    public string? SiteId { get; init; }

    /// <summary>The user whose OneDrive it is; null for a library.</summary>
    public string? User { get; init; }

    /// <summary>The columns a library has (always Title).</summary>
    public HashSet<string> Columns { get; } = new(StringComparer.Ordinal) { "Title" };
}

/// <summary>
/// An in-memory Microsoft Graph, as an <see cref="HttpMessageHandler"/>: the part of Graph (v1.0)
/// the connector uses for OneDrive and SharePoint (sites, drives, items, path addressing, simple
/// and session uploads, downloads by signed address with ranges, PDF conversion, copies with a
/// monitor, the recycle bin, sharing links, list item fields and the delta), and Entra ID's token
/// endpoint for apps. It stands alone (it uses nothing else of the connector), so a test can
/// compile it in. Give it to the connector as the services' <see cref="HttpMessageHandler"/>, and
/// point credentials at <see cref="ApiUrl"/> and <see cref="LoginUrl"/>; a test's web host can
/// also pass requests to it (any host works: it reads only the path).
/// </summary>
public sealed class FakeMicrosoftGraph : HttpMessageHandler
{
    /// <summary>Graph's address in the fake.</summary>
    public const string ApiUrl = "https://graph.fake.test/v1.0/";

    /// <summary>Entra ID's sign-in address in the fake.</summary>
    public const string LoginUrl = "https://login.fake.test/";

    /// <summary>The fake's tenant.</summary>
    public const string Tenant = "fake-tenant";

    /// <summary>The SharePoint host of the fake's sites.</summary>
    public const string SharePointHost = "contoso.sharepoint.test";

    /// <summary>The signed-in person's email.</summary>
    public const string Person = "gears-test@contoso.test";

    /// <summary>The signed-in person's user principal name, as <c>me</c> answers it: <see cref="Person"/>, or a guest's (<c>name#EXT#@tenant</c>).</summary>
    public string Me { get; set; } = Person;

    private const string Version = "/v1.0/";
    private readonly object _lock = new();
    private readonly Dictionary<string, FakeGraphItem> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeGraphDrive> _drives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Name, string Path)> _sites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _apps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _people = new(StringComparer.Ordinal);
    private readonly HashSet<string> _appTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Session> _sessions = [];
    private readonly Dictionary<int, (string Copy, int Polls)> _copies = [];
    private readonly List<(int Seq, string ItemId)> _changes = [];
    private readonly List<string> _requests = [];
    private int _next;

    private sealed class Session
    {
        public required string DriveId { get; init; }
        public required string ParentId { get; init; }
        public required string Name { get; init; }
        public required bool Replace { get; init; }
        public MemoryStream Received { get; } = new();
    }

    /// <summary>A Graph with the signed-in person's OneDrive.</summary>
    public FakeMicrosoftGraph()
    {
        MyDrive = AddDrive("OneDrive", "business", null, Person);
    }

    /// <summary>The signed-in person's OneDrive's id.</summary>
    public string MyDrive { get; }

    /// <summary>Whether searching for sites is refused, as it is for an app with only <c>Sites.Selected</c>.</summary>
    public bool RefuseSiteSearch { get; set; }

    /// <summary>The requests it was sent: method and path.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_lock)
                return [.. _requests];
        }
    }

    /// <summary>The last token request's form.</summary>
    public IReadOnlyDictionary<string, string>? LastTokenRequest { get; private set; }

    /// <summary>Registers an app in the fake's tenant, with its secret.</summary>
    public FakeMicrosoftGraph AddApp(string clientId, string secret)
    {
        lock (_lock)
            _apps[clientId] = secret;
        return this;
    }

    /// <summary>Takes <paramref name="token"/> as the signed-in person's access token.</summary>
    public FakeMicrosoftGraph AcceptToken(string token)
    {
        lock (_lock)
            _people.Add(token);
        return this;
    }

    /// <summary>Makes a site (<c>/sites/{name}</c>) with a Documents library, returning the site's id.</summary>
    public string AddSite(string name)
    {
        lock (_lock)
        {
            var id = $"{SharePointHost},{Guid.NewGuid()},{Guid.NewGuid()}";
            _sites[id] = (name, "/sites/" + name.ToLowerInvariant().Replace(' ', '-'));
            AddDrive("Documents", "documentLibrary", id, null);
            return id;
        }
    }

    /// <summary>A site's Documents library's id.</summary>
    public string Documents(string siteId)
    {
        lock (_lock)
            return _drives.Values.First(d => d.SiteId == siteId && d.Name == "Documents").Id;
    }

    /// <summary>Makes another document library in a site, with columns, returning its id.</summary>
    public string AddLibrary(string siteId, string name, params string[] columns)
    {
        lock (_lock)
        {
            var id = AddDrive(name, "documentLibrary", siteId, null);
            _drives[id].Columns.UnionWith(columns);
            return id;
        }
    }

    /// <summary>Adds columns to a library.</summary>
    public void AddColumns(string driveId, params string[] columns)
    {
        lock (_lock)
            _drives[driveId].Columns.UnionWith(columns);
    }

    /// <summary>Makes a user's OneDrive (a personal account's, with <paramref name="personal"/>), returning its id.</summary>
    public string AddUser(string email, bool personal = false) => AddDrive("OneDrive", personal ? "personal" : "business", null, email);

    /// <summary>A drive's root folder's id.</summary>
    public string Root(string driveId)
    {
        lock (_lock)
            return _drives[driveId].RootId;
    }

    /// <summary>Makes a folder.</summary>
    public string AddFolder(string parentId, string name) => Add(parentId, name, null, null).Id;

    /// <summary>Makes a file.</summary>
    public string AddFile(string parentId, string name, byte[] content, string mimeType = "application/octet-stream") => Add(parentId, name, content, mimeType).Id;

    /// <summary>An item as it's kept (in the recycle bin too); null when there's none.</summary>
    public FakeGraphItem? Item(string id)
    {
        lock (_lock)
            return _items.TryGetValue(id, out var item) && !item.Purged ? item : null;
    }

    /// <summary>What's in a folder and there.</summary>
    public IReadOnlyList<FakeGraphItem> Children(string parentId)
    {
        lock (_lock)
            return [.. _items.Values.Where(i => i.ParentId == parentId && i.Live)];
    }

    /// <summary>Changes a file's content from outside, as someone in OneDrive would.</summary>
    public void Change(string id, byte[] content)
    {
        lock (_lock)
        {
            var item = _items[id];
            item.Content = content;
            item.ContentVersion++;
            Touch(item);
        }
    }

    private string AddDrive(string name, string type, string? site, string? user)
    {
        lock (_lock)
        {
            var id = "b!" + NewId();
            var root = new FakeGraphItem { Id = NewId(), DriveId = id, Name = "root", IsFolder = true };
            _items[root.Id] = root;
            _drives[id] = new FakeGraphDrive { Id = id, Name = name, DriveType = type, RootId = root.Id, SiteId = site, User = user };
            return id;
        }
    }

    private FakeGraphItem Add(string parentId, string name, byte[]? content, string? mimeType)
    {
        lock (_lock)
        {
            var parent = _items[parentId];
            var item = new FakeGraphItem
            {
                Id = NewId(), DriveId = parent.DriveId, Name = name, ParentId = parentId, IsFolder = content is null,
                Content = content, MimeType = content is null ? null : mimeType
            };
            _items[item.Id] = item;
            Record(item);
            return item;
        }
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);
        var api = $"{uri.Scheme}://{uri.Authority}{Version}";
        lock (_lock)
        {
            _requests.Add($"{request.Method} {path}");
            try
            {
                if (path.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
                    return TokenResponse(path, Encoding.UTF8.GetString(body));
                if (path.StartsWith("/download/", StringComparison.Ordinal))
                    return Download(request, path["/download/".Length..], query["format"]);
                if (path.StartsWith("/upload/", StringComparison.Ordinal))
                    return UploadPart(request, int.Parse(path["/upload/".Length..]), body, api);
                if (path.StartsWith("/monitor/", StringComparison.Ordinal))
                    return Monitor(int.Parse(path["/monitor/".Length..]));
                if (!path.StartsWith(Version, StringComparison.Ordinal))
                    return Error(HttpStatusCode.NotFound, "itemNotFound", $"No route {path}.");
                var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } t } ? t : null;
                if (token is null || !(_people.Contains(token) || _appTokens.Contains(token)))
                    return Error(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken", "Access token is empty or invalid.");
                return Route(request.Method.Method, path[Version.Length..], query, body, api, _appTokens.Contains(token));
            }
            catch (FakeGraphError e)
            {
                return Error(e.Status, e.Code, e.Message);
            }
        }
    }

    private HttpResponseMessage Route(string method, string path, System.Collections.Specialized.NameValueCollection query, byte[] body, string api, bool app)
    {
        var decoded = Uri.UnescapeDataString(path);
        if (decoded == "me" || decoded.StartsWith("me/", StringComparison.Ordinal))
        {
            if (app)
                throw new FakeGraphError(HttpStatusCode.BadRequest, "BadRequest", "/me request is only valid with delegated authentication flow.");
            return decoded switch
            {
                "me" => Json(new JsonObject { ["id"] = "fake-user", ["displayName"] = "Gears Test", ["userPrincipalName"] = Me, ["mail"] = Person }),
                "me/drive" => Json(DriveJson(_drives[MyDrive])),
                "me/drives" => Page(_drives.Values.Where(d => d.User == Person).Select(DriveJson), query, $"{api}me/drives"),
                _ => throw NotFound(decoded)
            };
        }
        if (decoded.StartsWith("users/", StringComparison.Ordinal))
        {
            var parts = decoded.Split('/');
            var drives = _drives.Values.Where(d => string.Equals(d.User, parts[1], StringComparison.OrdinalIgnoreCase)).ToList();
            if (drives.Count == 0)
                throw new FakeGraphError(HttpStatusCode.NotFound, "ResourceNotFound", $"User not found: {parts[1]}.");
            return parts.Length == 3 && parts[2] == "drive" ? Json(DriveJson(drives[0]))
                : parts.Length == 3 && parts[2] == "drives" ? Page(drives.Select(DriveJson), query, $"{api}{path}")
                : throw NotFound(decoded);
        }
        if (decoded == "sites" && method == "GET")
        {
            if (RefuseSiteSearch)
                throw new FakeGraphError(HttpStatusCode.Forbidden, "accessDenied", "Access denied");
            var search = query["search"] ?? "*";
            var sites = _sites.Where(s => search == "*" || s.Value.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Value.Name, StringComparer.Ordinal);
            return Page(sites.Select(s => SiteJson(s.Key)), query, $"{api}sites?search={Uri.EscapeDataString(search)}");
        }
        if (decoded.StartsWith("sites/", StringComparison.Ordinal))
            return Site(decoded["sites/".Length..], query, api);
        if (decoded.StartsWith("drives/", StringComparison.Ordinal))
            return Drive(method, decoded["drives/".Length..], path, query, body, api);
        throw NotFound(decoded);
    }

    #region Sign-in
    private HttpResponseMessage TokenResponse(string path, string form)
    {
        var values = HttpUtility.ParseQueryString(form);
        LastTokenRequest = values.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => values[k] ?? "");
        var tenant = path.Split('/', StringSplitOptions.RemoveEmptyEntries)[0];
        if (tenant != Tenant)
            return OAuthError(HttpStatusCode.BadRequest, "invalid_request", $"AADSTS90002: Tenant '{tenant}' not found.");
        if (values["grant_type"] != "client_credentials")
            return OAuthError(HttpStatusCode.BadRequest, "unsupported_grant_type", "AADSTS70003: The app requested an unsupported grant type.");
        var client = values["client_id"] ?? "";
        if (!_apps.TryGetValue(client, out var secret))
            return OAuthError(HttpStatusCode.BadRequest, "unauthorized_client", $"AADSTS700016: Application with identifier '{client}' was not found in the directory '{Tenant}'.");
        if (values["client_secret"] != secret)
            return OAuthError(HttpStatusCode.Unauthorized, "invalid_client", "AADSTS7000215: Invalid client secret provided.");
        if (values["scope"] != "https://graph.microsoft.com/.default")
            return OAuthError(HttpStatusCode.BadRequest, "invalid_scope", "AADSTS1002012: The provided value for scope is not valid.");
        var token = "fake-app-" + NewId();
        _appTokens.Add(token);
        return Json(new JsonObject { ["access_token"] = token, ["expires_in"] = 3599, ["token_type"] = "Bearer" });
    }

    private static HttpResponseMessage OAuthError(HttpStatusCode status, string error, string description)
        => Json(new JsonObject { ["error"] = error, ["error_description"] = description }, status);
    #endregion

    #region Sites and drives
    private HttpResponseMessage Site(string rest, System.Collections.Specialized.NameValueCollection query, string api)
    {
        string? id;
        string tail;
        var colon = rest.IndexOf(':');
        if (colon >= 0)
        {
            // sites/{host}:/{path}: and what follows.
            var host = rest[..colon];
            var after = rest[(colon + 1)..];
            var end = after.IndexOf(':');
            var sitePath = (end >= 0 ? after[..end] : after).TrimEnd('/');
            tail = end >= 0 ? after[(end + 1)..] : "";
            id = host == SharePointHost ? _sites.FirstOrDefault(s => string.Equals(s.Value.Path, sitePath, StringComparison.OrdinalIgnoreCase)).Key : null;
        }
        else
        {
            var slash = rest.IndexOf('/');
            id = slash < 0 ? rest : rest[..slash];
            tail = slash < 0 ? "" : rest[slash..];
            if (!_sites.ContainsKey(id))
                id = null;
        }
        if (id is null)
            throw new FakeGraphError(HttpStatusCode.NotFound, "itemNotFound", "Requested site could not be found");
        return tail switch
        {
            "" => Json(SiteJson(id)),
            "/drive" => Json(DriveJson(_drives.Values.First(d => d.SiteId == id && d.Name == "Documents"))),
            "/drives" => Page(_drives.Values.Where(d => d.SiteId == id).OrderBy(d => d.Name, StringComparer.Ordinal).Select(DriveJson), query, $"{api}sites/{id}/drives"),
            _ => throw NotFound(rest)
        };
    }

    private JsonObject SiteJson(string id) => new()
    {
        ["id"] = id,
        ["displayName"] = _sites[id].Name,
        ["name"] = _sites[id].Path["/sites/".Length..],
        ["webUrl"] = $"https://{SharePointHost}{_sites[id].Path}"
    };

    private static JsonObject DriveJson(FakeGraphDrive drive) => new()
    {
        ["id"] = drive.Id,
        ["name"] = drive.Name,
        ["driveType"] = drive.DriveType,
        ["webUrl"] = $"https://{SharePointHost}/drives/{drive.Id}",
        ["owner"] = drive.User is null ? null : new JsonObject { ["user"] = new JsonObject { ["email"] = drive.User } }
    };
    #endregion

    #region Items
    private HttpResponseMessage Drive(string method, string rest, string raw, System.Collections.Specialized.NameValueCollection query, byte[] body, string api)
    {
        var slash = rest.IndexOf('/');
        var driveId = slash < 0 ? rest : rest[..slash];
        if (!_drives.TryGetValue(driveId, out var drive))
            throw new FakeGraphError(HttpStatusCode.NotFound, "itemNotFound", "The drive could not be found.");
        var tail = slash < 0 ? "" : rest[slash..];
        if (tail == "")
            return Json(DriveJson(drive));
        if (tail == "/root")
            return Json(ItemJson(_items[drive.RootId]));
        if (tail == "/root/delta")
            return Delta(drive, query, api);
        if (tail.StartsWith("/root/search(q='", StringComparison.Ordinal))
        {
            var text = tail["/root/search(q='".Length..^2].Replace("''", "'");
            var found = _items.Values.Where(i => i.DriveId == driveId && i.Live && i.ParentId != null && i.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.Name, StringComparer.Ordinal);
            return Page(found.Select(ItemJson), query, $"{api}drives/{driveId}/root/search(q='{Uri.EscapeDataString(text)}')");
        }
        if (!tail.StartsWith("/items/", StringComparison.Ordinal))
            throw NotFound(rest);
        tail = tail["/items/".Length..];
        // Path addressing: items/{id}:/{name} and items/{id}:/{name}:/{action}.
        var addressed = tail.IndexOf(":/", StringComparison.Ordinal);
        if (addressed >= 0)
        {
            var parent = Live(driveId, tail[..addressed]);
            var named = tail[(addressed + 2)..];
            var end = named.IndexOf(":/", StringComparison.Ordinal);
            var name = end >= 0 ? named[..end] : named.TrimEnd(':');
            var action = end >= 0 ? named[(end + 2)..] : "";
            var child = Named(parent.Id, name);
            return (action, method) switch
            {
                ("", "GET") => child is null ? throw new FakeGraphError(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.") : Json(ItemJson(child)),
                ("content", "PUT") => Json(ItemJson(Write(parent, name, body, query["@microsoft.graph.conflictBehavior"] == "replace")), HttpStatusCode.Created),
                ("createUploadSession", "POST") => StartSession(parent, name, body, api),
                _ => throw NotFound(rest)
            };
        }
        var next = tail.IndexOf('/');
        var id = next < 0 ? tail : tail[..next];
        var verb = next < 0 ? "" : tail[(next + 1)..];
        return (verb, method) switch
        {
            ("", "GET") => Json(ItemJson(Live(driveId, id))),
            ("", "PATCH") => Json(ItemJson(Update(Live(driveId, id), JsonNode.Parse(body)!.AsObject()))),
            ("", "DELETE") => Recycle(Live(driveId, id)),
            ("children", "GET") => Page(Live(driveId, id) is var folder ? Ordered(folder.Id).Select(ItemJson) : [], query, $"{api}drives/{driveId}/items/{id}/children"),
            ("children", "POST") => Json(MakeFolder(Live(driveId, id), JsonNode.Parse(body)!.AsObject()), HttpStatusCode.Created),
            ("content", "GET") => Redirect(api, Live(driveId, id), query["format"]),
            ("copy", "POST") => StartCopy(Live(driveId, id), JsonNode.Parse(body)!.AsObject(), api),
            ("permanentDelete", "POST") => Purge(Live(driveId, id)),
            ("createLink", "POST") => Link(Live(driveId, id), JsonNode.Parse(body)!.AsObject()),
            ("listItem/fields", "PATCH") => SetFields(drive, Live(driveId, id), JsonNode.Parse(body)!.AsObject()),
            _ => throw NotFound(raw)
        };
    }

    private FakeGraphItem Live(string driveId, string id)
        => _items.TryGetValue(id, out var item) && item.Live && item.DriveId == driveId ? item
            : throw new FakeGraphError(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.");

    private FakeGraphItem? Named(string parentId, string name)
        => _items.Values.FirstOrDefault(i => i.ParentId == parentId && i.Live && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<FakeGraphItem> Ordered(string parentId)
        => _items.Values.Where(i => i.ParentId == parentId && i.Live).OrderBy(i => i.IsFolder ? 0 : 1).ThenBy(i => i.Name, StringComparer.Ordinal);

    private void Taken(string parentId, string name, string? except = null)
    {
        if (Named(parentId, name) is { } there && there.Id != except)
            throw new FakeGraphError(HttpStatusCode.Conflict, "nameAlreadyExists", "The specified item name already exists.");
    }

    private FakeGraphItem Write(FakeGraphItem parent, string name, byte[] content, bool replace)
    {
        if (!parent.IsFolder)
            throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", "The parent isn't a folder.");
        if (Named(parent.Id, name) is { } there)
        {
            if (!replace || there.IsFolder)
                throw new FakeGraphError(HttpStatusCode.Conflict, "nameAlreadyExists", "The specified item name already exists.");
            there.Content = content;
            there.ContentVersion++;
            Touch(there);
            return there;
        }
        var item = new FakeGraphItem { Id = NewId(), DriveId = parent.DriveId, Name = name, ParentId = parent.Id, Content = content, MimeType = MimeOf(name) };
        _items[item.Id] = item;
        Record(item);
        return item;
    }

    private JsonObject MakeFolder(FakeGraphItem parent, JsonObject body)
    {
        var name = body["name"]!.GetValue<string>();
        Taken(parent.Id, name);
        var folder = new FakeGraphItem { Id = NewId(), DriveId = parent.DriveId, Name = name, ParentId = parent.Id, IsFolder = true };
        _items[folder.Id] = folder;
        Record(folder);
        return ItemJson(folder);
    }

    private FakeGraphItem Update(FakeGraphItem item, JsonObject changes)
    {
        var name = changes["name"]?.GetValue<string>() ?? item.Name;
        var parentId = changes["parentReference"]?["id"]?.GetValue<string>() ?? item.ParentId!;
        if (parentId != item.ParentId)
        {
            var target = Live(item.DriveId, parentId);
            for (var at = target; at != null; at = at.ParentId is null ? null : _items[at.ParentId])
                if (at.Id == item.Id)
                    throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", "An item can't be moved into itself.");
        }
        Taken(parentId, name, item.Id);
        item.Name = name;
        item.ParentId = parentId;
        Touch(item);
        return item;
    }

    private HttpResponseMessage Recycle(FakeGraphItem item)
    {
        if (item.ParentId is null)
            throw new FakeGraphError(HttpStatusCode.Forbidden, "accessDenied", "The root can't be deleted.");
        foreach (var each in WithDescendants(item))
        {
            each.Recycled = true;
            Record(each);
        }
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Purge(FakeGraphItem item)
    {
        if (_drives[item.DriveId].DriveType == "personal")
            throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", "Permanent delete isn't supported for personal OneDrive.");
        foreach (var each in WithDescendants(item))
        {
            each.Purged = true;
            Record(each);
        }
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private List<FakeGraphItem> WithDescendants(FakeGraphItem item)
    {
        List<FakeGraphItem> all = [item];
        for (var i = 0; i < all.Count; i++)
            all.AddRange(_items.Values.Where(c => c.ParentId == all[i].Id && c.Live));
        return all;
    }

    private HttpResponseMessage Redirect(string api, FakeGraphItem item, string? format)
    {
        if (item.IsFolder)
            throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", "A folder has no content.");
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        var host = api[..^Version.Length];
        response.Headers.Location = new Uri($"{host}/download/{item.Id}?v={item.ContentVersion}{(format is null ? "" : $"&format={format}")}");
        return response;
    }

    private HttpResponseMessage Download(HttpRequestMessage request, string id, string? format)
    {
        if (!_items.TryGetValue(id, out var item) || !item.Live || item.Content is null)
            throw new FakeGraphError(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.");
        var content = format == "pdf" ? Encoding.UTF8.GetBytes($"%PDF {item.Name} converted") : item.Content;
        if (request.Headers.Range?.Ranges.FirstOrDefault() is { } range && format is null)
        {
            var from = range.From ?? 0;
            if (from >= content.Length)
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            var to = Math.Min(range.To ?? content.Length - 1, content.Length - 1);
            var part = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(content[(int)from..(int)(to + 1)]) };
            part.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
            return part;
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
    }

    private HttpResponseMessage StartSession(FakeGraphItem parent, string name, byte[] body, string api)
    {
        var replace = JsonNode.Parse(body)?["item"]?["@microsoft.graph.conflictBehavior"]?.GetValue<string>() == "replace";
        if (!replace)
            Taken(parent.Id, name);
        var number = ++_next;
        _sessions[number] = new Session { DriveId = parent.DriveId, ParentId = parent.Id, Name = name, Replace = replace };
        return Json(new JsonObject { ["uploadUrl"] = $"{api[..^Version.Length]}/upload/{number}", ["expirationDateTime"] = DateTime.UtcNow.AddDays(1) });
    }

    private HttpResponseMessage UploadPart(HttpRequestMessage request, int number, byte[] body, string api)
    {
        if (!_sessions.TryGetValue(number, out var session))
            throw new FakeGraphError(HttpStatusCode.NotFound, "itemNotFound", "The upload session isn't there.");
        if (request.Method == HttpMethod.Delete)
        {
            _sessions.Remove(number);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (request.Headers.Authorization != null)
            throw new FakeGraphError(HttpStatusCode.Unauthorized, "unauthenticated", "An upload session's address is signed already: send no Authorization.");
        var range = request.Content!.Headers.ContentRange ?? throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", "Content-Range is required.");
        if (range.From != session.Received.Length || range.Length is not { } total || range.To - range.From + 1 != body.Length)
            throw new FakeGraphError(HttpStatusCode.RequestedRangeNotSatisfiable, "invalidRange", $"Expected the range from {session.Received.Length}.");
        session.Received.Write(body);
        if (session.Received.Length < total)
            return Json(new JsonObject { ["nextExpectedRanges"] = new JsonArray($"{session.Received.Length}-") }, HttpStatusCode.Accepted);
        _sessions.Remove(number);
        return Json(ItemJson(Write(_items[session.ParentId], session.Name, session.Received.ToArray(), session.Replace)), HttpStatusCode.Created);
    }

    private HttpResponseMessage StartCopy(FakeGraphItem item, JsonObject body, string api)
    {
        var parent = Live(item.DriveId, body["parentReference"]?["id"]?.GetValue<string>() ?? item.ParentId!);
        var name = body["name"]?.GetValue<string>() ?? item.Name;
        Taken(parent.Id, name);
        var copy = CopyOf(item, parent.Id, name);
        var number = ++_next;
        _copies[number] = (copy.Id, 0);
        var response = new HttpResponseMessage(HttpStatusCode.Accepted);
        response.Headers.Location = new Uri($"{api[..^Version.Length]}/monitor/{number}");
        return response;
    }

    private FakeGraphItem CopyOf(FakeGraphItem item, string parentId, string name)
    {
        var copy = new FakeGraphItem
        {
            Id = NewId(), DriveId = item.DriveId, Name = name, ParentId = parentId, IsFolder = item.IsFolder,
            Content = item.Content?.ToArray(), MimeType = item.MimeType
        };
        _items[copy.Id] = copy;
        Record(copy);
        foreach (var child in _items.Values.Where(c => c.ParentId == item.Id && c.Live).ToList())
            CopyOf(child, copy.Id, child.Name);
        return copy;
    }

    private HttpResponseMessage Monitor(int number)
    {
        var (copy, polls) = _copies[number];
        _copies[number] = (copy, polls + 1);
        return polls == 0
            ? Json(new JsonObject { ["status"] = "inProgress", ["percentageComplete"] = 50.0 }, HttpStatusCode.Accepted)
            : Json(new JsonObject { ["status"] = "completed", ["percentageComplete"] = 100.0, ["resourceId"] = copy });
    }

    private HttpResponseMessage Link(FakeGraphItem item, JsonObject body)
    {
        var type = body["type"]!.GetValue<string>();
        var scope = body["scope"]!.GetValue<string>();
        item.Links.Add((type, scope));
        return Json(new JsonObject { ["link"] = new JsonObject { ["type"] = type, ["scope"] = scope, ["webUrl"] = $"https://{SharePointHost}/:f:/s/{item.Id}?{type}-{scope}" } });
    }

    private HttpResponseMessage SetFields(FakeGraphDrive drive, FakeGraphItem item, JsonObject fields)
    {
        if (drive.DriveType == "personal")
            throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", "A personal OneDrive has no list items.");
        foreach (var (name, _) in fields)
            if (!drive.Columns.Contains(name))
                throw new FakeGraphError(HttpStatusCode.BadRequest, "invalidRequest", $"Field '{name}' is not recognized");
        foreach (var (name, value) in fields)
            item.Fields[name] = value?.DeepClone();
        Touch(item);
        var result = new JsonObject();
        foreach (var (name, value) in item.Fields)
            result[name] = value?.DeepClone();
        return Json(result);
    }
    #endregion

    #region Delta
    private HttpResponseMessage Delta(FakeGraphDrive drive, System.Collections.Specialized.NameValueCollection query, string api)
    {
        var token = query["token"];
        var current = _changes.Count;
        var link = $"{api}drives/{drive.Id}/root/delta";
        if (token == "latest")
            return Json(new JsonObject { ["value"] = new JsonArray(), ["@odata.deltaLink"] = $"{link}?token={current}" });
        if (!int.TryParse(token, out var since) || since > current)
            throw new FakeGraphError(HttpStatusCode.Gone, "resyncRequired", "Resync required: the token is no longer valid.");
        var skip = int.TryParse(query["skip"], out var s) ? s : 0;
        var changed = _changes.Where(c => c.Seq > since).GroupBy(c => c.ItemId).Select(g => (Id: g.Key, Seq: g.Max(c => c.Seq)))
            .OrderBy(c => c.Seq).Select(c => _items[c.Id]).Where(i => i.DriveId == drive.Id).ToList();
        const int size = 3;
        var page = changed.Skip(skip).Take(size).ToList();
        var result = new JsonObject
        {
            ["value"] = new JsonArray([.. page.Select(i => (JsonNode)(i.Live ? ItemJson(i)
                : new JsonObject { ["id"] = i.Id, ["deleted"] = new JsonObject { ["state"] = "deleted" }, ["parentReference"] = new JsonObject { ["driveId"] = i.DriveId } }))])
        };
        if (skip + page.Count < changed.Count)
            result["@odata.nextLink"] = $"{link}?token={since}&skip={skip + page.Count}";
        else
            result["@odata.deltaLink"] = $"{link}?token={current}";
        return Json(result);
    }
    #endregion

    #region Helpers
    private JsonObject ItemJson(FakeGraphItem item)
    {
        var drive = _drives[item.DriveId];
        var json = new JsonObject
        {
            ["id"] = item.Id,
            ["name"] = item.Name,
            ["eTag"] = $"\"{{{item.Id}}},{item.Version}\"",
            ["cTag"] = $"\"c:{{{item.Id}}},{item.ContentVersion}\"",
            ["size"] = item.IsFolder ? _items.Values.Where(c => c.ParentId == item.Id && c.Live).Sum(c => (long)(c.Content?.Length ?? 0)) : item.Content?.Length ?? 0,
            ["createdDateTime"] = item.Created,
            ["lastModifiedDateTime"] = item.Modified,
            ["webUrl"] = $"https://{SharePointHost}/drives/{item.DriveId}/{item.Id}",
            ["createdBy"] = new JsonObject { ["user"] = new JsonObject { ["displayName"] = "Gears Test", ["email"] = Person } },
            ["lastModifiedBy"] = new JsonObject { ["user"] = new JsonObject { ["displayName"] = "Gears Test", ["email"] = Person } },
            ["parentReference"] = new JsonObject { ["driveId"] = item.DriveId, ["driveType"] = drive.DriveType, ["id"] = item.ParentId }
        };
        if (item.ParentId is null)
            json["root"] = new JsonObject();
        if (item.IsFolder)
            json["folder"] = new JsonObject { ["childCount"] = _items.Values.Count(c => c.ParentId == item.Id && c.Live) };
        else
        {
            var content = item.Content ?? [];
            var hashes = new JsonObject { ["quickXorHash"] = Convert.ToBase64String(SHA1.HashData(content)) };
            if (drive.DriveType == "personal")
            {
                hashes["sha1Hash"] = Convert.ToHexString(SHA1.HashData(content));
                hashes["sha256Hash"] = Convert.ToHexString(SHA256.HashData(content));
            }
            json["file"] = new JsonObject { ["mimeType"] = item.MimeType ?? MimeOf(item.Name), ["hashes"] = hashes };
        }
        return json;
    }

    private static HttpResponseMessage Page(IEnumerable<JsonObject> all, System.Collections.Specialized.NameValueCollection query, string address)
    {
        var list = all.ToList();
        var top = int.TryParse(query["$top"], out var t) ? t : 200;
        var skip = int.TryParse(query["$skiptoken"], out var s) ? s : 0;
        var page = list.Skip(skip).Take(top).ToList();
        var result = new JsonObject { ["value"] = new JsonArray([.. page.Cast<JsonNode>()]) };
        if (skip + page.Count < list.Count)
            result["@odata.nextLink"] = $"{address}{(address.Contains('?') ? '&' : '?')}$top={top}&$skiptoken={skip + page.Count}";
        return Json(result);
    }

    private void Touch(FakeGraphItem item)
    {
        item.Version++;
        item.Modified = DateTime.UtcNow;
        Record(item);
    }

    private void Record(FakeGraphItem item) => _changes.Add((_changes.Count + 1, item.Id));

    private static string MimeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".txt" => "text/plain",
        ".pdf" => "application/pdf",
        ".csv" => "text/csv",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _ => "application/octet-stream"
    };

    private string NewId() => "01FAKE" + (++_next).ToString("D6") + Convert.ToHexString(RandomNumberGenerator.GetBytes(6));

    private static FakeGraphError NotFound(string path) => new(HttpStatusCode.BadRequest, "invalidRequest", $"The fake has no route for {path}.");

    private static HttpResponseMessage Json(JsonNode json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string code, string message)
        => Json(new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }, status);

    private sealed class FakeGraphError(HttpStatusCode status, string code, string message) : Exception(message)
    {
        public HttpStatusCode Status { get; } = status;
        public string Code { get; } = code;
    }
    #endregion
}
