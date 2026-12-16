using System.Net;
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
/// run and removed after it, serving <c>/dav/</c> to a user signing in with a password. Without
/// Docker, the tests are skipped.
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
        """;

    private static readonly Lazy<Task<WebDavBasicCredentials?>> Started = new(StartAsync);
    private static string? _whyNot;

    /// <summary>The server's sign-in: <c>/dav/</c>, by password.</summary>
    public static async Task<WebDavBasicCredentials> ServerAsync()
    {
        var server = await Started.Value;
        Assert.SkipWhen(server is null, $"No WebDAV server: {_whyNot}");
        return server!;
    }

    /// <summary>A new folder's name, for a test of its own.</summary>
    public static string NewFolder() => "test-" + Guid.NewGuid().ToString("N")[..16];

    /// <summary>A copy of the sign-in with other values.</summary>
    public static WebDavBasicCredentials With(WebDavBasicCredentials c, string? address = null, string? password = null)
        => new() { Address = address ?? c.Address, User = c.User, Password = password ?? c.Password };

    private static async Task<WebDavBasicCredentials?> StartAsync()
    {
        try
        {
            var container = new ContainerBuilder()
                .WithImage(Image)
                .WithResourceMapping(Encoding.ASCII.GetBytes(Config.Replace("\r\n", "\n") + "\n"), "/usr/local/apache2/conf/dav.conf")
                .WithEntrypoint("sh", "-c")
                .WithCommand("echo 'Include conf/dav.conf' >> conf/httpd.conf && mkdir -p var dav && chown www-data var dav "
                    + $"&& htpasswd -cb user.passwd {User} {Password} && exec httpd-foreground")
                .WithPortBinding(80, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(80))
                .Build();
            await container.StartAsync();
            var credentials = new WebDavBasicCredentials { Address = $"http://{container.Hostname}:{container.GetMappedPublicPort(80)}/dav/", User = User, Password = Password };
            for (var tries = 0; ; tries++)
            {
                var test = await new WebDavCredentialTest().TestAsync(credentials, null!, CancellationToken.None);
                if (test.Succeeded)
                    return credentials;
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
    protected override IStorageProvider Storage => _storage ??= new WebDavStorageProvider(TestWebDav.ServerAsync().GetAwaiter().GetResult(),
        new WebDavLocation { Folder = Folder, CreateFolder = true });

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
