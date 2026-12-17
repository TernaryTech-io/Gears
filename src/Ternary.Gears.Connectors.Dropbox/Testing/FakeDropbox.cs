using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace Ternary.Gears.Connectors.Dropbox.Testing;

/// <summary>A file or folder kept by <see cref="FakeDropbox"/>.</summary>
public sealed class FakeDropboxItem
{
    /// <summary>Its id (<c>id:…</c>).</summary>
    public required string Id { get; init; }

    /// <summary>The namespace (a person's space, or a team space) it's in.</summary>
    public required string Namespace { get; init; }

    /// <summary>Its path, in the case it was given (<c>/Folder/name</c>).</summary>
    public required string Path { get; set; }

    /// <summary>Whether it's a folder.</summary>
    public bool IsFolder { get; init; }

    /// <summary>Its content; none for folders.</summary>
    public byte[]? Content { get; set; }

    /// <summary>Its revision.</summary>
    public string Rev { get; set; } = "";

    /// <summary>When Dropbox last received it.</summary>
    public DateTime Modified { get; set; } = DateTime.UtcNow;

    /// <summary>Whether it's deleted (and in the recovery window).</summary>
    public bool Deleted { get; set; }

    /// <summary>Its shared link, when it has one.</summary>
    public (string Url, string Audience, string Access)? Link { get; set; }

    /// <summary>Its name.</summary>
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>Its path, in lower case.</summary>
    public string PathLower => Path.ToLowerInvariant();
}

/// <summary>
/// An in-memory Dropbox, as an <see cref="HttpMessageHandler"/>: the part of Dropbox's HTTP API
/// (v2) the connector uses (accounts with their own space and, for a team, a team space chosen
/// with <c>Dropbox-API-Path-Root</c>; metadata by path or id; folder listings and their cursors,
/// which also give what changed; revisions; folders; moves and copies; deleting, for good too;
/// search; shared links; downloads with ranges; uploads and upload sessions, each checked against
/// its content hash), and the token endpoint's refresh. It stands alone (it uses nothing else of
/// the connector), so a test can compile it in. Give it to the connector as the services'
/// <see cref="HttpMessageHandler"/>, and point the sign-in at <see cref="ApiUrl"/> and
/// <see cref="ContentUrl"/>; a test's web host can also pass requests to it (any host works: it
/// reads only the path).
/// </summary>
public sealed class FakeDropbox : HttpMessageHandler
{
    /// <summary>The API address in the fake.</summary>
    public const string ApiUrl = "https://api.dropbox.fake.test/2/";

    /// <summary>The content address in the fake.</summary>
    public const string ContentUrl = "https://content.dropbox.fake.test/2/";

    /// <summary>The token address in the fake.</summary>
    public const string TokenUrl = "https://api.dropbox.fake.test/oauth2/token";

    private const int Block = 4 * 1024 * 1024;
    private readonly object _lock = new();
    private readonly List<FakeDropboxItem> _items = [];
    private readonly Dictionary<string, Account> _accounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _tokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Account, string Client)> _refreshTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Account, string Client, string Challenge, string Redirect, bool Offline)> _codes = new(StringComparer.Ordinal);
    private readonly List<(long Seq, string Namespace, string PathLower)> _log = [];
    private readonly List<(string Namespace, string PathLower, string Id)> _history = [];
    private readonly Dictionary<string, (string Namespace, string Account, MemoryStream Data)> _sessions = new(StringComparer.Ordinal);
    private readonly List<string> _requests = [];
    private long _next;
    private long _seq;
    private long _resetBefore;

    private sealed record Account(string Id, string Email, string Name, string Home, string? Team);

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

    /// <summary>How many changes a cursor's page gives at most.</summary>
    public int ChangesPageSize { get; set; } = 500;

    /// <summary>The account a browser signs in as at the authorize address (<c>/oauth2/authorize</c>).</summary>
    public string? SignsInAs { get; set; }

    /// <summary>Whether downloads give content that doesn't match the file's content hash (a byte is changed).</summary>
    public bool CorruptDownloads { get; set; }

    #region Setting up
    /// <summary>Makes a team space, returning its namespace id.</summary>
    public string AddTeam()
    {
        lock (_lock)
            return NewNamespace();
    }

    /// <summary>Adds an account with its own space (and, with <paramref name="team"/>, a team's), returning its id.</summary>
    public string AddAccount(string email, string name, string? team = null)
    {
        lock (_lock)
        {
            var id = "dbid:" + Random();
            _accounts[id] = new Account(id, email, name, NewNamespace(), team);
            return id;
        }
    }

    /// <summary>A sign-in's tokens for an account, as Dropbox gives them after the person signs in: the access token and the refresh token.</summary>
    public (string Access, string Refresh) SignIn(string clientId, string account)
    {
        lock (_lock)
        {
            var access = "fake-access-" + Random();
            _tokens[access] = account;
            var refresh = "fake-refresh-" + Random();
            _refreshTokens[refresh] = (account, clientId);
            return (access, refresh);
        }
    }

    /// <summary>An account's own space's namespace id.</summary>
    public string Home(string account)
    {
        lock (_lock)
            return _accounts[account].Home;
    }

    /// <summary>Makes a folder (and the folders above it) in a namespace, returning its id.</summary>
    public string AddFolder(string ns, string path)
    {
        lock (_lock)
            return Folder(ns, path).Id;
    }

    /// <summary>Makes a file (and the folders above it) in a namespace, returning its id.</summary>
    public string AddFile(string ns, string path, byte[] content)
    {
        lock (_lock)
            return Write(ns, path, content, overwrite: false).Id;
    }

    /// <summary>An item by id, deleted too; null when there's none.</summary>
    public FakeDropboxItem? Item(string id)
    {
        lock (_lock)
            return _items.FirstOrDefault(i => i.Id == id);
    }

    /// <summary>What's in a folder of a namespace ("" for the top) and not deleted.</summary>
    public IReadOnlyList<FakeDropboxItem> Children(string ns, string folder)
    {
        lock (_lock)
        {
            var lower = folder.ToLowerInvariant().TrimEnd('/');
            return [.. Live(ns).Where(i => Parent(i.PathLower) == lower)];
        }
    }

    /// <summary>Changes a file's content from outside, as someone in Dropbox would.</summary>
    public void Change(string id, byte[] content)
    {
        lock (_lock)
        {
            var item = _items.Single(i => i.Id == id);
            item.Content = content;
            item.Rev = NewRev();
            item.Modified = DateTime.UtcNow;
            Log(item.Namespace, item.PathLower);
        }
    }

    /// <summary>Makes every cursor given so far expire, as Dropbox does now and then.</summary>
    public void ExpireCursors()
    {
        lock (_lock)
            _resetBefore = _seq + 1;
    }
    #endregion

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var path = request.RequestUri!.AbsolutePath;
        lock (_lock)
        {
            _requests.Add($"{request.Method} {path}");
            try
            {
                if (path == "/oauth2/token" && request.Method == HttpMethod.Post)
                    return TokenResponse(Encoding.UTF8.GetString(body));
                if (path == "/oauth2/authorize" && request.Method == HttpMethod.Get)
                    return Authorize(HttpUtility.ParseQueryString(request.RequestUri.Query));
                if (!path.StartsWith("/2/", StringComparison.Ordinal) || request.Method != HttpMethod.Post)
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                var account = Caller(request);
                var ns = Space(request, account);
                var route = path["/2/".Length..];
                if (request.Headers.TryGetValues("Dropbox-API-Arg", out var args))
                    return Content(route, JsonNode.Parse(args.First())!.AsObject(), body, request, ns, account);
                var argument = body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject;
                return Rpc(route, argument ?? [], ns, account);
            }
            catch (FakeDropboxError e)
            {
                return e.Status == HttpStatusCode.Conflict
                    ? Json(new JsonObject { ["error_summary"] = e.Summary + "/..", ["error"] = e.Error ?? Tagged(e.Summary) }, e.Status)
                    : new HttpResponseMessage(e.Status) { Content = new StringContent(e.Message) };
            }
        }
    }

    private Account Caller(HttpRequestMessage request)
    {
        var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } t } ? t : null;
        if (token is null || !_tokens.TryGetValue(token, out var account))
            throw new FakeDropboxError(HttpStatusCode.Unauthorized, "invalid_access_token", "Invalid authorization value in HTTP header");
        return _accounts[account];
    }

    /// <summary>The namespace paths start at: the account's own, or, with Dropbox-API-Path-Root, its team's.</summary>
    private static string Space(HttpRequestMessage request, Account account)
    {
        if (!request.Headers.TryGetValues("Dropbox-API-Path-Root", out var values))
            return account.Home;
        var root = JsonNode.Parse(values.First())!;
        var wanted = root["root"]?.GetValue<string>();
        if (root[".tag"]?.GetValue<string>() != "root" || wanted is null || wanted != (account.Team ?? account.Home))
            throw new FakeDropboxError((HttpStatusCode)422, "invalid_root", "The root namespace isn't the account's.");
        return wanted;
    }

    #region Sign-in
    /// <summary>The sign-in page: <see cref="SignsInAs"/> agrees at once, and the browser goes back with a code.</summary>
    private HttpResponseMessage Authorize(System.Collections.Specialized.NameValueCollection query)
    {
        var redirect = query["redirect_uri"];
        if (SignsInAs is null || query["response_type"] != "code" || query["client_id"] is not { Length: > 0 } client || redirect is null
            || query["code_challenge_method"] != "S256" || query["code_challenge"] is not { Length: > 0 } challenge)
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("Bad sign-in request (the fake wants code, PKCE with S256, and someone to sign in as).") };
        var code = "fake-code-" + Random();
        _codes[code] = (SignsInAs, client, challenge, redirect, query["token_access_type"] == "offline");
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri($"{redirect}?code={code}&state={Uri.EscapeDataString(query["state"] ?? "")}");
        return response;
    }

    private HttpResponseMessage TokenResponse(string form)
    {
        var values = HttpUtility.ParseQueryString(form);
        LastTokenRequest = values.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => values[k] ?? "");
        string account;
        string? refresh = null;
        switch (values["grant_type"])
        {
            case "authorization_code":
            {
                if (!_codes.Remove(values["code"] ?? "", out var held) || held.Client != values["client_id"] || held.Redirect != values["redirect_uri"]
                    || Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(values["code_verifier"] ?? ""))) != held.Challenge)
                    return Json(new JsonObject { ["error"] = "invalid_grant", ["error_description"] = "code doesn't exist or has expired" }, HttpStatusCode.BadRequest);
                account = held.Account;
                if (held.Offline)
                {
                    refresh = "fake-refresh-" + Random();
                    _refreshTokens[refresh] = (account, held.Client);
                }
                break;
            }
            case "refresh_token":
            {
                if (!_refreshTokens.TryGetValue(values["refresh_token"] ?? "", out var held) || held.Client != values["client_id"])
                    return Json(new JsonObject { ["error"] = "invalid_grant", ["error_description"] = "refresh token is malformed" }, HttpStatusCode.BadRequest);
                account = held.Account;
                break;
            }
            default:
                return Json(new JsonObject { ["error"] = "unsupported_grant_type", ["error_description"] = "The fake signs in and refreshes only." }, HttpStatusCode.BadRequest);
        }
        var access = "fake-access-" + Random();
        _tokens[access] = account;
        // Dropbox's refresh tokens last: a refresh gives none back.
        var json = new JsonObject { ["access_token"] = access, ["token_type"] = "bearer", ["expires_in"] = 14400, ["account_id"] = account };
        if (refresh != null)
            json["refresh_token"] = refresh;
        return Json(json);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    #endregion

    #region Calls
    private HttpResponseMessage Rpc(string route, JsonObject arg, string ns, Account account)
    {
        switch (route)
        {
            case "users/get_current_account":
                return Json(new JsonObject
                {
                    ["account_id"] = account.Id, ["email"] = account.Email, ["name"] = new JsonObject { ["display_name"] = account.Name },
                    ["root_info"] = new JsonObject
                    {
                        [".tag"] = account.Team is null ? "user" : "team",
                        ["root_namespace_id"] = account.Team ?? account.Home,
                        ["home_namespace_id"] = account.Home
                    }
                });
            case "files/get_metadata":
            {
                var path = Resolve(ns, Text(arg, "path"));
                if (path.Length == 0)
                    throw new FakeDropboxError(HttpStatusCode.BadRequest, "", "Error in call to API function \"files/get_metadata\": request body: path: The root folder is unsupported.");
                return Json(MetadataJson(At(ns, path) ?? throw new FakeDropboxError("path/not_found")));
            }
            case "files/list_folder":
                return List(ns, Text(arg, "path"), arg["recursive"]?.GetValue<bool>() == true, arg["include_deleted"]?.GetValue<bool>() == true,
                    arg["limit"]?.GetValue<int>() ?? 2000);
            case "files/list_folder/continue":
                return Continue(ns, Text(arg, "cursor"));
            case "files/list_folder/get_latest_cursor":
            {
                var folder = FolderOf(ns, Text(arg, "path"));
                return Json(new JsonObject { ["cursor"] = Cursor(ns, folder, arg["recursive"]?.GetValue<bool>() == true, _seq, null) });
            }
            case "files/list_revisions":
                return Revisions(ns, Resolve(ns, Text(arg, "path")).ToLowerInvariant());
            case "files/create_folder_v2":
            {
                var path = Resolve(ns, Text(arg, "path"));
                CheckName(path);
                if (At(ns, path) is { } there)
                    throw new FakeDropboxError($"path/conflict/{(there.IsFolder ? "folder" : "file")}");
                var made = MetadataJson(Folder(ns, path));
                made.Remove(".tag");
                return Json(new JsonObject { ["metadata"] = made });
            }
            case "files/move_v2":
            case "files/copy_v2":
                return Relocate(ns, Text(arg, "from_path"), Text(arg, "to_path"), route == "files/copy_v2");
            case "files/delete_v2":
            {
                var item = At(ns, Resolve(ns, Text(arg, "path"))) ?? throw new FakeDropboxError("path_lookup/not_found");
                var json = MetadataJson(item);
                foreach (var gone in Below(item).Prepend(item).ToList())
                    gone.Deleted = true;
                Log(ns, item.PathLower);
                return Json(new JsonObject { ["metadata"] = json });
            }
            case "files/permanently_delete":
            {
                if (account.Team is null)
                    throw new FakeDropboxError(HttpStatusCode.BadRequest, "", "Error in call to API function \"files/permanently_delete\": This API function operates on a single Dropbox account, but the OAuth 2 access token you provided is for an entire Dropbox Business team.");
                var item = At(ns, Resolve(ns, Text(arg, "path"))) ?? throw new FakeDropboxError("path_lookup/not_found");
                foreach (var gone in Below(item).Prepend(item).ToList())
                {
                    _items.Remove(gone);
                    _history.RemoveAll(h => h.Id == gone.Id);
                }
                Log(ns, item.PathLower);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", Encoding.UTF8, "application/json") };
            }
            case "files/search_v2":
            case "files/search/continue_v2":
                return Search(ns, arg, route == "files/search/continue_v2");
            case "sharing/create_shared_link_with_settings":
            {
                var item = At(ns, Resolve(ns, Text(arg, "path"))) ?? throw new FakeDropboxError("path/not_found");
                if (item.Link is { } link)
                    throw new FakeDropboxError("shared_link_already_exists/metadata", new JsonObject
                    {
                        [".tag"] = "shared_link_already_exists",
                        ["shared_link_already_exists"] = new JsonObject { [".tag"] = "metadata", ["metadata"] = LinkJson(item, link.Url) }
                    });
                var settings = arg["settings"] as JsonObject ?? [];
                var audience = settings["audience"]?.GetValue<string>() ?? "public";
                var access = settings["access"]?.GetValue<string>() ?? "viewer";
                if (audience == "team" && account.Team is null)
                    throw new FakeDropboxError("settings_error/not_authorized");
                item.Link = ($"https://www.dropbox.fake.test/scl/fi/{Random()}/{Uri.EscapeDataString(item.Name)}", audience, access);
                return Json(LinkJson(item, item.Link.Value.Url));
            }
            case "sharing/list_shared_links":
            {
                var item = At(ns, Resolve(ns, Text(arg, "path")));
                return Json(new JsonObject
                {
                    ["links"] = item?.Link is { } link ? new JsonArray(LinkJson(item, link.Url)) : new JsonArray(),
                    ["has_more"] = false
                });
            }
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($"Unknown API function: \"{route}\"") };
        }
    }

    private HttpResponseMessage List(string ns, string path, bool recursive, bool includeDeleted, int limit)
    {
        var folder = FolderOf(ns, path);
        var all = Under(ns, folder, recursive).Where(i => includeDeleted || !i.Deleted).OrderBy(i => i.PathLower, StringComparer.Ordinal).ToList();
        return Page(ns, folder, recursive, _seq, all, 0, limit);
    }

    private HttpResponseMessage Page(string ns, string? folder, bool recursive, long seq, List<FakeDropboxItem> all, int offset, int limit)
    {
        var page = all.Skip(offset).Take(limit).ToList();
        var more = offset + page.Count < all.Count;
        return Json(new JsonObject
        {
            ["entries"] = new JsonArray([.. page.Select(i => (JsonNode)MetadataJson(i))]),
            ["cursor"] = Cursor(ns, folder, recursive, seq, more ? offset + page.Count : null, more ? limit : null),
            ["has_more"] = more
        });
    }

    private HttpResponseMessage Continue(string ns, string cursor)
    {
        JsonObject state;
        try
        {
            state = JsonNode.Parse(Convert.FromBase64String(cursor))!.AsObject();
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException)
        {
            throw new FakeDropboxError(HttpStatusCode.BadRequest, "", "Error in call to API function \"files/list_folder/continue\": Invalid \"cursor\" parameter");
        }
        if (state["ns"]!.GetValue<string>() != ns)
            throw new FakeDropboxError(HttpStatusCode.BadRequest, "", "The cursor is for another namespace.");
        var seq = state["seq"]!.GetValue<long>();
        if (seq < _resetBefore)
            throw new FakeDropboxError("reset");
        var folder = state["folder"]?.GetValue<string>();
        var recursive = state["recursive"]!.GetValue<bool>();
        if (state["offset"] is { } offset)
        {
            var all = Under(ns, folder, recursive).Where(i => !i.Deleted).OrderBy(i => i.PathLower, StringComparer.Ordinal).ToList();
            return Page(ns, folder, recursive, seq, all, offset.GetValue<int>(), state["limit"]!.GetValue<int>());
        }
        // What changed since: the state now of each path that changed, page by page.
        var root = folder is null ? "" : (_items.FirstOrDefault(i => i.Id == folder)?.PathLower ?? throw new FakeDropboxError("path/not_found"));
        var changed = _log.Where(l => l.Seq > seq && l.Namespace == ns && Within(l.PathLower, root, recursive)).Take(ChangesPageSize).ToList();
        var last = changed.Count > 0 ? changed[^1].Seq : seq;
        var more = _log.Any(l => l.Seq > last && l.Namespace == ns && Within(l.PathLower, root, recursive));
        JsonArray entries = [];
        foreach (var (_, _, pathLower) in changed)
            entries.Add(Live(ns).FirstOrDefault(i => i.PathLower == pathLower) is { } now ? MetadataJson(now)
                : new JsonObject { [".tag"] = "deleted", ["name"] = pathLower[(pathLower.LastIndexOf('/') + 1)..], ["path_lower"] = pathLower, ["path_display"] = pathLower });
        return Json(new JsonObject { ["entries"] = entries, ["cursor"] = Cursor(ns, folder, recursive, last, null), ["has_more"] = more });
    }

    private static bool Within(string pathLower, string root, bool recursive)
        => recursive ? pathLower.StartsWith(root + "/", StringComparison.Ordinal) : Parent(pathLower) == root;

    private static string Cursor(string ns, string? folder, bool recursive, long seq, int? offset, int? limit = null)
    {
        var state = new JsonObject { ["ns"] = ns, ["folder"] = folder, ["recursive"] = recursive, ["seq"] = seq };
        if (offset is { } at)
        {
            state["offset"] = at;
            state["limit"] = limit;
        }
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(state.ToJsonString()));
    }

    private HttpResponseMessage Revisions(string ns, string pathLower)
    {
        if (Live(ns).FirstOrDefault(i => i.PathLower == pathLower) is { IsFolder: true })
            throw new FakeDropboxError("path/not_file");
        var id = _history.LastOrDefault(h => h.Namespace == ns && h.PathLower == pathLower).Id;
        var item = id is null ? null : _items.FirstOrDefault(i => i.Id == id);
        if (item is null || item.IsFolder)
            throw new FakeDropboxError(item is null ? "path/not_found" : "path/not_file");
        // A revision is the file as it was: its id, even when it's deleted now.
        var revision = new JsonObject
        {
            ["name"] = pathLower[(pathLower.LastIndexOf('/') + 1)..], ["id"] = item.Id, ["path_lower"] = pathLower, ["path_display"] = pathLower,
            ["rev"] = item.Rev, ["size"] = item.Content!.Length, ["content_hash"] = Hash(item.Content)
        };
        return Json(new JsonObject
        {
            ["is_deleted"] = !(item.PathLower == pathLower && !item.Deleted),
            ["entries"] = new JsonArray(revision)
        });
    }

    private HttpResponseMessage Relocate(string ns, string from, string to, bool copy)
    {
        var item = At(ns, Resolve(ns, from)) ?? throw new FakeDropboxError("from_lookup/not_found");
        var target = Resolve(ns, to);
        CheckName(target);
        var targetLower = target.ToLowerInvariant();
        if (item.IsFolder && ((copy && targetLower == item.PathLower) || targetLower.StartsWith(item.PathLower + "/", StringComparison.Ordinal)))
            throw new FakeDropboxError(copy ? "cant_copy_shared_folder" : "cant_move_folder_into_itself");
        // Moving onto its own path in another case renames it.
        if (At(ns, target) is { } there && (copy || there.Id != item.Id))
            throw new FakeDropboxError($"to/conflict/{(there.IsFolder ? "folder" : "file")}");
        var parent = Parent(targetLower);
        if (parent.Length > 0 && At(ns, parent) is not { IsFolder: true })
            throw new FakeDropboxError("to/not_found");
        if (copy)
            return Json(new JsonObject { ["metadata"] = MetadataJson(CopyTo(item, target)) });
        var old = item.PathLower;
        foreach (var below in Below(item).ToList())
        {
            var was = below.PathLower;
            below.Path = target + below.Path[item.Path.Length..];
            Log(ns, was);
            Remember(below);
        }
        item.Path = target;
        Log(ns, old);
        Remember(item);
        Log(ns, item.PathLower);
        foreach (var below in Below(item))
            Log(ns, below.PathLower);
        return Json(new JsonObject { ["metadata"] = MetadataJson(item) });
    }

    private FakeDropboxItem CopyTo(FakeDropboxItem item, string target)
    {
        var copy = item.IsFolder ? Folder(item.Namespace, target) : Write(item.Namespace, target, [.. item.Content!], overwrite: false);
        if (item.IsFolder)
            foreach (var child in Live(item.Namespace).Where(i => Parent(i.PathLower) == item.PathLower).ToList())
                CopyTo(child, target + "/" + child.Name);
        return copy;
    }

    private HttpResponseMessage Search(string ns, JsonObject arg, bool next)
    {
        string query;
        int offset;
        if (next)
        {
            var state = JsonNode.Parse(Convert.FromBase64String(Text(arg, "cursor")))!;
            (query, offset) = (state["query"]!.GetValue<string>(), state["offset"]!.GetValue<int>());
        }
        else
            (query, offset) = (Text(arg, "query"), 0);
        var foldersOnly = (arg["options"]?["file_categories"] as JsonArray)?.Any(c => c?.GetValue<string>() == "folder") == true || next;
        var found = Live(ns).Where(i => (!foldersOnly || i.IsFolder) && i.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.PathLower, StringComparer.Ordinal).ToList();
        const int size = 100;
        var page = found.Skip(offset).Take(size).ToList();
        var more = offset + page.Count < found.Count;
        return Json(new JsonObject
        {
            ["matches"] = new JsonArray([.. page.Select(i => (JsonNode)new JsonObject { ["metadata"] = new JsonObject { [".tag"] = "metadata", ["metadata"] = MetadataJson(i) } })]),
            ["has_more"] = more,
            ["cursor"] = more ? Convert.ToBase64String(Encoding.UTF8.GetBytes(new JsonObject { ["query"] = query, ["offset"] = offset + size }.ToJsonString())) : null
        });
    }
    #endregion

    #region Content
    private HttpResponseMessage Content(string route, JsonObject arg, byte[] body, HttpRequestMessage request, string ns, Account account)
    {
        switch (route)
        {
            case "files/download":
            {
                var item = At(ns, Resolve(ns, Text(arg, "path"))) ?? throw new FakeDropboxError("path/not_found");
                if (item.IsFolder)
                    throw new FakeDropboxError("path/not_file");
                var content = item.Content!;
                if (CorruptDownloads && content.Length > 0)
                {
                    content = [.. content];
                    content[0] ^= 0xFF;
                }
                HttpResponseMessage response;
                if (request.Headers.Range?.Ranges.FirstOrDefault() is { From: { } from } range)
                {
                    if (from >= content.Length)
                        return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
                    var to = Math.Min(range.To ?? content.Length - 1, content.Length - 1);
                    response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(content, (int)from, (int)(to - from + 1)) };
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
                }
                else
                    response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
                response.Headers.TryAddWithoutValidation("Dropbox-API-Result", MetadataJson(item).ToJsonString());
                return response;
            }
            case "files/upload":
                CheckHash(arg, body);
                return Json(MetadataJson(Commit(ns, arg, body)));
            case "files/upload_session/start":
            {
                CheckHash(arg, body);
                var id = "AAAA" + Random();
                var data = new MemoryStream();
                data.Write(body);
                _sessions[id] = (ns, account.Id, data);
                return Json(new JsonObject { ["session_id"] = id });
            }
            case "files/upload_session/append_v2":
            case "files/upload_session/finish":
            {
                CheckHash(arg, body);
                var cursor = arg["cursor"]!;
                var id = cursor["session_id"]!.GetValue<string>();
                if (!_sessions.TryGetValue(id, out var session) || session.Account != account.Id)
                    throw new FakeDropboxError("lookup_failed/not_found");
                if (cursor["offset"]!.GetValue<long>() != session.Data.Length)
                    throw new FakeDropboxError("lookup_failed/incorrect_offset", new JsonObject
                    {
                        [".tag"] = "lookup_failed",
                        ["lookup_failed"] = new JsonObject { [".tag"] = "incorrect_offset", ["correct_offset"] = session.Data.Length }
                    });
                session.Data.Write(body);
                if (route.EndsWith("append_v2", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", Encoding.UTF8, "application/json") };
                _sessions.Remove(id);
                return Json(MetadataJson(Commit(session.Namespace, arg["commit"]!.AsObject(), session.Data.ToArray())));
            }
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($"Unknown API function: \"{route}\"") };
        }
    }

    /// <summary>The upload sessions not finished.</summary>
    public int OpenSessions
    {
        get
        {
            lock (_lock)
                return _sessions.Count;
        }
    }

    private static void CheckHash(JsonObject arg, byte[] body)
    {
        if (arg["content_hash"]?.GetValue<string>() is { } hash && hash != Hash(body))
            throw new FakeDropboxError("content_hash_mismatch");
    }

    private FakeDropboxItem Commit(string ns, JsonObject commit, byte[] content)
    {
        var path = Resolve(ns, Text(commit, "path"));
        CheckName(path);
        var mode = commit["mode"] is JsonObject tagged ? tagged[".tag"]?.GetValue<string>() : commit["mode"]?.GetValue<string>();
        return Write(ns, path, content, mode == "overwrite");
    }
    #endregion

    #region Items
    private IEnumerable<FakeDropboxItem> Live(string ns) => _items.Where(i => i.Namespace == ns && !i.Deleted);

    private FakeDropboxItem? At(string ns, string path)
    {
        var lower = path.ToLowerInvariant();
        return Live(ns).FirstOrDefault(i => i.PathLower == lower);
    }

    /// <summary>A path as given: "" (the top), <c>/a/b</c>, or <c>id:…</c> with a path after it.</summary>
    private string Resolve(string ns, string path)
    {
        if (!path.StartsWith("id:", StringComparison.Ordinal))
            return path.Length == 0 || path.StartsWith('/') ? path.TrimEnd('/') : throw new FakeDropboxError("path/malformed_path");
        var slash = path.IndexOf('/');
        var id = slash < 0 ? path : path[..slash];
        var item = Live(ns).FirstOrDefault(i => i.Id == id) ?? throw new FakeDropboxError("path/not_found");
        return item.Path + (slash < 0 ? "" : path[slash..].TrimEnd('/'));
    }

    /// <summary>A folder to list, by id (null for the top).</summary>
    private string? FolderOf(string ns, string path)
    {
        var resolved = Resolve(ns, path);
        if (resolved.Length == 0)
            return null;
        var folder = At(ns, resolved) ?? throw new FakeDropboxError("path/not_found");
        return folder.IsFolder ? folder.Id : throw new FakeDropboxError("path/not_folder");
    }

    private IEnumerable<FakeDropboxItem> Under(string ns, string? folderId, bool recursive)
    {
        var root = folderId is null ? "" : _items.First(i => i.Id == folderId).PathLower;
        return _items.Where(i => i.Namespace == ns && Within(i.PathLower, root, recursive));
    }

    private IEnumerable<FakeDropboxItem> Below(FakeDropboxItem folder)
        => folder.IsFolder ? Live(folder.Namespace).Where(i => i.PathLower.StartsWith(folder.PathLower + "/", StringComparison.Ordinal)) : [];

    private static string Parent(string pathLower) => pathLower[..Math.Max(0, pathLower.LastIndexOf('/'))];

    private static void CheckName(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (name.Length == 0 || name is "." or ".." || name.Contains('\\') || name.Trim() != name)
            throw new FakeDropboxError("path/malformed_path");
    }

    /// <summary>A folder at a path, made (with the folders above it) if it isn't there.</summary>
    private FakeDropboxItem Folder(string ns, string path)
    {
        if (At(ns, path) is { } there)
            return there.IsFolder ? there : throw new FakeDropboxError("path/conflict/file");
        var parent = path[..path.LastIndexOf('/')];
        if (parent.Length > 0)
            Folder(ns, parent);
        var folder = new FakeDropboxItem { Id = "id:" + Random(), Namespace = ns, Path = path, IsFolder = true };
        _items.Add(folder);
        Remember(folder);
        Log(ns, folder.PathLower);
        return folder;
    }

    private FakeDropboxItem Write(string ns, string path, byte[] content, bool overwrite)
    {
        if (At(ns, path) is { } there)
        {
            if (there.IsFolder)
                throw new FakeDropboxError("path/conflict/folder");
            if (!overwrite)
                throw new FakeDropboxError("path/conflict/file");
            there.Content = content;
            there.Rev = NewRev();
            there.Modified = DateTime.UtcNow;
            Log(ns, there.PathLower);
            return there;
        }
        var parent = path[..path.LastIndexOf('/')];
        if (parent.Length > 0)
            Folder(ns, parent);
        var file = new FakeDropboxItem { Id = "id:" + Random(), Namespace = ns, Path = path, Content = content, Rev = NewRev() };
        _items.Add(file);
        Remember(file);
        Log(ns, file.PathLower);
        return file;
    }

    private void Remember(FakeDropboxItem item) => _history.Add((item.Namespace, item.PathLower, item.Id));

    private void Log(string ns, string pathLower) => _log.Add((++_seq, ns, pathLower));
    #endregion

    #region JSON
    private static JsonObject MetadataJson(FakeDropboxItem item)
    {
        var json = new JsonObject
        {
            [".tag"] = item.Deleted ? "deleted" : item.IsFolder ? "folder" : "file",
            ["name"] = item.Name,
            ["path_lower"] = item.PathLower,
            ["path_display"] = item.Path
        };
        if (item.Deleted)
            return json;
        json["id"] = item.Id;
        if (!item.IsFolder)
        {
            json["client_modified"] = item.Modified.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            json["server_modified"] = item.Modified.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            json["rev"] = item.Rev;
            json["size"] = item.Content!.Length;
            json["is_downloadable"] = true;
            json["content_hash"] = Hash(item.Content);
        }
        return json;
    }

    private static JsonObject LinkJson(FakeDropboxItem item, string url) => new()
    {
        [".tag"] = item.IsFolder ? "folder" : "file",
        ["url"] = url,
        ["name"] = item.Name,
        ["id"] = item.Id,
        ["path_lower"] = item.PathLower
    };

    /// <summary>Dropbox's content hash: the SHA-256 of the SHA-256s of each 4 MB block.</summary>
    public static string Hash(byte[] content)
    {
        using var blocks = new MemoryStream();
        for (var at = 0; at < content.Length; at += Block)
            blocks.Write(SHA256.HashData(content.AsSpan(at, Math.Min(Block, content.Length - at))));
        return Convert.ToHexStringLower(SHA256.HashData(blocks.ToArray()));
    }

    private static JsonNode Tagged(string summary)
    {
        // path/not_found → {".tag":"path","path":{".tag":"not_found"}}
        var parts = summary.Split('/');
        JsonObject? inner = null;
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var node = new JsonObject { [".tag"] = parts[i] };
            if (inner != null)
                node[parts[i]] = inner;
            inner = node;
        }
        return inner!;
    }

    private static string Text(JsonObject arg, string name)
        => arg[name]?.GetValue<string>() ?? throw new FakeDropboxError(HttpStatusCode.BadRequest, "", $"Error in call to API function: missing \"{name}\".");

    private static HttpResponseMessage Json(JsonNode json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private string NewNamespace() => (++_next + 1_000_000).ToString(CultureInfo.InvariantCulture);

    private string NewRev() => "0" + (++_next).ToString("x9", CultureInfo.InvariantCulture);

    private static string Random() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private sealed class FakeDropboxError : Exception
    {
        public FakeDropboxError(string summary, JsonNode? error = null) : base(summary)
        {
            Status = HttpStatusCode.Conflict;
            Summary = summary;
            Error = error;
        }

        public FakeDropboxError(HttpStatusCode status, string summary, string message) : base(message)
        {
            Status = status;
            Summary = summary;
        }

        public HttpStatusCode Status { get; }
        public string Summary { get; }
        public JsonNode? Error { get; }
    }
    #endregion
}
