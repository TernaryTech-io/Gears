#if HAS_SHARED_STORAGE_CONTRACT
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Tests;
using Ternary.Gears.Connectors.GoogleDrive.Testing;
using Ternary.Gears.Connectors.Testing;

namespace Ternary.Gears.Connectors.GoogleDrive.Tests;

/// <summary>The storage contract on a folder of a shared drive, in the fake Drive.</summary>
public class DriveStorageContractTests : StorageProviderTestsBase
{
    private readonly FakeGoogleDrive _drive = new();
    private readonly ServiceProvider _services;
    private DriveStorageProvider? _storage;

    public DriveStorageContractTests()
    {
        _services = ConnectorTestKit.Services(new MemorySecrets(), s => s.AddSingleton<HttpMessageHandler>(_drive));
    }

    /// <summary>The fake Drive.</summary>
    protected FakeGoogleDrive Drive => _drive;

    /// <summary>The storage's location, made in the fake.</summary>
    protected virtual DriveLocation Location()
    {
        var shared = _drive.AddSharedDrive("Team");
        return new DriveLocation { Drive = shared, Folder = _drive.AddFolder(shared, "Gears") };
    }

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= new DriveStorageProvider(GoogleDriveClient.For(new GoogleServiceAccountCredentials
    {
        Key = _drive.ServiceAccount(), ApiUrl = FakeGoogleDrive.BaseUrl
    }, _services), Location());

    /// <inheritdoc/>
    protected override string UnknownId => "1NothingHereAtAllInThisFakeDrive";

    [Fact]
    public async Task ALargeWrite_GoesInParts()
    {
        var content = Content(2 * GoogleDriveClient.UploadChunk + 17, 9);

        var entry = await Storage.WriteAsync(null, "large.bin", new ForwardOnlyStream(content), null, Token);

        Assert.Equal(content.Length, entry.Size);
        Assert.Equal(content, await Read(entry));
        Assert.Equal(3, Drive.Requests.Count(r => r.StartsWith("PUT /upload/session/", StringComparison.Ordinal)));
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _storage?.Dispose();
        _services.Dispose();
        _drive.Dispose();
        base.Dispose();
    }
}

/// <summary>The storage contract on the whole of My Drive, in the fake Drive.</summary>
public class MyDriveStorageContractTests : DriveStorageContractTests
{
    /// <inheritdoc/>
    protected override DriveLocation Location() => new();
}

/// <summary>
/// The storage contract against a real Google Drive: <c>GEARS_GOOGLE_DRIVE</c> names a JSON file
/// with a service account's <c>key</c> (its key file's JSON, as text or an object) and the
/// <c>folder</c> (and its shared drive, <c>drive</c>) the tests work in. Each test makes a folder
/// of its own there and deletes it after. Without it, the tests are skipped.
/// </summary>
public class RealDriveStorageContractTests : StorageProviderTestsBase
{
    private readonly ServiceProvider _services = ConnectorTestKit.Services(new MemorySecrets());
    private DriveStorageProvider? _storage;
    private GoogleDriveClient? _client;
    private string? _folder;

    /// <inheritdoc/>
    protected override IStorageProvider Storage => _storage ??= Make();

    /// <inheritdoc/>
    protected override string UnknownId => "1NothingHereAtAllInThisDriveFolder";

    private DriveStorageProvider Make()
    {
        var path = Environment.GetEnvironmentVariable("GEARS_GOOGLE_DRIVE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(path) || !File.Exists(path), "No Google Drive test account: set GEARS_GOOGLE_DRIVE.");
        using var settings = JsonDocument.Parse(File.ReadAllText(path!));
        var key = settings.RootElement.GetProperty("key");
        var credentials = new GoogleServiceAccountCredentials { Key = key.ValueKind == JsonValueKind.String ? key.GetString()! : key.GetRawText() };
        var drive = settings.RootElement.TryGetProperty("drive", out var d) ? d.GetString() ?? "" : "";
        var parent = settings.RootElement.GetProperty("folder").GetString()!;
        _client = GoogleDriveClient.For(credentials, _services);
        _folder = _client.CreateFolderAsync(parent, $"gears-test-{Guid.NewGuid():N}", Token).GetAwaiter().GetResult().Id;
        return new DriveStorageProvider(GoogleDriveClient.For(credentials, _services), new DriveLocation { Drive = drive, Folder = _folder, DeletePermanently = true });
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
