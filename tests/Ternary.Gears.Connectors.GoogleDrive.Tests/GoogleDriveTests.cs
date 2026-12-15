using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors.GoogleDrive.Testing;
using Ternary.Gears.Connectors.Testing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Connectors.GoogleDrive.Tests;

/// <summary>A fake Drive with a service account in the Vault as <c>drive</c>, and services that send requests to it.</summary>
public sealed class DriveFixture : IDisposable
{
    public FakeGoogleDrive Drive { get; } = new();
    public MemorySecrets Secrets { get; } = new();
    public ServiceProvider Services { get; }
    public GoogleServiceAccountCredentials Account { get; }

    public DriveFixture(bool dryRun = false)
    {
        Account = new GoogleServiceAccountCredentials { Key = Drive.ServiceAccount(), ApiUrl = FakeGoogleDrive.BaseUrl };
        Secrets.SetCredential("drive", Account);
        Services = ConnectorTestKit.Services(Secrets, s =>
        {
            s.AddSingleton<HttpMessageHandler>(Drive);
            s.AddSingleton(new NodeRunOptions { DryRun = dryRun });
        });
    }

    public IStorageProvider Storage(JsonObject location) => GoogleDriveTests.Registry.CreateStorage(GoogleDriveConnector.StorageKind, location, "drive", Services);

    public void Dispose()
    {
        Services.Dispose();
        Drive.Dispose();
    }
}

/// <summary>The Google Drive connector as Gears finds and uses it, against the fake Drive.</summary>
public class GoogleDriveTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ConnectorRegistry Registry { get; } = ConnectorRegistry.FromAssemblies(typeof(DriveStorageCapability).Assembly);

    private static async Task<byte[]> ReadAll(IStorageProvider storage, StorageEntry entry, ByteRange? range = null)
    {
        await using var stream = await storage.OpenReadAsync(entry, range, Token);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Token);
        return copy.ToArray();
    }

    #region The connector
    [Fact]
    public void TheRegistry_FindsTheConnector_AndItsStorageTakesEitherShape()
    {
        var connector = Registry.Find(GoogleDriveConnector.Key)!;

        Assert.Equal("Google Drive", connector.Name);
        Assert.Equal(["google-service-account", "google-sign-in"], connector.Credentials.Order(StringComparer.Ordinal));
        Assert.Equal([GoogleDriveConnector.StorageKind], connector.Storages);
        Assert.Equal([GoogleDriveConnector.Drives, GoogleDriveConnector.Folders], connector.Options.Order(StringComparer.Ordinal));
        Assert.Equal(["google-drive.create-folder", "google-drive.export-pdf", "google-drive.find", "google-drive.share"], connector.NodeTypes.Order(StringComparer.Ordinal));
        var kind = Registry.StorageKind(GoogleDriveConnector.StorageKind)!;
        Assert.Equal("google-service-account,google-sign-in", kind.Credentials);
        Assert.Equal(GoogleDriveConnector.Folders, kind.Settings.Single(f => f.Name == "folder").Source);
        Assert.True(Registry.Shape("google-service-account")!.Fields.Single(f => f.Name == "key").Secret);
        var signIn = Registry.Shape("google-sign-in")!;
        Assert.Equal(CredentialKind.OAuth2AuthorizationCode, signIn.Kind);
        Assert.Equal("access_type=offline&prompt=consent", signIn.Fields.Single(f => f.Name == "extraParameters").Default!.GetValue<string>());
        Assert.True(Registry.HasTest("google-service-account"));
        Assert.True(Registry.HasTest("google-sign-in"));
        Assert.Equal(GoogleDriveConnector.CredentialKinds,
            NodeTypeRegistry.FromAssemblies(typeof(DriveStorageCapability).Assembly).Find("google-drive.find")!.Settings.Single(f => f.Name == "credential").Kinds);
    }

    [Fact]
    public void EitherShape_IsReadFromTheVault_AsAGoogleCredential_AndOthersAreRefused()
    {
        var secrets = new MemorySecrets()
            .SetCredential("account", new GoogleServiceAccountCredentials { Key = "{}" })
            .SetCredential("person", new GoogleSignInCredentials { ClientId = "client" })
            .SetCredential("other", new BearerCredentials { Token = "t" });
        var credentials = new VaultCredentials(secrets);

        Assert.IsType<GoogleServiceAccountCredentials>(credentials.Get<IGoogleCredentials>("account"));
        var person = Assert.IsType<GoogleSignInCredentials>(credentials.Get<IGoogleCredentials>("person"));
        Assert.Equal("person", person.CredentialName);
        Assert.Equal("https://oauth2.googleapis.com/token", person.TokenUrl);
        var refused = Assert.Throws<GearsException>(() => credentials.Get<IGoogleCredentials>("other"));
        Assert.Equal("The Vault secret other is a bearer credential, not a google-service-account or google-sign-in one.", refused.Message);
        Assert.Equal("google-service-account,google-sign-in", CredentialJson.ShapesOf(typeof(IGoogleCredentials)));
    }
    #endregion

    #region Signing in
    [Fact]
    public async Task AServiceAccount_SignsIn_WithASignedAssertion_AndKeepsItsToken()
    {
        using var fixture = new DriveFixture();
        var account = fixture.Account;
        account.Subject = "someone@example.com";

        var result = await Registry.TestAsync("google-service-account", "drive", fixture.Services, Token);
        using var client = GoogleDriveClient.For(account, fixture.Services);
        await client.AboutAsync(Token);
        await client.AboutAsync(Token);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Signed in as gears-test@example.com; it sees 0 shared drives.", result.Message);
        var claims = fixture.Drive.LastAssertion!;
        Assert.Equal("gears-test@fake-project.iam.gserviceaccount.com", claims["iss"]!.GetValue<string>());
        Assert.Equal(FakeGoogleDrive.BaseUrl + "token", claims["aud"]!.GetValue<string>());
        Assert.Equal(GoogleDriveConnector.DriveScope, claims["scope"]!.GetValue<string>());
        Assert.Equal("someone@example.com", claims["sub"]!.GetValue<string>());
        Assert.Equal(3600, claims["exp"]!.GetValue<long>() - claims["iat"]!.GetValue<long>());
        // The test (no subject) and the client (a subject) are two accounts as far as tokens go; each signs in once.
        Assert.Equal(2, fixture.Drive.Requests.Count(r => r == "POST /token"));
    }

    [Fact]
    public async Task ARefusedSignIn_SaysWhatToCheck()
    {
        using var fixture = new DriveFixture();
        var delegated = new GoogleServiceAccountCredentials { Key = fixture.Account.Key, Subject = "refused@example.com", ApiUrl = FakeGoogleDrive.BaseUrl };
        var forged = new GoogleServiceAccountCredentials { Key = new FakeGoogleDrive().ServiceAccount(), ApiUrl = FakeGoogleDrive.BaseUrl };
        var notAKey = new GoogleServiceAccountCredentials { Key = "{\"type\":\"authorized_user\"}", ApiUrl = FakeGoogleDrive.BaseUrl };
        var test = new GoogleCredentialTest();

        var refused = await test.TestAsync(delegated, fixture.Services, Token);
        var wrong = await test.TestAsync(forged, fixture.Services, Token);
        var unread = await test.TestAsync(notAKey, fixture.Services, Token);

        Assert.False(refused.Succeeded);
        Assert.StartsWith("Google refused to let gears-test@fake-project.iam.gserviceaccount.com act as refused@example.com: give it domain-wide delegation", refused.Message);
        Assert.False(wrong.Succeeded);
        Assert.StartsWith("Google refused the service account's key", wrong.Message);
        Assert.False(unread.Succeeded);
        Assert.StartsWith("The key isn't a service account's JSON key", unread.Message);
    }

    [Fact]
    public async Task ASignIn_UsesTheKeptToken_AndSaysWhenItIsntConnected()
    {
        using var fixture = new DriveFixture();
        fixture.Drive.AcceptToken("person-token");
        var connected = new GoogleSignInCredentials
        {
            ClientId = "client", ApiUrl = FakeGoogleDrive.BaseUrl, CredentialName = "Person",
            Token = new OAuth2Token("person-token", "Bearer", DateTimeOffset.UtcNow.AddHours(1), "refresh", GoogleDriveConnector.DriveScope, DateTimeOffset.UtcNow)
        };
        var notConnected = new GoogleSignInCredentials { ClientId = "client", ApiUrl = FakeGoogleDrive.BaseUrl, CredentialName = "Nobody" };
        var test = new GoogleCredentialTest();

        var good = await test.TestAsync(connected, fixture.Services, Token);
        var bad = await test.TestAsync(notConnected, fixture.Services, Token);

        Assert.True(good.Succeeded, good.Message);
        Assert.False(bad.Succeeded);
        Assert.StartsWith("Nobody isn't connected", bad.Message);
        Assert.DoesNotContain("POST /token", fixture.Drive.Requests);
    }
    #endregion

    #region Storage
    [Fact]
    public async Task AStorage_KeepsToItsFolder_WithPathsFromIt()
    {
        using var fixture = new DriveFixture();
        var drive = fixture.Drive;
        var team = drive.AddSharedDrive("Team");
        var root = drive.AddFolder(team, "Gears");
        var invoices = drive.AddFolder(root, "Invoices");
        var march = drive.AddFile(invoices, "march.pdf", "pdf"u8.ToArray(), "application/pdf");
        var outside = drive.AddFile(team, "secret.txt", "no"u8.ToArray(), "text/plain");
        var storage = fixture.Storage(new JsonObject { ["drive"] = team, ["folder"] = root });

        var top = await storage.ListAsync(null, null, 10, Token);
        var found = (await storage.GetAsync(march, Token))!;

        Assert.Equal(["Invoices"], top.Entries.Select(e => e.Name));
        Assert.Equal("/Invoices/march.pdf", found.Path);
        Assert.Equal("application/pdf", found.ContentType);
        Assert.Equal(StorageHash.Sha256, found.Hash!.Algorithm);
        Assert.StartsWith("https://drive.fake.test/file/d/", found.Properties[DriveStorageProvider.WebViewLinkProperty]);
        Assert.Equal("gears-test@example.com", found.ModifiedBy);
        Assert.Null(await storage.GetAsync(outside, Token));
        Assert.Null(await storage.GetAsync(root, Token));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(found with { Id = outside }, null, Token));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.ListAsync(team, null, 10, Token));
        var tested = await Registry.TestStorageAsync(GoogleDriveConnector.StorageKind, new JsonObject { ["drive"] = team, ["folder"] = root }, "drive", fixture.Services, Token);
        Assert.Equal("It's reachable: 1 item at the top.", tested.Message);
    }

    [Fact]
    public async Task GooglesOwnFiles_AreReadAsTheirExports_AndShortcutsAndFormsAreLeftOut()
    {
        using var fixture = new DriveFixture();
        var drive = fixture.Drive;
        var doc = drive.AddGoogleFile(FakeGoogleDrive.MyDriveRoot, "Plan");
        drive.AddGoogleFile(FakeGoogleDrive.MyDriveRoot, "Survey", "application/vnd.google-apps.form");
        drive.AddGoogleFile(FakeGoogleDrive.MyDriveRoot, "Link", GoogleDriveClient.ShortcutType);
        var storage = fixture.Storage([]);

        var entries = (await storage.ListAsync(null, null, 10, Token)).Entries;
        var plan = Assert.Single(entries);
        var content = Encoding.UTF8.GetString(await ReadAll(storage, plan));
        var part = await ReadAll(storage, plan, new ByteRange(0, 4));

        Assert.Equal(doc, plan.Id);
        Assert.Null(plan.Size);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", plan.ContentType);
        Assert.Equal("application/vnd.google-apps.document", plan.Properties[DriveStorageProvider.GoogleTypeProperty]);
        Assert.Equal("Plan as application/vnd.openxmlformats-officedocument.wordprocessingml.document", content);
        Assert.Equal("Plan"u8.ToArray(), part);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "Plan", new MemoryStream([1]), new StorageWriteOptions { Overwrite = true }, Token));
    }

    [Fact]
    public async Task Deleting_MovesToTheTrash_UnlessTheLocationSaysForGood()
    {
        using var fixture = new DriveFixture();
        var trashing = fixture.Storage([]);
        var deleting = fixture.Storage(new JsonObject { ["deletePermanently"] = true });
        var kept = await trashing.WriteAsync(null, "kept.txt", new MemoryStream("a"u8.ToArray()), null, Token);
        var gone = await trashing.WriteAsync(null, "gone.txt", new MemoryStream("b"u8.ToArray()), null, Token);

        await trashing.DeleteAsync(kept, Token);
        await deleting.DeleteAsync(gone, Token);

        Assert.True(fixture.Drive.File(kept.Id)!.Trashed);
        Assert.Null(fixture.Drive.File(gone.Id));
        Assert.Empty((await trashing.ListAsync(null, null, 10, Token)).Entries);
        await Assert.ThrowsAsync<FileStorageException>(() => trashing.DeleteAsync(new StorageEntry { Id = FakeGoogleDrive.MyDriveRoot, Path = "/", Name = "" }, Token));
    }

    [Fact]
    public async Task AWriteOfTheWrongLength_AbandonsItsUpload()
    {
        using var fixture = new DriveFixture();
        var storage = fixture.Storage([]);

        await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "short.bin", new MemoryStream(new byte[10]), new StorageWriteOptions { Length = 11 }, Token));

        Assert.Contains(fixture.Drive.Requests, r => r.StartsWith("DELETE /upload/session/", StringComparison.Ordinal));
        Assert.Empty(fixture.Drive.Children(FakeGoogleDrive.MyDriveRoot));
    }

    [Fact]
    public async Task TheChangeFeed_SaysWhatChangedUnderTheFolder()
    {
        using var fixture = new DriveFixture();
        var drive = fixture.Drive;
        var team = drive.AddSharedDrive("Team");
        var root = drive.AddFolder(team, "Gears");
        var elsewhere = drive.AddFolder(team, "Elsewhere");
        var storage = fixture.Storage(new JsonObject { ["drive"] = team, ["folder"] = root });
        var start = await storage.ChangesAsync(null, Token);
        Assert.Empty(start.Changes);

        var written = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
        var moved = await storage.WriteAsync(null, "b.txt", new MemoryStream("b"u8.ToArray()), null, Token);
        drive.Change(written.Id, "changed"u8.ToArray());
        drive.AddFile(elsewhere, "outside.txt", "x"u8.ToArray());
        await storage.MoveAsync(moved, null, "b2.txt", Token);
        var trashed = await storage.WriteAsync(null, "c.txt", new MemoryStream("c"u8.ToArray()), null, Token);
        await storage.DeleteAsync(trashed, Token);

        List<StorageChange> changes = [];
        var since = start.Token;
        StorageChangeSet set;
        do
        {
            set = await storage.ChangesAsync(since, Token);
            changes.AddRange(set.Changes);
            since = set.Token;
        }
        while (set.HasMore);
        var last = changes.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.Last());

        Assert.Equal(StorageChangeKind.Changed, last[written.Id].Kind);
        Assert.Equal(7, last[written.Id].Entry!.Size);
        Assert.Equal("/b2.txt", last[moved.Id].Entry!.Path);
        Assert.Equal(StorageChangeKind.Removed, last[trashed.Id].Kind);
        Assert.DoesNotContain(changes, c => c.Entry?.Name == "outside.txt");
        Assert.Empty((await storage.ChangesAsync(since, Token)).Changes);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.ChangesAsync("not-a-token", Token));
    }
    #endregion

    #region Pickers
    [Fact]
    public async Task ThePickers_ListSharedDrives_AndFoldersWithTheirPaths()
    {
        using var fixture = new DriveFixture();
        var drive = fixture.Drive;
        var team = drive.AddSharedDrive("Team");
        drive.AddSharedDrive("Finance");
        var projects = drive.AddFolder(team, "Projects");
        var gears = drive.AddFolder(projects, "Gears");
        drive.AddFile(projects, "notes.txt", [1]);
        drive.AddFolder(FakeGoogleDrive.MyDriveRoot, "Mine");

        var drives = await Registry.OptionsAsync(GoogleDriveConnector.Drives, new OptionsRequest(new JsonObject { ["credential"] = "drive" }), fixture.Services, Token);
        var filtered = await Registry.OptionsAsync(GoogleDriveConnector.Drives, new OptionsRequest(new JsonObject { ["credential"] = "drive" }, "fin"), fixture.Services, Token);
        var folders = await Registry.OptionsAsync(GoogleDriveConnector.Folders, new OptionsRequest(new JsonObject { ["credential"] = "drive", ["drive"] = team }), fixture.Services, Token);
        var mine = await Registry.OptionsAsync(GoogleDriveConnector.Folders, new OptionsRequest(new JsonObject { ["credential"] = "drive" }), fixture.Services, Token);

        Assert.Equal(["Finance", "Team"], drives.Items.Select(i => i.Label));
        Assert.Equal(["Finance"], filtered.Items.Select(i => i.Label));
        Assert.Equal([(gears, "Gears", "/Projects/Gears"), (projects, "Projects", "/Projects")], folders.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal([("Mine", "/Mine")], mine.Items.Select(i => (i.Label, i.Description)));
    }
    #endregion

    #region Nodes
    [Fact]
    public async Task TheNodes_FindExportShareAndMakeFolders()
    {
        using var fixture = new DriveFixture();
        var drive = fixture.Drive;
        var reports = drive.AddFolder(FakeGoogleDrive.MyDriveRoot, "Reports");
        var doc = drive.AddGoogleFile(reports, "Q1 report");
        drive.AddFile(reports, "data.csv", "a,b"u8.ToArray(), "text/csv");
        var input = new WorkState();
        input.Set("doc", doc);
        input.Set("who", "pat@example.com");

        var found = await ConnectorTestKit.RunNodeAsync<FindFilesNode>(fixture.Services,
            new FindFilesSettings { Credential = "drive", Folder = reports, NameContains = "report" }, token: Token);
        var exported = await ConnectorTestKit.RunNodeAsync<ExportPdfNode>(fixture.Services,
            new ExportPdfSettings { Credential = "drive", File = "{{ doc }}" }, input, Token);
        var notGoogle = await ConnectorTestKit.RunNodeAsync<ExportPdfNode>(fixture.Services,
            new ExportPdfSettings { Credential = "drive", File = drive.Children(reports).Single(f => f.Name == "data.csv").Id }, token: Token);
        var shared = await ConnectorTestKit.RunNodeAsync<ShareFileNode>(fixture.Services,
            new ShareFileSettings { Credential = "drive", File = "{{ doc }}", Email = "{{ who }}", Role = DriveShareRole.Writer, Notify = false }, input, Token);
        var made = await ConnectorTestKit.RunNodeAsync<CreateFolderNode>(fixture.Services,
            new CreateFolderSettings { Credential = "drive", Parent = reports, Name = "2026" }, token: Token);
        var again = await ConnectorTestKit.RunNodeAsync<CreateFolderNode>(fixture.Services,
            new CreateFolderSettings { Credential = "drive", Parent = reports, Name = "2026" }, token: Token);

        Assert.Equal("Found 1 file.", found.Result.Message);
        Assert.Equal("Q1 report", found.State.Values["files"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("Saved Q1 report.pdf.", exported.Result.Message);
        var pdf = drive.File(exported.State.Values["pdf"]!["id"]!.GetValue<string>())!;
        Assert.Equal([reports], pdf.Parents);
        Assert.StartsWith("%PDF", Encoding.UTF8.GetString(pdf.Content!));
        Assert.Equal(NodeOutcome.Failure, notGoogle.Result.Outcome);
        Assert.Equal("Shared with pat@example.com as a writer.", shared.Result.Message);
        Assert.Equal([("pat@example.com", "writer")], drive.File(doc)!.SharedWith);
        Assert.Equal("Made 2026.", made.Result.Message);
        Assert.Equal("2026 is there already.", again.Result.Message);
        Assert.Equal(made.State.Values["folder"]!["id"]!.GetValue<string>(), again.State.Values["folder"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnExecuteStep_ChangesNothing()
    {
        using var fixture = new DriveFixture(dryRun: true);
        var drive = fixture.Drive;
        var doc = drive.AddGoogleFile(FakeGoogleDrive.MyDriveRoot, "Plan");

        var exported = await ConnectorTestKit.RunNodeAsync<ExportPdfNode>(fixture.Services, new ExportPdfSettings { Credential = "drive", File = doc }, token: Token);
        var shared = await ConnectorTestKit.RunNodeAsync<ShareFileNode>(fixture.Services, new ShareFileSettings { Credential = "drive", File = doc, Email = "pat@example.com" }, token: Token);
        var made = await ConnectorTestKit.RunNodeAsync<CreateFolderNode>(fixture.Services,
            new CreateFolderSettings { Credential = "drive", Parent = FakeGoogleDrive.MyDriveRoot, Name = "New" }, token: Token);

        Assert.Equal("Plan.pdf would be saved (an Execute step saves nothing).", exported.Result.Message);
        Assert.StartsWith(doc + " would be shared with pat@example.com as a reader", shared.Result.Message);
        Assert.Equal("New would be made (an Execute step makes nothing).", made.Result.Message);
        Assert.Single(drive.Children(FakeGoogleDrive.MyDriveRoot));
        Assert.Empty(drive.File(doc)!.SharedWith);
    }
    #endregion
}
