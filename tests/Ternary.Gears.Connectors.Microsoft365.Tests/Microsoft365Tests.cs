using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors.Microsoft365.Testing;
using Ternary.Gears.Connectors.Testing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Connectors.Microsoft365.Tests;

/// <summary>A fake Graph with an app in the Vault as <c>app</c> and a sign-in as <c>person</c>, and services that send requests to it.</summary>
public sealed class GraphFixture : IDisposable
{
    public FakeMicrosoftGraph Graph { get; } = new();
    public MemorySecrets Secrets { get; } = new();
    public ServiceProvider Services { get; }
    public MicrosoftAppCredentials App { get; }
    public MicrosoftSignInCredentials Person { get; }
    public MicrosoftPersonalCredentials Personal { get; }

    public GraphFixture(bool dryRun = false)
    {
        Graph.AddApp("gears-app", "s3cret").AcceptToken("person-token");
        App = new MicrosoftAppCredentials
        {
            Tenant = FakeMicrosoftGraph.Tenant, ClientId = "gears-app", ClientSecret = "s3cret", LoginUrl = FakeMicrosoftGraph.LoginUrl, ApiUrl = FakeMicrosoftGraph.ApiUrl
        };
        Person = new MicrosoftSignInCredentials
        {
            ClientId = "client", ApiUrl = FakeMicrosoftGraph.ApiUrl,
            Token = new OAuth2Token("person-token", "Bearer", DateTimeOffset.UtcNow.AddHours(1), "refresh", null, DateTimeOffset.UtcNow)
        };
        Personal = new MicrosoftPersonalCredentials
        {
            ClientId = "client", ApiUrl = FakeMicrosoftGraph.ApiUrl,
            Token = new OAuth2Token("person-token", "Bearer", DateTimeOffset.UtcNow.AddHours(1), "refresh", null, DateTimeOffset.UtcNow)
        };
        Secrets.SetCredential("app", App);
        Secrets.SetCredential("person", Person);
        Secrets.SetCredential("personal", Personal);
        Services = ConnectorTestKit.Services(Secrets, s =>
        {
            s.AddSingleton<HttpMessageHandler>(Graph);
            s.AddSingleton(new NodeRunOptions { DryRun = dryRun });
        });
    }

    public GraphStorageProvider Storage(JsonObject location, string credential = "app")
        => (GraphStorageProvider)Microsoft365Tests.Registry.CreateStorage(Microsoft365Connector.StorageKind, location, credential, Services);

    public Task<OptionsPage> Options(string key, JsonObject settings, string? filter = null)
        => Microsoft365Tests.Registry.OptionsAsync(key, new OptionsRequest(settings, filter), Services, TestContext.Current.CancellationToken);

    public void Dispose()
    {
        Services.Dispose();
        Graph.Dispose();
    }
}

/// <summary>The OneDrive and SharePoint connector as Gears finds and uses it, against the fake Graph.</summary>
public class Microsoft365Tests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ConnectorRegistry Registry { get; } = ConnectorRegistry.FromAssemblies(typeof(GraphStorageCapability).Assembly);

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
        var connector = Registry.Find(Microsoft365Connector.Key)!;

        Assert.Equal("OneDrive and SharePoint", connector.Name);
        Assert.Equal(["microsoft-app", "microsoft-personal", "microsoft-sign-in"], connector.Credentials.Order(StringComparer.Ordinal));
        Assert.Equal([Microsoft365Connector.StorageKind], connector.Storages);
        Assert.Equal([Microsoft365Connector.Drives, Microsoft365Connector.Folders, Microsoft365Connector.Sites], connector.Options.Order(StringComparer.Ordinal));
        Assert.Equal(["microsoft-365.export-pdf", "microsoft-365.set-columns", "microsoft-365.share-link"], connector.NodeTypes.Order(StringComparer.Ordinal));
        var kind = Registry.StorageKind(Microsoft365Connector.StorageKind)!;
        Assert.Equal("microsoft-app,microsoft-sign-in,microsoft-personal", kind.Credentials);
        Assert.Equal(Microsoft365Connector.Sites, kind.Settings.Single(f => f.Name == "site").Source);
        Assert.Equal(Microsoft365Connector.Folders, kind.Settings.Single(f => f.Name == "folder").Source);
        // Site is SharePoint's, User OneDrive's: the form shows each for its own.
        Assert.Equal(["sharePoint"], kind.Settings.Single(f => f.Name == "site").When!.Values);
        Assert.Equal(["oneDrive"], kind.Settings.Single(f => f.Name == "user").When!.Values);
        Assert.Equal(["sharePoint"], kind.Settings.Single(f => f.Name == "drive").When!.Values);
        Assert.Equal(["sharePoint", "oneDrive"], kind.Settings.Single(f => f.Name == "where").Options);
        Assert.True(Registry.Shape("microsoft-app")!.Fields.Single(f => f.Name == "clientSecret").Secret);
        var signIn = Registry.Shape("microsoft-sign-in")!;
        Assert.Equal(CredentialKind.OAuth2AuthorizationCode, signIn.Kind);
        Assert.Equal("https://login.microsoftonline.com/organizations/oauth2/v2.0/token", signIn.Fields.Single(f => f.Name == "tokenUrl").Default!.GetValue<string>());
        Assert.Contains("offline_access", signIn.Fields.Single(f => f.Name == "scopes").Default!.GetValue<string>());
        Assert.True(Registry.HasTest("microsoft-app"));
        Assert.True(Registry.HasTest("microsoft-sign-in"));
        // A personal account's sign-in: consumers in its addresses, and no SharePoint in its scopes.
        var personal = Registry.Shape("microsoft-personal")!;
        Assert.Equal(CredentialKind.OAuth2AuthorizationCode, personal.Kind);
        Assert.Equal("https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize", personal.Fields.Single(f => f.Name == "authorizeUrl").Default!.GetValue<string>());
        Assert.Equal("https://login.microsoftonline.com/consumers/oauth2/v2.0/token", personal.Fields.Single(f => f.Name == "tokenUrl").Default!.GetValue<string>());
        Assert.Equal("offline_access User.Read Files.ReadWrite.All", personal.Fields.Single(f => f.Name == "scopes").Default!.GetValue<string>());
        Assert.True(Registry.HasTest("microsoft-personal"));
        Assert.Equal(Microsoft365Connector.CredentialKinds,
            NodeTypeRegistry.FromAssemblies(typeof(GraphStorageCapability).Assembly).Find("microsoft-365.share-link")!.Settings.Single(f => f.Name == "credential").Kinds);
    }

    [Fact]
    public void EitherShape_IsReadFromTheVault_AsAMicrosoftCredential()
    {
        using var fixture = new GraphFixture();
        var credentials = new VaultCredentials(fixture.Secrets);

        Assert.IsType<MicrosoftAppCredentials>(credentials.Get<IMicrosoftCredentials>("app"));
        var person = Assert.IsType<MicrosoftSignInCredentials>(credentials.Get<IMicrosoftCredentials>("person"));
        Assert.Equal("person-token", person.Token!.AccessToken);
        Assert.IsType<MicrosoftPersonalCredentials>(credentials.Get<IMicrosoftCredentials>("personal"));
        Assert.Equal("microsoft-app,microsoft-sign-in,microsoft-personal", CredentialJson.ShapesOf(typeof(IMicrosoftCredentials)));
    }
    #endregion

    #region Signing in
    [Fact]
    public async Task AnApp_SignsIn_ToItsTenant_AndKeepsItsToken()
    {
        using var fixture = new GraphFixture();
        fixture.Graph.AddSite("Team");

        var result = await Registry.TestAsync("microsoft-app", "app", fixture.Services, Token);
        using (var storage = fixture.Storage(new JsonObject { ["site"] = $"https://{FakeMicrosoftGraph.SharePointHost}/sites/team" }))
            await storage.ListAsync(null, null, 10, Token);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Signed in to tenant fake-tenant; it finds 1 SharePoint site.", result.Message);
        var form = fixture.Graph.LastTokenRequest!;
        Assert.Equal("client_credentials", form["grant_type"]);
        Assert.Equal("gears-app", form["client_id"]);
        Assert.Equal(Microsoft365Connector.AppScope, form["scope"]);
        Assert.Single(fixture.Graph.Requests, r => r == $"POST /{FakeMicrosoftGraph.Tenant}/oauth2/v2.0/token");
    }

    [Fact]
    public async Task ARefusedApp_SaysWhatToCheck()
    {
        using var fixture = new GraphFixture();
        var test = new MicrosoftCredentialTest();
        MicrosoftAppCredentials With(Action<MicrosoftAppCredentials> change)
        {
            var app = new MicrosoftAppCredentials
            {
                Tenant = FakeMicrosoftGraph.Tenant, ClientId = "gears-app", ClientSecret = "s3cret", LoginUrl = FakeMicrosoftGraph.LoginUrl, ApiUrl = FakeMicrosoftGraph.ApiUrl
            };
            change(app);
            return app;
        }

        var secret = await test.TestAsync(With(a => a.ClientSecret = "wrong"), fixture.Services, Token);
        var client = await test.TestAsync(With(a => a.ClientId = "nobody"), fixture.Services, Token);
        var tenant = await test.TestAsync(With(a => a.Tenant = "elsewhere"), fixture.Services, Token);
        var common = await test.TestAsync(With(a => a.Tenant = "common"), fixture.Services, Token);

        Assert.StartsWith("The client secret is wrong: copy the secret's Value, not its id.", secret.Message);
        Assert.StartsWith("Tenant fake-tenant has no app nobody", client.Message);
        Assert.StartsWith("There's no tenant elsewhere", tenant.Message);
        Assert.Equal("An app signs in to one tenant, not 'common': give its directory (tenant) id.", common.Message);
        Assert.All([secret, client, tenant, common], r => Assert.False(r.Succeeded));
    }

    [Fact]
    public async Task AnAppThatMayNotSearchSites_StillTests_AndSaysToPasteTheSite()
    {
        using var fixture = new GraphFixture();
        fixture.Graph.RefuseSiteSearch = true;

        var result = await Registry.TestAsync("microsoft-app", "app", fixture.Services, Token);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("Sites.Selected: paste a site's address", result.Message);
    }

    [Fact]
    public async Task ASignIn_UsesTheKeptToken_AndSaysWhenItIsntConnected()
    {
        using var fixture = new GraphFixture();
        var test = new MicrosoftCredentialTest();

        var good = await Registry.TestAsync("microsoft-sign-in", "person", fixture.Services, Token);
        var bad = await test.TestAsync(new MicrosoftSignInCredentials { ClientId = "client", ApiUrl = FakeMicrosoftGraph.ApiUrl, CredentialName = "Nobody" }, fixture.Services, Token);

        Assert.True(good.Succeeded, good.Message);
        Assert.Equal($"Signed in as {FakeMicrosoftGraph.Person}; their OneDrive is OneDrive.", good.Message);
        Assert.False(bad.Succeeded);
        Assert.StartsWith("Nobody isn't connected", bad.Message);
        Assert.DoesNotContain(fixture.Graph.Requests, r => r.EndsWith("/token", StringComparison.Ordinal));

        // A personal account signed in through a tenant's address is its guest: the test says so, and how to sign in as the account.
        fixture.Graph.Me = "gears-test_outlook.com#EXT#@contoso.onmicrosoft.com";
        var guest = await Registry.TestAsync("microsoft-sign-in", "person", fixture.Services, Token);
        Assert.False(guest.Succeeded);
        Assert.StartsWith("Signed in as a guest of a tenant (gears-test_outlook.com#EXT#@contoso.onmicrosoft.com)", guest.Message);
        Assert.Contains("consumers", guest.Message);
    }
    #endregion

    #region Storage
    [Fact]
    public async Task AStorage_KeepsToItsFolder_WithPathsFromIt()
    {
        using var fixture = new GraphFixture();
        var graph = fixture.Graph;
        var site = graph.AddSite("Team");
        var documents = graph.Documents(site);
        var root = graph.AddFolder(graph.Root(documents), "Gears");
        var invoices = graph.AddFolder(root, "Invoices");
        var march = graph.AddFile(invoices, "march.pdf", "pdf"u8.ToArray(), "application/pdf");
        var outside = graph.AddFile(graph.Root(documents), "secret.txt", "no"u8.ToArray(), "text/plain");
        var location = new JsonObject { ["site"] = $"https://{FakeMicrosoftGraph.SharePointHost}/sites/team/Shared%20Documents/Forms/AllItems.aspx", ["folder"] = root };
        using var storage = fixture.Storage(location);

        var top = await storage.ListAsync(null, null, 10, Token);
        var found = (await storage.GetAsync(march, Token))!;

        Assert.Equal(["Invoices"], top.Entries.Select(e => e.Name));
        Assert.Equal("/Invoices/march.pdf", found.Path);
        Assert.Equal("application/pdf", found.ContentType);
        Assert.Equal(GraphStorageProvider.QuickXorHash, found.Hash!.Algorithm);
        Assert.Equal(documents, found.Properties[GraphStorageProvider.DriveIdProperty]);
        Assert.StartsWith($"https://{FakeMicrosoftGraph.SharePointHost}/", found.Properties[GraphStorageProvider.WebUrlProperty]);
        Assert.Equal(FakeMicrosoftGraph.Person, found.ModifiedBy);
        Assert.Equal("pdf"u8.ToArray(), await ReadAll(storage, found));
        Assert.Null(await storage.GetAsync(outside, Token));
        Assert.Null(await storage.GetAsync(root, Token));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(found with { Id = outside }, null, Token));
        var tested = await Registry.TestStorageAsync(Microsoft365Connector.StorageKind, location, "app", fixture.Services, Token);
        Assert.Equal("It's reachable: 1 item at the top.", tested.Message);
    }

    [Fact]
    public async Task ALocation_FindsItsDrive_OrSaysWhatsMissing()
    {
        using var fixture = new GraphFixture();
        var graph = fixture.Graph;
        var site = graph.AddSite("Team");
        var records = graph.AddLibrary(site, "Records");
        graph.AddFile(graph.Root(records), "a.txt", "a"u8.ToArray());
        var colleague = graph.AddUser("sam@contoso.test");
        graph.AddFile(graph.Root(colleague), "sam.txt", "s"u8.ToArray());
        graph.AddFile(graph.Root(graph.MyDrive), "mine.txt", "m"u8.ToArray());

        async Task<string> Names(JsonObject location, string credential = "app")
        {
            using var storage = fixture.Storage(location, credential);
            return string.Join(",", (await storage.ListAsync(null, null, 10, Token)).Entries.Select(e => e.Name));
        }
        async Task<string> Refusal(JsonObject location, string credential = "app")
        {
            using var storage = fixture.Storage(location, credential);
            return (await Assert.ThrowsAsync<FileStorageException>(() => storage.ListAsync(null, null, 10, Token))).Message;
        }

        Assert.Equal("a.txt", await Names(new JsonObject { ["site"] = site, ["drive"] = records }));
        Assert.Equal("sam.txt", await Names(new JsonObject { ["where"] = "OneDrive", ["user"] = "sam@contoso.test" }));
        // A library left from choosing SharePoint first is ignored for a OneDrive.
        Assert.Equal("sam.txt", await Names(new JsonObject { ["where"] = "OneDrive", ["user"] = "sam@contoso.test", ["site"] = site, ["drive"] = records }));
        Assert.Equal("mine.txt", await Names(new JsonObject { ["where"] = "OneDrive" }, "person"));
        // A personal account's sign-in reaches its own OneDrive; it has no SharePoint, and says so.
        Assert.Equal("mine.txt", await Names(new JsonObject { ["where"] = "OneDrive" }, "personal"));
        Assert.Equal(PickerForm.PersonalHasNoSharePoint, await Refusal(new JsonObject { ["site"] = site }, "personal"));
        Assert.True((await Registry.TestAsync("microsoft-personal", "personal", fixture.Services, Token)).Succeeded);
        Assert.Equal("Name the SharePoint site: pick it, or paste its address.", await Refusal([]));
        Assert.Equal("An app has no OneDrive of its own: give the user whose OneDrive it is, by email.", await Refusal(new JsonObject { ["where"] = "OneDrive" }));
        Assert.StartsWith("SharePoint has no site https://", await Refusal(new JsonObject { ["site"] = $"https://{FakeMicrosoftGraph.SharePointHost}/sites/elsewhere" }));
        Assert.StartsWith("nobody@contoso.test has no OneDrive", await Refusal(new JsonObject { ["where"] = "OneDrive", ["user"] = "nobody@contoso.test" }));
    }

    [Fact]
    public async Task Deleting_GoesToTheRecycleBin_UnlessTheLocationSaysForGood()
    {
        using var fixture = new GraphFixture();
        var site = fixture.Graph.AddSite("Team");
        using var recycling = fixture.Storage(new JsonObject { ["site"] = site });
        using var deleting = fixture.Storage(new JsonObject { ["site"] = site, ["deletePermanently"] = true });
        var kept = await recycling.WriteAsync(null, "kept.txt", new MemoryStream("a"u8.ToArray()), null, Token);
        var gone = await recycling.WriteAsync(null, "gone.txt", new MemoryStream("b"u8.ToArray()), null, Token);

        await recycling.DeleteAsync(kept, Token);
        await deleting.DeleteAsync(gone, Token);

        Assert.True(fixture.Graph.Item(kept.Id)!.Recycled);
        Assert.Null(fixture.Graph.Item(gone.Id));
        Assert.Empty((await recycling.ListAsync(null, null, 10, Token)).Entries);
        await recycling.DeleteAsync(kept, Token);
    }

    [Fact]
    public async Task Names_AreTakenIgnoringCase_AndOverwriteKeepsTheFilesId()
    {
        using var fixture = new GraphFixture();
        var site = fixture.Graph.AddSite("Team");
        using var storage = fixture.Storage(new JsonObject { ["site"] = site });
        var first = await storage.WriteAsync(null, "Report.txt", new MemoryStream("one"u8.ToArray()), null, Token);

        var taken = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "report.TXT", new MemoryStream("two"u8.ToArray()), null, Token));
        var replaced = await storage.WriteAsync(null, "report.TXT", new MemoryStream("three"u8.ToArray()), new StorageWriteOptions { Overwrite = true }, Token);
        var renamed = await storage.MoveAsync(replaced, null, "REPORT.txt", Token);
        var badName = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "what?.txt", new MemoryStream([1]), null, Token));

        Assert.Equal("Report.txt is already there.", taken.Message);
        Assert.Equal(first.Id, replaced.Id);
        Assert.Equal("Report.txt", replaced.Name);
        Assert.Equal("three"u8.ToArray(), await ReadAll(storage, replaced));
        Assert.Equal("REPORT.txt", renamed.Name);
        Assert.StartsWith("'what?.txt' can't be a file or folder name", badName.Message);
    }

    [Fact]
    public async Task WritingWithProperties_SetsTheLibrarysColumns_OrKeepsNothing()
    {
        using var fixture = new GraphFixture();
        var graph = fixture.Graph;
        var site = graph.AddSite("Team");
        graph.AddColumns(graph.Documents(site), "Customer");
        using var storage = fixture.Storage(new JsonObject { ["site"] = site });

        var written = await storage.WriteAsync(null, "order.txt", new MemoryStream("o"u8.ToArray()),
            new StorageWriteOptions { Properties = new Dictionary<string, string> { ["Customer"] = "Acme" } }, Token);
        var refused = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "other.txt", new MemoryStream("x"u8.ToArray()),
            new StorageWriteOptions { Properties = new Dictionary<string, string> { ["Nope"] = "x" } }, Token));

        Assert.Equal("Acme", graph.Item(written.Id)!.Fields["Customer"]!.GetValue<string>());
        Assert.StartsWith("other.txt wasn't kept: its SharePoint columns (Nope) couldn't be set.", refused.Message);
        Assert.Equal(["order.txt"], (await storage.ListAsync(null, null, 10, Token)).Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task TheChangeFeed_SaysWhatChangedUnderTheFolder_PageByPage()
    {
        using var fixture = new GraphFixture();
        var graph = fixture.Graph;
        var site = graph.AddSite("Team");
        var top = graph.Root(graph.Documents(site));
        var root = graph.AddFolder(top, "Gears");
        var elsewhere = graph.AddFolder(top, "Elsewhere");
        using var storage = fixture.Storage(new JsonObject { ["site"] = site, ["folder"] = root });
        var start = await storage.ChangesAsync(null, Token);
        Assert.Empty(start.Changes);

        var written = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
        var moved = await storage.WriteAsync(null, "b.txt", new MemoryStream("b"u8.ToArray()), null, Token);
        var folder = await storage.CreateFolderAsync(null, "Sub", Token);
        var inside = await storage.WriteAsync(folder.Id, "c.txt", new MemoryStream("c"u8.ToArray()), null, Token);
        graph.Change(written.Id, "changed"u8.ToArray());
        graph.AddFile(elsewhere, "outside.txt", "x"u8.ToArray());
        await storage.MoveAsync(moved, null, "b2.txt", Token);
        await storage.MoveAsync(folder, null, "Renamed", Token);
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
        Assert.Equal(StorageChangeKind.Removed, last[deleted.Id].Kind);
        Assert.Equal(StorageChangeKind.Removed, last[graph.Children(elsewhere).Single().Id].Kind);
        Assert.Empty((await storage.ChangesAsync(since, Token)).Changes);
        Assert.Equal("That isn't a page or change token Microsoft Graph gave for this storage.",
            (await Assert.ThrowsAsync<FileStorageException>(() => storage.ChangesAsync("https://elsewhere.test/v1.0/delta", Token))).Message);
        Assert.StartsWith("Microsoft Graph's change token has expired",
            (await Assert.ThrowsAsync<FileStorageException>(() => storage.ChangesAsync(since.Replace("token=", "token=9"), Token))).Message);
    }
    #endregion

    #region Pickers
    [Fact]
    public async Task ThePickers_FindSites_TheirLibraries_AndFoldersWithTheirPaths()
    {
        using var fixture = new GraphFixture();
        var graph = fixture.Graph;
        var team = graph.AddSite("Team");
        graph.AddSite("Finance");
        var records = graph.AddLibrary(team, "Records");
        var projects = graph.AddFolder(graph.Root(graph.Documents(team)), "Projects");
        var gears = graph.AddFolder(projects, "Gears");
        graph.AddFile(projects, "gears notes.txt", [1]);
        graph.AddUser("sam@contoso.test");

        var sites = await fixture.Options(Microsoft365Connector.Sites, new JsonObject { ["credential"] = "app" });
        var filtered = await fixture.Options(Microsoft365Connector.Sites, new JsonObject { ["credential"] = "app" }, "fin");
        var pasted = await fixture.Options(Microsoft365Connector.Sites, new JsonObject { ["credential"] = "app" }, $"https://{FakeMicrosoftGraph.SharePointHost}/sites/team");
        var libraries = await fixture.Options(Microsoft365Connector.Drives, new JsonObject { ["credential"] = "app", ["site"] = team });
        var oneDrives = await fixture.Options(Microsoft365Connector.Drives, new JsonObject { ["credential"] = "app", ["where"] = "OneDrive", ["user"] = "sam@contoso.test" });
        var top = await fixture.Options(Microsoft365Connector.Folders, new JsonObject { ["credential"] = "app", ["site"] = team });
        var found = await fixture.Options(Microsoft365Connector.Folders, new JsonObject { ["credential"] = "app", ["site"] = team }, "gears");
        var noSite = await Assert.ThrowsAsync<GearsException>(() => fixture.Options(Microsoft365Connector.Drives, new JsonObject { ["credential"] = "app" }));
        // A OneDrive needs no site: its Site picker offers none, and asks Graph nothing (a personal account has no SharePoint).
        var asked = graph.Requests.Count;
        var oneDriveSites = await fixture.Options(Microsoft365Connector.Sites, new JsonObject { ["credential"] = "app", ["where"] = "oneDrive" });
        var personalSites = await fixture.Options(Microsoft365Connector.Sites, new JsonObject { ["credential"] = "personal" });
        var personalLibraries = await Assert.ThrowsAsync<GearsException>(() => fixture.Options(Microsoft365Connector.Drives, new JsonObject { ["credential"] = "personal" }));

        Assert.Equal(["Finance", "Team"], sites.Items.Select(i => i.Label));
        Assert.Equal(["Finance"], filtered.Items.Select(i => i.Label));
        Assert.Equal([team], pasted.Items.Select(i => i.Value));
        Assert.Equal(["Documents", "Records"], libraries.Items.Select(i => i.Label));
        Assert.Contains(records, libraries.Items.Select(i => i.Value));
        Assert.Equal(["OneDrive"], oneDrives.Items.Select(i => i.Label));
        Assert.Equal([(projects, "Projects", "/Projects")], top.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal([(gears, "Gears", "/Projects/Gears")], found.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal("Pick the SharePoint site first.", noSite.Message);
        Assert.Empty(oneDriveSites.Items);
        Assert.Empty(personalSites.Items);
        Assert.Equal(PickerForm.PersonalHasNoSharePoint, personalLibraries.Message);
        Assert.Equal(asked, graph.Requests.Count);
    }
    #endregion

    #region Nodes
    [Fact]
    public async Task TheNodes_ExportPdfs_MakeLinks_AndSetColumns()
    {
        using var fixture = new GraphFixture();
        var graph = fixture.Graph;
        var site = graph.AddSite("Team");
        var drive = graph.Documents(site);
        graph.AddColumns(drive, "Status", "Amount", "Approved");
        var reports = graph.AddFolder(graph.Root(drive), "Reports");
        var doc = graph.AddFile(reports, "Q1 report.docx", "a document"u8.ToArray());
        var input = new WorkState();
        input.Set("drive", drive);
        input.Set("doc", doc);
        input.Set("status", "Final");

        var exported = await ConnectorTestKit.RunNodeAsync<GraphExportPdfNode>(fixture.Services,
            new GraphExportPdfSettings { Credential = "app", Drive = "{{ drive }}", File = "{{ doc }}" }, input, Token);
        var again = await ConnectorTestKit.RunNodeAsync<GraphExportPdfNode>(fixture.Services,
            new GraphExportPdfSettings { Credential = "app", Drive = drive, File = doc }, token: Token);
        var linked = await ConnectorTestKit.RunNodeAsync<GraphShareLinkNode>(fixture.Services,
            new GraphShareLinkSettings { Credential = "app", Drive = drive, File = doc, Type = GraphLinkType.Edit }, token: Token);
        var set = await ConnectorTestKit.RunNodeAsync<GraphSetColumnsNode>(fixture.Services, new GraphSetColumnsSettings
        {
            Credential = "app", Drive = drive, File = doc,
            Columns = [new NamedValue { Name = "Status", Value = "{{ status }}" }, new NamedValue { Name = "Amount", Value = "12.50" }, new NamedValue { Name = "Approved", Value = "true" }]
        }, input, Token);
        var wrong = await ConnectorTestKit.RunNodeAsync<GraphSetColumnsNode>(fixture.Services, new GraphSetColumnsSettings
        {
            Credential = "app", Drive = drive, File = doc, Columns = [new NamedValue { Name = "Nope", Value = "x" }]
        }, token: Token);

        Assert.Equal("Saved Q1 report.pdf.", exported.Result.Message);
        var pdf = graph.Item(exported.State.Values["pdf"]!["id"]!.GetValue<string>())!;
        Assert.Equal(reports, pdf.ParentId);
        Assert.StartsWith("%PDF", Encoding.UTF8.GetString(pdf.Content!));
        Assert.Equal(NodeOutcome.Failure, again.Result.Outcome);
        Assert.Equal("Q1 report.pdf is already there: turn on Replace, or give another name.", again.Result.Message);
        Assert.Equal("Made an edit link for the organization.", linked.Result.Message);
        Assert.StartsWith($"https://{FakeMicrosoftGraph.SharePointHost}/", linked.State.Values["link"]!.GetValue<string>());
        Assert.Equal([("edit", "organization")], graph.Item(doc)!.Links);
        Assert.Equal("Set Status, Amount, Approved.", set.Result.Message);
        Assert.Equal("Final", graph.Item(doc)!.Fields["Status"]!.GetValue<string>());
        Assert.Equal(12.50m, graph.Item(doc)!.Fields["Amount"]!.GetValue<decimal>());
        Assert.True(graph.Item(doc)!.Fields["Approved"]!.GetValue<bool>());
        Assert.Equal(NodeOutcome.Failure, wrong.Result.Outcome);
    }

    [Fact]
    public async Task AnExecuteStep_ChangesNothing()
    {
        using var fixture = new GraphFixture(dryRun: true);
        var graph = fixture.Graph;
        var drive = graph.Documents(graph.AddSite("Team"));
        var doc = graph.AddFile(graph.Root(drive), "plan.docx", "plan"u8.ToArray());

        var exported = await ConnectorTestKit.RunNodeAsync<GraphExportPdfNode>(fixture.Services, new GraphExportPdfSettings { Credential = "app", Drive = drive, File = doc }, token: Token);
        var linked = await ConnectorTestKit.RunNodeAsync<GraphShareLinkNode>(fixture.Services, new GraphShareLinkSettings { Credential = "app", Drive = drive, File = doc }, token: Token);
        var set = await ConnectorTestKit.RunNodeAsync<GraphSetColumnsNode>(fixture.Services,
            new GraphSetColumnsSettings { Credential = "app", Drive = drive, File = doc, Columns = [new NamedValue { Name = "Title", Value = "x" }] }, token: Token);

        Assert.Equal("plan.pdf would be saved (an Execute step saves nothing).", exported.Result.Message);
        Assert.Equal($"A view link to {doc} would be made (an Execute step makes nothing).", linked.Result.Message);
        Assert.Equal("1 column would be set (an Execute step sets nothing).", set.Result.Message);
        Assert.Single(graph.Children(graph.Root(drive)));
        Assert.Empty(graph.Item(doc)!.Links);
        Assert.Empty(graph.Item(doc)!.Fields);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("true", "true")]
    [InlineData("12.5", "12.5")]
    [InlineData("-3", "-3")]
    [InlineData("007", "\"007\"")]
    [InlineData("1,000", "\"1,000\"")]
    [InlineData("Final", "\"Final\"")]
    public void AColumnsValue_IsANumberOrTrueFalse_WhenItReadsAsOne(string text, string? json)
        => Assert.Equal(json, GraphSetColumnsNode.Value(text)?.ToJsonString());
    #endregion
}
