using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace Ternary.Gears.Connectors.Box.Testing;

/// <summary>A file or folder kept by <see cref="FakeBox"/>.</summary>
public sealed class FakeBoxItem
{
    /// <summary>Its id.</summary>
    public required string Id { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; set; }

    /// <summary>Its folder: <c>0</c> at the top of its owner's All Files.</summary>
    public required string ParentId { get; set; }

    /// <summary>Whose it is (at the top of whose All Files it is).</summary>
    public required string OwnerId { get; set; }

    /// <summary>Whether it's a folder.</summary>
    public bool IsFolder { get; init; }

    /// <summary>Its content; none for folders.</summary>
    public byte[]? Content { get; set; }

    /// <summary>Its current version's id.</summary>
    public string VersionId { get; set; } = "";

    /// <summary>Up with every change.</summary>
    public int Etag { get; set; }

    /// <summary>When it was made.</summary>
    public DateTime Created { get; init; } = DateTime.UtcNow;

    /// <summary>When it last changed.</summary>
    public DateTime Modified { get; set; } = DateTime.UtcNow;

    /// <summary>Whether it's in the trash.</summary>
    public bool Trashed { get; set; }

    /// <summary>Its metadata instances, by <c>scope/template</c>.</summary>
    public Dictionary<string, JsonObject> Metadata { get; } = new(StringComparer.Ordinal);

    /// <summary>Its shared link's access, when it has one.</summary>
    public string? SharedAccess { get; set; }

    /// <summary>Its shared link.</summary>
    public string? SharedUrl { get; set; }

    /// <summary>Its content's SHA-1, as hex.</summary>
    public string? Sha1 => Content is null ? null : Convert.ToHexStringLower(SHA1.HashData(Content));
}

/// <summary>
/// An in-memory Box, as an <see cref="HttpMessageHandler"/>: the part of Box's API (2.0) the
/// connector uses (users, files and folders with path collections, marker paging, search,
/// preflight checks, direct and session uploads with SHA-1 digests, downloads by signed address
/// with ranges, copies, the trash, shared links, metadata and the event stream), and Box's token
/// endpoint for apps (Client Credentials Grant) and sign-ins (rotating refresh tokens). Accounts
/// see what's theirs and folders shared with them, as Box's service accounts do; a token may act
/// as another user (As-User) when its app may. It stands alone (it uses nothing else of the
/// connector), so a test can compile it in. Give it to the connector as the services'
/// <see cref="HttpMessageHandler"/>, and point credentials at <see cref="ApiUrl"/>,
/// <see cref="UploadUrl"/> and <see cref="TokenUrl"/>; a test's web host can also pass requests
/// to it (any host works: it reads only the path).
/// </summary>
public sealed class FakeBox : HttpMessageHandler
{
    /// <summary>The API's address in the fake.</summary>
    public const string ApiUrl = "https://api.box.fake.test/2.0/";

    /// <summary>The upload address in the fake.</summary>
    public const string UploadUrl = "https://upload.box.fake.test/api/2.0/";

    /// <summary>The token address in the fake.</summary>
    public const string TokenUrl = "https://api.box.fake.test/oauth2/token";

    /// <summary>The fake's enterprise.</summary>
    public const string Enterprise = "900001";

    /// <summary>The All Files folder's id.</summary>
    public const string AllFiles = "0";

    private const string Api = "/2.0/", Uploads = "/api/2.0/";
    private readonly object _lock = new();
    private readonly Dictionary<string, FakeBoxItem> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Name, string Login)> _users = new(StringComparer.Ordinal);
    private readonly Dictionary<string, App> _apps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string User, bool ActAs)> _tokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string User, string Client)> _refreshTokens = new(StringComparer.Ordinal);
    private readonly HashSet<(string Folder, string User)> _shares = [];
    private readonly Dictionary<string, Dictionary<string, string>> _templates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly List<(long Position, string Type, string ItemId, bool Folder)> _events = [];
    private readonly List<string> _requests = [];
    private long _nextId = 100_000;
    private long _nextVersion = 500_000;
    private long _position = 1_000;

    private sealed record App(string Secret, string ServiceAccount, bool AsUser, HashSet<string> Users);

    private sealed class Session
    {
        public required string User { get; init; }
        public required string ParentId { get; init; }
        public string? FileId { get; init; }
        public required string Name { get; init; }
        public required long Size { get; init; }
        public byte[] Data { get; init; } = [];
        public Dictionary<long, JsonObject> Parts { get; } = [];
        public int Waits { get; set; }
    }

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

    /// <summary>The size of an upload session's parts (Box's is about 8 MB).</summary>
    public int PartSize { get; set; } = 8 * 1024 * 1024;

    /// <summary>How many times a session's commit answers 202 (still working) before it's done.</summary>
    public int CommitWaits { get; set; } = 1;

    /// <summary>Whether downloads give content that doesn't match the file's SHA-1 (a byte is changed).</summary>
    public bool CorruptDownloads { get; set; }

    /// <summary>How long an access token is good for, in seconds.</summary>
    public int TokenLifetime { get; set; } = 3600;

    #region Setting up
    /// <summary>Adds a user of the enterprise, returning their id.</summary>
    public string AddUser(string name, string login)
    {
        lock (_lock)
        {
            var id = NewId();
            _users[id] = (name, login);
            return id;
        }
    }

    /// <summary>
    /// Registers an app (Client Credentials Grant) authorized in the enterprise, with its service
    /// account, returning the service account's id. It may act for <paramref name="users"/>, and
    /// as them with As-User when <paramref name="asUser"/>.
    /// </summary>
    public string AddApp(string clientId, string secret, bool asUser = false, params string[] users)
    {
        lock (_lock)
        {
            var account = NewId();
            _users[account] = ($"{clientId} service account", $"AutomationUser_{account}@boxdevedition.test");
            _apps[clientId] = new App(secret, account, asUser, [.. users]);
            return account;
        }
    }

    /// <summary>A sign-in's tokens for a user, as Box gives them after the person signs in: the access token and the refresh token.</summary>
    public (string Access, string Refresh) SignIn(string clientId, string user)
    {
        lock (_lock)
        {
            var access = "fake-access-" + Random();
            _tokens[access] = (user, false);
            var refresh = "fake-refresh-" + Random();
            _refreshTokens[refresh] = (user, clientId);
            return (access, refresh);
        }
    }

    /// <summary>Lets a sign-in's client refresh tokens with its secret.</summary>
    public FakeBox AddSignInClient(string clientId, string secret)
    {
        lock (_lock)
            _apps[clientId] = new App(secret, "", false, []);
        return this;
    }

    /// <summary>Adds an enterprise metadata template, with its fields' types (<c>string</c>, <c>float</c>, <c>date</c>).</summary>
    public FakeBox AddTemplate(string key, params (string Key, string Type)[] fields)
    {
        lock (_lock)
            _templates[key] = fields.ToDictionary(f => f.Key, f => f.Type, StringComparer.Ordinal);
        return this;
    }

    /// <summary>Makes a folder.</summary>
    /// <param name="parentId">Its folder; <see cref="AllFiles"/> for the top of <paramref name="owner"/>'s All Files.</param>
    /// <param name="name">Its name.</param>
    /// <param name="owner">Whose it is, at the top.</param>
    public string AddFolder(string parentId, string name, string? owner = null) => Add(parentId, name, null, owner).Id;

    /// <summary>Makes a file.</summary>
    public string AddFile(string parentId, string name, byte[] content, string? owner = null) => Add(parentId, name, content, owner).Id;

    /// <summary>Shares (collaborates) a folder with a user, who then sees it at the top of their All Files.</summary>
    public void Share(string folderId, string user)
    {
        lock (_lock)
            _shares.Add((folderId, user));
    }

    /// <summary>An item as it's kept (in the trash too); null when there's none.</summary>
    public FakeBoxItem? Item(string id)
    {
        lock (_lock)
            return _items.GetValueOrDefault(id);
    }

    /// <summary>What's in a folder and not in the trash.</summary>
    public IReadOnlyList<FakeBoxItem> Children(string parentId)
    {
        lock (_lock)
            return [.. _items.Values.Where(i => i.ParentId == parentId && !i.Trashed)];
    }

    /// <summary>Changes a file's content from outside, as someone in Box would: a new version.</summary>
    public void Change(string id, byte[] content)
    {
        lock (_lock)
        {
            var item = _items[id];
            item.Content = content;
            item.VersionId = NextVersion();
            Touch(item, "ITEM_UPLOAD");
        }
    }

    /// <summary>Renames an item from outside.</summary>
    public void Rename(string id, string name)
    {
        lock (_lock)
        {
            _items[id].Name = name;
            Touch(_items[id], "ITEM_RENAME");
        }
    }

    /// <summary>Moves an item to the trash from outside.</summary>
    public void Trash(string id)
    {
        lock (_lock)
        {
            _items[id].Trashed = true;
            Touch(_items[id], "ITEM_TRASH");
        }
    }

    private FakeBoxItem Add(string parentId, string name, byte[]? content, string? owner)
    {
        lock (_lock)
        {
            var item = new FakeBoxItem
            {
                Id = NewId(), Name = name, ParentId = parentId, IsFolder = content is null, Content = content,
                OwnerId = parentId == AllFiles ? owner ?? throw new ArgumentException("Name the owner of a top folder.", nameof(owner)) : _items[parentId].OwnerId,
                VersionId = content is null ? "" : NextVersion()
            };
            _items[item.Id] = item;
            Record("ITEM_CREATE", item);
            return item;
        }
    }
    #endregion

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);
        lock (_lock)
        {
            _requests.Add($"{request.Method} {path}");
            try
            {
                if (path == "/oauth2/token" && request.Method == HttpMethod.Post)
                    return TokenResponse(Encoding.UTF8.GetString(body));
                if (path.StartsWith("/download/", StringComparison.Ordinal))
                    return Download(request, path["/download/".Length..]);
                var upload = path.StartsWith(Uploads, StringComparison.Ordinal);
                if (!upload && !path.StartsWith(Api, StringComparison.Ordinal))
                    throw new FakeBoxError(HttpStatusCode.NotFound, "not_found", $"No route {path}.");
                var user = Caller(request);
                var rest = Uri.UnescapeDataString(path[(upload ? Uploads : Api).Length..]);
                return upload
                    ? UploadRoute(request, rest, query, body, user)
                    : Route(request, rest, query, body, user, $"{uri.Scheme}://{uri.Authority}");
            }
            catch (FakeBoxError e)
            {
                return Error(e.Status, e.Code, e.Message, e.Conflicts);
            }
        }
    }

    /// <summary>Who a request acts as: its token's account, or the user As-User names when the token may.</summary>
    private string Caller(HttpRequestMessage request)
    {
        var token = request.Headers.Authorization is { Scheme: var scheme, Parameter: { } t } && scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? t : null;
        if (token is null || !_tokens.TryGetValue(token, out var holder))
            throw new FakeBoxError(HttpStatusCode.Unauthorized, "unauthorized", "Unauthorized");
        if (request.Headers.TryGetValues("As-User", out var values) && values.FirstOrDefault() is { } asUser)
        {
            if (!holder.ActAs)
                throw new FakeBoxError(HttpStatusCode.Forbidden, "access_denied_insufficient_permissions", "Access denied - insufficient permission");
            if (!_users.ContainsKey(asUser))
                throw new FakeBoxError(HttpStatusCode.NotFound, "not_found", "Not Found");
            return asUser;
        }
        return holder.User;
    }

    private HttpResponseMessage Route(HttpRequestMessage request, string rest, System.Collections.Specialized.NameValueCollection query, byte[] body, string user, string host)
    {
        var method = request.Method.Method;
        var parts = rest.Split('/');
        var metadata = (query["fields"] ?? "").Contains("metadata.", StringComparison.Ordinal);
        switch (parts)
        {
            case ["users", "me"]:
                return Json(new JsonObject { ["type"] = "user", ["id"] = user, ["name"] = _users[user].Name, ["login"] = _users[user].Login });
            case ["search"] when method == "GET":
                return Search(query, user);
            case ["events"] when method == "GET":
                return Events(query);
            case ["files", "content"] when method == "OPTIONS":
                return Preflight(Object(body), user);
            case ["folders"] when method == "POST":
                return Json(ItemJson(MakeFolder(Object(body), user), user, metadata), HttpStatusCode.Created);
        }
        if (parts.Length < 2 || parts[0] is not ("files" or "folders"))
            throw NotFound(rest);
        var folder = parts[0] == "folders";
        var id = parts[1];
        if (folder && id == AllFiles)
        {
            return (parts.Length, method) switch
            {
                (2, "GET") => Json(RootJson()),
                (3, "GET") when parts[2] == "items" => Items(AllFiles, query, user),
                _ => throw new FakeBoxError(HttpStatusCode.Forbidden, "access_denied_insufficient_permissions", "All Files can't be changed.")
            };
        }
        if (parts.Length == 3 && parts[2] == "trash" && method == "DELETE")
            return Purge(Trashed(id, folder, user));
        var item = Visible(id, folder, user);
        return (parts.Length > 2 ? parts[2] : "", method) switch
        {
            ("", "GET") => Json(ItemJson(item, user, metadata)),
            ("", "PUT") => Json(ItemJson(Update(item, Object(body), user), user, metadata)),
            ("", "DELETE") => Trash(item, query["recursive"] == "true"),
            ("items", "GET") when folder => Items(item.Id, query, user),
            ("content", "GET") when !folder => Redirect(host, item),
            ("copy", "POST") => Json(ItemJson(Copy(item, Object(body), user), user, metadata), HttpStatusCode.Created),
            ("metadata", _) when parts.Length == 5 => Metadata(method, item, parts[3], parts[4], request, body),
            _ => throw NotFound(rest)
        };
    }

    #region Sign-in
    private HttpResponseMessage TokenResponse(string form)
    {
        var values = HttpUtility.ParseQueryString(form);
        LastTokenRequest = values.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => values[k] ?? "");
        var client = values["client_id"] ?? "";
        if (!_apps.TryGetValue(client, out var app) || values["client_secret"] != app.Secret)
            return OAuthError("invalid_client", "The client credentials are invalid");
        switch (values["grant_type"])
        {
            case "client_credentials":
            {
                if (app.ServiceAccount.Length == 0)
                    return OAuthError("unauthorized_client", "This app is not authorized by the enterprise admin");
                var (type, subject) = (values["box_subject_type"], values["box_subject_id"]);
                string user;
                if (type == "enterprise" && subject == Enterprise)
                    user = app.ServiceAccount;
                else if (type == "user" && subject is not null && app.Users.Contains(subject))
                    user = subject;
                else
                    return OAuthError("invalid_grant", "Grant credentials are invalid");
                var token = "fake-app-" + Random();
                _tokens[token] = (user, app.AsUser);
                return Json(new JsonObject { ["access_token"] = token, ["expires_in"] = TokenLifetime, ["token_type"] = "bearer", ["restricted_to"] = new JsonArray() });
            }
            case "refresh_token":
            {
                var refresh = values["refresh_token"] ?? "";
                if (!_refreshTokens.Remove(refresh, out var held) || held.Client != client)
                    return OAuthError("invalid_grant", "Invalid refresh token");
                // Box rotates refresh tokens: the one used is spent, and a new one comes with the access token.
                var access = "fake-access-" + Random();
                _tokens[access] = (held.User, false);
                var next = "fake-refresh-" + Random();
                _refreshTokens[next] = held;
                return Json(new JsonObject { ["access_token"] = access, ["expires_in"] = TokenLifetime, ["token_type"] = "bearer", ["refresh_token"] = next, ["restricted_to"] = new JsonArray() });
            }
            default:
                return OAuthError("unsupported_grant_type", "Grant type is not supported");
        }
    }

    private static HttpResponseMessage OAuthError(string error, string description)
        => Json(new JsonObject { ["error"] = error, ["error_description"] = description }, HttpStatusCode.BadRequest);
    #endregion

    #region Items
    /// <summary>The folders above an item as <paramref name="user"/> sees them (top first, All Files not included), or null when they don't see it.</summary>
    private List<FakeBoxItem>? Above(FakeBoxItem item, string user, bool trashed = false)
    {
        List<FakeBoxItem> chain = [item];
        for (var current = item; current.ParentId != AllFiles; current = _items[current.ParentId])
            chain.Add(_items[current.ParentId]);
        chain.Reverse();
        if (!trashed && chain.Any(i => i.Trashed))
            return null;
        var start = chain[0].OwnerId == user ? 0 : chain.FindIndex(i => i.IsFolder && _shares.Contains((i.Id, user)));
        return start < 0 ? null : chain.GetRange(start, chain.Count - 1 - start);
    }

    private FakeBoxItem Visible(string id, bool folder, string user)
        => _items.TryGetValue(id, out var item) && item.IsFolder == folder && Above(item, user) is not null ? item
            : throw new FakeBoxError(HttpStatusCode.NotFound, item?.Trashed == true ? "trashed" : "not_found", "Item is trashed or not found");

    private FakeBoxItem Trashed(string id, bool folder, string user)
        => _items.TryGetValue(id, out var item) && item.IsFolder == folder && item.Trashed && Above(item, user, trashed: true) is not null ? item
            : throw new FakeBoxError(HttpStatusCode.NotFound, "not_trashed", "Item is not in the trash");

    private string Owner(FakeBoxItem item)
    {
        var current = item;
        while (current.ParentId != AllFiles)
            current = _items[current.ParentId];
        return current.OwnerId;
    }

    /// <summary>A folder a user may put things in: All Files (theirs) or one they see.</summary>
    private string Target(JsonNode? parent, string user)
    {
        var id = parent?["id"]?.GetValue<string>() ?? throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "parent.id is required");
        return id == AllFiles ? id : Visible(id, true, user).Id;
    }

    /// <summary>What a user sees in a folder.</summary>
    private IEnumerable<FakeBoxItem> In(string folderId, string user)
        => (folderId == AllFiles
            ? _items.Values.Where(i => !i.Trashed && ((i.ParentId == AllFiles && i.OwnerId == user) || (i.IsFolder && _shares.Contains((i.Id, user)) && Above(i, user) is { Count: 0 })))
            : _items.Values.Where(i => i.ParentId == folderId && !i.Trashed))
            .OrderBy(i => i.IsFolder ? 0 : 1).ThenBy(i => i.Name, StringComparer.Ordinal);

    /// <summary>Box's refusal of a taken name (in any case), with what has it.</summary>
    private void Taken(string folderId, string name, string user, string? except = null)
    {
        if (In(folderId, user).FirstOrDefault(i => i.Id != except && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) is { } there)
        {
            var mini = Mini(there);
            mini["sha1"] = there.Sha1;
            throw new FakeBoxError(HttpStatusCode.Conflict, "item_name_in_use", "Item with the same name already exists",
                there.IsFolder ? new JsonArray(mini) : mini);
        }
    }

    private static void CheckName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name is "." or ".." || name.Contains('/') || name.Contains('\\') || name.Trim() != name)
            throw new FakeBoxError(HttpStatusCode.BadRequest, "item_name_invalid", "Item name invalid");
    }

    private HttpResponseMessage Items(string folderId, System.Collections.Specialized.NameValueCollection query, string user)
    {
        if (query["usemarker"] != "true")
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "The fake pages by marker only.");
        var limit = int.Parse(query["limit"] ?? "100", CultureInfo.InvariantCulture);
        var start = query["marker"] is { Length: > 1 } marker && marker[0] == 'm' ? int.Parse(marker[1..], CultureInfo.InvariantCulture) : 0;
        var all = In(folderId, user).ToList();
        var page = all.Skip(start).Take(limit).ToList();
        var metadata = (query["fields"] ?? "").Contains("metadata.", StringComparison.Ordinal);
        return Json(new JsonObject
        {
            ["entries"] = new JsonArray([.. page.Select(i => (JsonNode)ItemJson(i, user, metadata))]),
            ["limit"] = limit,
            ["next_marker"] = start + page.Count < all.Count ? $"m{start + page.Count}" : null
        });
    }

    private HttpResponseMessage Search(System.Collections.Specialized.NameValueCollection query, string user)
    {
        var text = query["query"] ?? "";
        var found = _items.Values
            .Where(i => (query["type"] is not { } type || (type == "folder") == i.IsFolder) && i.Name.Contains(text, StringComparison.OrdinalIgnoreCase) && Above(i, user) is not null)
            .OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
        var offset = int.Parse(query["offset"] ?? "0", CultureInfo.InvariantCulture);
        var limit = int.Parse(query["limit"] ?? "30", CultureInfo.InvariantCulture);
        return Json(new JsonObject
        {
            ["total_count"] = found.Count,
            ["offset"] = offset,
            ["limit"] = limit,
            ["entries"] = new JsonArray([.. found.Skip(offset).Take(limit).Select(i => (JsonNode)ItemJson(i, user, false))])
        });
    }

    private HttpResponseMessage Preflight(JsonObject body, string user)
    {
        var name = body["name"]?.GetValue<string>();
        CheckName(name);
        var folder = Target(body["parent"], user);
        Taken(folder, name!, user);
        return Json(new JsonObject { ["upload_url"] = UploadUrl + "files/content", ["upload_token"] = null });
    }

    private FakeBoxItem MakeFolder(JsonObject body, string user)
    {
        var name = body["name"]?.GetValue<string>();
        CheckName(name);
        var parent = Target(body["parent"], user);
        Taken(parent, name!, user);
        return Add(parent, name!, null, user);
    }

    private FakeBoxItem Update(FakeBoxItem item, JsonObject changes, string user)
    {
        var name = changes["name"]?.GetValue<string>() ?? item.Name;
        CheckName(name);
        var parent = changes["parent"] is { } p ? Target(p, user) : item.ParentId;
        if (item.IsFolder && parent != AllFiles && Chain(parent).Contains(item.Id))
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Cannot move a folder into itself or one of its subfolders");
        Taken(parent, name, user, item.Id);
        var moved = parent != item.ParentId;
        var renamed = name != item.Name;
        if (moved)
        {
            item.ParentId = parent;
            if (parent == AllFiles)
                item.OwnerId = user;
        }
        item.Name = name;
        if (changes["shared_link"] is JsonObject link)
        {
            item.SharedAccess = link["access"]?.GetValue<string>() ?? "open";
            if (item.SharedAccess is not ("open" or "company" or "collaborators"))
                throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Invalid shared link access");
            item.SharedUrl ??= "https://app.box.fake.test/s/" + Random();
            item.Etag++;
            Record("ITEM_SHARED_UPDATE", item);
        }
        else if (changes.ContainsKey("shared_link"))
        {
            item.SharedAccess = item.SharedUrl = null;
            item.Etag++;
        }
        if (moved || renamed)
            Touch(item, moved ? "ITEM_MOVE" : "ITEM_RENAME");
        return item;
    }

    /// <summary>A folder and the folders above it.</summary>
    private List<string> Chain(string folderId)
    {
        List<string> ids = [];
        for (var current = folderId; current != AllFiles; current = _items[current].ParentId)
            ids.Add(current);
        return ids;
    }

    private FakeBoxItem Copy(FakeBoxItem item, JsonObject body, string user)
    {
        var parent = Target(body["parent"], user);
        var name = body["name"]?.GetValue<string>() ?? item.Name;
        CheckName(name);
        if (item.IsFolder && parent != AllFiles && Chain(parent).Contains(item.Id))
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Cannot copy a folder into itself or one of its subfolders");
        Taken(parent, name, user);
        var copy = CopyInto(item, parent, name, user);
        return copy;
    }

    private FakeBoxItem CopyInto(FakeBoxItem item, string parent, string name, string user)
    {
        var copy = Add(parent, name, item.Content is null ? null : [.. item.Content], parent == AllFiles ? user : null);
        foreach (var (key, instance) in item.Metadata)
            copy.Metadata[key] = (JsonObject)instance.DeepClone();
        if (item.IsFolder)
            foreach (var child in _items.Values.Where(i => i.ParentId == item.Id && !i.Trashed).ToList())
                CopyInto(child, copy.Id, child.Name, user);
        return copy;
    }

    private HttpResponseMessage Trash(FakeBoxItem item, bool recursive)
    {
        if (item.IsFolder && !recursive && _items.Values.Any(i => i.ParentId == item.Id && !i.Trashed))
            throw new FakeBoxError(HttpStatusCode.BadRequest, "folder_not_empty", "Cannot delete - folder not empty");
        item.Trashed = true;
        Touch(item, "ITEM_TRASH");
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Purge(FakeBoxItem item)
    {
        foreach (var id in Descendants(item.Id).Append(item.Id).ToList())
            _items.Remove(id);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private IEnumerable<string> Descendants(string id)
    {
        foreach (var child in _items.Values.Where(i => i.ParentId == id).ToList())
        {
            yield return child.Id;
            foreach (var below in Descendants(child.Id))
                yield return below;
        }
    }

    private static HttpResponseMessage Redirect(string host, FakeBoxItem item)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri($"{host}/download/{item.Id}?version={item.VersionId}");
        return response;
    }

    private HttpResponseMessage Download(HttpRequestMessage request, string id)
    {
        // The signed address needs no token; it's good for the file's current version.
        if (!_items.TryGetValue(id, out var item) || item.Content is null || item.Trashed)
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        var content = item.Content;
        if (CorruptDownloads && content.Length > 0)
        {
            content = [.. content];
            content[0] ^= 0xFF;
        }
        if (request.Headers.Range?.Ranges.FirstOrDefault() is { } range)
        {
            var from = range.From ?? Math.Max(0, content.Length - (range.To ?? 0));
            var to = range.From is null ? content.Length - 1 : Math.Min(range.To ?? content.Length - 1, content.Length - 1);
            if (from >= content.Length)
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            var part = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(content, (int)from, (int)(to - from + 1)) };
            part.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
            return part;
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
    }
    #endregion

    #region Uploads
    private HttpResponseMessage UploadRoute(HttpRequestMessage request, string rest, System.Collections.Specialized.NameValueCollection query, byte[] body, string user)
    {
        var method = request.Method.Method;
        var parts = rest.Split('/');
        var metadata = (query["fields"] ?? "").Contains("metadata.", StringComparison.Ordinal);
        return (parts, method) switch
        {
            (["files", "content"], "POST") => Uploaded(Direct(request, body, null, user), user, metadata),
            (["files", var id, "content"], "POST") => Uploaded(Direct(request, body, Visible(id, false, user), user), user, metadata),
            (["files", "upload_sessions"], "POST") => StartSession(Object(body), null, user),
            (["files", var id, "upload_sessions"], "POST") => StartSession(Object(body), Visible(id, false, user), user),
            (["files", "upload_sessions", var id], "PUT") => Part(Live(id, user), request, body),
            (["files", "upload_sessions", var id], "DELETE") => Abort(id, user),
            (["files", "upload_sessions", var id, "commit"], "POST") => Commit(Live(id, user), request, Object(body), user, metadata),
            _ => throw NotFound(rest)
        };
    }

    private HttpResponseMessage Uploaded(FakeBoxItem item, string user, bool metadata)
        => Json(new JsonObject { ["total_count"] = 1, ["entries"] = new JsonArray(ItemJson(item, user, metadata)) }, HttpStatusCode.Created);

    /// <summary>A multipart upload: the attributes first, then the file.</summary>
    private FakeBoxItem Direct(HttpRequestMessage request, byte[] body, FakeBoxItem? file, string user)
    {
        var boundary = request.Content?.Headers.ContentType?.Parameters.FirstOrDefault(p => p.Name == "boundary")?.Value?.Trim('"')
            ?? throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "A multipart body is required.");
        var parts = Multipart(body, boundary);
        if (parts.Count != 2 || parts[0].Name != "attributes" || parts[1].Name != "file")
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "The attributes part must come before the file part.");
        var attributes = Object(parts[0].Content);
        var content = parts[1].Content;
        if (file is null)
        {
            var name = attributes["name"]?.GetValue<string>();
            CheckName(name);
            var parent = Target(attributes["parent"], user);
            Taken(parent, name!, user);
            var made = Add(parent, name!, content, parent == AllFiles ? user : null);
            Record("ITEM_UPLOAD", made);
            return made;
        }
        if (attributes["name"]?.GetValue<string>() is { } rename && rename != file.Name)
        {
            CheckName(rename);
            Taken(file.ParentId, rename, user, file.Id);
            file.Name = rename;
        }
        file.Content = content;
        file.VersionId = NextVersion();
        Touch(file, "ITEM_UPLOAD");
        return file;
    }

    private static List<(string Name, byte[] Content)> Multipart(byte[] body, string boundary)
    {
        var marker = Encoding.ASCII.GetBytes("--" + boundary);
        List<(string, byte[])> parts = [];
        var at = IndexOf(body, marker, 0);
        while (at >= 0)
        {
            var start = at + marker.Length;
            if (start + 1 < body.Length && body[start] == '-' && body[start + 1] == '-')
                break;
            start += 2;
            var headersEnd = IndexOf(body, "\r\n\r\n"u8.ToArray(), start);
            var next = IndexOf(body, marker, headersEnd);
            if (headersEnd < 0 || next < 0)
                break;
            var headers = Encoding.UTF8.GetString(body, start, headersEnd - start);
            var name = headers.Split("\r\n").Select(h => h.Trim()).FirstOrDefault(h => h.StartsWith("Content-Disposition", StringComparison.OrdinalIgnoreCase)) is { } disposition
                ? disposition.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("name=", StringComparison.Ordinal))?["name=".Length..].Trim('"') ?? ""
                : "";
            var contentStart = headersEnd + 4;
            parts.Add((name, body[contentStart..(next - 2)]));
            at = next;
        }
        return parts;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int from)
        => from < 0 ? -1 : haystack.AsSpan(from).IndexOf(needle) is var i and >= 0 ? from + i : -1;

    private HttpResponseMessage StartSession(JsonObject body, FakeBoxItem? file, string user)
    {
        var size = body["file_size"]?.GetValue<long>() ?? throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "file_size is required");
        if (size < 20_000_000)
            throw new FakeBoxError(HttpStatusCode.BadRequest, "file_size_too_small", "File size is less than minimum allowed for this API");
        var name = body["file_name"]?.GetValue<string>() ?? file?.Name;
        CheckName(name);
        var parent = file?.ParentId ?? Target(new JsonObject { ["id"] = body["folder_id"]?.GetValue<string>() }, user);
        if (file is null)
            Taken(parent, name!, user);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _sessions[id] = new Session { User = user, ParentId = parent, FileId = file?.Id, Name = name!, Size = size, Data = new byte[size], Waits = CommitWaits };
        return Json(new JsonObject
        {
            ["type"] = "upload_session",
            ["id"] = id,
            ["part_size"] = PartSize,
            ["total_parts"] = (int)((size + PartSize - 1) / PartSize),
            ["num_parts_processed"] = 0
        }, HttpStatusCode.Created);
    }

    private Session Live(string id, string user)
        => _sessions.TryGetValue(id, out var session) && session.User == user ? session
            : throw new FakeBoxError(HttpStatusCode.NotFound, "not_found", "Upload session not found");

    private HttpResponseMessage Part(Session session, HttpRequestMessage request, byte[] body)
    {
        var range = request.Content?.Headers.ContentRange is { From: { } from, To: { } to, Length: { } total } ? (from, to, total)
            : throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Content-Range is required.");
        if (range.total != session.Size || range.from % PartSize != 0 || range.to - range.from + 1 != body.Length
            || (body.Length != PartSize && range.to != session.Size - 1))
            throw new FakeBoxError(HttpStatusCode.RequestedRangeNotSatisfiable, "range_not_satisfiable", "The part's range doesn't fit the session.");
        var sha = SHA1.HashData(body);
        if (Digest(request) != Convert.ToBase64String(sha))
            throw new FakeBoxError(HttpStatusCode.PreconditionFailed, "sha1_mismatch", "The Digest doesn't match the part.");
        body.CopyTo(session.Data, range.from);
        var part = new JsonObject { ["part_id"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)), ["offset"] = range.from, ["size"] = (long)body.Length, ["sha1"] = Convert.ToHexStringLower(sha) };
        session.Parts[range.from] = part;
        return Json(new JsonObject { ["part"] = part.DeepClone() });
    }

    private HttpResponseMessage Commit(Session session, HttpRequestMessage request, JsonObject body, string user, bool metadata)
    {
        var listed = (body["parts"] as JsonArray ?? []).OfType<JsonObject>().Select(p => p["part_id"]?.GetValue<string>()).ToList();
        if (session.Parts.Values.Sum(p => p["size"]!.GetValue<long>()) != session.Size
            || !listed.SequenceEqual(session.Parts.OrderBy(p => p.Key).Select(p => p.Value["part_id"]!.GetValue<string>())))
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "The parts don't make the file.");
        if (Digest(request) != Convert.ToBase64String(SHA1.HashData(session.Data)))
            throw new FakeBoxError(HttpStatusCode.PreconditionFailed, "sha1_mismatch", "The Digest doesn't match the file.");
        if (session.Waits-- > 0)
        {
            var wait = new HttpResponseMessage(HttpStatusCode.Accepted);
            wait.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return wait;
        }
        _sessions.Remove(_sessions.First(s => s.Value == session).Key);
        FakeBoxItem item;
        if (session.FileId is { } fileId)
        {
            item = _items[fileId];
            item.Content = session.Data;
            item.VersionId = NextVersion();
            Touch(item, "ITEM_UPLOAD");
        }
        else
        {
            Taken(session.ParentId, session.Name, user);
            item = Add(session.ParentId, session.Name, session.Data, session.ParentId == AllFiles ? user : null);
            Record("ITEM_UPLOAD", item);
        }
        return Uploaded(item, user, metadata);
    }

    private HttpResponseMessage Abort(string id, string user)
    {
        Live(id, user);
        _sessions.Remove(id);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private static string? Digest(HttpRequestMessage request)
        => request.Headers.TryGetValues("Digest", out var values) && values.FirstOrDefault() is { } digest && digest.StartsWith("sha=", StringComparison.Ordinal) ? digest[4..] : null;

    /// <summary>The sessions not committed or aborted.</summary>
    public int OpenSessions
    {
        get
        {
            lock (_lock)
                return _sessions.Count;
        }
    }
    #endregion

    #region Metadata
    private HttpResponseMessage Metadata(string method, FakeBoxItem item, string scope, string template, HttpRequestMessage request, byte[] body)
    {
        if (scope.StartsWith("enterprise", StringComparison.Ordinal))
            scope = "enterprise";
        else if (scope != "global")
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Unknown scope");
        Dictionary<string, string>? fields = null;
        if (scope == "global" ? template != "properties" : !_templates.TryGetValue(template, out fields))
            throw new FakeBoxError(HttpStatusCode.NotFound, "instance_tuple_not_found", "Template not found");
        var key = $"{scope}/{template}";
        switch (method)
        {
            case "GET":
                return item.Metadata.TryGetValue(key, out var found) ? Json(Instance(item, scope, template, found))
                    : throw new FakeBoxError(HttpStatusCode.NotFound, "instance_not_found", "Instance not found");
            case "POST":
            {
                if (item.Metadata.ContainsKey(key))
                    throw new FakeBoxError(HttpStatusCode.Conflict, "tuple_already_exists", "A metadata instance with that template already exists");
                var values = Object(body);
                foreach (var (name, value) in values)
                    Check(fields, name, value);
                item.Metadata[key] = values;
                item.Etag++;
                return Json(Instance(item, scope, template, values), HttpStatusCode.Created);
            }
            case "PUT":
            {
                if (request.Content?.Headers.ContentType?.MediaType != "application/json-patch+json")
                    throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Content-Type must be application/json-patch+json");
                var instance = item.Metadata.TryGetValue(key, out var there) ? (JsonObject)there.DeepClone()
                    : throw new FakeBoxError(HttpStatusCode.NotFound, "instance_not_found", "Instance not found");
                foreach (var operation in JsonNode.Parse(body)!.AsArray().OfType<JsonObject>())
                {
                    var name = operation["path"]!.GetValue<string>()[1..].Replace("~1", "/").Replace("~0", "~");
                    switch (operation["op"]?.GetValue<string>())
                    {
                        case "add":
                            Check(fields, name, operation["value"]);
                            instance[name] = operation["value"]?.DeepClone();
                            break;
                        case "replace" when instance.ContainsKey(name):
                            Check(fields, name, operation["value"]);
                            instance[name] = operation["value"]?.DeepClone();
                            break;
                        case "remove" when instance.ContainsKey(name):
                            instance.Remove(name);
                            break;
                        default:
                            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", $"Can't {operation["op"]} {name}.");
                    }
                }
                item.Metadata[key] = instance;
                item.Etag++;
                return Json(Instance(item, scope, template, instance));
            }
            default:
                throw NotFound(template);
        }
    }

    private static void Check(Dictionary<string, string>? fields, string name, JsonNode? value)
    {
        if (name.StartsWith('$'))
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", $"{name} is reserved");
        if (fields is null)
        {
            if (value is not JsonValue v || !v.TryGetValue<string>(out _))
                throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "Properties take strings");
            return;
        }
        if (!fields.TryGetValue(name, out var type))
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", $"{name} isn't a field of the template");
        var ok = type switch
        {
            "float" => value is JsonValue n && n.TryGetValue<double>(out _),
            _ => value is JsonValue s && s.TryGetValue<string>(out _)
        };
        if (!ok)
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", $"{name} must be a {type}");
    }

    private static JsonObject Instance(FakeBoxItem item, string scope, string template, JsonObject values)
    {
        var json = new JsonObject
        {
            ["$id"] = $"{item.Id}-{template}",
            ["$parent"] = $"{(item.IsFolder ? "folder" : "file")}_{item.Id}",
            ["$scope"] = scope == "enterprise" ? $"enterprise_{Enterprise}" : scope,
            ["$template"] = template,
            ["$version"] = item.Etag
        };
        foreach (var (key, value) in values)
            json[key] = value?.DeepClone();
        return json;
    }
    #endregion

    #region Events
    private HttpResponseMessage Events(System.Collections.Specialized.NameValueCollection query)
    {
        if (query["stream_type"] != "changes")
            throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "The fake keeps the changes stream only.");
        var at = query["stream_position"];
        if (at == "now")
            return Json(new JsonObject { ["chunk_size"] = 0, ["next_stream_position"] = _position, ["entries"] = new JsonArray() });
        var position = long.Parse(at ?? "0", CultureInfo.InvariantCulture);
        var limit = int.Parse(query["limit"] ?? "100", CultureInfo.InvariantCulture);
        var page = _events.Where(e => e.Position > position).Take(limit).ToList();
        return Json(new JsonObject
        {
            ["chunk_size"] = page.Count,
            // Box gives the position as a number, or sometimes as text.
            ["next_stream_position"] = (page.Count > 0 ? page[^1].Position : position).ToString(CultureInfo.InvariantCulture),
            ["entries"] = new JsonArray([.. page.Select(e => (JsonNode)new JsonObject
            {
                ["type"] = "event",
                ["event_id"] = $"evt-{e.Position}",
                ["event_type"] = e.Type,
                ["source"] = _items.TryGetValue(e.ItemId, out var item) ? Mini(item)
                    : new JsonObject { ["type"] = e.Folder ? "folder" : "file", ["id"] = e.ItemId }
            })])
        });
    }

    private void Record(string type, FakeBoxItem item) => _events.Add((++_position, type, item.Id, item.IsFolder));

    private void Touch(FakeBoxItem item, string type)
    {
        item.Modified = DateTime.UtcNow;
        item.Etag++;
        Record(type, item);
    }
    #endregion

    #region JSON
    private JsonObject ItemJson(FakeBoxItem item, string user, bool metadata)
    {
        var above = Above(item, user) ?? [];
        var path = new JsonArray(new JsonObject { ["type"] = "folder", ["id"] = AllFiles, ["name"] = "All Files" });
        foreach (var folder in above)
            path.Add(Mini(folder));
        var parent = above.Count > 0 ? Mini(above[^1]) : new JsonObject { ["type"] = "folder", ["id"] = AllFiles, ["name"] = "All Files" };
        var json = new JsonObject
        {
            ["type"] = item.IsFolder ? "folder" : "file",
            ["id"] = item.Id,
            ["etag"] = item.Etag.ToString(CultureInfo.InvariantCulture),
            ["name"] = item.Name,
            ["size"] = item.IsFolder ? Descendants(item.Id).Sum(id => (long)(_items[id].Content?.Length ?? 0)) : item.Content!.Length,
            ["created_at"] = item.Created.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
            ["modified_at"] = item.Modified.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
            ["created_by"] = UserJson(Owner(item)),
            ["modified_by"] = UserJson(user),
            ["parent"] = parent,
            ["path_collection"] = new JsonObject { ["total_count"] = path.Count, ["entries"] = path },
            ["item_status"] = item.Trashed ? "trashed" : "active",
            ["shared_link"] = item.SharedUrl is null ? null : new JsonObject { ["url"] = item.SharedUrl, ["access"] = item.SharedAccess }
        };
        if (!item.IsFolder)
        {
            json["sha1"] = item.Sha1;
            json["file_version"] = new JsonObject { ["type"] = "file_version", ["id"] = item.VersionId, ["sha1"] = item.Sha1 };
        }
        if (metadata)
        {
            var properties = item.Metadata.TryGetValue("global/properties", out var values) ? Instance(item, "global", "properties", values) : null;
            json["metadata"] = new JsonObject { ["global"] = properties is null ? new JsonObject() : new JsonObject { ["properties"] = properties } };
        }
        return json;
    }

    private static JsonObject RootJson() => new()
    {
        ["type"] = "folder",
        ["id"] = AllFiles,
        ["name"] = "All Files",
        ["parent"] = null,
        ["path_collection"] = new JsonObject { ["total_count"] = 0, ["entries"] = new JsonArray() },
        ["item_status"] = "active"
    };

    private static JsonObject Mini(FakeBoxItem item) => new() { ["type"] = item.IsFolder ? "folder" : "file", ["id"] = item.Id, ["name"] = item.Name, ["etag"] = item.Etag.ToString(CultureInfo.InvariantCulture) };

    private JsonObject UserJson(string id) => new()
    {
        ["type"] = "user",
        ["id"] = id,
        ["name"] = _users.TryGetValue(id, out var user) ? user.Name : id,
        ["login"] = _users.TryGetValue(id, out var known) ? known.Login : null
    };

    private static JsonObject Object(byte[] body)
        => body.Length == 0 ? [] : JsonNode.Parse(body) as JsonObject ?? throw new FakeBoxError(HttpStatusCode.BadRequest, "bad_request", "A JSON object is required.");

    private static HttpResponseMessage Json(JsonNode json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string code, string message, JsonNode? conflicts)
        => Json(new JsonObject
        {
            ["type"] = "error",
            ["status"] = (int)status,
            ["code"] = code,
            ["message"] = message,
            ["context_info"] = conflicts is null ? null : new JsonObject { ["conflicts"] = conflicts },
            ["request_id"] = Random()
        }, status);

    private static FakeBoxError NotFound(string what) => new(HttpStatusCode.NotFound, "not_found", $"Not found: {what}");

    private string NewId() => (++_nextId).ToString(CultureInfo.InvariantCulture);

    private string NextVersion() => (++_nextVersion).ToString(CultureInfo.InvariantCulture);

    private static string Random() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    private sealed class FakeBoxError(HttpStatusCode status, string code, string message, JsonNode? conflicts = null) : Exception(message)
    {
        public HttpStatusCode Status { get; } = status;
        public string Code { get; } = code;
        public JsonNode? Conflicts { get; } = conflicts;
    }
    #endregion
}
