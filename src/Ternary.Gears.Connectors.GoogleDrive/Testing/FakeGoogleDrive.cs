using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;

namespace Ternary.Gears.Connectors.GoogleDrive.Testing;

/// <summary>A file kept by <see cref="FakeGoogleDrive"/>.</summary>
public sealed class FakeDriveFile
{
    /// <summary>Its id.</summary>
    public required string Id { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; set; }

    /// <summary>Its MIME type.</summary>
    public required string MimeType { get; set; }

    /// <summary>Its folder; none for a drive's top.</summary>
    public List<string> Parents { get; set; } = [];

    /// <summary>Its content; none for folders and Google's own files.</summary>
    public byte[]? Content { get; set; }

    /// <summary>Whether it's in the trash.</summary>
    public bool Trashed { get; set; }

    /// <summary>The shared drive it's on; null for My Drive.</summary>
    public string? DriveId { get; init; }

    /// <summary>When it was made.</summary>
    public DateTime Created { get; init; } = DateTime.UtcNow;

    /// <summary>When it last changed.</summary>
    public DateTime Modified { get; set; } = DateTime.UtcNow;

    /// <summary>Its version: up with every change.</summary>
    public long Version { get; set; } = 1;

    /// <summary>Its content's revision.</summary>
    public string? Revision { get; set; }

    /// <summary>Its custom properties.</summary>
    public Dictionary<string, string> Properties { get; set; } = [];

    /// <summary>Who it's shared with: email and role.</summary>
    public List<(string Email, string Role)> SharedWith { get; } = [];

    /// <summary>Whether it's a folder.</summary>
    public bool IsFolder => MimeType == FakeGoogleDrive.FolderType;
}

/// <summary>
/// An in-memory Google Drive, as an <see cref="HttpMessageHandler"/>: the part of Drive's REST API
/// (v3) the connector uses, with resumable uploads, ranges, exports, the trash, shared drives,
/// permissions and the change feed, and Google's token endpoint for service accounts. It stands
/// alone (it uses nothing else of the connector), so a test can compile it in. Give it to
/// the connector as the services' <see cref="HttpMessageHandler"/>, and point credentials'
/// API address at <see cref="BaseUrl"/>; a test's web host can also pass requests to it.
/// </summary>
/// <remarks>Query support is what the connector sends: terms joined with <c>and</c> on parents, name, MIME type and the trash.</remarks>
public sealed partial class FakeGoogleDrive : HttpMessageHandler
{
    /// <summary>The address the fake answers at, when it's the handler (any host works: it only reads the path).</summary>
    public const string BaseUrl = "https://drive.fake.test/";

    /// <summary>My Drive's top folder's id.</summary>
    public const string MyDriveRoot = "0AFakeMyDriveRootFolder";

    // Its own copies of Drive's names: the fake stands alone, so a test can compile it without the connector.
    internal const string FolderType = "application/vnd.google-apps.folder";
    private const string GoogleTypes = "application/vnd.google-apps.";
    private const string JwtBearerGrant = "urn:ietf:params:oauth:grant-type:jwt-bearer";

    private readonly object _lock = new();
    private readonly Dictionary<string, FakeDriveFile> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _drives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RSA> _accounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Upload> _uploads = [];
    private readonly List<(long Seq, string FileId, bool Removed, string? DriveId)> _changes = [];
    private readonly List<string> _requests = [];
    private int _next;

    private sealed class Upload
    {
        public string? FileId { get; init; }
        public required JsonObject Metadata { get; init; }
        public string? ContentType { get; init; }
        public MemoryStream Received { get; } = new();
    }

    /// <summary>A Drive with an empty My Drive.</summary>
    public FakeGoogleDrive()
    {
        _files[MyDriveRoot] = new FakeDriveFile { Id = MyDriveRoot, Name = "My Drive", MimeType = FolderType };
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

    /// <summary>The claims of the last service account assertion it was sent.</summary>
    public JsonObject? LastAssertion { get; private set; }

    /// <summary>Makes a service account, returning its key file (JSON) with tokens from <paramref name="tokenUri"/>.</summary>
    /// <param name="email">The account's email.</param>
    /// <param name="tokenUri">Where its tokens come from: this fake's address (<see cref="BaseUrl"/>, or a test host's) and <c>token</c>.</param>
    public string ServiceAccount(string email = "gears-test@fake-project.iam.gserviceaccount.com", string tokenUri = BaseUrl + "token")
    {
        var rsa = RSA.Create(2048);
        lock (_lock)
            _accounts[email] = rsa;
        return new JsonObject
        {
            ["type"] = "service_account",
            ["project_id"] = "fake-project",
            ["private_key_id"] = Guid.NewGuid().ToString("N"),
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = email,
            ["client_id"] = "1234567890",
            ["token_uri"] = tokenUri
        }.ToJsonString();
    }

    /// <summary>Takes <paramref name="token"/> as a signed-in person's access token.</summary>
    public FakeGoogleDrive AcceptToken(string token)
    {
        lock (_lock)
            _tokens.Add(token);
        return this;
    }

    /// <summary>Makes a shared drive, returning its id (also its top folder's).</summary>
    public string AddSharedDrive(string name)
    {
        lock (_lock)
        {
            var id = "0A" + NewId()[2..];
            _drives[id] = name;
            _files[id] = new FakeDriveFile { Id = id, Name = name, MimeType = FolderType, DriveId = id };
            return id;
        }
    }

    /// <summary>Makes a folder.</summary>
    public string AddFolder(string parent, string name)
        => Add(parent, name, FolderType, null).Id;

    /// <summary>Makes a file with content.</summary>
    public string AddFile(string parent, string name, byte[] content, string mimeType = "application/octet-stream")
        => Add(parent, name, mimeType, content).Id;

    /// <summary>Makes one of Google's own files (<c>application/vnd.google-apps.document</c>), which has no content but its exports.</summary>
    public string AddGoogleFile(string parent, string name, string mimeType = "application/vnd.google-apps.document")
        => Add(parent, name, mimeType, null).Id;

    /// <summary>A file as it's kept; null when there's none.</summary>
    public FakeDriveFile? File(string id)
    {
        lock (_lock)
            return _files.GetValueOrDefault(id);
    }

    /// <summary>What's in a folder, trash included.</summary>
    public IReadOnlyList<FakeDriveFile> Children(string parent)
    {
        lock (_lock)
            return [.. _files.Values.Where(f => f.Parents.Contains(parent))];
    }

    /// <summary>Changes a file's content from outside, as someone in Drive would.</summary>
    public void Change(string id, byte[] content)
    {
        lock (_lock)
        {
            var file = _files[id];
            SetContent(file, content);
            Touch(file);
        }
    }

    private FakeDriveFile Add(string parent, string name, string mimeType, byte[]? content)
    {
        lock (_lock)
        {
            var folder = _files[parent];
            var file = new FakeDriveFile { Id = NewId(), Name = name, MimeType = mimeType, Parents = [parent], DriveId = folder.DriveId };
            if (content != null)
                SetContent(file, content);
            _files[file.Id] = file;
            Record(file);
            return file;
        }
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var path = request.RequestUri!.AbsolutePath;
        var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
        lock (_lock)
        {
            _requests.Add($"{request.Method} {path}");
            try
            {
                if (path == "/token" && request.Method == HttpMethod.Post)
                    return TokenResponse(Encoding.UTF8.GetString(body));
                if (!path.StartsWith("/upload/session/", StringComparison.Ordinal) && !SignedIn(request))
                    return Error(HttpStatusCode.Unauthorized, "authError", "Request had invalid authentication credentials.");
                return Route(request, path, query, body);
            }
            catch (FakeDriveError e)
            {
                return Error(e.Status, e.Reason, e.Message);
            }
        }
    }

    private HttpResponseMessage Route(HttpRequestMessage request, string path, System.Collections.Specialized.NameValueCollection query, byte[] body)
    {
        var method = request.Method.Method;
        if (path == "/drive/v3/about")
            return Json(new JsonObject { ["user"] = new JsonObject { ["displayName"] = "Gears Test", ["emailAddress"] = "gears-test@example.com" } });
        if (path == "/drive/v3/drives" && method == "GET")
            return ListDrives(query);
        if (path == "/drive/v3/changes/startPageToken")
            return Json(new JsonObject { ["startPageToken"] = (_changes.Count + 1).ToString() });
        if (path == "/drive/v3/changes")
            return Changes(query);
        if (path == "/drive/v3/files" && method == "GET")
            return ListFiles(query);
        if (path == "/drive/v3/files" && method == "POST")
            return Json(FileJson(CreateFile(JsonNode.Parse(body)!.AsObject(), null)));
        if (path == "/upload/drive/v3/files" && method == "POST")
            return StartUpload(request, null, body);
        if (path.StartsWith("/upload/drive/v3/files/", StringComparison.Ordinal) && method == "PATCH")
            return StartUpload(request, Live(path["/upload/drive/v3/files/".Length..]).Id, body);
        if (path.StartsWith("/upload/session/", StringComparison.Ordinal))
            return Session(request, int.Parse(path["/upload/session/".Length..]), body);
        var file = FilePath().Match(path);
        if (file.Success)
        {
            var id = file.Groups["id"].Value == "root" ? MyDriveRoot : file.Groups["id"].Value;
            return (file.Groups["rest"].Value, method) switch
            {
                ("", "GET") when query["alt"] == "media" => Download(request, Live(id)),
                ("", "GET") => Json(FileJson(Find(id))),
                ("", "PATCH") => Json(FileJson(Update(Find(id), JsonNode.Parse(body.Length == 0 ? "{}"u8 : body)!.AsObject(), query["addParents"], query["removeParents"]))),
                ("", "DELETE") => Delete(Find(id)),
                ("/export", "GET") => Export(Live(id), query["mimeType"] ?? ""),
                ("/copy", "POST") => Json(FileJson(Copy(Live(id), JsonNode.Parse(body)!.AsObject()))),
                ("/permissions", "POST") => Share(Live(id), JsonNode.Parse(body)!.AsObject()),
                _ => Error(HttpStatusCode.NotFound, "notFound", $"No route {method} {path}.")
            };
        }
        return Error(HttpStatusCode.NotFound, "notFound", $"No route {method} {path}.");
    }

    [GeneratedRegex("^/drive/v3/files/(?<id>[A-Za-z0-9_-]+)(?<rest>/[a-z]+)?$")]
    private static partial Regex FilePath();

    #region Sign-in
    private bool SignedIn(HttpRequestMessage request)
        => request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } token } && _tokens.Contains(token);

    private HttpResponseMessage TokenResponse(string form)
    {
        var values = HttpUtility.ParseQueryString(form);
        if (values["grant_type"] != JwtBearerGrant || values["assertion"] is not { } assertion)
            return Json(new JsonObject { ["error"] = "unsupported_grant_type", ["error_description"] = "Only the JWT bearer grant." }, HttpStatusCode.BadRequest);
        var parts = assertion.Split('.');
        var claims = JsonNode.Parse(FromBase64Url(parts[1]))!.AsObject();
        LastAssertion = claims;
        var email = claims["iss"]?.GetValue<string>() ?? "";
        if (!_accounts.TryGetValue(email, out var rsa)
            || !rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            return Json(new JsonObject { ["error"] = "invalid_grant", ["error_description"] = "Invalid JWT Signature." }, HttpStatusCode.BadRequest);
        if (claims["sub"]?.GetValue<string>() is { } subject && subject.StartsWith("refused", StringComparison.Ordinal))
            return Json(new JsonObject { ["error"] = "unauthorized_client", ["error_description"] = "Client is unauthorized to retrieve access tokens using this method." }, HttpStatusCode.Unauthorized);
        var token = "fake-" + NewId();
        _tokens.Add(token);
        return Json(new JsonObject { ["access_token"] = token, ["expires_in"] = 3599, ["token_type"] = "Bearer" });
    }
    #endregion

    #region Files
    private HttpResponseMessage ListFiles(System.Collections.Specialized.NameValueCollection query)
    {
        var terms = (query["q"] ?? "").Split(" and ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<FakeDriveFile> files = _files.Values.Where(f => f.Parents.Count > 0);
        var driveId = query["driveId"];
        files = query["corpora"] == "drive" ? files.Where(f => f.DriveId == driveId) : files.Where(f => f.DriveId is null);
        foreach (var term in terms)
            files = files.Where(Matches(term));
        files = (query["orderBy"] ?? "") switch
        {
            "folder,name" => files.OrderBy(f => f.IsFolder ? 0 : 1).ThenBy(f => f.Name, StringComparer.Ordinal),
            "name" => files.OrderBy(f => f.Name, StringComparer.Ordinal),
            "modifiedTime desc" => files.OrderByDescending(f => f.Modified),
            _ => files.OrderBy(f => f.Created).ThenBy(f => f.Id, StringComparer.Ordinal)
        };
        var list = files.ToList();
        var skip = int.TryParse(query["pageToken"], out var s) ? s : 0;
        var size = int.TryParse(query["pageSize"], out var p) ? p : 100;
        var page = list.Skip(skip).Take(size).ToList();
        var result = new JsonObject { ["files"] = new JsonArray([.. page.Select(f => (JsonNode)FileJson(f))]) };
        if (skip + page.Count < list.Count)
            result["nextPageToken"] = (skip + page.Count).ToString();
        return Json(result);
    }

    private static Func<FakeDriveFile, bool> Matches(string term)
    {
        var parent = Regex.Match(term, @"^'(?<v>(?:[^'\\]|\\.)*)' in parents$");
        if (parent.Success)
            return f => f.Parents.Contains(Unescape(parent.Groups["v"].Value));
        var compare = Regex.Match(term, @"^(?<field>name|mimeType|trashed) (?<op>=|!=|contains) (?:'(?<v>(?:[^'\\]|\\.)*)'|(?<b>true|false))$");
        if (!compare.Success)
            throw new FakeDriveError(HttpStatusCode.BadRequest, "invalid", $"Invalid Value: the fake doesn't read {term}.");
        var value = compare.Groups["v"].Success ? Unescape(compare.Groups["v"].Value) : compare.Groups["b"].Value;
        Func<FakeDriveFile, string> field = compare.Groups["field"].Value switch
        {
            "name" => f => f.Name,
            "mimeType" => f => f.MimeType,
            _ => f => f.Trashed ? "true" : "false"
        };
        return compare.Groups["op"].Value switch
        {
            "=" => f => field(f) == value,
            "!=" => f => field(f) != value,
            _ => f => field(f).Contains(value, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string Unescape(string value) => value.Replace("\\'", "'").Replace("\\\\", "\\");

    private FakeDriveFile CreateFile(JsonObject metadata, byte[]? content, string? contentType = null)
    {
        var parent = (metadata["parents"] as JsonArray)?.FirstOrDefault()?.GetValue<string>() ?? MyDriveRoot;
        var folder = Live(parent);
        if (!folder.IsFolder)
            throw new FakeDriveError(HttpStatusCode.BadRequest, "invalidParent", $"{parent} isn't a folder.");
        var file = new FakeDriveFile
        {
            Id = NewId(),
            Name = metadata["name"]?.GetValue<string>() ?? "Untitled",
            MimeType = metadata["mimeType"]?.GetValue<string>() ?? contentType ?? "application/octet-stream",
            Parents = [parent],
            DriveId = folder.DriveId,
            Properties = Props(metadata) ?? []
        };
        if (!file.IsFolder && !file.MimeType.StartsWith(GoogleTypes, StringComparison.Ordinal))
            SetContent(file, content ?? []);
        _files[file.Id] = file;
        Record(file);
        return file;
    }

    private FakeDriveFile Update(FakeDriveFile file, JsonObject metadata, string? addParent, string? removeParent)
    {
        if (metadata["name"]?.GetValue<string>() is { } name)
            file.Name = name;
        if (metadata["trashed"]?.GetValue<bool>() is { } trashed)
            foreach (var each in WithDescendants(file))
                each.Trashed = trashed;
        if (Props(metadata) is { } properties)
            foreach (var (key, value) in properties)
                file.Properties[key] = value;
        if (addParent != null)
        {
            var target = Live(addParent);
            if (removeParent != null)
                file.Parents.Remove(removeParent);
            file.Parents.Add(target.Id);
            foreach (var each in WithDescendants(file))
                Record(each);
        }
        Touch(file);
        return file;
    }

    private HttpResponseMessage Delete(FakeDriveFile file)
    {
        foreach (var each in WithDescendants(file).ToList())
        {
            _files.Remove(each.Id);
            _changes.Add((_changes.Count + 1, each.Id, true, each.DriveId));
        }
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private FakeDriveFile Copy(FakeDriveFile file, JsonObject metadata)
    {
        if (file.IsFolder)
            throw new FakeDriveError(HttpStatusCode.Forbidden, "fileNotCopyable", "Folders can't be copied.");
        var copy = CreateFile(new JsonObject
        {
            ["name"] = metadata["name"]?.GetValue<string>() ?? $"Copy of {file.Name}",
            ["parents"] = metadata["parents"]?.DeepClone() ?? new JsonArray(file.Parents.First()),
            ["mimeType"] = file.MimeType
        }, file.Content);
        return copy;
    }

    private HttpResponseMessage Share(FakeDriveFile file, JsonObject permission)
    {
        file.SharedWith.Add((permission["emailAddress"]?.GetValue<string>() ?? "", permission["role"]?.GetValue<string>() ?? ""));
        return Json(new JsonObject { ["id"] = NewId(), ["role"] = permission["role"]?.DeepClone(), ["type"] = "user" });
    }

    private HttpResponseMessage Download(HttpRequestMessage request, FakeDriveFile file)
    {
        if (file.Content is null)
            throw new FakeDriveError(HttpStatusCode.Forbidden, "fileNotDownloadable", "Only files with binary content can be downloaded. Use Export with Docs Editors files.");
        if (request.Headers.Range?.Ranges.FirstOrDefault() is not { } range)
            return Bytes(file.Content, file.MimeType);
        var from = range.From ?? 0;
        if (from >= file.Content.Length)
            return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
        var to = Math.Min(range.To ?? file.Content.Length - 1, file.Content.Length - 1);
        var response = Bytes(file.Content[(int)from..(int)(to + 1)], file.MimeType);
        response.StatusCode = HttpStatusCode.PartialContent;
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, file.Content.Length);
        return response;
    }

    private static HttpResponseMessage Export(FakeDriveFile file, string mimeType)
    {
        if (!file.MimeType.StartsWith(GoogleTypes, StringComparison.Ordinal) || file.IsFolder)
            throw new FakeDriveError(HttpStatusCode.Forbidden, "fileNotExportable", "Export only supports Docs Editors files.");
        return Bytes(Encoding.UTF8.GetBytes($"{(mimeType == "application/pdf" ? "%PDF-1.7 " : "")}{file.Name} as {mimeType}"), mimeType);
    }
    #endregion

    #region Uploads
    private HttpResponseMessage StartUpload(HttpRequestMessage request, string? fileId, byte[] body)
    {
        var metadata = body.Length == 0 ? [] : JsonNode.Parse(body)!.AsObject();
        if (fileId is null && metadata["parents"] is JsonArray { Count: > 0 } parents)
            Live(parents[0]!.GetValue<string>());
        var id = ++_next;
        _uploads[id] = new Upload
        {
            FileId = fileId, Metadata = metadata,
            ContentType = request.Headers.TryGetValues("X-Upload-Content-Type", out var types) ? types.First() : null
        };
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Location = new Uri(request.RequestUri!, $"/upload/session/{id}");
        return response;
    }

    private HttpResponseMessage Session(HttpRequestMessage request, int id, byte[] body)
    {
        if (!_uploads.TryGetValue(id, out var upload))
            throw new FakeDriveError(HttpStatusCode.NotFound, "notFound", "No such upload.");
        if (request.Method == HttpMethod.Delete)
        {
            _uploads.Remove(id);
            return new HttpResponseMessage((HttpStatusCode)499);
        }
        var range = request.Content?.Headers.ContentRange ?? throw new FakeDriveError(HttpStatusCode.BadRequest, "badRequest", "No Content-Range.");
        if (range.HasRange && range.From != upload.Received.Length)
            throw new FakeDriveError(HttpStatusCode.BadRequest, "badRequest", $"The part starts at {range.From}, but {upload.Received.Length} bytes were received.");
        upload.Received.Write(body);
        if (range.Length is not { } total || upload.Received.Length < total)
        {
            var incomplete = new HttpResponseMessage((HttpStatusCode)308);
            if (upload.Received.Length > 0)
                incomplete.Headers.TryAddWithoutValidation("Range", $"bytes=0-{upload.Received.Length - 1}");
            return incomplete;
        }
        if (upload.Received.Length != total)
            throw new FakeDriveError(HttpStatusCode.BadRequest, "badRequest", $"{upload.Received.Length} bytes were received, not {total}.");
        _uploads.Remove(id);
        FakeDriveFile file;
        if (upload.FileId is { } existing)
        {
            file = Live(existing);
            SetContent(file, upload.Received.ToArray());
            if (Props(upload.Metadata) is { } properties)
                foreach (var (key, value) in properties)
                    file.Properties[key] = value;
            Touch(file);
        }
        else
            file = CreateFile(upload.Metadata, upload.Received.ToArray(), upload.ContentType);
        return Json(FileJson(file));
    }
    #endregion

    #region Drives and changes
    private HttpResponseMessage ListDrives(System.Collections.Specialized.NameValueCollection query)
    {
        var filter = query["q"] is { } q ? Regex.Match(q, @"name contains '(?<v>(?:[^'\\]|\\.)*)'").Groups["v"].Value : "";
        var drives = _drives.Where(d => d.Value.Contains(Unescape(filter), StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Value, StringComparer.Ordinal).ToList();
        var skip = int.TryParse(query["pageToken"], out var s) ? s : 0;
        var size = int.TryParse(query["pageSize"], out var p) ? p : 10;
        var page = drives.Skip(skip).Take(size).ToList();
        var result = new JsonObject { ["drives"] = new JsonArray([.. page.Select(d => (JsonNode)new JsonObject { ["id"] = d.Key, ["name"] = d.Value })]) };
        if (skip + page.Count < drives.Count)
            result["nextPageToken"] = (skip + page.Count).ToString();
        return Json(result);
    }

    private HttpResponseMessage Changes(System.Collections.Specialized.NameValueCollection query)
    {
        if (!long.TryParse(query["pageToken"], out var from) || from < 1 || from > _changes.Count + 1)
            throw new FakeDriveError(HttpStatusCode.BadRequest, "invalid", "Invalid Value: pageToken.");
        var driveId = query["driveId"];
        var size = int.TryParse(query["pageSize"], out var p) ? p : 100;
        var pending = _changes.Where(c => c.Seq >= from && c.DriveId == driveId).ToList();
        var page = pending.Take(size).ToList();
        var result = new JsonObject
        {
            ["changes"] = new JsonArray([.. page.Select(c =>
            {
                var change = new JsonObject { ["changeType"] = "file", ["fileId"] = c.FileId, ["removed"] = c.Removed || !_files.ContainsKey(c.FileId) };
                if (!c.Removed && _files.TryGetValue(c.FileId, out var file))
                    change["file"] = FileJson(file);
                return (JsonNode)change;
            })])
        };
        if (page.Count < pending.Count)
            result["nextPageToken"] = (page[^1].Seq + 1).ToString();
        else
            result["newStartPageToken"] = (_changes.Count + 1).ToString();
        return Json(result);
    }
    #endregion

    #region Helpers
    private FakeDriveFile Find(string id)
        => _files.GetValueOrDefault(id) ?? throw new FakeDriveError(HttpStatusCode.NotFound, "notFound", $"File not found: {id}.");

    private FakeDriveFile Live(string id)
    {
        var file = Find(id);
        return file.Trashed ? throw new FakeDriveError(HttpStatusCode.NotFound, "notFound", $"File not found: {id}.") : file;
    }

    private IEnumerable<FakeDriveFile> WithDescendants(FakeDriveFile file)
    {
        yield return file;
        if (!file.IsFolder)
            yield break;
        foreach (var child in _files.Values.Where(f => f.Parents.Contains(file.Id)).ToList())
            foreach (var each in WithDescendants(child))
                yield return each;
    }

    private void SetContent(FakeDriveFile file, byte[] content)
    {
        file.Content = content;
        file.Revision = "rev" + NewId()[..10];
    }

    private void Touch(FakeDriveFile file)
    {
        file.Modified = DateTime.UtcNow;
        file.Version++;
        Record(file);
    }

    private void Record(FakeDriveFile file) => _changes.Add((_changes.Count + 1, file.Id, false, file.DriveId));

    private static Dictionary<string, string>? Props(JsonObject metadata)
        => metadata["properties"] is JsonObject properties ? properties.ToDictionary(p => p.Key, p => p.Value?.GetValue<string>() ?? "") : null;

    private JsonObject FileJson(FakeDriveFile file)
    {
        var json = new JsonObject
        {
            ["id"] = file.Id,
            ["name"] = file.Name,
            ["mimeType"] = file.MimeType,
            ["parents"] = new JsonArray([.. file.Parents.Select(p => (JsonNode)p)]),
            ["createdTime"] = file.Created.ToString("O"),
            ["modifiedTime"] = file.Modified.ToString("O"),
            ["trashed"] = file.Trashed,
            ["version"] = file.Version.ToString(),
            ["webViewLink"] = $"https://drive.fake.test/file/d/{file.Id}/view",
            ["lastModifyingUser"] = new JsonObject { ["displayName"] = "Gears Test", ["emailAddress"] = "gears-test@example.com" }
        };
        if (file.DriveId != null)
            json["driveId"] = file.DriveId;
        if (file.Properties.Count > 0)
            json["properties"] = new JsonObject([.. file.Properties.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))]);
        if (file.Content is { } content)
        {
            json["size"] = content.Length.ToString();
            json["md5Checksum"] = Convert.ToHexStringLower(MD5.HashData(content));
            json["sha256Checksum"] = Convert.ToHexStringLower(SHA256.HashData(content));
            json["headRevisionId"] = file.Revision;
        }
        return json;
    }

    private string NewId()
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        Span<char> id = stackalloc char[33];
        for (var i = 0; i < id.Length; i++)
            id[i] = letters[RandomNumberGenerator.GetInt32(letters.Length)];
        return "1" + new string(id);
    }

    private static HttpResponseMessage Json(JsonNode json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] bytes, string mimeType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.TryParse(mimeType, out var type) ? type : new MediaTypeHeaderValue("application/octet-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string reason, string message)
        => Json(new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = (int)status, ["message"] = message,
                ["errors"] = new JsonArray(new JsonObject { ["reason"] = reason, ["message"] = message })
            }
        }, status);

    private static byte[] FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
    }

    private sealed class FakeDriveError(HttpStatusCode status, string reason, string message) : Exception(message)
    {
        public HttpStatusCode Status { get; } = status;
        public string Reason { get; } = reason;
    }
    #endregion
}
