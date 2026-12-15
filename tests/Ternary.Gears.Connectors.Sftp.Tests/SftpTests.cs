using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using Ternary.Data;
#if HAS_SHARED_STORAGE_CONTRACT
using Ternary.Data.Tests;
#endif
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.Sftp.Tests;

/// <summary>
/// The SSH server the tests use: an OpenSSH container (atmoz/sftp) started once for the run and
/// removed after it, with a user signing in by password or by a key made for the run, writing
/// to <c>/upload</c> (the user's home is chrooted, and isn't theirs). Without Docker, the tests
/// are skipped.
/// </summary>
public static class TestSftp
{
    private const string Image = "atmoz/sftp:alpine@sha256:a4d5c4c5d7e43148f42ff049af68258f6b0a9dadacccd279bc6ef66de5ab680d";
    private const string User = "gears";
    private const string Password = "gears-test-secret";

    /// <summary>The folder the user may write in.</summary>
    public const string Writable = "upload";

    private static readonly Lazy<Task<Server?>> Started = new(StartAsync);
    private static string? _whyNot;

    /// <summary>The server: a password sign-in and a key one, each with the host key pinned.</summary>
    public sealed record Server(SftpPasswordCredentials Password, SftpKeyCredentials Key, string HostKey);

    /// <summary>The server, skipping the test when there's none.</summary>
    public static async Task<Server> ServerAsync()
    {
        var server = await Started.Value;
        Assert.SkipWhen(server is null, $"No SFTP server: {_whyNot}");
        return server!;
    }

    /// <summary>A new folder's name, for a test of its own.</summary>
    public static string NewFolder() => "test-" + Guid.NewGuid().ToString("N")[..16];

    /// <summary>A copy of the password sign-in with other values.</summary>
    public static SftpPasswordCredentials With(SftpPasswordCredentials c, string? password = null, string? hostKey = null)
        => new() { Host = c.Host, Port = c.Port, User = c.User, Password = password ?? c.Password, HostKey = hostKey ?? c.HostKey };

    private static async Task<Server?> StartAsync()
    {
        try
        {
            using var rsa = RSA.Create(2048);
            var container = new ContainerBuilder()
                .WithImage(Image)
                .WithCommand($"{User}:{Password}:::{Writable}")
                .WithResourceMapping(Encoding.ASCII.GetBytes(OpenSshPublicKey(rsa) + "\n"), $"/home/{User}/.ssh/keys/id_rsa.pub")
                .WithPortBinding(22, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(22))
                .Build();
            await container.StartAsync();
            var password = new SftpPasswordCredentials { Host = container.Hostname, Port = container.GetMappedPublicPort(22), User = User, Password = Password };
            // The port opens a moment before sshd answers; the first test learns the host key.
            for (var tries = 0; ; tries++)
            {
                var test = await new SftpCredentialTest().TestAsync(password, null!, CancellationToken.None);
                if (test.Succeeded)
                {
                    var hostKey = test.Fill!["hostKey"];
                    password.HostKey = hostKey;
                    var key = new SftpKeyCredentials { Host = password.Host, Port = password.Port, User = User, PrivateKey = rsa.ExportRSAPrivateKeyPem(), HostKey = hostKey };
                    return new Server(password, key, hostKey);
                }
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

    /// <summary>An RSA key's public half as <c>authorized_keys</c> has it.</summary>
    private static string OpenSshPublicKey(RSA rsa)
    {
        var parameters = rsa.ExportParameters(false);
        using var blob = new MemoryStream();
        void Write(byte[] bytes)
        {
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
            blob.Write(length);
            blob.Write(bytes);
        }
        // An mpint: big-endian, with a leading zero when its top bit is set.
        byte[] Mpint(byte[] value) => value[0] >= 0x80 ? [0, .. value] : value;
        Write("ssh-rsa"u8.ToArray());
        Write(Mpint(parameters.Exponent!));
        Write(Mpint(parameters.Modulus!));
        return "ssh-rsa " + Convert.ToBase64String(blob.ToArray()) + " gears-test";
    }
}

#if HAS_SHARED_STORAGE_CONTRACT
/// <summary>The storage contract on a folder in the user's writable folder, made for each test, signed in by password.</summary>
public class SftpStorageContractTests : StorageProviderTestsBase
{
    private readonly string _folder = TestSftp.NewFolder();
    private SftpStorageProvider? _storage;

    /// <summary>The folder (made by the storage).</summary>
    protected virtual string Folder => $"{TestSftp.Writable}/{_folder}";

    /// <summary>The sign-in.</summary>
    protected virtual ISftpCredentials Credentials(TestSftp.Server server) => server.Password;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= new SftpStorageProvider(Credentials(TestSftp.ServerAsync().GetAwaiter().GetResult()),
        new SftpLocation { Folder = Folder, CreateFolder = true });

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
                var server = TestSftp.ServerAsync().GetAwaiter().GetResult();
                using var root = new SftpStorageProvider(server.Password, new SftpLocation { Folder = TestSftp.Writable });
                var top = Folder.Split('/')[1];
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

/// <summary>The storage contract two folders deep, by a full path, signed in with a key.</summary>
public class SftpKeyStorageContractTests : SftpStorageContractTests
{
    private readonly string _outer = TestSftp.NewFolder();

    /// <inheritdoc/>
    protected override string Folder => $"/{TestSftp.Writable}/{_outer}/archive/2026";

    /// <inheritdoc/>
    protected override ISftpCredentials Credentials(TestSftp.Server server) => server.Key;
}
#endif

/// <summary>The SFTP connector as Gears finds and uses it: its registry entry, the host key, storages from a Vault credential, the picker.</summary>
public class SftpConnectorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ConnectorRegistry Registry => ConnectorRegistry.FromAssemblies(typeof(SftpStorageCapability).Assembly);

    [Fact]
    public void TheRegistry_FindsTheConnector()
    {
        var connector = Registry.Find("sftp")!;

        Assert.Equal("SFTP", connector.Name);
        Assert.Equal(["sftp-key", "sftp-password"], connector.Credentials.Order(StringComparer.Ordinal));
        Assert.Equal(["Sftp"], connector.Storages);
        Assert.Equal(["sftp.folders"], connector.Options);
        Assert.Equal("sftp-password,sftp-key", Registry.StorageKind("Sftp")!.Credentials);
        Assert.True(Registry.Shape("sftp-key")!.Fields.Single(f => f.Name == "privateKey").Secret);
        Assert.False(Registry.Shape("sftp-password")!.Fields.Single(f => f.Name == "hostKey").Required);
        // One test, of the interface, tests both shapes.
        Assert.True(Registry.HasTest("sftp-password"));
        Assert.True(Registry.HasTest("sftp-key"));
    }

    [Theory]
    [InlineData("", "/home/gears", "/home/gears")]
    [InlineData("upload/2026", "/home/gears", "/home/gears/upload/2026")]
    [InlineData(@"upload\2026\", "/", "/upload/2026")]
    [InlineData("/srv/files", "/home/gears", "/srv/files")]
    [InlineData("/", "/home/gears", "/")]
    public void AFolder_IsInTheHome_UnlessItsAFullPath(string folder, string home, string path)
        => Assert.Equal(path, SftpLocation.FolderPath(folder, home));

    [Fact]
    public void AFolderWithDots_IsRefused() => Assert.Throws<FileStorageException>(() => SftpLocation.FolderPath("upload/../etc", "/home/gears"));

    [Fact]
    public void AKeyPastedOnOneLine_GetsItsLinesBack()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportRSAPrivateKeyPem();

        var mended = SftpConnection.PrivateKeyText(pem.Replace("\n", ""));

        Assert.Equal(pem.Replace("\n", ""), mended.Replace("\n", ""));
        Assert.StartsWith("-----BEGIN RSA PRIVATE KEY-----\n", mended);
        Assert.All(mended.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.True(line.Length <= 64 || line.StartsWith("-----")));
        Assert.Equal(pem.Trim() + "\n", SftpConnection.PrivateKeyText(pem));
    }

    [Theory]
    [InlineData("SHA256:abc=", "SHA256:abc")]
    [InlineData("abc", "SHA256:abc")]
    [InlineData(" sha256:abc ", "SHA256:abc")]
    [InlineData("", null)]
    public void Fingerprints_AreReadAsOpenSshShowsThem(string text, string? fingerprint) => Assert.Equal(fingerprint, SftpConnection.Fingerprint(text));

    [Fact]
    public async Task TheTest_LearnsTheHostKey_ThenHoldsTheServerToIt()
    {
        var server = await TestSftp.ServerAsync();
        var test = new SftpCredentialTest();

        var first = await test.TestAsync(TestSftp.With(server.Password, hostKey: ""), null!, Token);
        var pinned = await test.TestAsync(server.Password, null!, Token);
        var other = await test.TestAsync(TestSftp.With(server.Password, hostKey: "SHA256:AnotherServersKeyAltogether"), null!, Token);
        var wrong = await test.TestAsync(TestSftp.With(server.Password, password: "wrong"), null!, Token);
        var key = await test.TestAsync(server.Key, null!, Token);
        var oneLine = await test.TestAsync(new SftpKeyCredentials
        {
            Host = server.Key.Host, Port = server.Key.Port, User = server.Key.User, PrivateKey = server.Key.PrivateKey.Replace("\n", ""), HostKey = server.HostKey
        }, null!, Token);

        Assert.True(first.Succeeded, first.Message);
        Assert.Equal(server.HostKey, first.Fill!["hostKey"]);
        Assert.Contains(server.HostKey, first.Message);
        Assert.StartsWith("SHA256:", server.HostKey);
        Assert.True(pinned.Succeeded, pinned.Message);
        Assert.Null(pinned.Fill);
        Assert.False(other.Succeeded);
        Assert.Contains($"host key is {server.HostKey}, not the SHA256:AnotherServersKeyAltogether", other.Message);
        Assert.False(wrong.Succeeded);
        Assert.EndsWith("refused gears's password.", wrong.Message);
        Assert.True(key.Succeeded, key.Message);
        Assert.True(oneLine.Succeeded, oneLine.Message);
    }

    [Fact]
    public async Task AStorage_NeedsTheHostKey_AndIsMadeFromItsLocation_AndAVaultCredential()
    {
        var server = await TestSftp.ServerAsync();
        var folder = TestSftp.NewFolder();
        using var unpinned = new SftpStorageProvider(TestSftp.With(server.Password, hostKey: ""), new SftpLocation { Folder = TestSftp.Writable });
        Assert.Contains("has no host key", (await Assert.ThrowsAsync<FileStorageException>(() => unpinned.ListAsync(null, null, 10, Token))).Message);
        using var missing = new SftpStorageProvider(server.Password, new SftpLocation { Folder = $"{TestSftp.Writable}/{folder}" });
        Assert.StartsWith("There's no folder", (await Assert.ThrowsAsync<FileStorageException>(() => missing.ListAsync(null, null, 10, Token))).Message);

        using var services = ConnectorTestKit.Services(new MemorySecrets().SetCredential("files", server.Key));
        try
        {
            Assert.True(await Registry.CreateLocationAsync("Sftp", new JsonObject { ["folder"] = $"{TestSftp.Writable}/{folder}/inner" }, "files", services, Token));
            Assert.False(await Registry.CreateLocationAsync("Sftp", new JsonObject { ["folder"] = $"{TestSftp.Writable}/{folder}/inner" }, "files", services, Token));
            var storage = Registry.CreateStorage("Sftp", new JsonObject { ["folder"] = $"{TestSftp.Writable}/{folder}" }, "files", services);
            using (storage as IDisposable)
            {
                var entry = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
                Assert.Equal("/a.txt", entry.Id);
                Assert.Equal(["a.txt", "inner"], (await storage.ListAsync(null, null, 10, Token)).Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
            }
            var top = await Registry.OptionsAsync("sftp.folders", new OptionsRequest(new JsonObject { ["credential"] = "files" }, "up"), services, Token);
            Assert.Equal([TestSftp.Writable], top.Items.Select(i => i.Value));
            var inside = await Registry.OptionsAsync("sftp.folders", new OptionsRequest(new JsonObject { ["credential"] = "files" }, $"/{TestSftp.Writable}/{folder}/in"), services, Token);
            Assert.Equal([$"/{TestSftp.Writable}/{folder}/inner"], inside.Items.Select(i => i.Value));
            var tested = await Registry.TestStorageAsync("Sftp", new JsonObject { ["folder"] = $"{TestSftp.Writable}/{folder}" }, "files", services, Token);
            Assert.True(tested.Succeeded, tested.Message);
        }
        finally
        {
            using var root = new SftpStorageProvider(server.Password, new SftpLocation { Folder = TestSftp.Writable });
            if (await root.GetAsync("/" + folder, Token) is { } made)
                await root.DeleteAsync(made, Token);
        }
    }
}
