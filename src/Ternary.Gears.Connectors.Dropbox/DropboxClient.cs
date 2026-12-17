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

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>A file, folder or deleted entry, as Dropbox describes it.</summary>
public sealed record DropboxMetadata
{
    /// <summary><c>file</c>, <c>folder</c> or <c>deleted</c>.</summary>
    [JsonPropertyName(".tag")]
    public string Tag { get; init; } = "";

    /// <summary>Its name, in the case it was given.</summary>
    public string Name { get; init; } = "";

    /// <summary>Its id (<c>id:…</c>), which stays the same when it moves; none for a deleted entry.</summary>
    public string? Id { get; init; }

    /// <summary>Its path, in lower case: what Dropbox compares.</summary>
    public string? PathLower { get; init; }

    /// <summary>Its path, in the case it was given.</summary>
    public string? PathDisplay { get; init; }

    /// <summary>When the file was changed where it came from.</summary>
    public DateTimeOffset? ClientModified { get; init; }

    /// <summary>When Dropbox last received it.</summary>
    public DateTimeOffset? ServerModified { get; init; }

    /// <summary>The file's revision: it changes with its content.</summary>
    public string? Rev { get; init; }

    /// <summary>The file's size.</summary>
    public long? Size { get; init; }

    /// <summary>The file's content hash (<see cref="DropboxContentHash"/>), as hex.</summary>
    public string? ContentHash { get; init; }

    /// <summary>Whether it's a folder.</summary>
    [JsonIgnore]
    public bool IsFolder => Tag == "folder";

    /// <summary>Whether it's a file.</summary>
    [JsonIgnore]
    public bool IsFile => Tag == "file";

    /// <summary>Whether it's an entry for something deleted.</summary>
    [JsonIgnore]
    public bool IsDeleted => Tag == "deleted";
}

/// <summary>A page of a folder's entries, or of what changed.</summary>
public sealed record DropboxListResult
{
    /// <summary>The entries.</summary>
    public List<DropboxMetadata> Entries { get; init; } = [];

    /// <summary>What to go on with.</summary>
    public string Cursor { get; init; } = "";

    /// <summary>Whether there's more now.</summary>
    public bool HasMore { get; init; }
}

/// <summary>A signed-in Dropbox account.</summary>
public sealed record DropboxAccount
{
    /// <summary>Its id.</summary>
    public string? AccountId { get; init; }

    /// <summary>Its email.</summary>
    public string? Email { get; init; }

    /// <summary>Its name.</summary>
    public DropboxName? Name { get; init; }

    /// <summary>Where its paths start: its own space, or its team's.</summary>
    public DropboxRootInfo? RootInfo { get; init; }
}

/// <summary>A Dropbox account's name.</summary>
public sealed record DropboxName
{
    /// <summary>The name to show.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>Where an account's paths start.</summary>
public sealed record DropboxRootInfo
{
    /// <summary><c>user</c> (its own space) or <c>team</c> (a team space).</summary>
    [JsonPropertyName(".tag")]
    public string? Tag { get; init; }

    /// <summary>The namespace at the top: the team space's, for a team.</summary>
    public string? RootNamespaceId { get; init; }

    /// <summary>The account's own namespace.</summary>
    public string? HomeNamespaceId { get; init; }
}

/// <summary>Dropbox refused a request, or answered with an error.</summary>
/// <param name="status">The HTTP status.</param>
/// <param name="summary">Dropbox's error summary (<c>path/not_found/…</c>), when it gave one.</param>
/// <param name="message">What happened, for people.</param>
/// <param name="error">Dropbox's error, as it gave it.</param>
public sealed class DropboxException(HttpStatusCode status, string? summary, string message, JsonNode? error = null) : Exception(message)
{
    /// <summary>The HTTP status.</summary>
    public HttpStatusCode Status { get; } = status;

    /// <summary>Dropbox's error summary, when it gave one.</summary>
    public string? Summary { get; } = summary;

    /// <summary>Dropbox's error, as it gave it.</summary>
    public JsonNode? Error { get; } = error;

    /// <summary>Whether the summary starts with <paramref name="prefix"/> (<c>path/not_found</c>).</summary>
    public bool Is(string prefix) => Summary?.StartsWith(prefix, StringComparison.Ordinal) == true;

    /// <summary>Whether Dropbox refused a name as taken.</summary>
    public bool Conflict => Summary?.Contains("/conflict", StringComparison.Ordinal) == true;
}

/// <summary>
/// Every call the connector makes to Dropbox's HTTP API (v2), over <see cref="ConnectorHttp"/>:
/// signed in, retried and logged. JSON calls go to the API address; uploads and downloads go to
/// the content address, with their arguments in the <c>Dropbox-API-Arg</c> header. Uploads go
/// through a client that doesn't retry, so content isn't held for a second try. With
/// <see cref="PathRoot"/>, paths start at a team space.
/// </summary>
public sealed class DropboxClient : IDisposable
{
    /// <summary>What's sent in one upload request, or one part of an upload session.</summary>
    public const int ChunkSize = 8 * 1024 * 1024;

    /// <summary>The most a file can be to go up in one request without a session (kept in memory, with its hash).</summary>
    public const int SimpleUploadLimit = 4 * 1024 * 1024;

    private static readonly SocketsHttpHandler Network = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    /// <summary>How Dropbox's JSON is read and written.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _api;
    private readonly HttpClient _content;
    private readonly HttpClient _upload;

    /// <summary>A client for a Dropbox sign-in.</summary>
    /// <param name="credentials">The sign-in.</param>
    /// <param name="logger">Where requests are logged.</param>
    /// <param name="inner">What sends the requests (a test's fake); null for the network.</param>
    public DropboxClient(DropboxSignInCredentials credentials, ILogger? logger = null, HttpMessageHandler? inner = null)
    {
        var api = new Uri(credentials.ApiUrl.EndsWith('/') ? credentials.ApiUrl : credentials.ApiUrl + "/");
        var content = new Uri(credentials.ContentUrl.EndsWith('/') ? credentials.ContentUrl : credentials.ContentUrl + "/");
        var authentication = DropboxAuthentication.Shared;
        _api = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = api }, logger, inner ?? Network);
        _content = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = content, Timeout = TimeSpan.FromMinutes(10) }, logger, inner ?? Network);
        _upload = ConnectorHttp.Create(authentication, credentials, new ConnectorHttpOptions { BaseAddress = content, MaxAttempts = 1, Timeout = TimeSpan.FromHours(1) },
            logger, inner ?? Network);
    }

    /// <summary>A client for a sign-in, with a run's or the Studio's services: their HTTP handler (a test's) and logging.</summary>
    public static DropboxClient For(DropboxSignInCredentials credentials, IServiceProvider services)
        => new(credentials, services.GetService<ILoggerFactory>()?.CreateLogger("Ternary.Gears.Connectors.Dropbox"), services.GetService<HttpMessageHandler>());

    /// <summary>The namespace paths start at (a team space's root, from <see cref="DropboxRootInfo.RootNamespaceId"/>); null for the account's own space.</summary>
    public string? PathRoot { get; set; }

    #region Account and metadata
    /// <summary>Who's signed in, and where their paths start.</summary>
    public Task<DropboxAccount> AccountAsync(CancellationToken token = default) => CallAsync<DropboxAccount>("users/get_current_account", null, token);

    /// <summary>A file or folder by path or id (<c>id:…</c>); null when there's none.</summary>
    public async Task<DropboxMetadata?> MetadataAsync(string path, CancellationToken token = default)
    {
        try
        {
            return await CallAsync<DropboxMetadata>("files/get_metadata", new JsonObject { ["path"] = path }, token);
        }
        catch (DropboxException e) when (e.Is("path/not_found"))
        {
            return null;
        }
    }

    /// <summary>The first page of a folder's entries ("" for the top), or, <paramref name="recursive"/>, of everything under it.</summary>
    public Task<DropboxListResult> ListFolderAsync(string path, bool recursive = false, bool includeDeleted = false, int limit = 2000, CancellationToken token = default)
        => CallAsync<DropboxListResult>("files/list_folder", new JsonObject
        {
            ["path"] = path, ["recursive"] = recursive, ["include_deleted"] = includeDeleted, ["limit"] = Math.Clamp(limit, 1, 2000)
        }, token);

    /// <summary>The next page of a listing, or what changed since its cursor.</summary>
    /// <exception cref="DropboxException">The cursor has expired (<c>reset</c>) or isn't one.</exception>
    public Task<DropboxListResult> ContinueAsync(string cursor, CancellationToken token = default)
        => CallAsync<DropboxListResult>("files/list_folder/continue", new JsonObject { ["cursor"] = cursor }, token);

    /// <summary>A cursor for now: <see cref="ContinueAsync"/> with it gives what changes from here on.</summary>
    public async Task<string> LatestCursorAsync(string path, bool recursive, CancellationToken token = default)
        => (await CallAsync<JsonObject>("files/list_folder/get_latest_cursor", new JsonObject
        {
            ["path"] = path, ["recursive"] = recursive, ["include_deleted"] = true
        }, token))["cursor"]?.GetValue<string>() ?? throw new DropboxException(HttpStatusCode.OK, null, "Dropbox gave no cursor.");

    /// <summary>A file's last revision (with its id), even when it's deleted; null for a folder, or a path that never had a file.</summary>
    public async Task<(DropboxMetadata File, bool Deleted)?> LastRevisionAsync(string path, CancellationToken token = default)
    {
        try
        {
            var result = await CallAsync<JsonObject>("files/list_revisions", new JsonObject { ["path"] = path, ["mode"] = "path", ["limit"] = 1 }, token);
            return (result["entries"] as JsonArray)?.FirstOrDefault()?.Deserialize<DropboxMetadata>(Json) is { } file
                ? (file with { Tag = "file" }, result["is_deleted"]?.GetValue<bool>() == true)
                : null;
        }
        catch (DropboxException e) when (e.Is("path/not_found") || e.Is("path/not_file"))
        {
            return null;
        }
    }

    /// <summary>A page of the folders a search by name finds; <paramref name="cursor"/> goes on from the last.</summary>
    public async Task<(List<DropboxMetadata> Folders, string? Cursor)> SearchFoldersAsync(string text, string? cursor, CancellationToken token = default)
    {
        var result = cursor is null
            ? await CallAsync<JsonObject>("files/search_v2", new JsonObject
            {
                ["query"] = text,
                ["options"] = new JsonObject { ["file_categories"] = new JsonArray("folder"), ["max_results"] = 100, ["filename_only"] = true }
            }, token)
            : await CallAsync<JsonObject>("files/search/continue_v2", new JsonObject { ["cursor"] = cursor }, token);
        List<DropboxMetadata> folders = [];
        foreach (var match in (result["matches"] as JsonArray ?? []).OfType<JsonObject>())
            if (match["metadata"]?["metadata"]?.Deserialize<DropboxMetadata>(Json) is { IsFolder: true } folder)
                folders.Add(folder);
        return (folders, result["has_more"]?.GetValue<bool>() == true ? result["cursor"]?.GetValue<string>() : null);
    }
    #endregion

    #region Changing
    /// <summary>Makes a folder at a path; a taken name is refused (<c>path/conflict</c>).</summary>
    public async Task<DropboxMetadata> CreateFolderAsync(string path, CancellationToken token = default)
    {
        var result = await CallAsync<JsonObject>("files/create_folder_v2", new JsonObject { ["path"] = path, ["autorename"] = false }, token);
        return Metadata(result, "folder");
    }

    /// <summary>Moves (or renames) a file or folder to a path; a taken name is refused (<c>to/conflict</c>).</summary>
    public async Task<DropboxMetadata> MoveAsync(string from, string to, CancellationToken token = default)
        => Metadata(await CallAsync<JsonObject>("files/move_v2", new JsonObject { ["from_path"] = from, ["to_path"] = to, ["autorename"] = false }, token));

    /// <summary>Copies a file or folder (with what's in it) to a path.</summary>
    public async Task<DropboxMetadata> CopyAsync(string from, string to, CancellationToken token = default)
        => Metadata(await CallAsync<JsonObject>("files/copy_v2", new JsonObject { ["from_path"] = from, ["to_path"] = to, ["autorename"] = false }, token));

    /// <summary>Deletes a file or folder (with what's in it); Dropbox keeps it for its recovery window. What's gone already is fine.</summary>
    public async Task DeleteAsync(string path, CancellationToken token = default)
    {
        try
        {
            await CallAsync<JsonObject>("files/delete_v2", new JsonObject { ["path"] = path }, token);
        }
        catch (DropboxException e) when (e.Is("path_lookup/not_found"))
        {
        }
    }

    /// <summary>Deletes a file or folder for good, past the recovery window (Dropbox Business only). What's gone already is fine.</summary>
    public async Task DeleteForGoodAsync(string path, CancellationToken token = default)
    {
        try
        {
            await CallAsync<JsonNode>("files/permanently_delete", new JsonObject { ["path"] = path }, token);
        }
        catch (DropboxException e) when (e.Is("path_lookup/not_found"))
        {
        }
    }

    /// <summary>
    /// A shared link to a file or folder (<paramref name="audience"/> <c>public</c>, <c>team</c> or
    /// <c>no_one</c>; <paramref name="access"/> <c>viewer</c> or <c>editor</c>), or the link it has
    /// already.
    /// </summary>
    public async Task<string> ShareAsync(string path, string audience, string access, CancellationToken token = default)
    {
        try
        {
            var link = await CallAsync<JsonObject>("sharing/create_shared_link_with_settings", new JsonObject
            {
                ["path"] = path,
                ["settings"] = new JsonObject { ["audience"] = audience, ["access"] = access }
            }, token);
            return link["url"]?.GetValue<string>() ?? throw new DropboxException(HttpStatusCode.OK, null, "Dropbox made no link.");
        }
        catch (DropboxException e) when (e.Is("shared_link_already_exists"))
        {
            if (e.Error?["shared_link_already_exists"]?["metadata"]?["url"]?.GetValue<string>() is { } there)
                return there;
            var links = await CallAsync<JsonObject>("sharing/list_shared_links", new JsonObject { ["path"] = path, ["direct_only"] = true }, token);
            return (links["links"] as JsonArray)?.FirstOrDefault()?["url"]?.GetValue<string>() ?? throw new DropboxException(e.Status, e.Summary, "Dropbox says there's a link already, but gave none.");
        }
    }

    private static DropboxMetadata Metadata(JsonObject result, string? tag = null)
    {
        var metadata = result["metadata"]?.Deserialize<DropboxMetadata>(Json) ?? throw new DropboxException(HttpStatusCode.OK, null, "Dropbox answered with no entry.");
        // Some answers leave the tag out (create_folder_v2's is always a folder).
        return metadata.Tag.Length == 0 && tag != null ? metadata with { Tag = tag } : metadata;
    }
    #endregion

    #region Content
    /// <summary>A file's content, or a range of it, by path or id.</summary>
    /// <exception cref="DropboxException">It's gone.</exception>
    public async Task<Stream> DownloadAsync(string path, long? offset = null, long? length = null, CancellationToken token = default)
    {
        using var request = Content("files/download", new JsonObject { ["path"] = path });
        if (offset is { } start)
            request.Headers.Range = new RangeHeaderValue(start, length is { } count ? start + count - 1 : null);
        var response = await _content.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            await EnsureAsync(response, token);
            var stream = await response.Content.ReadAsStreamAsync(token);
            if (offset is { } from && response.StatusCode == HttpStatusCode.OK && (from > 0 || length != null))
                stream = StorageStreams.Range(stream, from, length);
            return StorageStreams.OwnedBy(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes a file at a path: up to <see cref="SimpleUploadLimit"/> in one request, else in an
    /// upload session, <see cref="ChunkSize"/> at a time, so content of any length streams. Each
    /// request carries the content hash of what it sends, and the file's is checked at the end.
    /// Nothing is kept unless all of it arrives (and, when <paramref name="length"/> is given,
    /// it's that long); an abandoned session expires on its own.
    /// </summary>
    /// <param name="path">Where it goes.</param>
    /// <param name="overwrite">Whether a file there is replaced (keeping its id); otherwise a taken name is refused.</param>
    /// <param name="content">The content, read once.</param>
    /// <param name="length">How long it's said to be, when that's known.</param>
    /// <param name="token">A token to cancel the write.</param>
    /// <exception cref="FileStorageException">The content wasn't <paramref name="length"/> bytes, or didn't arrive as it was sent.</exception>
    public async Task<DropboxMetadata> UploadAsync(string path, bool overwrite, Stream content, long? length, CancellationToken token = default)
    {
        var mode = overwrite ? "overwrite" : "add";
        var buffer = new byte[ChunkSize];
        var read = await content.ReadAtLeastAsync(buffer, SimpleUploadLimit + 1, throwOnEndOfStream: false, token);
        if (read <= SimpleUploadLimit)
        {
            Expect(read, length);
            var data = buffer.AsMemory(0, read);
            return await SendAsync<DropboxMetadata>("files/upload", Commit(path, mode, DropboxContentHash.Of(data.Span)), data, token);
        }
        var whole = new DropboxContentHash();
        long sent = 0;
        string? session = null;
        while (true)
        {
            // Fill the chunk, unless the content ends first.
            if (read < ChunkSize)
                read += await content.ReadAtLeastAsync(buffer.AsMemory(read), ChunkSize - read, throwOnEndOfStream: false, token);
            var chunk = buffer.AsMemory(0, read);
            var last = read < ChunkSize;
            if (length is { } said && sent + read > said)
                throw new FileStorageException($"The content was more than {said} bytes, the length it was said to be, so it wasn't kept.");
            whole.Append(chunk.Span);
            var hash = DropboxContentHash.Of(chunk.Span);
            if (session is null)
                session = (await SendAsync<JsonObject>("files/upload_session/start", new JsonObject { ["close"] = false, ["content_hash"] = hash }, chunk, token))["session_id"]?.GetValue<string>()
                    ?? throw new DropboxException(HttpStatusCode.OK, null, "Dropbox started no upload session.");
            else if (!last)
                await SendAsync<JsonNode>("files/upload_session/append_v2", new JsonObject { ["cursor"] = Cursor(session, sent), ["close"] = false, ["content_hash"] = hash }, chunk, token);
            sent += read;
            read = 0;
            if (!last)
                continue;
            Expect(sent, length);
            // A session whose content ended in its first chunk sent it with start: it finishes with nothing more.
            var finishing = sent == chunk.Length ? ReadOnlyMemory<byte>.Empty : chunk;
            var cursor = Cursor(session, sent - finishing.Length);
            var finished = await SendAsync<DropboxMetadata>("files/upload_session/finish", new JsonObject
            {
                ["cursor"] = cursor,
                ["commit"] = new JsonObject { ["path"] = path, ["mode"] = mode, ["autorename"] = false, ["mute"] = true, ["strict_conflict"] = true },
                ["content_hash"] = DropboxContentHash.Of(finishing.Span)
            }, finishing, token);
            var expected = whole.Finish();
            if (finished.ContentHash is { } got && !string.Equals(got, expected, StringComparison.OrdinalIgnoreCase))
                throw new FileStorageException($"Dropbox kept {finished.Name} with content that doesn't match what was sent (content hash {got}, not {expected}).");
            return finished;
        }
    }

    private static void Expect(long got, long? length)
    {
        if (length is { } said && got != said)
            throw new FileStorageException($"The content was {got} bytes, not the {said} it was said to be, so it wasn't kept.");
    }

    private static JsonObject Commit(string path, string mode, string hash) => new()
    {
        ["path"] = path, ["mode"] = mode, ["autorename"] = false, ["mute"] = true, ["strict_conflict"] = true, ["content_hash"] = hash
    };

    private static JsonObject Cursor(string session, long offset) => new() { ["session_id"] = session, ["offset"] = offset };

    private async Task<T> SendAsync<T>(string route, JsonObject argument, ReadOnlyMemory<byte> data, CancellationToken token) where T : class
    {
        using var request = Content(route, argument);
        request.Content = new ReadOnlyMemoryContent(data);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _upload.SendAsync(request, token);
        return await ReadAsync<T>(response, token);
    }

    /// <summary>A content request: its argument in the header, as ASCII (anything else escaped, as Dropbox wants).</summary>
    private HttpRequestMessage Content(string route, JsonObject argument)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Headers.TryAddWithoutValidation("Dropbox-API-Arg", argument.ToJsonString());
        Root(request);
        return request;
    }
    #endregion

    #region Requests
    private void Root(HttpRequestMessage request)
    {
        if (PathRoot is { Length: > 0 } root)
            request.Headers.TryAddWithoutValidation("Dropbox-API-Path-Root", new JsonObject { [".tag"] = "root", ["root"] = root }.ToJsonString());
    }

    private async Task<T> CallAsync<T>(string route, JsonObject? argument, CancellationToken token) where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        if (argument is not null)
            request.Content = new StringContent(argument.ToJsonString(), Encoding.UTF8, "application/json");
        Root(request);
        using var response = await _api.SendAsync(request, token);
        return await ReadAsync<T>(response, token);
    }

    /// <summary>A call's answer; for <see cref="JsonNode"/>, an answer of nothing (<c>null</c>, as append_v2 and permanently_delete give) is fine.</summary>
    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken token) where T : class
    {
        await EnsureAsync(response, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (typeof(T) == typeof(JsonNode) && (body.Length == 0 || body == "null"))
            return (T)(object)JsonValue.Create(0)!;
        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new DropboxException(response.StatusCode, null, "Dropbox answered with nothing.");
    }

    /// <summary>Throws <see cref="DropboxException"/> with what Dropbox said when the request failed.</summary>
    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
            return;
        var body = await response.Content.ReadAsStringAsync(token);
        string? summary = null;
        JsonNode? error = null;
        try
        {
            if (body.StartsWith('{') && JsonNode.Parse(body) is JsonObject json)
            {
                summary = json["error_summary"] is JsonValue s && s.TryGetValue<string>(out var text) ? text : null;
                error = json["error"];
            }
        }
        catch (JsonException)
        {
        }
        var status = (int)response.StatusCode;
        throw new DropboxException(response.StatusCode, summary, response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => $"Dropbox refused the sign-in ({summary ?? status.ToString()}): connect it again.",
            HttpStatusCode.Forbidden => $"Dropbox refused it ({summary ?? status.ToString()}): the app may lack a scope it needs (files.content.write, sharing.write…).",
            HttpStatusCode.BadRequest => $"Dropbox refused the request: {(body.Length > 300 ? body[..300] : body)}",
            (HttpStatusCode)422 => $"Dropbox refused where the paths start ({summary ?? body}): the account has no such team space.",
            HttpStatusCode.Conflict => Describe(summary),
            _ => $"Dropbox answered {status} {response.ReasonPhrase}{(summary is null ? "." : $": {summary}")}"
        }, error);
    }

    /// <summary>A refusal (409) for people.</summary>
    private static string Describe(string? summary) => summary switch
    {
        null => "Dropbox refused it.",
        _ when summary.Contains("/not_found", StringComparison.Ordinal) => "Dropbox has no such file or folder.",
        _ when summary.Contains("/conflict", StringComparison.Ordinal) => "The name is already taken there.",
        _ when summary.Contains("insufficient_space", StringComparison.Ordinal) => "The Dropbox is full.",
        _ when summary.Contains("no_write_permission", StringComparison.Ordinal) => "The sign-in may not change that.",
        _ when summary.Contains("malformed_path", StringComparison.Ordinal) || summary.Contains("disallowed_name", StringComparison.Ordinal)
            => "Dropbox doesn't take that name.",
        _ when summary.Contains("cant_move_folder_into_itself", StringComparison.Ordinal) || summary.Contains("cant_copy_shared_folder", StringComparison.Ordinal)
            => "Dropbox can't put it there.",
        _ when summary.Contains("reset", StringComparison.Ordinal) => "Dropbox's change cursor has expired.",
        _ => $"Dropbox refused it ({summary.TrimEnd('.', '/')})."
    };

    /// <summary>Whether a text can be a Dropbox id: <c>id:</c> and letters, digits, <c>_</c> or <c>-</c>.</summary>
    public static bool ValidId(string? id)
        => id is { Length: > 3 and <= 100 } && id.StartsWith("id:", StringComparison.Ordinal) && id[3..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _api.Dispose();
        _content.Dispose();
        _upload.Dispose();
    }
}

/// <summary>
/// Dropbox's content hash: the SHA-256 of the SHA-256s of each 4 MB block, as lowercase hex. It
/// can be worked out as content goes by.
/// </summary>
public sealed class DropboxContentHash
{
    /// <summary>The block size.</summary>
    public const int BlockSize = 4 * 1024 * 1024;

    private readonly IncrementalHash _blocks = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private IncrementalHash _block = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private int _inBlock;

    /// <summary>Adds what comes next.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            var take = Math.Min(BlockSize - _inBlock, data.Length);
            _block.AppendData(data[..take]);
            _inBlock += take;
            data = data[take..];
            if (_inBlock == BlockSize)
                EndBlock();
        }
    }

    /// <summary>The hash of everything added.</summary>
    public string Finish()
    {
        if (_inBlock > 0)
            EndBlock();
        return Convert.ToHexStringLower(_blocks.GetHashAndReset());
    }

    private void EndBlock()
    {
        _blocks.AppendData(_block.GetHashAndReset());
        _inBlock = 0;
    }

    /// <summary>The hash of some content.</summary>
    public static string Of(ReadOnlySpan<byte> data)
    {
        var hash = new DropboxContentHash();
        hash.Append(data);
        return hash.Finish();
    }
}

/// <summary>A stream that checks what's read against a Dropbox content hash: when the last byte has been read, a mismatch throws.</summary>
internal sealed class ContentHashCheckStream(Stream inner, string expected, string name) : Stream
{
    private readonly DropboxContentHash _hash = new();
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
            _hash.Append(buffer.Span[..read]);
        else if (!_checked && buffer.Length > 0)
        {
            _checked = true;
            var got = _hash.Finish();
            if (!string.Equals(got, expected, StringComparison.OrdinalIgnoreCase))
                throw new FileStorageException($"{name}'s content didn't match its content hash ({got}, not {expected.ToLowerInvariant()}): it may have changed while it was read.");
        }
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}
