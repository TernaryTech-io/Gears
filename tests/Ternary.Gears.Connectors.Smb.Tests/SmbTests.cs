using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using Ternary.Data;
#if HAS_SHARED_STORAGE_CONTRACT
using Ternary.Data.Tests;
#endif
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.Smb.Tests;

/// <summary>
/// The SMB server the tests use: <c>TERNARY_SMB</c> (<c>server|port|share|user|password</c>), or
/// a Samba container started once for the run and removed after it. Without either, the tests
/// are skipped.
/// </summary>
public static class TestSmb
{
    private const string Image = "dockurr/samba:4.23.10";
    private const string ShareName = "gears";
    private const string User = "gears";
    private const string Password = "gears-test-secret";

    private static readonly Lazy<Task<(SmbCredentials Credentials, string Share)?>> Server = new(StartAsync);
    private static string? _whyNot;

    /// <summary>An account on the server and its share, skipping the test when there's none.</summary>
    public static async Task<(SmbCredentials Credentials, string Share)> ServerAsync()
    {
        var server = await Server.Value;
        Assert.SkipWhen(server is null, $"No SMB server: {_whyNot}");
        return server!.Value;
    }

    /// <summary>A new folder's name, for a test of its own.</summary>
    public static string NewFolder() => "test-" + Guid.NewGuid().ToString("N")[..16];

    private static async Task<(SmbCredentials, string)?> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("TERNARY_SMB") is { Length: > 0 } given)
        {
            var parts = given.Split('|');
            return (new SmbCredentials { Server = parts[0], Port = int.Parse(parts[1]), User = parts[3], Password = parts[4] }, parts[2]);
        }
        try
        {
            var container = new ContainerBuilder()
                .WithImage(Image)
                .WithEnvironment("NAME", ShareName)
                .WithEnvironment("USER", User)
                .WithEnvironment("PASS", Password)
                .WithPortBinding(445, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(445))
                .Build();
            await container.StartAsync();
            var credentials = new SmbCredentials { Server = container.Hostname, Port = container.GetMappedPublicPort(445), User = User, Password = Password };
            // The port opens a moment before Samba signs anyone in.
            for (var tries = 0; ; tries++)
            {
                var test = await new SmbCredentialTest().TestAsync(credentials, null!, CancellationToken.None);
                if (test.Succeeded)
                    return (credentials, ShareName);
                if (tries >= 30)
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
/// <summary>The storage contract on a folder of a Samba share, made for each test.</summary>
public class SmbStorageContractTests : StorageProviderTestsBase
{
    private readonly string _folder = TestSmb.NewFolder();
    private SmbStorageProvider? _storage;

    /// <summary>The folder in the share the storage keeps to (made by the storage).</summary>
    protected virtual string Folder => _folder;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    /// <inheritdoc/>
    protected override string UnknownId => "/nothing-here.bin";

    private SmbStorageProvider Make()
    {
        var (credentials, share) = TestSmb.ServerAsync().GetAwaiter().GetResult();
        return new SmbStorageProvider(credentials, new SmbLocation { Share = share, Folder = Folder, CreateFolder = true });
    }

    [Fact]
    public async Task ALargeWrite_GoesInTheServersChunks_AndReadsBack()
    {
        var content = Content(9 * 1024 * 1024 + 17, 9);

        var entry = await Storage.WriteAsync(null, "large.bin", new ForwardOnlyStream(content), null, Token);

        Assert.Equal(content.Length, entry.Size);
        Assert.Equal(content, await Read(entry));
        Assert.Equal(StorageHash.Sha256, entry.Hash!.Algorithm);
    }

    [Fact]
    public async Task Listings_LeaveOutWritesInProgress_AndCaseOnlyRenamesWork()
    {
        var entry = await Write(Content(10), "Report.txt");

        var renamed = await Storage.MoveAsync(entry, null, "report.txt", Token);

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
                var (credentials, share) = TestSmb.ServerAsync().GetAwaiter().GetResult();
                using var root = new SmbStorageProvider(credentials, new SmbLocation { Share = share });
                var folder = root.GetAsync("/" + Folder.Split('/')[0]).GetAwaiter().GetResult();
                if (folder is not null)
                    root.DeleteAsync(folder).GetAwaiter().GetResult();
            }
            catch (FileStorageException)
            {
            }
            _storage.Dispose();
        }
        base.Dispose();
    }
}

/// <summary>The storage contract on a folder two deep.</summary>
public class SmbNestedStorageContractTests : SmbStorageContractTests
{
    private readonly string _outer = TestSmb.NewFolder();

    /// <inheritdoc/>
    protected override string Folder => _outer + "/archive/2026";
}
#endif

/// <summary>The SMB connector as Gears finds and uses it: its registry entry, storages from a Vault credential, the pickers, the credential test.</summary>
public class SmbConnectorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ConnectorRegistry Registry => ConnectorRegistry.FromAssemblies(typeof(SmbStorageCapability).Assembly);

    [Fact]
    public void TheRegistry_FindsTheConnector()
    {
        var connector = Registry.Find("smb")!;

        Assert.Equal("SMB", connector.Name);
        Assert.Equal(["smb"], connector.Credentials);
        Assert.Equal(["Smb"], connector.Storages);
        Assert.Equal(["smb.folders", "smb.shares"], connector.Options.Order(StringComparer.Ordinal));
        var kind = Registry.StorageKind("Smb")!;
        Assert.Equal("smb", kind.Credentials);
        Assert.Equal("smb.shares", kind.Settings.Single(f => f.Name == "share").Source);
        Assert.Equal("smb.folders", kind.Settings.Single(f => f.Name == "folder").Source);
        Assert.True(Registry.Shape("smb")!.Fields.Single(f => f.Name == "password").Secret);
    }

    [Theory]
    [InlineData("shares", "shares")]
    [InlineData(@"\\192.168.1.134\shares", "shares")]
    [InlineData("//nas/shares/", "shares")]
    public void AShare_IsItsName(string typed, string name) => Assert.Equal(name, SmbLocation.ShareName(typed));

    [Fact]
    public void AFolder_IsItsNames_EitherSlash()
    {
        Assert.Equal(["Invoices", "2026"], SmbLocation.FolderSegments(@"/Invoices\2026/"));
        Assert.Empty(SmbLocation.FolderSegments(""));
        Assert.Throws<FileStorageException>(() => SmbLocation.FolderSegments("a/../b"));
    }

    [Fact]
    public async Task AStorage_IsMadeFromItsLocation_AndAVaultCredential_AndThePickersSeeIt()
    {
        var (credentials, share) = await TestSmb.ServerAsync();
        var folder = TestSmb.NewFolder();
        using var services = ConnectorTestKit.Services(new MemorySecrets().SetCredential("nas", credentials));
        var storage = Registry.CreateStorage("Smb", new JsonObject { ["share"] = share, ["folder"] = folder, ["createFolder"] = true }, "nas", services);
        try
        {
            var entry = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
            await storage.CreateFolderAsync(null, "Invoices", Token);

            Assert.Equal("/a.txt", entry.Id);
            var shares = await Registry.OptionsAsync("smb.shares", new OptionsRequest(new JsonObject { ["credential"] = "nas" }), services, Token);
            Assert.Contains(shares.Items, i => i.Value == share);
            var top = await Registry.OptionsAsync("smb.folders", new OptionsRequest(new JsonObject { ["credential"] = "nas", ["share"] = share }, folder[..10]), services, Token);
            Assert.Equal([folder], top.Items.Select(i => i.Value));
            var inside = await Registry.OptionsAsync("smb.folders", new OptionsRequest(new JsonObject { ["credential"] = "nas", ["share"] = share }, folder + "/inv"), services, Token);
            Assert.Equal([folder + "/Invoices"], inside.Items.Select(i => i.Value));
            var tested = await Registry.TestStorageAsync("Smb", new JsonObject { ["share"] = share, ["folder"] = folder }, "nas", services, Token);
            Assert.True(tested.Succeeded, tested.Message);
        }
        finally
        {
            await DeleteAsync(credentials, share, folder);
            (storage as IDisposable)?.Dispose();
        }
    }

    [Fact]
    public async Task TheCredentialTest_SignsIn_OrSaysWhyNot()
    {
        var (credentials, share) = await TestSmb.ServerAsync();
        var test = new SmbCredentialTest();

        var good = await test.TestAsync(credentials, null!, Token);
        var bad = await test.TestAsync(new SmbCredentials { Server = credentials.Server, Port = credentials.Port, User = credentials.User, Password = "wrong" }, null!, Token);
        var nowhere = await test.TestAsync(new SmbCredentials { Server = credentials.Server, Port = 1, User = credentials.User, Password = "wrong" }, null!, Token);

        Assert.True(good.Succeeded, good.Message);
        Assert.Contains(share, good.Message);
        Assert.False(bad.Succeeded);
        Assert.EndsWith("refused the user name or password.", bad.Message);
        Assert.False(nowhere.Succeeded);
        Assert.Contains("couldn't be reached on port 1", nowhere.Message);
    }

    [Fact]
    public async Task AMissingShareOrFolder_IsSaidSo_AndMakingTheLocation_MakesTheFolder()
    {
        var (credentials, share) = await TestSmb.ServerAsync();
        var folder = TestSmb.NewFolder();
        using var services = ConnectorTestKit.Services(new MemorySecrets().SetCredential("nas", credentials));

        using var noShare = new SmbStorageProvider(credentials, new SmbLocation { Share = "nothing-here" });
        Assert.StartsWith($"{credentials.Server} has no share nothing-here", (await Assert.ThrowsAsync<FileStorageException>(() => noShare.ListAsync(null, null, 10, Token))).Message);
        using var noFolder = new SmbStorageProvider(credentials, new SmbLocation { Share = share, Folder = folder });
        Assert.StartsWith("There's no folder", (await Assert.ThrowsAsync<FileStorageException>(() => noFolder.ListAsync(null, null, 10, Token))).Message);
        try
        {
            Assert.True(await Registry.CreateLocationAsync("Smb", new JsonObject { ["share"] = share, ["folder"] = folder + "/inner" }, "nas", services, Token));
            Assert.False(await Registry.CreateLocationAsync("Smb", new JsonObject { ["share"] = share, ["folder"] = folder + "/inner" }, "nas", services, Token));
            using var made = new SmbStorageProvider(credentials, new SmbLocation { Share = share, Folder = folder + "/inner" });
            Assert.Empty((await made.ListAsync(null, null, 10, Token)).Entries);
        }
        finally
        {
            await DeleteAsync(credentials, share, folder);
        }
    }

    private static async Task DeleteAsync(SmbCredentials credentials, string share, string folder)
    {
        using var root = new SmbStorageProvider(credentials, new SmbLocation { Share = share });
        if (await root.GetAsync("/" + folder) is { } made)
            await root.DeleteAsync(made);
    }
}
