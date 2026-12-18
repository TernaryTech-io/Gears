#if HAS_SHARED_STORAGE_CONTRACT
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Tests;
using Ternary.Gears.Connectors.Microsoft365.Testing;
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.Microsoft365.Tests;

/// <summary>The storage contract on a folder of a SharePoint library, through an app, in the fake Graph.</summary>
public class GraphStorageContractTests : StorageProviderTestsBase
{
    private readonly FakeMicrosoftGraph _graph = new();
    private readonly ServiceProvider _services;
    private GraphStorageProvider? _storage;

    public GraphStorageContractTests()
    {
        _graph.AddApp("gears-app", "s3cret");
        _services = ConnectorTestKit.Services(new MemorySecrets(), s => s.AddSingleton<HttpMessageHandler>(_graph));
    }

    /// <summary>The fake Graph.</summary>
    protected FakeMicrosoftGraph Graph => _graph;

    /// <summary>The credential the storage signs in with.</summary>
    protected virtual IMicrosoftCredentials Credentials() => new MicrosoftAppCredentials
    {
        Tenant = FakeMicrosoftGraph.Tenant, ClientId = "gears-app", ClientSecret = "s3cret",
        LoginUrl = FakeMicrosoftGraph.LoginUrl, ApiUrl = FakeMicrosoftGraph.ApiUrl
    };

    /// <summary>The storage's location, made in the fake.</summary>
    protected virtual GraphLocation Location()
    {
        var site = _graph.AddSite("Team");
        var documents = _graph.Documents(site);
        return new GraphLocation { Site = site, Folder = _graph.AddFolder(_graph.Root(documents), "Gears") };
    }

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= new GraphStorageProvider(GraphClient.For(Credentials(), _services), Location(), true);

    /// <inheritdoc/>
    protected override string UnknownId => "01NOTHINGHEREATALLINTHISFAKEGRAPH";

    [Fact]
    public async Task ALargeWrite_GoesInParts_WhetherItsLengthIsKnownOrNot()
    {
        var content = Content(2 * GraphClient.UploadChunk + 17, 9);

        var piped = await Storage.WriteAsync(null, "piped.bin", new ForwardOnlyStream(content), null, Token);
        var known = await Storage.WriteAsync(null, "known.bin", new ForwardOnlyStream(content), new StorageWriteOptions { Length = content.Length }, Token);

        Assert.Equal(content.Length, piped.Size);
        Assert.Equal(content, await Read(piped));
        Assert.Equal(content, await Read(known));
        Assert.Equal(6, Graph.Requests.Count(r => r.StartsWith("PUT /upload/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ALargeWriteOfTheWrongLength_AbandonsItsSession()
    {
        var content = Content(GraphClient.SimpleUploadLimit + 10, 4);

        await Assert.ThrowsAsync<FileStorageException>(() => Storage.WriteAsync(null, "short.bin", new MemoryStream(content),
            new StorageWriteOptions { Length = content.Length + 1 }, Token));

        Assert.Contains(Graph.Requests, r => r.StartsWith("DELETE /upload/", StringComparison.Ordinal));
        Assert.Empty(await ListAll());
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _storage?.Dispose();
        _services.Dispose();
        _graph.Dispose();
        base.Dispose();
    }
}

/// <summary>The storage contract on the whole of a personal OneDrive (which gives SHA-256s, so whole reads are checked), through a sign-in, in the fake Graph.</summary>
public class OneDriveStorageContractTests : GraphStorageContractTests
{
    private string? _user;

    /// <inheritdoc/>
    protected override IMicrosoftCredentials Credentials()
    {
        Graph.AcceptToken("person-token");
        return new MicrosoftSignInCredentials
        {
            ClientId = "client", ApiUrl = FakeMicrosoftGraph.ApiUrl,
            Token = new OAuth2Token("person-token", "Bearer", DateTimeOffset.UtcNow.AddHours(1), "refresh", null, DateTimeOffset.UtcNow)
        };
    }

    /// <inheritdoc/>
    protected override GraphLocation Location()
    {
        _user = "pat@outlook.test";
        Graph.AddUser(_user, personal: true);
        return new GraphLocation { Where = MicrosoftDriveSource.OneDrive, User = _user };
    }
}

/// <summary>
/// The storage contract against a real tenant: <c>GEARS_MICROSOFT_365</c> names a JSON file with
/// an app's <c>tenant</c>, <c>clientId</c> and <c>clientSecret</c>, the <c>site</c> (an address or
/// id) and the <c>folder</c> (an id in its Documents library) the tests work in. Each test makes a
/// folder of its own there and deletes it after. Without it, the tests are skipped.
/// </summary>
public class RealGraphStorageContractTests : StorageProviderTestsBase
{
    private readonly ServiceProvider _services = ConnectorTestKit.Services(new MemorySecrets());
    private GraphStorageProvider? _storage;
    private GraphClient? _client;
    private string? _drive;
    private string? _folder;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    /// <inheritdoc/>
    protected override string UnknownId => "01NOTHINGHEREATALLINTHISTENANTSDRIVE";

    private GraphStorageProvider Make()
    {
        var path = Environment.GetEnvironmentVariable("GEARS_MICROSOFT_365");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(path) || !File.Exists(path), "No Microsoft 365 test tenant: set GEARS_MICROSOFT_365.");
        using var settings = JsonDocument.Parse(File.ReadAllText(path!));
        var root = settings.RootElement;
        var credentials = new MicrosoftAppCredentials
        {
            Tenant = root.GetProperty("tenant").GetString()!, ClientId = root.GetProperty("clientId").GetString()!, ClientSecret = root.GetProperty("clientSecret").GetString()!
        };
        var site = root.GetProperty("site").GetString()!;
        _client = GraphClient.For(credentials, _services);
        var found = _client.SiteAsync(site, Token).GetAwaiter().GetResult() ?? throw new InvalidOperationException($"No site {site}.");
        _drive = _client.DefaultDriveAsync($"sites/{found.Id}", Token).GetAwaiter().GetResult()!.Id;
        _folder = _client.CreateFolderAsync(_drive, root.GetProperty("folder").GetString()!, $"gears-test-{Guid.NewGuid():N}", Token).GetAwaiter().GetResult().Id;
        return new GraphStorageProvider(GraphClient.For(credentials, _services), new GraphLocation { Site = found.Id, Drive = _drive, Folder = _folder, DeletePermanently = true }, true);
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (_client != null && _drive != null && _folder != null)
            _client.DeleteForGoodAsync(_drive, _folder).GetAwaiter().GetResult();
        _client?.Dispose();
        _storage?.Dispose();
        _services.Dispose();
        base.Dispose();
    }
}
#endif
