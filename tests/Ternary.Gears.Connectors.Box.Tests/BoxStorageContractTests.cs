#if HAS_SHARED_STORAGE_CONTRACT
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Tests;
using Ternary.Gears.Connectors.Box.Testing;
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.Box.Tests;

/// <summary>The storage contract on a folder shared with an app's service account, in the fake Box.</summary>
public class BoxStorageContractTests : StorageProviderTestsBase
{
    private readonly FakeBox _box = new();
    private readonly ServiceProvider _services;
    private BoxStorageProvider? _storage;

    public BoxStorageContractTests()
    {
        _services = ConnectorTestKit.Services(new MemorySecrets(), s => s.AddSingleton<HttpMessageHandler>(_box));
    }

    /// <summary>The fake Box.</summary>
    protected FakeBox Box => _box;

    /// <summary>The account the storage acts as: the app's service account.</summary>
    protected string? Account { get; set; }

    /// <summary>The credential the storage signs in with.</summary>
    protected virtual IBoxCredentials Credentials()
    {
        Account = _box.AddApp("gears-app", "s3cret");
        return new BoxAppCredentials
        {
            ClientId = "gears-app", ClientSecret = "s3cret", SubjectId = FakeBox.Enterprise,
            TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl
        };
    }

    /// <summary>The storage's location, made in the fake: someone's folder, shared with the service account.</summary>
    protected virtual BoxLocation Location()
    {
        var folder = _box.AddFolder(FakeBox.AllFiles, "Gears", _box.AddUser("Sam", "sam@example.test"));
        _box.Share(folder, Account!);
        return new BoxLocation { Folder = folder };
    }

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    private BoxStorageProvider Make()
    {
        var credentials = Credentials();
        return new BoxStorageProvider(BoxClient.For(credentials, _services), Location());
    }

    /// <inheritdoc/>
    protected override string UnknownId => "987654321987";

    [Fact]
    public async Task ALargeWrite_GoesInAnUploadSession_WhetherItsLengthIsKnownOrNot()
    {
        var content = Content((int)BoxClient.SessionThreshold + 17, 9);

        var piped = await Storage.WriteAsync(null, "piped.bin", new ForwardOnlyStream(content), null, Token);
        var known = await Storage.WriteAsync(null, "known.bin", new ForwardOnlyStream(content), new StorageWriteOptions { Length = content.Length }, Token);

        Assert.Equal(content.Length, piped.Size);
        Assert.Equal(content, await Read(piped));
        Assert.Equal(content, await Read(known));
        // Three parts each, and each commit asked again once while Box put the parts together.
        Assert.Equal(6, Box.Requests.Count(r => r.StartsWith("PUT /api/2.0/files/upload_sessions/", StringComparison.Ordinal)));
        Assert.Equal(4, Box.Requests.Count(r => r.EndsWith("/commit", StringComparison.Ordinal)));
        Assert.Equal(0, Box.OpenSessions);
    }

    [Fact]
    public async Task ALargeWriteOfTheWrongLength_AbandonsItsSession()
    {
        var content = Content((int)BoxClient.SessionThreshold + 10, 4);

        await Assert.ThrowsAsync<FileStorageException>(() => Storage.WriteAsync(null, "short.bin", new MemoryStream(content),
            new StorageWriteOptions { Length = content.Length + 1 }, Token));

        Assert.Contains(Box.Requests, r => r.StartsWith("DELETE /api/2.0/files/upload_sessions/", StringComparison.Ordinal));
        Assert.Equal(0, Box.OpenSessions);
        Assert.Empty(await ListAll());
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _storage?.Dispose();
        _services.Dispose();
        _box.Dispose();
        base.Dispose();
    }
}

/// <summary>The storage contract on the whole of a person's All Files, through a sign-in, in the fake Box.</summary>
public class AllFilesStorageContractTests : BoxStorageContractTests
{
    private string? _person;

    /// <inheritdoc/>
    protected override IBoxCredentials Credentials()
    {
        _person ??= Box.AddUser("Pat", "pat@example.test");
        var (access, refresh) = Box.SignIn("client", _person);
        return new BoxSignInCredentials
        {
            ClientId = "client", ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl,
            Token = new OAuth2Token(access, "Bearer", DateTimeOffset.UtcNow.AddHours(1), refresh, null, DateTimeOffset.UtcNow)
        };
    }

    /// <inheritdoc/>
    protected override BoxLocation Location() => new();
}

/// <summary>
/// The storage contract against a real Box enterprise: <c>GEARS_BOX</c> names a JSON file with an
/// app's <c>clientId</c> and <c>clientSecret</c> (Client Credentials Grant), the
/// <c>enterpriseId</c>, and the <c>folder</c> (an id shared with the app's service account) the
/// tests work in. Each test makes a folder of its own there and deletes it after. Without it, the
/// tests are skipped.
/// </summary>
public class RealBoxStorageContractTests : StorageProviderTestsBase
{
    private readonly ServiceProvider _services = ConnectorTestKit.Services(new MemorySecrets());
    private BoxStorageProvider? _storage;
    private BoxClient? _client;
    private BoxItem? _folder;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    /// <inheritdoc/>
    protected override string UnknownId => "987654321987";

    private BoxStorageProvider Make()
    {
        var path = Environment.GetEnvironmentVariable("GEARS_BOX");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(path) || !File.Exists(path), "No Box test enterprise: set GEARS_BOX.");
        using var settings = JsonDocument.Parse(File.ReadAllText(path!));
        var root = settings.RootElement;
        var credentials = new BoxAppCredentials
        {
            ClientId = root.GetProperty("clientId").GetString()!, ClientSecret = root.GetProperty("clientSecret").GetString()!,
            SubjectId = root.GetProperty("enterpriseId").GetString()!
        };
        _client = BoxClient.For(credentials, _services);
        _folder = _client.CreateFolderAsync(root.GetProperty("folder").GetString()!, $"gears-test-{Guid.NewGuid():N}", Token).GetAwaiter().GetResult();
        return new BoxStorageProvider(BoxClient.For(credentials, _services), new BoxLocation { Folder = _folder.Id, DeletePermanently = true });
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (_client != null && _folder != null)
            _client.DeleteAsync(_folder, forGood: true).GetAwaiter().GetResult();
        _client?.Dispose();
        _storage?.Dispose();
        _services.Dispose();
        base.Dispose();
    }
}
#endif
