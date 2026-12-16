using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;

namespace Ternary.Gears.Connectors.WebDav;

/// <summary>What a <c>PROPFIND</c> says of one file or folder.</summary>
/// <param name="Path">Its path on the server, unescaped, without a trailing <c>/</c>.</param>
/// <param name="Name">Its name: the path's last part.</param>
/// <param name="IsFolder">Whether it's a folder (a collection).</param>
/// <param name="Size">A file's length.</param>
/// <param name="ModifiedAt">When it last changed.</param>
/// <param name="ETag">Its ETag, as the server gives it.</param>
/// <param name="ContentType">A file's content type.</param>
internal sealed record DavItem(string Path, string Name, bool IsFolder, long? Size, DateTimeOffset? ModifiedAt, string? ETag, string? ContentType);

/// <summary>What a <c>PROPFIND</c> found: the file or folder asked for, and a folder's files and folders.</summary>
internal sealed record DavListing(DavItem Item, IReadOnlyList<DavItem> Children);

/// <summary>
/// WebDAV over <see cref="ConnectorHttp"/>, signed in with a credential: <c>PROPFIND</c>,
/// <c>MKCOL</c>, <c>PUT</c>, <c>GET</c>, <c>MOVE</c>, <c>COPY</c> and <c>DELETE</c>, with the
/// server's answers said in the storage's words (<see cref="FileStorageException"/>).
/// </summary>
/// <remarks>
/// <para>
/// A server may send a folder's address without its <c>/</c> on to the one with it (Apache does,
/// for every method): such a redirect is followed on the same server only, so the credential isn't
/// sent anywhere else. Uploads go through a client that doesn't retry, so their content is
/// streamed and never held in memory.
/// </para>
/// <para>
/// A certificate the system trusts is taken. One it doesn't (a NAS's own, self-signed) is taken
/// only when its SHA-256 fingerprint is the one the credential pins; for the credential's test
/// with none pinned it's taken too, and said (<see cref="UntrustedCertificate"/>), so saving can pin it.
/// </para>
/// </remarks>
internal sealed class WebDavClient : IDisposable
{
    private static readonly SocketsHttpHandler Network = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };

    private static readonly XNamespace Dav = "DAV:";

    private static readonly HttpMethod Propfind = new("PROPFIND");
    private static readonly HttpMethod Mkcol = new("MKCOL");
    private static readonly HttpMethod MoveMethod = new("MOVE");
    private static readonly HttpMethod CopyMethod = new("COPY");

    private const string PropfindBody = """
        <?xml version="1.0" encoding="utf-8"?>
        <d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/><d:getetag/><d:getcontenttype/></d:prop></d:propfind>
        """;

    private readonly HttpClient _http;
    private readonly HttpClient _upload;
    private readonly SocketsHttpHandler? _network;
    private readonly string _signIn;
    private readonly string? _pinned;
    private (string Fingerprint, SslPolicyErrors Errors)? _refused;

    /// <summary>A client for a credential.</summary>
    /// <param name="credentials">The credential: the address, and how it signs in.</param>
    /// <param name="logger">Where requests are logged.</param>
    /// <param name="inner">What sends the requests (a test's fake); null for the network.</param>
    /// <param name="learn">Take a certificate the system doesn't trust when the credential pins none (its test), saying it in <see cref="UntrustedCertificate"/>.</param>
    /// <exception cref="FileStorageException">The credential's address isn't an http(s) address, or its certificate fingerprint isn't one.</exception>
    public WebDavClient(IWebDavCredentials credentials, ILogger? logger = null, HttpMessageHandler? inner = null, bool learn = false)
    {
        Address = WebDavConnector.AddressOf(credentials.Address);
        Host = Address.Authority;
        _pinned = WebDavConnector.CertificateFingerprint(credentials.Certificate);
        if (inner is null && Address.Scheme == Uri.UriSchemeHttps)
        {
            // Its own connections, so the certificate is checked against this credential's pin.
            _network = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };
            _network.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) => Check(certificate, errors, learn);
            inner = _network;
        }
        _signIn = credentials is WebDavBearerCredentials ? "token" : "user name and password";
        ValueTask Authenticate(HttpRequestMessage request, CancellationToken token)
        {
            request.Headers.Authorization = credentials switch
            {
                WebDavBasicCredentials basic => new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes($"{basic.User.Trim()}:{basic.Password}"))),
                WebDavBearerCredentials bearer => new AuthenticationHeaderValue("Bearer", bearer.Token.Trim()),
                _ => null
            };
            return ValueTask.CompletedTask;
        }
        _http = ConnectorHttp.Create(Authenticate, new ConnectorHttpOptions(), logger, inner ?? Network);
        // One try, so the content streams (a retry would hold it all in memory); an hour for a large file.
        _upload = ConnectorHttp.Create(Authenticate, new ConnectorHttpOptions { MaxAttempts = 1, Timeout = TimeSpan.FromHours(1) }, logger, inner ?? Network);
    }

    /// <summary>A client for a credential, with a run's or the Studio's services: their HTTP handler (a test's) and logging.</summary>
    public static WebDavClient For(IWebDavCredentials credentials, IServiceProvider? services, bool learn = false)
        => new(credentials, services?.GetService<ILoggerFactory>()?.CreateLogger("Ternary.Gears.Connectors.WebDav"), services?.GetService<HttpMessageHandler>(), learn);

    /// <summary>
    /// The fingerprint of a certificate the system doesn't trust, taken for the credential's test
    /// because it pins none; null when the certificate was trusted (or pinned).
    /// </summary>
    public string? UntrustedCertificate { get; private set; }

    /// <summary>Whether to take the server's certificate: one the system trusts, the pinned one, or (for the test, with none pinned) any.</summary>
    private bool Check(X509Certificate? certificate, SslPolicyErrors errors, bool learn)
    {
        if (errors == SslPolicyErrors.None)
            return true;
        if (certificate is null)
            return false;
        var seen = WebDavConnector.CertificateFingerprint(certificate.GetCertHashString(HashAlgorithmName.SHA256))!;
        if (seen == _pinned)
            return true;
        if (learn && _pinned is null)
        {
            UntrustedCertificate = seen;
            return true;
        }
        _refused = (seen, errors);
        return false;
    }

    /// <summary>The credential's address, ending in <c>/</c>.</summary>
    public Uri Address { get; }

    /// <summary>The server, for messages: its host, and port when it isn't the usual one.</summary>
    public string Host { get; }

    /// <summary>The address of a path under <see cref="Address"/>: its parts escaped, ending in <c>/</c> for a folder.</summary>
    public Uri At(IEnumerable<string> segments, bool folder)
    {
        var path = string.Join('/', segments.Select(Uri.EscapeDataString));
        return new Uri(Address.AbsoluteUri + path + (folder && path.Length > 0 ? "/" : ""));
    }

    /// <summary>
    /// What's at <paramref name="address"/> and, for a folder with <paramref name="children"/>, what's
    /// in it; null when nothing's there.
    /// </summary>
    public async Task<DavListing?> PropfindAsync(Uri address, bool children, CancellationToken token)
    {
        using var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(Propfind, address) { Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml") };
            request.Headers.Add("Depth", children ? "1" : "0");
            return request;
        }, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (response.StatusCode != HttpStatusCode.MultiStatus)
            throw Failed(response, "list", address);
        XDocument document;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            document = await XDocument.LoadAsync(stream, LoadOptions.None, token);
        }
        catch (System.Xml.XmlException e)
        {
            throw new FileStorageException($"{Host} answered a listing that can't be read: {e.Message}", e);
        }
        var items = document.Root?.Elements(Dav + "response").Select(Item).OfType<DavItem>().ToList() ?? [];
        if (items.Count == 0)
            return null;
        // The one asked for has the path asked for (the server may escape it otherwise), or failing that the shortest.
        var asked = Unescaped(response.RequestMessage?.RequestUri ?? address);
        var self = items.FirstOrDefault(i => string.Equals(i.Path, asked, StringComparison.Ordinal))
            ?? items.FirstOrDefault(i => string.Equals(i.Path, asked, StringComparison.OrdinalIgnoreCase))
            ?? items.MinBy(i => i.Path.Length)!;
        return new DavListing(self, children ? [.. items.Where(i => !ReferenceEquals(i, self) && i.Name.Length > 0)] : []);
    }

    /// <summary>Makes a folder. Returns false when something's there already.</summary>
    /// <exception cref="FileStorageException">The folder it's in isn't there, or the server refused.</exception>
    public async Task<bool> MakeFolderAsync(Uri address, CancellationToken token)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(Mkcol, address), token);
        return response.StatusCode switch
        {
            HttpStatusCode.Created or HttpStatusCode.OK or HttpStatusCode.NoContent => true,
            HttpStatusCode.MethodNotAllowed => false,
            HttpStatusCode.Conflict => throw new FileStorageException($"There's no folder for {Name(address)} on {Host}."),
            _ => throw Failed(response, "make", address)
        };
    }

    /// <summary>Writes a file's content, replacing what's there.</summary>
    public async Task PutAsync(Uri address, Stream content, long? length, CancellationToken token)
    {
        // The content stays the caller's: disposing the request leaves it open (it may still be asked its hash).
        using var request = new HttpRequestMessage(HttpMethod.Put, address) { Content = new StreamContent(new LeaveOpenStream(content), 256 * 1024) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (length is { } known)
            request.Content.Headers.ContentLength = known;
        using var response = await Guard(() => _upload.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token), address);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new FileStorageException($"There's no folder for {Name(address)} on {Host}.");
        if (!response.IsSuccessStatusCode)
            throw Failed(response, "write", address);
    }

    /// <summary>
    /// A file's content, or <paramref name="length"/> bytes of it from <paramref name="offset"/>
    /// (a <c>Range</c> request; a server that sends it all is read past the start).
    /// </summary>
    public async Task<Stream> GetAsync(Uri address, long offset, long? length, CancellationToken token)
    {
        var ranged = offset != 0 || length is not null;
        var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (ranged)
                request.Headers.Range = new RangeHeaderValue(offset, length is { } count ? offset + count - 1 : null);
            return request;
        }, token, HttpCompletionOption.ResponseHeadersRead);
        try
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                return new MemoryStream([], writable: false);
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new FileStorageException($"{Name(address)} is gone.");
            if (!response.IsSuccessStatusCode)
                throw Failed(response, "read", address);
            var stream = await response.Content.ReadAsStreamAsync(token);
            Stream content = ranged && response.StatusCode != HttpStatusCode.PartialContent ? new SliceStream(stream, offset, length) : stream;
            return StorageStreams.OwnedBy(content, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Moves or renames. Returns false when <paramref name="target"/> is taken and isn't to be replaced.</summary>
    public Task<bool> MoveAsync(Uri source, Uri target, bool replace, CancellationToken token) => TransferAsync(MoveMethod, source, target, replace, token);

    /// <summary>Copies on the server, a folder with all it holds. Returns false when <paramref name="target"/> is taken.</summary>
    public Task<bool> CopyAsync(Uri source, Uri target, CancellationToken token) => TransferAsync(CopyMethod, source, target, replace: false, token);

    private async Task<bool> TransferAsync(HttpMethod method, Uri source, Uri target, bool replace, CancellationToken token)
    {
        using var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(method, source);
            request.Headers.Add("Destination", target.AbsoluteUri);
            request.Headers.Add("Overwrite", replace ? "T" : "F");
            if (method == CopyMethod)
                request.Headers.Add("Depth", "infinity");
            return request;
        }, token);
        return response.StatusCode switch
        {
            HttpStatusCode.Created or HttpStatusCode.NoContent or HttpStatusCode.OK => true,
            HttpStatusCode.PreconditionFailed => false,
            HttpStatusCode.NotFound => throw new FileStorageException($"{Name(source)} is gone."),
            HttpStatusCode.Conflict => throw new FileStorageException($"There's no folder for {Name(target)} on {Host}."),
            HttpStatusCode.BadGateway => throw new FileStorageException($"{Host} won't {(method == MoveMethod ? "move" : "copy")} {Name(source)} there: it's on another server."),
            _ => throw Failed(response, method == MoveMethod ? "move" : "copy", source)
        };
    }

    /// <summary>Deletes a file, or a folder with all it holds. Nothing there is fine.</summary>
    public async Task DeleteAsync(Uri address, CancellationToken token)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, address), token);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            throw Failed(response, "delete", address);
    }

    /// <summary>
    /// Sends a request, following a redirect on the same server (a folder's address without its
    /// <c>/</c>, say) a few times; a redirect elsewhere is an error, so the credential stays here.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken token,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        Uri? next = null;
        for (var hops = 0; ; hops++)
        {
            var request = make();
            if (next is not null)
                request.RequestUri = next;
            var address = request.RequestUri!;
            var response = await Guard(() => _http.SendAsync(request, completion, token), address);
            if ((int)response.StatusCode is not (301 or 302 or 307 or 308) || response.Headers.Location is not { } location)
                return response;
            response.Dispose();
            var target = location.IsAbsoluteUri ? location : new Uri(address, location);
            if (!string.Equals(target.GetLeftPart(UriPartial.Authority), address.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                throw new FileStorageException($"{Host} sent {Name(address)} on to {target.Authority}; Gears signs in to {Host} only. Give the credential that address instead.");
            if (hops >= 4)
                throw new FileStorageException($"{Host} keeps sending {Name(address)} on elsewhere.");
            next = target;
        }
    }

    /// <summary>Sends, saying a network failure in the storage's words.</summary>
    private async Task<HttpResponseMessage> Guard(Func<Task<HttpResponseMessage>> send, Uri address)
    {
        _refused = null;
        try
        {
            return await send();
        }
        catch (HttpRequestException e) when (_refused is { } refused)
        {
            throw new FileStorageException(_pinned is not null
                ? $"{Host}'s certificate is {refused.Fingerprint}, not the {_pinned} the credential has: it may not be the same server. "
                    + "If its certificate changed on purpose, clear Certificate, test the credential again, and save it."
                : $"{Host}'s certificate isn't trusted ({Why(refused.Errors)}). If it's the server's own (a NAS's, say), test the credential: "
                    + "it shows the certificate's fingerprint, and saving pins it.", e);
        }
        catch (HttpRequestException e)
        {
            throw new FileStorageException($"{Host} can't be reached: {e.Message}", e);
        }
        catch (TimeoutException e)
        {
            throw new FileStorageException($"{Host} didn't answer in time ({Name(address)}).", e);
        }
    }

    /// <summary>Why the system doesn't trust a certificate, for people.</summary>
    private string Why(SslPolicyErrors errors) => string.Join(" and ", new[]
    {
        errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) ? "no authority this machine trusts signed it" : null,
        errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? $"it isn't for {Host}" : null,
        errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) ? "the server gave none" : null
    }.OfType<string>());

    /// <summary>What a refused request is said as.</summary>
    private FileStorageException Failed(HttpResponseMessage response, string doing, Uri address)
    {
        var name = Name(address);
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new FileStorageException($"{Host} refused the sign-in: check the credential's {_signIn}."),
            HttpStatusCode.Forbidden => new FileStorageException($"{Host} doesn't let the user {doing} {name}."),
            HttpStatusCode.Locked => new FileStorageException($"{name} is locked on {Host}."),
            HttpStatusCode.InsufficientStorage => new FileStorageException($"{Host} has no room for {name}."),
            _ when doing == "list" && (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.MethodNotAllowed) => new FileStorageException($"{Host} isn't a WebDAV server at {address.AbsolutePath}: check the credential's address."),
            _ => new FileStorageException($"{Host} couldn't {doing} {name}: {(int)response.StatusCode} {response.ReasonPhrase}.")
        };
    }

    /// <summary>One response of a multistatus, from its properties found (200).</summary>
    private static DavItem? Item(XElement response)
    {
        var href = response.Element(Dav + "href")?.Value.Trim();
        if (string.IsNullOrEmpty(href))
            return null;
        var path = Uri.TryCreate(href, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https"
            ? Uri.UnescapeDataString(absolute.AbsolutePath)
            : Uri.UnescapeDataString(href.Split('?')[0]);
        path = path.Length > 1 ? path.TrimEnd('/') : path;
        var found = response.Elements(Dav + "propstat")
            .Where(p => (p.Element(Dav + "status")?.Value ?? "").Contains(" 200", StringComparison.Ordinal))
            .Select(p => p.Element(Dav + "prop")).OfType<XElement>().SelectMany(p => p.Elements()).ToList();
        string? Value(string name) => found.FirstOrDefault(e => e.Name == Dav + name)?.Value.Trim() is { Length: > 0 } text ? text : null;
        var folder = found.FirstOrDefault(e => e.Name == Dav + "resourcetype")?.Element(Dav + "collection") is not null;
        return new DavItem(path, path[(path.LastIndexOf('/') + 1)..], folder,
            folder ? null : long.TryParse(Value("getcontentlength"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
            DateTimeOffset.TryParse(Value("getlastmodified"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var modified) ? modified : null,
            Value("getetag"), folder ? null : Value("getcontenttype"));
    }

    private static string Unescaped(Uri address)
    {
        var path = Uri.UnescapeDataString(address.AbsolutePath);
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    /// <summary>An address's last part, unescaped, for messages.</summary>
    public static string Name(Uri address)
    {
        var path = Unescaped(address);
        return path[(path.LastIndexOf('/') + 1)..] is { Length: > 0 } name ? name : path;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _http.Dispose();
        _upload.Dispose();
        _network?.Dispose();
    }

    /// <summary>A stream read through without disposing it.</summary>
    private sealed class LeaveOpenStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A forward-only part of a stream: it skips to <c>offset</c>, then reads <c>length</c> bytes (or to the end).</summary>
    private sealed class SliceStream(Stream inner, long offset, long? length) : Stream
    {
        private long _skip = offset;
        private long? _left = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_skip > 0)
            {
                var discard = new byte[64 * 1024];
                while (_skip > 0)
                {
                    var read = await inner.ReadAsync(discard.AsMemory(0, (int)Math.Min(discard.Length, _skip)), cancellationToken);
                    if (read == 0)
                        return 0;
                    _skip -= read;
                }
            }
            if (_left is 0)
                return 0;
            var wanted = _left is { } left ? (int)Math.Min(buffer.Length, left) : buffer.Length;
            var got = await inner.ReadAsync(buffer[..wanted], cancellationToken);
            if (_left is not null)
                _left -= got;
            return got;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
