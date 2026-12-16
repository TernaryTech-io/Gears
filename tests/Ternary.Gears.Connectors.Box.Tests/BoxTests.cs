using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors.Box.Testing;
using Ternary.Gears.Connectors.Testing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Connectors.Box.Tests;

/// <summary>
/// A fake Box with Sam (a user), an app whose service account may act as users, both in the
/// Vault (<c>app</c> and <c>person</c>, Sam's sign-in), and services that send requests to it.
/// </summary>
public sealed class BoxFixture : IDisposable
{
    public FakeBox Box { get; } = new();
    public MemorySecrets Secrets { get; } = new();
    public ServiceProvider Services { get; }
    public string Sam { get; }
    public string ServiceAccount { get; }
    public BoxAppCredentials App { get; }
    public BoxSignInCredentials Person { get; }

    public BoxFixture(bool dryRun = false)
    {
        Sam = Box.AddUser("Sam", "sam@example.test");
        ServiceAccount = Box.AddApp("gears-app", "s3cret", asUser: true, Sam);
        Box.AddSignInClient("sign-in", "shh");
        var (access, refresh) = Box.SignIn("sign-in", Sam);
        App = new BoxAppCredentials
        {
            ClientId = "gears-app", ClientSecret = "s3cret", SubjectId = FakeBox.Enterprise,
            TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl
        };
        Person = new BoxSignInCredentials
        {
            ClientId = "sign-in", ClientSecret = "shh", TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl,
            Token = new OAuth2Token(access, "Bearer", DateTimeOffset.UtcNow.AddHours(1), refresh, null, DateTimeOffset.UtcNow)
        };
        Secrets.SetCredential("app", App);
        Secrets.SetCredential("person", Person);
        Services = ConnectorTestKit.Services(Secrets, s =>
        {
            s.AddSingleton<HttpMessageHandler>(Box);
            s.AddSingleton(new NodeRunOptions { DryRun = dryRun });
        });
    }

    /// <summary>A folder of Sam's, shared with the app's service account.</summary>
    public string SharedFolder(string name = "Gears")
    {
        var folder = Box.AddFolder(FakeBox.AllFiles, name, Sam);
        Box.Share(folder, ServiceAccount);
        return folder;
    }

    public BoxStorageProvider Storage(JsonObject location, string credential = "app")
        => (BoxStorageProvider)BoxTests.Registry.CreateStorage(BoxConnector.StorageKind, location, credential, Services);

    public Task<OptionsPage> Options(JsonObject settings, string? filter = null, string? cursor = null)
        => BoxTests.Registry.OptionsAsync(BoxConnector.Folders, new OptionsRequest(settings, filter, cursor), Services, TestContext.Current.CancellationToken);

    public void Dispose()
    {
        Services.Dispose();
        Box.Dispose();
    }
}

/// <summary>The Box connector as Gears finds and uses it, against the fake Box.</summary>
public class BoxTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ConnectorRegistry Registry { get; } = ConnectorRegistry.FromAssemblies(typeof(BoxStorageCapability).Assembly);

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
        var connector = Registry.Find(BoxConnector.Key)!;

        Assert.Equal("Box", connector.Name);
        Assert.Equal(["box-app", "box-sign-in"], connector.Credentials.Order(StringComparer.Ordinal));
        Assert.Equal([BoxConnector.StorageKind], connector.Storages);
        Assert.Equal([BoxConnector.Folders], connector.Options);
        Assert.Equal(["box.set-metadata", "box.share-link"], connector.NodeTypes.Order(StringComparer.Ordinal));
        var kind = Registry.StorageKind(BoxConnector.StorageKind)!;
        Assert.Equal("box-app,box-sign-in", kind.Credentials);
        Assert.Equal(BoxConnector.Folders, kind.Settings.Single(f => f.Name == "folder").Source);
        var app = Registry.Shape("box-app")!;
        Assert.True(app.Fields.Single(f => f.Name == "clientSecret").Secret);
        Assert.Equal(BoxConnector.TokenUrl, app.Fields.Single(f => f.Name == "tokenUrl").Default!.GetValue<string>());
        var signIn = Registry.Shape("box-sign-in")!;
        Assert.Equal(CredentialKind.OAuth2AuthorizationCode, signIn.Kind);
        Assert.Equal("https://account.box.com/api/oauth2/authorize", signIn.Fields.Single(f => f.Name == "authorizeUrl").Default!.GetValue<string>());
        Assert.False(signIn.Fields.Single(f => f.Name == "usePkce").Default!.GetValue<bool>());
        Assert.True(Registry.HasTest("box-app"));
        Assert.True(Registry.HasTest("box-sign-in"));
        Assert.Equal(BoxConnector.CredentialKinds,
            NodeTypeRegistry.FromAssemblies(typeof(BoxStorageCapability).Assembly).Find("box.share-link")!.Settings.Single(f => f.Name == "credential").Kinds);
    }

    [Fact]
    public void EitherShape_IsReadFromTheVault_AsABoxCredential()
    {
        using var fixture = new BoxFixture();
        var credentials = new VaultCredentials(fixture.Secrets);

        Assert.IsType<BoxAppCredentials>(credentials.Get<IBoxCredentials>("app"));
        var person = Assert.IsType<BoxSignInCredentials>(credentials.Get<IBoxCredentials>("person"));
        Assert.NotNull(person.Token!.RefreshToken);
        Assert.Equal("box-app,box-sign-in", CredentialJson.ShapesOf(typeof(IBoxCredentials)));
    }
    #endregion

    #region Signing in
    [Fact]
    public async Task AnApp_SignsInAsItsServiceAccount_WithTheSubjectInTheTokenRequest_AndKeepsItsToken()
    {
        using var fixture = new BoxFixture();
        var folder = fixture.SharedFolder();

        var result = await Registry.TestAsync("box-app", "app", fixture.Services, Token);
        using (var storage = fixture.Storage(new JsonObject { ["folder"] = folder }))
            await storage.ListAsync(null, null, 10, Token);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal($"Signed in as AutomationUser_{fixture.ServiceAccount}@boxdevedition.test; All Files has 1 item at the top.", result.Message);
        var form = fixture.Box.LastTokenRequest!;
        Assert.Equal("client_credentials", form["grant_type"]);
        Assert.Equal("enterprise", form["box_subject_type"]);
        Assert.Equal(FakeBox.Enterprise, form["box_subject_id"]);
        Assert.Equal("gears-app", form["client_id"]);
        Assert.Single(fixture.Box.Requests, r => r == "POST /oauth2/token");
    }

    [Fact]
    public async Task AnApp_CanSignInAsAUser_OrActAsOne()
    {
        using var fixture = new BoxFixture();
        fixture.Box.AddFile(FakeBox.AllFiles, "sams.txt", "hi"u8.ToArray(), fixture.Sam);
        var test = new BoxCredentialTest();

        var asUser = await test.TestAsync(new BoxAppCredentials
        {
            ClientId = "gears-app", ClientSecret = "s3cret", Subject = BoxSubject.User, SubjectId = fixture.Sam,
            TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl
        }, fixture.Services, Token);
        var actingAs = await test.TestAsync(new BoxAppCredentials
        {
            ClientId = "gears-app", ClientSecret = "s3cret", SubjectId = FakeBox.Enterprise, AsUser = fixture.Sam,
            TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl
        }, fixture.Services, Token);
        fixture.Box.AddApp("plain-app", "s3cret");
        var refused = await test.TestAsync(new BoxAppCredentials
        {
            ClientId = "plain-app", ClientSecret = "s3cret", SubjectId = FakeBox.Enterprise, AsUser = fixture.Sam,
            TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl
        }, fixture.Services, Token);

        Assert.Equal("Signed in as sam@example.test; All Files has 1 item at the top.", asUser.Message);
        Assert.Equal("Signed in as sam@example.test; All Files has 1 item at the top.", actingAs.Message);
        Assert.False(refused.Succeeded);
        Assert.StartsWith("Box refused it (access_denied_insufficient_permissions)", refused.Message);
    }

    [Fact]
    public async Task ARefusedApp_SaysWhatToCheck()
    {
        using var fixture = new BoxFixture();
        var test = new BoxCredentialTest();
        BoxAppCredentials With(Action<BoxAppCredentials> change)
        {
            var app = new BoxAppCredentials
            {
                ClientId = "gears-app", ClientSecret = "s3cret", SubjectId = FakeBox.Enterprise,
                TokenUrl = FakeBox.TokenUrl, ApiUrl = FakeBox.ApiUrl, UploadUrl = FakeBox.UploadUrl
            };
            change(app);
            return app;
        }

        var secret = await test.TestAsync(With(a => a.ClientSecret = "wrong"), fixture.Services, Token);
        var enterprise = await test.TestAsync(With(a => a.SubjectId = "12345"), fixture.Services, Token);
        var notANumber = await test.TestAsync(With(a => a.SubjectId = "acme"), fixture.Services, Token);
        var user = await test.TestAsync(With(a => { a.Subject = BoxSubject.User; a.SubjectId = "777"; }), fixture.Services, Token);

        Assert.StartsWith("Box refused the client id or secret.", secret.Message);
        Assert.StartsWith("Box refused the enterprise id 12345: check it, and that the app may act for it.", enterprise.Message);
        Assert.Equal("Give the enterprise's id: a number, such as 1234567.", notANumber.Message);
        Assert.StartsWith("Box refused the user id 777", user.Message);
    }

    [Fact]
    public async Task ASignIn_UsesTheKeptToken_AndBoxsRefreshTokensRotate()
    {
        using var fixture = new BoxFixture();
        var test = new BoxCredentialTest();
        var http = new HttpClient(fixture.Box, disposeHandler: false);

        var good = await Registry.TestAsync("box-sign-in", "person", fixture.Services, Token);
        var bad = await test.TestAsync(new BoxSignInCredentials { ClientId = "sign-in", ApiUrl = FakeBox.ApiUrl, CredentialName = "Nobody" }, fixture.Services, Token);
        var first = fixture.Person.Token!;
        var refreshed = await OAuth2.RefreshAsync(http, fixture.Person, first, token: Token);
        var spent = await Assert.ThrowsAsync<OAuth2Exception>(() => OAuth2.RefreshAsync(http, fixture.Person, first, token: Token));
        var again = await OAuth2.RefreshAsync(http, fixture.Person, refreshed, token: Token);

        Assert.True(good.Succeeded, good.Message);
        Assert.Equal("Signed in as sam@example.test; All Files has 0 items at the top.", good.Message);
        Assert.False(bad.Succeeded);
        Assert.StartsWith("Nobody isn't connected", bad.Message);
        Assert.NotEqual(first.RefreshToken, refreshed.RefreshToken);
        Assert.Equal("invalid_grant", spent.Error);
        Assert.NotEqual(refreshed.RefreshToken, again.RefreshToken);
    }
    #endregion

    #region Storage
    [Fact]
    public async Task AStorage_KeepsToItsFolder_WithPathsFromIt()
    {
        using var fixture = new BoxFixture();
        var box = fixture.Box;
        var root = fixture.SharedFolder();
        var invoices = box.AddFolder(root, "Invoices");
        var march = box.AddFile(invoices, "march.pdf", "pdf"u8.ToArray());
        var outside = box.AddFile(FakeBox.AllFiles, "secret.txt", "no"u8.ToArray(), fixture.Sam);
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });

        var top = await storage.ListAsync(null, null, 10, Token);
        var inside = await storage.ListAsync(invoices, null, 10, Token);
        var file = await storage.GetAsync(march, Token);

        Assert.Equal([("Invoices", "/Invoices", true)], top.Entries.Select(e => (e.Name, e.Path, e.IsFolder)));
        Assert.Equal([("march.pdf", "/Invoices/march.pdf")], inside.Entries.Select(e => (e.Name, e.Path)));
        Assert.Equal(new StorageHash(BoxStorageProvider.Sha1, box.Item(march)!.Sha1!), file!.Hash);
        Assert.Equal(box.Item(march)!.VersionId, file.ETag);
        Assert.Equal("sam@example.test", file.CreatedBy);
        Assert.False(file.Properties.ContainsKey(BoxStorageProvider.WebUrlProperty));
        Assert.Equal("pdf"u8.ToArray(), await ReadAll(storage, file));
        Assert.Equal("df"u8.ToArray(), await ReadAll(storage, file, new ByteRange(1, 5)));
        Assert.Null(await storage.GetAsync(outside, Token));
        Assert.Null(await storage.GetAsync(root, Token));
        Assert.Null(await storage.GetAsync("not-an-id", Token));
        Assert.Equal("There's no folder " + outside + ".", (await Assert.ThrowsAsync<FileStorageException>(() => storage.ListAsync(outside, null, 10, Token))).Message);
    }

    [Fact]
    public async Task AServiceAccount_SeesOnlyWhatsSharedWithIt()
    {
        using var fixture = new BoxFixture();
        var shared = fixture.SharedFolder("Shared");
        var hidden = fixture.Box.AddFolder(FakeBox.AllFiles, "Hidden", fixture.Sam);
        using var whole = fixture.Storage(new JsonObject());
        using var notShared = fixture.Storage(new JsonObject { ["folder"] = hidden });
        using var actingAsSam = fixture.Storage(new JsonObject { ["folder"] = hidden }, "person");

        var top = await whole.ListAsync(null, null, 10, Token);

        Assert.Equal([("Shared", "/Shared")], top.Entries.Select(e => (e.Name, e.Path)));
        Assert.Equal($"Box has no folder {hidden}, or the credential can't see it (an app's service account sees only what's shared with it).",
            (await Assert.ThrowsAsync<FileStorageException>(() => notShared.ListAsync(null, null, 10, Token))).Message);
        Assert.Empty((await actingAsSam.ListAsync(null, null, 10, Token)).Entries);
        Assert.Equal(shared, top.Entries.Single().Id);
    }

    [Fact]
    public async Task AWholeRead_IsCheckedAgainstTheFilesSha1()
    {
        using var fixture = new BoxFixture();
        var root = fixture.SharedFolder();
        fixture.Box.AddFile(root, "a.txt", "content"u8.ToArray());
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });
        var entry = (await storage.ListAsync(null, null, 10, Token)).Entries.Single();
        fixture.Box.CorruptDownloads = true;

        var e = await Assert.ThrowsAsync<FileStorageException>(() => ReadAll(storage, entry));
        var part = await ReadAll(storage, entry, new ByteRange(1, 3));

        Assert.StartsWith("a.txt's content didn't match its SHA-1", e.Message);
        Assert.Equal("ont"u8.ToArray(), part);
    }

    [Fact]
    public async Task Deleting_GoesToTheTrash_UnlessTheLocationSaysForGood()
    {
        using var fixture = new BoxFixture();
        var root = fixture.SharedFolder();
        using var trashing = fixture.Storage(new JsonObject { ["folder"] = root });
        using var purging = fixture.Storage(new JsonObject { ["folder"] = root, ["deletePermanently"] = true });
        var folder = await trashing.CreateFolderAsync(null, "Old", Token);
        await trashing.WriteAsync(folder.Id, "in.txt", new MemoryStream([1]), null, Token);
        var file = await trashing.WriteAsync(null, "gone.txt", new MemoryStream([1]), null, Token);

        await trashing.DeleteAsync(folder, Token);
        await purging.DeleteAsync(file, Token);
        await trashing.DeleteAsync(file, Token);

        Assert.True(fixture.Box.Item(folder.Id)!.Trashed);
        Assert.Null(fixture.Box.Item(file.Id));
        Assert.Null(await trashing.GetAsync(folder.Id, Token));
        Assert.Equal("The storage's folder can't be deleted.",
            (await Assert.ThrowsAsync<FileStorageException>(() => trashing.DeleteAsync(new StorageEntry { Id = root, Path = "", Name = "", IsFolder = true }, Token))).Message);
    }

    [Fact]
    public async Task Names_AreTakenIgnoringCase_AndOverwriteMakesANewVersionOfTheFile()
    {
        using var fixture = new BoxFixture();
        var root = fixture.SharedFolder();
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });
        var first = await storage.WriteAsync(null, "Report.txt", new MemoryStream("one"u8.ToArray()), null, Token);
        var folder = await storage.CreateFolderAsync(null, "Sub", Token);

        var taken = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "REPORT.TXT", new MemoryStream([1]), null, Token));
        var second = await storage.WriteAsync(null, "report.TXT", new MemoryStream("two!"u8.ToArray()), new StorageWriteOptions { Overwrite = true }, Token);
        var onFolder = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "sub", new MemoryStream([1]), new StorageWriteOptions { Overwrite = true }, Token));
        var folderTaken = await Assert.ThrowsAsync<FileStorageException>(() => storage.CreateFolderAsync(null, "SUB", Token));
        var moveTaken = await Assert.ThrowsAsync<FileStorageException>(() => storage.MoveAsync(folder, null, "report.txt", Token));
        var badName = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "a/b", new MemoryStream([1]), null, Token));

        Assert.Equal("Report.txt is already there.", taken.Message);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Report.txt", second.Name);
        Assert.Equal(4, second.Size);
        Assert.NotEqual(first.ETag, second.ETag);
        Assert.Equal("Sub is a folder: it can't be replaced with content.", onFolder.Message);
        Assert.Equal("Sub is already there.", folderTaken.Message);
        Assert.Equal("Report.txt is already there.", moveTaken.Message);
        Assert.StartsWith("'a/b' can't be a file or folder name in Box", badName.Message);
    }

    [Fact]
    public async Task WritingWithProperties_SetsTheFilesMetadata_OrKeepsNothing()
    {
        using var fixture = new BoxFixture();
        var root = fixture.SharedFolder();
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });

        var written = await storage.WriteAsync(null, "tagged.txt", new MemoryStream([1]),
            new StorageWriteOptions { Properties = new Dictionary<string, string> { ["customer"] = "Acme", ["year"] = "2026" } }, Token);
        var again = await storage.WriteAsync(null, "tagged.txt", new MemoryStream([2]),
            new StorageWriteOptions { Overwrite = true, Properties = new Dictionary<string, string> { ["year"] = "2027" } }, Token);
        var reserved = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "bad.txt", new MemoryStream([1]),
            new StorageWriteOptions { Properties = new Dictionary<string, string> { ["$id"] = "x" } }, Token));
        var read = await storage.GetAsync(written.Id, Token);

        Assert.Equal("Acme", written.Properties["customer"]);
        Assert.Equal("2026", written.Properties["year"]);
        Assert.Equal("2027", again.Properties["year"]);
        Assert.Equal("Acme", read!.Properties["customer"]);
        Assert.DoesNotContain(read.Properties.Keys, k => k.StartsWith('$'));
        Assert.StartsWith("'$id' can't be a Box metadata key", reserved.Message);
        Assert.Single(fixture.Box.Children(root));
    }

    [Fact]
    public async Task MovingAndCopying_StayInTheStorage_AndAFolderCantGoInsideItself()
    {
        using var fixture = new BoxFixture();
        var root = fixture.SharedFolder();
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });
        var a = await storage.CreateFolderAsync(null, "A", Token);
        var b = await storage.CreateFolderAsync(a.Id, "B", Token);
        var file = await storage.WriteAsync(b.Id, "f.txt", new MemoryStream("f"u8.ToArray()), null, Token);

        var copied = await storage.CopyAsync(a, null, "A copy", Token);
        var moved = await storage.MoveAsync(file, null, "g.txt", Token);
        var inside = await Assert.ThrowsAsync<FileStorageException>(() => storage.MoveAsync(a, b.Id, null, Token));
        var copyInside = await Assert.ThrowsAsync<FileStorageException>(() => storage.CopyAsync(a, b.Id, null, Token));

        Assert.Equal("/A copy", copied.Path);
        Assert.Equal(["B"], (await storage.ListAsync(copied.Id, null, 10, Token)).Entries.Select(e => e.Name));
        Assert.Equal(("/g.txt", file.Id), (moved.Path, moved.Id));
        Assert.Equal("A can't go inside itself.", inside.Message);
        Assert.Equal("A can't be copied inside itself.", copyInside.Message);
    }

    [Fact]
    public async Task TheChangeFeed_SaysWhatChangedUnderTheFolder_PageByPage()
    {
        using var fixture = new BoxFixture();
        var box = fixture.Box;
        var root = fixture.SharedFolder();
        var elsewhere = fixture.SharedFolder("Elsewhere");
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });
        storage.EventPageSize = 3;
        var start = await storage.ChangesAsync(null, Token);
        Assert.Empty(start.Changes);

        var written = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
        var moved = await storage.WriteAsync(null, "b.txt", new MemoryStream("b"u8.ToArray()), null, Token);
        var folder = await storage.CreateFolderAsync(null, "Sub", Token);
        var inside = await storage.WriteAsync(folder.Id, "c.txt", new MemoryStream("c"u8.ToArray()), null, Token);
        var leaving = await storage.CreateFolderAsync(null, "Leaving", Token);
        var left = await storage.WriteAsync(leaving.Id, "l.txt", new MemoryStream("l"u8.ToArray()), null, Token);
        box.Change(written.Id, "changed"u8.ToArray());
        box.AddFile(elsewhere, "outside.txt", "x"u8.ToArray());
        await storage.MoveAsync(moved, null, "b2.txt", Token);
        box.Rename(folder.Id, "Renamed");
        MoveOut(fixture, leaving.Id, elsewhere);
        var deleted = await storage.WriteAsync(null, "d.txt", new MemoryStream("d"u8.ToArray()), null, Token);
        await storage.DeleteAsync(deleted, Token);

        List<StorageChange> changes = [];
        var since = start.Token;
        var pages = 0;
        StorageChangeSet set;
        do
        {
            set = await storage.ChangesAsync(since, Token);
            changes.AddRange(set.Changes);
            since = set.Token;
            pages++;
        }
        while (set.HasMore);
        var last = changes.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.Last());

        Assert.True(pages > 1);
        Assert.Equal(StorageChangeKind.Changed, last[written.Id].Kind);
        Assert.Equal(7, last[written.Id].Entry!.Size);
        Assert.Equal("/b2.txt", last[moved.Id].Entry!.Path);
        Assert.Equal("/Renamed/c.txt", last[inside.Id].Entry!.Path);
        Assert.Equal(StorageChangeKind.Removed, last[leaving.Id].Kind);
        Assert.Equal(StorageChangeKind.Removed, last[left.Id].Kind);
        Assert.Equal(StorageChangeKind.Removed, last[deleted.Id].Kind);
        Assert.Equal(StorageChangeKind.Removed, last[box.Children(elsewhere).Single(i => i.Name == "outside.txt").Id].Kind);
        Assert.Empty((await storage.ChangesAsync(since, Token)).Changes);
        Assert.StartsWith("'here' isn't a Box stream position",
            (await Assert.ThrowsAsync<FileStorageException>(() => storage.ChangesAsync("here", Token))).Message);
    }

    /// <summary>Moves an item into another folder from outside, as someone in Box would.</summary>
    private static void MoveOut(BoxFixture fixture, string id, string folder)
    {
        using var client = BoxClient.For(fixture.App, fixture.Services);
        var item = client.FolderAsync(id, Token).GetAwaiter().GetResult()!;
        client.UpdateAsync(item, new JsonObject { ["parent"] = new JsonObject { ["id"] = folder } }, Token).GetAwaiter().GetResult();
    }
    #endregion

    #region Picker
    [Fact]
    public async Task ThePicker_FindsTopFolders_AndFoldersBySearch_WithTheirPaths()
    {
        using var fixture = new BoxFixture();
        var box = fixture.Box;
        var projects = fixture.SharedFolder("Projects");
        var gears = box.AddFolder(projects, "Gears");
        box.AddFile(projects, "gears notes.txt", [1]);
        box.AddFolder(FakeBox.AllFiles, "Gears of Sam's", fixture.Sam);

        var top = await fixture.Options(new JsonObject { ["credential"] = "app" });
        var found = await fixture.Options(new JsonObject { ["credential"] = "app" }, "gears");
        var sams = await fixture.Options(new JsonObject { ["credential"] = "person" }, "gears");

        Assert.Equal([(projects, "Projects", "/Projects")], top.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal([(gears, "Gears", "/Projects/Gears")], found.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal(["Gears", "Gears of Sam's"], sams.Items.Select(i => i.Label));
        Assert.Null(found.Cursor);
    }
    #endregion

    #region Nodes
    [Fact]
    public async Task TheNodes_MakeSharedLinks_AndSetMetadata()
    {
        using var fixture = new BoxFixture();
        var box = fixture.Box;
        box.AddTemplate("invoice", ("status", "string"), ("amount", "float"));
        var root = fixture.SharedFolder();
        var doc = box.AddFile(root, "Q1 report.docx", "a document"u8.ToArray());
        var input = new WorkState();
        input.Set("doc", doc);
        input.Set("status", "Final");

        var linked = await ConnectorTestKit.RunNodeAsync<BoxShareLinkNode>(fixture.Services,
            new BoxShareLinkSettings { Credential = "app", Item = "{{ doc }}", Access = BoxLinkAccess.Open }, input, Token);
        var folderLink = await ConnectorTestKit.RunNodeAsync<BoxShareLinkNode>(fixture.Services,
            new BoxShareLinkSettings { Credential = "app", Kind = BoxItemKind.Folder, Item = root }, token: Token);
        var set = await ConnectorTestKit.RunNodeAsync<BoxSetMetadataNode>(fixture.Services, new BoxSetMetadataSettings
        {
            Credential = "app", Item = doc, Template = "invoice",
            Fields = [new NamedValue { Name = "status", Value = "{{ status }}" }, new NamedValue { Name = "amount", Value = "12.50" }]
        }, input, Token);
        var changed = await ConnectorTestKit.RunNodeAsync<BoxSetMetadataNode>(fixture.Services, new BoxSetMetadataSettings
        {
            Credential = "app", Item = doc, Template = "invoice", Fields = [new NamedValue { Name = "amount", Value = "99" }, new NamedValue { Name = "status", Value = "" }]
        }, token: Token);
        var properties = await ConnectorTestKit.RunNodeAsync<BoxSetMetadataNode>(fixture.Services, new BoxSetMetadataSettings
        {
            Credential = "app", Item = doc, Fields = [new NamedValue { Name = "year", Value = "2026" }]
        }, token: Token);
        var wrong = await ConnectorTestKit.RunNodeAsync<BoxSetMetadataNode>(fixture.Services, new BoxSetMetadataSettings
        {
            Credential = "app", Item = doc, Template = "invoice", Fields = [new NamedValue { Name = "nope", Value = "x" }]
        }, token: Token);
        var missing = await ConnectorTestKit.RunNodeAsync<BoxShareLinkNode>(fixture.Services,
            new BoxShareLinkSettings { Credential = "app", Item = "123" }, token: Token);

        Assert.Equal("Shared Q1 report.docx with a link for anyone with it.", linked.Result.Message);
        Assert.StartsWith("https://app.box.fake.test/s/", linked.State.Values["link"]!["url"]!.GetValue<string>());
        Assert.Equal("open", box.Item(doc)!.SharedAccess);
        Assert.Equal("Shared Gears with a link for the company.", folderLink.Result.Message);
        Assert.Equal("Set status, amount on Q1 report.docx.", set.Result.Message);
        Assert.Equal("Final", set.State.Values["metadata"]!["status"]!.GetValue<string>());
        Assert.Equal(12.5, set.State.Values["metadata"]!["amount"]!.GetValue<double>());
        Assert.Equal(NodeOutcome.Success, changed.Result.Outcome);
        Assert.Equal(99, box.Item(doc)!.Metadata["enterprise/invoice"]["amount"]!.GetValue<double>());
        Assert.False(box.Item(doc)!.Metadata["enterprise/invoice"].ContainsKey("status"));
        Assert.Equal("2026", box.Item(doc)!.Metadata["global/properties"]["year"]!.GetValue<string>());
        Assert.Equal(NodeOutcome.Failure, wrong.Result.Outcome);
        Assert.Equal(NodeOutcome.Failure, missing.Result.Outcome);
        Assert.Equal("Box has no file 123, or the credential can't see it.", missing.Result.Message);
    }

    [Fact]
    public async Task AnExecuteStep_ChangesNothing()
    {
        using var fixture = new BoxFixture(dryRun: true);
        var root = fixture.SharedFolder();
        var doc = fixture.Box.AddFile(root, "plan.docx", "plan"u8.ToArray());

        var linked = await ConnectorTestKit.RunNodeAsync<BoxShareLinkNode>(fixture.Services, new BoxShareLinkSettings { Credential = "app", Item = doc }, token: Token);
        var set = await ConnectorTestKit.RunNodeAsync<BoxSetMetadataNode>(fixture.Services,
            new BoxSetMetadataSettings { Credential = "app", Item = doc, Fields = [new NamedValue { Name = "year", Value = "2026" }] }, token: Token);

        Assert.Equal("plan.docx would get a shared link for the company (an Execute step makes nothing).", linked.Result.Message);
        Assert.Equal("1 field of plan.docx would be set (an Execute step sets nothing).", set.Result.Message);
        Assert.Null(fixture.Box.Item(doc)!.SharedAccess);
        Assert.Empty(fixture.Box.Item(doc)!.Metadata);
    }

    [Theory]
    [InlineData("12.5", "12.5")]
    [InlineData("-3", "-3")]
    [InlineData("007", "\"007\"")]
    [InlineData("2026-12-16T00:00:00Z", "\"2026-12-16T00:00:00Z\"")]
    public void ATemplateFieldsValue_IsANumber_WhenItReadsAsOne(string text, string json)
        => Assert.Equal(json, BoxSetMetadataNode.Value(text).ToJsonString());
    #endregion
}
