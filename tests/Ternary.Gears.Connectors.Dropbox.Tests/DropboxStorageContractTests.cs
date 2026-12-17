#if HAS_SHARED_STORAGE_CONTRACT
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Tests;
using Ternary.Gears.Connectors.Dropbox.Testing;
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.Dropbox.Tests;

/// <summary>The storage contract on a folder of a person's own Dropbox, in the fake Dropbox.</summary>
public class DropboxStorageContractTests : StorageProviderTestsBase
{
    private readonly FakeDropbox _dropbox = new();
    private readonly ServiceProvider _services;
    private DropboxStorageProvider? _storage;

    public DropboxStorageContractTests()
    {
        _services = ConnectorTestKit.Services(new MemorySecrets(), s => s.AddSingleton<HttpMessageHandler>(_dropbox));
    }

    /// <summary>The fake Dropbox.</summary>
    protected FakeDropbox Dropbox => _dropbox;

    /// <summary>The signed-in account.</summary>
    protected string? Account { get; set; }

    /// <summary>The account the storage signs in as, made in the fake.</summary>
    protected virtual string MakeAccount() => _dropbox.AddAccount("pat@example.test", "Pat");

    /// <summary>The storage's location, made in the fake.</summary>
    protected virtual DropboxLocation Location() => new() { Folder = _dropbox.AddFolder(_dropbox.Home(Account!), "/Gears") };

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    private DropboxStorageProvider Make()
    {
        Account = MakeAccount();
        var (access, refresh) = _dropbox.SignIn("app-key", Account);
        var credentials = new DropboxSignInCredentials
        {
            ClientId = "app-key", ApiUrl = FakeDropbox.ApiUrl, ContentUrl = FakeDropbox.ContentUrl, TokenUrl = FakeDropbox.TokenUrl,
            Token = new OAuth2Token(access, "bearer", DateTimeOffset.UtcNow.AddHours(4), refresh, null, DateTimeOffset.UtcNow)
        };
        return new DropboxStorageProvider(DropboxClient.For(credentials, _services), Location());
    }

    /// <inheritdoc/>
    protected override string UnknownId => "id:nothingHereAtAll";

    [Theory]
    [InlineData(2 * DropboxClient.ChunkSize + 17, 1)]
    [InlineData(2 * DropboxClient.ChunkSize, 1)]
    [InlineData(DropboxClient.SimpleUploadLimit + 1, 0)]
    public async Task ALargeWrite_GoesInAnUploadSession_WhetherItsLengthIsKnownOrNot(int size, int appends)
    {
        var content = Content(size, 9);

        var piped = await Storage.WriteAsync(null, "piped.bin", new ForwardOnlyStream(content), null, Token);
        var known = await Storage.WriteAsync(null, "known.bin", new ForwardOnlyStream(content), new StorageWriteOptions { Length = content.Length }, Token);

        Assert.Equal(content.Length, piped.Size);
        Assert.Equal(FakeDropbox.Hash(content), piped.Hash!.Value);
        Assert.Equal(content, await Read(piped));
        Assert.Equal(content, await Read(known));
        Assert.Equal(2, Dropbox.Requests.Count(r => r == "POST /2/files/upload_session/start"));
        Assert.Equal(2 * appends, Dropbox.Requests.Count(r => r == "POST /2/files/upload_session/append_v2"));
        Assert.Equal(2, Dropbox.Requests.Count(r => r == "POST /2/files/upload_session/finish"));
        Assert.Equal(0, Dropbox.OpenSessions);
    }

    [Fact]
    public async Task ALargeWriteOfTheWrongLength_IsntFinished()
    {
        var content = Content(DropboxClient.ChunkSize + 10, 4);

        await Assert.ThrowsAsync<FileStorageException>(() => Storage.WriteAsync(null, "short.bin", new MemoryStream(content),
            new StorageWriteOptions { Length = content.Length + 1 }, Token));
        await Assert.ThrowsAsync<FileStorageException>(() => Storage.WriteAsync(null, "long.bin", new MemoryStream(content),
            new StorageWriteOptions { Length = content.Length - 1 }, Token));

        Assert.DoesNotContain(Dropbox.Requests, r => r.EndsWith("/finish", StringComparison.Ordinal));
        Assert.Empty(await ListAll());
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _storage?.Dispose();
        _services.Dispose();
        _dropbox.Dispose();
        base.Dispose();
    }
}

/// <summary>The storage contract on all of a team space, in the fake Dropbox.</summary>
public class TeamSpaceStorageContractTests : DropboxStorageContractTests
{
    /// <inheritdoc/>
    protected override string MakeAccount() => Dropbox.AddAccount("sam@example.test", "Sam", Dropbox.AddTeam());

    /// <inheritdoc/>
    protected override DropboxLocation Location() => new() { Space = DropboxSpace.Team };
}

/// <summary>
/// The storage contract against a real Dropbox: <c>GEARS_DROPBOX</c> names a JSON file with an
/// app's <c>clientId</c> (its key; and <c>clientSecret</c>, unless the refresh token came with
/// PKCE), a <c>refreshToken</c>, and the <c>folder</c> (a path) the tests work in. Each test makes
/// a folder of its own there and deletes it after. Without it, the tests are skipped.
/// </summary>
public class RealDropboxStorageContractTests : StorageProviderTestsBase
{
    private readonly ServiceProvider _services = ConnectorTestKit.Services(new MemorySecrets());
    private DropboxStorageProvider? _storage;
    private DropboxClient? _client;
    private string? _folder;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    /// <inheritdoc/>
    protected override string UnknownId => "id:nothingHereAtAll";

    private DropboxStorageProvider Make()
    {
        var path = Environment.GetEnvironmentVariable("GEARS_DROPBOX");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(path) || !File.Exists(path), "No Dropbox test account: set GEARS_DROPBOX.");
        using var settings = JsonDocument.Parse(File.ReadAllText(path!));
        var root = settings.RootElement;
        var credentials = new DropboxSignInCredentials
        {
            ClientId = root.GetProperty("clientId").GetString()!,
            ClientSecret = root.TryGetProperty("clientSecret", out var secret) ? secret.GetString()! : ""
        };
        using (var http = new HttpClient())
            credentials.Token = OAuth2.RefreshAsync(http, credentials,
                new OAuth2Token("", "bearer", DateTimeOffset.MinValue, root.GetProperty("refreshToken").GetString()!, null, DateTimeOffset.MinValue), token: Token).GetAwaiter().GetResult();
        _client = DropboxClient.For(credentials, _services);
        _folder = _client.CreateFolderAsync($"{root.GetProperty("folder").GetString()!.TrimEnd('/')}/gears-test-{Guid.NewGuid():N}", Token).GetAwaiter().GetResult().Id;
        return new DropboxStorageProvider(DropboxClient.For(credentials, _services), new DropboxLocation { Folder = _folder! });
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (_client != null && _folder != null)
            _client.DeleteAsync(_folder).GetAwaiter().GetResult();
        _client?.Dispose();
        _storage?.Dispose();
        _services.Dispose();
        base.Dispose();
    }
}
#endif
