using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
#if HAS_SHARED_STORAGE_CONTRACT
using Ternary.Data.Tests;
#endif
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.WebDav.Tests;

/// <summary>
/// The WebDAV server the tests use: Apache's <c>mod_dav</c> (the httpd image) started once for the
/// run and removed after it, serving <c>/dav/</c> to a user signing in with a password, over HTTP
/// and over HTTPS with a self-signed certificate made for the run. Without Docker, the tests are skipped.
/// </summary>
public static class TestWebDav
{
    private const string Image = "httpd:2.4@sha256:9cf7522cf82993ba13c53f0a81ff3b4fff5ae2a7e50daaa95421fbf13f8ec82f";
    private const string User = "gears";
    private const string Password = "gears-test-secret";

    private const string Config = """
        LoadModule dav_module modules/mod_dav.so
        LoadModule dav_fs_module modules/mod_dav_fs.so
        DavLockDB /usr/local/apache2/var/DavLock
        Alias /dav /usr/local/apache2/dav
        <Directory /usr/local/apache2/dav>
            Dav On
            Options None
            AllowOverride None
            AuthType Basic
            AuthName "Gears tests"
            AuthUserFile /usr/local/apache2/user.passwd
            Require valid-user
        </Directory>
        LoadModule ssl_module modules/mod_ssl.so
        Listen 443
        <VirtualHost *:443>
            SSLEngine on
            SSLCertificateFile /usr/local/apache2/conf/cert.pem
            SSLCertificateKeyFile /usr/local/apache2/conf/key.pem
        </VirtualHost>
        """;

    /// <summary>The server's sign-ins, over HTTP and HTTPS, and the HTTPS certificate's fingerprint (as browsers show it).</summary>
    public sealed record Server(WebDavBasicCredentials Plain, WebDavBasicCredentials Secure, string Fingerprint);

    private static readonly Lazy<Task<Server?>> Started = new(StartAsync);
    private static string? _whyNot;

    /// <summary>The server's sign-in over HTTP: <c>/dav/</c>, by password.</summary>
    public static async Task<WebDavBasicCredentials> ServerAsync() => (await BothAsync()).Plain;

    /// <summary>The server, over HTTP and HTTPS.</summary>
    public static async Task<Server> BothAsync()
    {
        var server = await Started.Value;
        Assert.SkipWhen(server is null, $"No WebDAV server: {_whyNot}");
        return server!;
    }

    /// <summary>A new folder's name, for a test of its own.</summary>
    public static string NewFolder() => "test-" + Guid.NewGuid().ToString("N")[..16];

    /// <summary>A copy of the sign-in with other values.</summary>
    public static WebDavBasicCredentials With(WebDavBasicCredentials c, string? address = null, string? password = null, string? certificate = null)
        => new() { Address = address ?? c.Address, User = c.User, Password = password ?? c.Password, Certificate = certificate ?? c.Certificate };

    private static async Task<Server?> StartAsync()
    {
        try
        {
            // A NAS's kind of certificate: self-signed, and for a name the tests don't use.
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=nas.local", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
            var fingerprint = string.Join(':', certificate.GetCertHashString(HashAlgorithmName.SHA256).Chunk(2).Select(p => new string(p)));
            var container = new ContainerBuilder()
                .WithImage(Image)
                .WithResourceMapping(Encoding.ASCII.GetBytes(Config.Replace("\r\n", "\n") + "\n"), "/usr/local/apache2/conf/dav.conf")
                .WithResourceMapping(Encoding.ASCII.GetBytes(certificate.ExportCertificatePem() + "\n"), "/usr/local/apache2/conf/cert.pem")
                .WithResourceMapping(Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem() + "\n"), "/usr/local/apache2/conf/key.pem")
                .WithEntrypoint("sh", "-c")
                .WithCommand("echo 'Include conf/dav.conf' >> conf/httpd.conf && mkdir -p var dav && chown www-data var dav "
                    + $"&& htpasswd -cb user.passwd {User} {Password} && exec httpd-foreground")
                .WithPortBinding(80, assignRandomHostPort: true)
                .WithPortBinding(443, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(80))
                .Build();
            await container.StartAsync();
            var credentials = new WebDavBasicCredentials { Address = $"http://{container.Hostname}:{container.GetMappedPublicPort(80)}/dav/", User = User, Password = Password };
            var secure = new WebDavBasicCredentials
            {
                Address = $"https://{container.Hostname}:{container.GetMappedPublicPort(443)}/dav/", User = User, Password = Password, Certificate = fingerprint
            };
            for (var tries = 0; ; tries++)
            {
                var test = await new WebDavCredentialTest().TestAsync(credentials, null!, CancellationToken.None);
                if (test.Succeeded)
                    return new Server(credentials, secure, fingerprint);
                if (tries >= 40)
                    throw new InvalidOperationException(test.Message);
                await Task.Delay(500);
            }
        }
        catch (Exception e)
        {
            _whyNot = e.Message;
            return null;
        }
    }
}

#if HAS_SHARED_STORAGE_CONTRACT
/// <summary>The storage contract on a folder made for each test.</summary>
public class WebDavStorageContractTests : StorageProviderTestsBase
{
    private readonly string _folder = TestWebDav.NewFolder();
    private WebDavStorageProvider? _storage;

    /// <summary>The folder (made by the storage).</summary>
    protected virtual string Folder => _folder;

    /// <inheritdoc/>
    /// <summary>The sign-in.</summary>
    protected virtual WebDavBasicCredentials Credentials => TestWebDav.ServerAsync().GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= new WebDavStorageProvider(Credentials, new WebDavLocation { Folder = Folder, CreateFolder = true });

    /// <inheritdoc/>
    protected override string UnknownId => "/nothing-here.bin";

    [Fact]
    public async Task ALargeWrite_ReadsBack()
    {
        var content = Content(5 * 1024 * 1024 + 17, 9);

        var entry = await Storage.WriteAsync(null, "large.bin", new ForwardOnlyStream(content), null, Token);

        Assert.Equal(content.Length, entry.Size);
        Assert.Equal(content, await Read(entry));
        Assert.Equal(StorageHash.Sha256, entry.Hash!.Algorithm);
    }

    [Fact]
    public async Task NamesThatNeedEscaping_WorkThroughout()
    {
        var folder = await Storage.CreateFolderAsync(null, "Q1 & Q2 #draft", Token);
        var file = await Storage.WriteAsync(folder.Id, "50% done (ü).txt", new MemoryStream(Content(30, 5)), null, Token);

        Assert.Equal("/Q1 & Q2 #draft/50% done (ü).txt", file.Id);
        Assert.Equal(["50% done (ü).txt"], (await Storage.ListAsync(folder.Id, null, 10, Token)).Entries.Select(e => e.Name));
        Assert.Equal(Content(30, 5), await Read((await Storage.GetAsync(file.Id, Token))!));
        var copy = await Storage.CopyAsync(folder, null, "Copy of Q1", Token);
        Assert.Equal(["50% done (ü).txt"], (await Storage.ListAsync(copy.Id, null, 10, Token)).Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task NamesThatDifferInCase_AreTwo_AndRenamesBetweenThemWork()
    {
        var upper = await Write(Content(10, 1), "Report.txt");
        await Write(Content(20, 2), "report.txt");
        await Storage.DeleteAsync((await Storage.GetAsync("/report.txt", Token))!, Token);

        var renamed = await Storage.MoveAsync(upper, null, "report.txt", Token);

        Assert.Equal("/report.txt", renamed.Id);
        Assert.Equal(["report.txt"], (await ListAll()).Select(e => e.Name));
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (_storage is not null)
        {
            try
            {
                using var root = new WebDavStorageProvider(TestWebDav.ServerAsync().GetAwaiter().GetResult(), new WebDavLocation());
                var top = Folder.Split('/')[0];
                if (root.GetAsync("/" + top).GetAwaiter().GetResult() is { } made)
                    root.DeleteAsync(made).GetAwaiter().GetResult();
            }
            catch (FileStorageException)
            {
            }
            _storage.Dispose();
        }
        base.Dispose();
    }
}

/// <summary>The storage contract over HTTPS, to a server whose self-signed certificate the credential pins.</summary>
public class WebDavPinnedStorageContractTests : WebDavStorageContractTests
{
    /// <inheritdoc/>
    protected override WebDavBasicCredentials Credentials => TestWebDav.BothAsync().GetAwaiter().GetResult().Secure;
}

/// <summary>The storage contract three folders deep.</summary>
public class WebDavDeepStorageContractTests : WebDavStorageContractTests
{
    private readonly string _outer = TestWebDav.NewFolder();

    /// <inheritdoc/>
    protected override string Folder => $"{_outer}/archive/2026";
}
#endif

/// <summary>The WebDAV connector as Gears finds and uses it: its registry entry, the sign-in, storages from a Vault credential, the picker.</summary>
public class WebDavConnectorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ConnectorRegistry Registry => ConnectorRegistry.FromAssemblies(typeof(WebDavStorageCapability).Assembly);

    [Fact]
    public void TheRegistry_FindsTheConnector()
    {
        var connector = Registry.Find("webdav")!;

        Assert.Equal("WebDAV", connector.Name);
        Assert.Equal(["webdav-basic", "webdav-bearer"], connector.Credentials.Order(StringComparer.Ordinal));
        Assert.Equal(["WebDav"], connector.Storages);
        Assert.Equal(["webdav.folders"], connector.Options);
        Assert.Equal("webdav-basic,webdav-bearer", Registry.StorageKind("WebDav")!.Credentials);
        Assert.True(Registry.Shape("webdav-basic")!.Fields.Single(f => f.Name == "password").Secret);
        Assert.True(Registry.Shape("webdav-bearer")!.Fields.Single(f => f.Name == "token").Secret);
        Assert.False(Registry.Shape("webdav-basic")!.Fields.Single(f => f.Name == "certificate").Required);
        Assert.False(Registry.Shape("webdav-bearer")!.Fields.Single(f => f.Name == "certificate").Required);
        Assert.True(Registry.HasTest("webdav-basic"));
        Assert.True(Registry.HasTest("webdav-bearer"));
    }

    [Theory]
    [InlineData("https://cloud.example.com/remote.php/dav/files/ann", "https://cloud.example.com/remote.php/dav/files/ann/")]
    [InlineData(" http://nas.local:5005/ ", "http://nas.local:5005/")]
    public void AnAddress_EndsInASlash(string address, string expected) => Assert.Equal(expected, WebDavConnector.AddressOf(address).AbsoluteUri);

    [Theory]
    [InlineData("", "Give the server's WebDAV address.")]
    [InlineData("cloud.example.com/dav", "isn't a WebDAV address")]
    [InlineData("ftp://files.example.com/", "isn't a WebDAV address")]
    [InlineData("https://ann:secret@cloud.example.com/dav/", "the folder's alone")]
    public void AnAddress_IsAnHttpOne(string address, string message)
        => Assert.Contains(message, Assert.Throws<FileStorageException>(() => WebDavConnector.AddressOf(address)).Message);

    [Theory]
    [InlineData("8A:AB:9D:63:8A:C5:0A:87:14:79:50:B0:09:41:28:4F:DB:17:D0:89:9A:E4:CF:B3:A1:DA:4D:63:50:4C:05:16")]
    [InlineData("8aab9d638ac50a87147950b00941284fdb17d0899ae4cfb3a1da4d63504c0516")]
    [InlineData(" sha256 Fingerprint=8A:AB:9D:63:8A:C5:0A:87:14:79:50:B0:09:41:28:4F:DB:17:D0:89:9A:E4:CF:B3:A1:DA:4D:63:50:4C:05:16 ")]
    [InlineData("SHA256:8a ab 9d 63 8a c5 0a 87 14 79 50 b0 09 41 28 4f db 17 d0 89 9a e4 cf b3 a1 da 4d 63 50 4c 05 16")]
    public void AFingerprint_IsReadAsBrowsersShowIt(string text)
        => Assert.Equal("8A:AB:9D:63:8A:C5:0A:87:14:79:50:B0:09:41:28:4F:DB:17:D0:89:9A:E4:CF:B3:A1:DA:4D:63:50:4C:05:16", WebDavConnector.CertificateFingerprint(text));

    [Fact]
    public void AFingerprint_IsEmptyOrSha256()
    {
        Assert.Null(WebDavConnector.CertificateFingerprint("  "));
        Assert.Contains("isn't a certificate's SHA-256 fingerprint", Assert.Throws<FileStorageException>(() => WebDavConnector.CertificateFingerprint("AB:CD")).Message);
    }

    [Fact]
    public async Task AnUntrustedCertificate_IsTakenOnlyWhenPinned_AndTheTestFillsItIn()
    {
        var server = await TestWebDav.BothAsync();
        var test = new WebDavCredentialTest();
        var unpinned = TestWebDav.With(server.Secure, certificate: "");
        var other = TestWebDav.With(server.Secure, certificate: new string('0', 64));

        var learned = await test.TestAsync(unpinned, null!, Token);
        var pinned = await test.TestAsync(server.Secure, null!, Token);
        var wrong = await test.TestAsync(other, null!, Token);
        var plain = await test.TestAsync(server.Plain, null!, Token);

        Assert.True(learned.Succeeded, learned.Message);
        Assert.Equal(server.Fingerprint, learned.Fill!["certificate"]);
        Assert.Contains($"its fingerprint is {server.Fingerprint}", learned.Message);
        Assert.True(pinned.Succeeded, pinned.Message);
        Assert.Null(pinned.Fill);
        Assert.False(wrong.Succeeded);
        Assert.Contains($"certificate is {server.Fingerprint}, not the 00:00:", wrong.Message);
        Assert.Null(plain.Fill);

        // A storage takes no certificate the machine doesn't trust unless it's pinned.
        using var refused = new WebDavStorageProvider(unpinned, new WebDavLocation());
        var why = (await Assert.ThrowsAsync<FileStorageException>(() => refused.ListAsync(null, null, 10, Token))).Message;
        Assert.Contains("certificate isn't trusted (no authority this machine trusts signed it and it isn't for", why);
        Assert.Contains("test the credential", why);
        using var taken = new WebDavStorageProvider(server.Secure, new WebDavLocation());
        await taken.ListAsync(null, null, 10, Token);
    }

    [Fact]
    public void AFolderWithDots_IsRefused() => Assert.Throws<FileStorageException>(() => WebDavLocation.Segments("Documents/../secret"));

    [Fact]
    public async Task ATokenIsSentAsBearer_AndARedirectElsewhereIsRefused()
    {
        var fake = new FakeServer();
        using var services = new ServiceCollection().AddSingleton<HttpMessageHandler>(fake).BuildServiceProvider();
        var credentials = new WebDavBearerCredentials { Address = "https://files.example.com/dav", Token = "the-token" };

        var signedIn = await new WebDavCredentialTest().TestAsync(credentials, services, Token);
        fake.SendTo = "https://elsewhere.example.com/dav/";
        var sentOn = await new WebDavCredentialTest().TestAsync(credentials, services, Token);

        Assert.True(signedIn.Succeeded, signedIn.Message);
        Assert.Equal("Bearer the-token", fake.Authorization);
        Assert.Equal("https://files.example.com/dav/", fake.Asked);
        Assert.False(sentOn.Succeeded);
        Assert.Contains("on to elsewhere.example.com; Gears signs in to files.example.com only", sentOn.Message);
    }

    [Fact]
    public async Task TheTest_SaysWhatsWrong()
    {
        var server = await TestWebDav.ServerAsync();
        var test = new WebDavCredentialTest();

        var good = await test.TestAsync(server, null!, Token);
        var wrong = await test.TestAsync(TestWebDav.With(server, password: "wrong"), null!, Token);
        var missing = await test.TestAsync(TestWebDav.With(server, address: server.Address + "nothing-here/"), null!, Token);
        var notDav = await test.TestAsync(TestWebDav.With(server, address: new Uri(new Uri(server.Address), "/").AbsoluteUri), null!, Token);

        Assert.True(good.Succeeded, good.Message);
        Assert.StartsWith("Signed in to", good.Message);
        Assert.False(wrong.Succeeded);
        Assert.EndsWith("refused the sign-in: check the credential's user name and password.", wrong.Message);
        Assert.False(missing.Succeeded);
        Assert.Contains("There's nothing at /dav/nothing-here/", missing.Message);
        Assert.False(notDav.Succeeded, notDav.Message);
    }

    [Fact]
    public async Task AStorage_IsMadeFromItsLocation_AndAVaultCredential()
    {
        var server = await TestWebDav.ServerAsync();
        var folder = TestWebDav.NewFolder();
        using var missing = new WebDavStorageProvider(server, new WebDavLocation { Folder = folder });
        Assert.StartsWith("There's no folder", (await Assert.ThrowsAsync<FileStorageException>(() => missing.ListAsync(null, null, 10, Token))).Message);

        using var services = ConnectorTestKit.Services(new MemorySecrets().SetCredential("files", server));
        try
        {
            Assert.True(await Registry.CreateLocationAsync("WebDav", new JsonObject { ["folder"] = $"{folder}/inner" }, "files", services, Token));
            Assert.False(await Registry.CreateLocationAsync("WebDav", new JsonObject { ["folder"] = $"{folder}/inner" }, "files", services, Token));
            var storage = Registry.CreateStorage("WebDav", new JsonObject { ["folder"] = folder }, "files", services);
            using (storage as IDisposable)
            {
                var entry = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
                Assert.Equal("/a.txt", entry.Id);
                Assert.Equal(["a.txt", "inner"], (await storage.ListAsync(null, null, 10, Token)).Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
                // A range, and a read past its start.
                await storage.WriteAsync(null, "digits.txt", new MemoryStream("0123456789"u8.ToArray()), null, Token);
                var digits = (await storage.GetAsync("/digits.txt", Token))!;
                await using (var part = await storage.OpenReadAsync(digits, new ByteRange(3, 4), Token))
                    Assert.Equal("3456", await new StreamReader(part).ReadToEndAsync(Token));
            }
            var top = await Registry.OptionsAsync("webdav.folders", new OptionsRequest(new JsonObject { ["credential"] = "files" }, folder[..10]), services, Token);
            Assert.Contains(folder, top.Items.Select(i => i.Value));
            var inside = await Registry.OptionsAsync("webdav.folders", new OptionsRequest(new JsonObject { ["credential"] = "files" }, $"{folder}/in"), services, Token);
            Assert.Equal([$"{folder}/inner"], inside.Items.Select(i => i.Value));
            var tested = await Registry.TestStorageAsync("WebDav", new JsonObject { ["folder"] = folder }, "files", services, Token);
            Assert.True(tested.Succeeded, tested.Message);
        }
        finally
        {
            using var root = new WebDavStorageProvider(server, new WebDavLocation());
            if (await root.GetAsync("/" + folder, Token) is { } made)
                await root.DeleteAsync(made, Token);
        }
    }

    /// <summary>A WebDAV server that has one empty folder, or sends every request on to <see cref="SendTo"/>.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public string? SendTo { get; set; }

        public string? Authorization { get; private set; }

        public string? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            Asked = request.RequestUri!.AbsoluteUri;
            if (SendTo is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri(SendTo) } });
            var body = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <D:multistatus xmlns:D="DAV:"><D:response><D:href>{request.RequestUri.AbsolutePath}</D:href>
                <D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response></D:multistatus>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MultiStatus) { Content = new StringContent(body, Encoding.UTF8, "application/xml") });
        }
    }
}
