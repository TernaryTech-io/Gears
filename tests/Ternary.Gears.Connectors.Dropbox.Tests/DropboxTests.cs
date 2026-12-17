using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors.Dropbox.Testing;
using Ternary.Gears.Connectors.Testing;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Connectors.Dropbox.Tests;

/// <summary>
/// A fake Dropbox with Pat (a person on their own) and Sam (on a team), their sign-ins in the
/// Vault as <c>pat</c> and <c>sam</c>, and services that send requests to it.
/// </summary>
public sealed class DropboxFixture : IDisposable
{
    public FakeDropbox Dropbox { get; } = new();
    public MemorySecrets Secrets { get; } = new();
    public ServiceProvider Services { get; }
    public string Pat { get; }
    public string Sam { get; }
    public string Team { get; }
    public DropboxSignInCredentials PatSignIn { get; }

    public DropboxFixture(bool dryRun = false)
    {
        Pat = Dropbox.AddAccount("pat@example.test", "Pat");
        Team = Dropbox.AddTeam();
        Sam = Dropbox.AddAccount("sam@example.test", "Sam", Team);
        PatSignIn = SignIn(Pat);
        Secrets.SetCredential("pat", PatSignIn);
        Secrets.SetCredential("sam", SignIn(Sam));
        Services = ConnectorTestKit.Services(Secrets, s =>
        {
            s.AddSingleton<HttpMessageHandler>(Dropbox);
            s.AddSingleton(new NodeRunOptions { DryRun = dryRun });
        });
    }

    private DropboxSignInCredentials SignIn(string account)
    {
        var (access, refresh) = Dropbox.SignIn("app-key", account);
        return new DropboxSignInCredentials
        {
            ClientId = "app-key", ApiUrl = FakeDropbox.ApiUrl, ContentUrl = FakeDropbox.ContentUrl, TokenUrl = FakeDropbox.TokenUrl,
            Token = new OAuth2Token(access, "bearer", DateTimeOffset.UtcNow.AddHours(4), refresh, null, DateTimeOffset.UtcNow)
        };
    }

    /// <summary>Pat's own space.</summary>
    public string PatsSpace => Dropbox.Home(Pat);

    public DropboxStorageProvider Storage(JsonObject location, string credential = "pat")
        => (DropboxStorageProvider)DropboxTests.Registry.CreateStorage(DropboxConnector.StorageKind, location, credential, Services);

    public Task<OptionsPage> Options(JsonObject settings, string? filter = null, string? cursor = null)
        => DropboxTests.Registry.OptionsAsync(DropboxConnector.Folders, new OptionsRequest(settings, filter, cursor), Services, TestContext.Current.CancellationToken);

    public void Dispose()
    {
        Services.Dispose();
        Dropbox.Dispose();
    }
}

/// <summary>The Dropbox connector as Gears finds and uses it, against the fake Dropbox.</summary>
public class DropboxTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static ConnectorRegistry Registry { get; } = ConnectorRegistry.FromAssemblies(typeof(DropboxStorageCapability).Assembly);

    private static async Task<byte[]> ReadAll(IStorageProvider storage, StorageEntry entry, ByteRange? range = null)
    {
        await using var stream = await storage.OpenReadAsync(entry, range, Token);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Token);
        return copy.ToArray();
    }

    #region The connector
    [Fact]
    public void TheRegistry_FindsTheConnector_WithItsSignIn()
    {
        var connector = Registry.Find(DropboxConnector.Key)!;

        Assert.Equal("Dropbox", connector.Name);
        Assert.Equal(["dropbox-sign-in"], connector.Credentials);
        Assert.Equal([DropboxConnector.StorageKind], connector.Storages);
        Assert.Equal([DropboxConnector.Folders], connector.Options);
        Assert.Equal(["dropbox.share-link"], connector.NodeTypes);
        var kind = Registry.StorageKind(DropboxConnector.StorageKind)!;
        Assert.Equal("dropbox-sign-in", kind.Credentials);
        Assert.Equal(DropboxConnector.Folders, kind.Settings.Single(f => f.Name == "folder").Source);
        var signIn = Registry.Shape("dropbox-sign-in")!;
        Assert.Equal(CredentialKind.OAuth2AuthorizationCode, signIn.Kind);
        Assert.Equal(DropboxConnector.AuthorizeUrl, signIn.Fields.Single(f => f.Name == "authorizeUrl").Default!.GetValue<string>());
        Assert.Equal("token_access_type=offline", signIn.Fields.Single(f => f.Name == "extraParameters").Default!.GetValue<string>());
        Assert.True(signIn.Fields.Single(f => f.Name == "usePkce").Default!.GetValue<bool>());
        Assert.Contains("files.content.write", signIn.Fields.Single(f => f.Name == "scopes").Default!.GetValue<string>());
        Assert.True(Registry.HasTest("dropbox-sign-in"));
    }

    [Fact]
    public async Task ASignIn_SaysWhoItIs_AndWhetherThereIsATeamSpace_AndItsRefreshTokenLasts()
    {
        using var fixture = new DropboxFixture();
        fixture.Dropbox.AddFile(fixture.PatsSpace, "/notes.txt", [1]);
        var http = new HttpClient(fixture.Dropbox, disposeHandler: false);

        var pat = await Registry.TestAsync("dropbox-sign-in", "pat", fixture.Services, Token);
        var sam = await Registry.TestAsync("dropbox-sign-in", "sam", fixture.Services, Token);
        var nobody = await new DropboxCredentialTest().TestAsync(new DropboxSignInCredentials { ClientId = "app-key", CredentialName = "Nobody" }, fixture.Services, Token);
        var first = fixture.PatSignIn.Token!;
        var refreshed = await OAuth2.RefreshAsync(http, fixture.PatSignIn, first, token: Token);
        var again = await OAuth2.RefreshAsync(http, fixture.PatSignIn, refreshed, token: Token);

        Assert.Equal("Signed in as pat@example.test; their Dropbox has 1 item at the top.", pat.Message);
        Assert.Equal("Signed in as sam@example.test, with a team space; their Dropbox has 0 items at the top.", sam.Message);
        Assert.StartsWith("Nobody isn't connected", nobody.Message);
        Assert.Equal(first.RefreshToken, refreshed.RefreshToken);
        Assert.NotEqual(first.AccessToken, refreshed.AccessToken);
        Assert.Equal(first.RefreshToken, again.RefreshToken);
        Assert.Equal("refresh_token", fixture.Dropbox.LastTokenRequest!["grant_type"]);
    }
    #endregion

    #region Storage
    [Fact]
    public async Task AStorage_KeepsToItsFolder_WithPathsFromIt()
    {
        using var fixture = new DropboxFixture();
        var box = fixture.Dropbox;
        var space = fixture.PatsSpace;
        var root = box.AddFolder(space, "/Clients/Acme");
        var march = box.AddFile(space, "/Clients/Acme/Invoices/March.pdf", "pdf"u8.ToArray());
        var outside = box.AddFile(space, "/Clients/secret.txt", "no"u8.ToArray());
        var invoices = box.Item(march)!.Path[..box.Item(march)!.Path.LastIndexOf('/')];
        using var byId = fixture.Storage(new JsonObject { ["folder"] = root });
        using var byPath = fixture.Storage(new JsonObject { ["folder"] = "clients/ACME/" });

        var top = await byId.ListAsync(null, null, 10, Token);
        var folderId = top.Entries.Single().Id;
        var inside = await byId.ListAsync(folderId, null, 10, Token);
        var file = await byPath.GetAsync(march, Token);

        Assert.Equal([("Invoices", "/Invoices", true)], top.Entries.Select(e => (e.Name, e.Path, e.IsFolder)));
        Assert.Equal("/Clients/Acme/Invoices", invoices);
        Assert.Equal([("March.pdf", "/Invoices/March.pdf")], inside.Entries.Select(e => (e.Name, e.Path)));
        Assert.Equal(new StorageHash(DropboxStorageProvider.ContentHash, FakeDropbox.Hash("pdf"u8.ToArray())), file!.Hash);
        Assert.Equal(box.Item(march)!.Rev, file.ETag);
        Assert.Equal("pdf"u8.ToArray(), await ReadAll(byId, file));
        Assert.Equal("df"u8.ToArray(), await ReadAll(byId, file, new ByteRange(1, 5)));
        Assert.Null(await byId.GetAsync(outside, Token));
        Assert.Null(await byId.GetAsync(root, Token));
        Assert.Null(await byId.GetAsync("not-an-id", Token));
        Assert.Equal($"There's no folder {outside}.", (await Assert.ThrowsAsync<FileStorageException>(() => byId.ListAsync(outside, null, 10, Token))).Message);
        Assert.Equal("Dropbox has no folder /Nowhere.",
            (await Assert.ThrowsAsync<FileStorageException>(() => fixture.Storage(new JsonObject { ["folder"] = "/Nowhere" }).ListAsync(null, null, 10, Token))).Message);
    }

    [Fact]
    public async Task ATeamSpace_IsWhereItsTeamFoldersAre_AndOnlyATeamHasOne()
    {
        using var fixture = new DropboxFixture();
        fixture.Dropbox.AddFolder(fixture.Team, "/Team Folder");
        fixture.Dropbox.AddFile(fixture.Dropbox.Home(fixture.Sam), "/mine.txt", [1]);
        using var team = fixture.Storage(new JsonObject { ["space"] = "Team" }, "sam");
        using var own = fixture.Storage(new JsonObject(), "sam");
        using var noTeam = fixture.Storage(new JsonObject { ["space"] = "Team" });

        Assert.Equal(["Team Folder"], (await team.ListAsync(null, null, 10, Token)).Entries.Select(e => e.Name));
        Assert.Equal(["mine.txt"], (await own.ListAsync(null, null, 10, Token)).Entries.Select(e => e.Name));
        Assert.Equal("pat@example.test has no team space: pick Personal.",
            (await Assert.ThrowsAsync<FileStorageException>(() => noTeam.ListAsync(null, null, 10, Token))).Message);
    }

    [Fact]
    public async Task AWholeRead_IsCheckedAgainstTheContentHash()
    {
        using var fixture = new DropboxFixture();
        fixture.Dropbox.AddFile(fixture.PatsSpace, "/a.txt", "content"u8.ToArray());
        using var storage = fixture.Storage(new JsonObject());
        var entry = (await storage.ListAsync(null, null, 10, Token)).Entries.Single();
        fixture.Dropbox.CorruptDownloads = true;

        var e = await Assert.ThrowsAsync<FileStorageException>(() => ReadAll(storage, entry));
        var part = await ReadAll(storage, entry, new ByteRange(1, 3));

        Assert.StartsWith("a.txt's content didn't match its content hash", e.Message);
        Assert.Equal("ont"u8.ToArray(), part);
    }

    [Fact]
    public async Task Deleting_LeavesItToTheRecoveryWindow_OrForGood_OnATeam()
    {
        using var fixture = new DropboxFixture();
        using var recoverable = fixture.Storage(new JsonObject());
        using var personalForGood = fixture.Storage(new JsonObject { ["deletePermanently"] = true });
        using var teamForGood = fixture.Storage(new JsonObject { ["deletePermanently"] = true }, "sam");
        var kept = await recoverable.WriteAsync(null, "kept.txt", new MemoryStream([1]), null, Token);
        var refused = await personalForGood.WriteAsync(null, "refused.txt", new MemoryStream([1]), null, Token);
        var gone = await teamForGood.WriteAsync(null, "gone.txt", new MemoryStream([1]), null, Token);

        await recoverable.DeleteAsync(kept, Token);
        var e = await Assert.ThrowsAsync<FileStorageException>(() => personalForGood.DeleteAsync(refused, Token));
        await teamForGood.DeleteAsync(gone, Token);
        await recoverable.DeleteAsync(kept, Token);

        Assert.True(fixture.Dropbox.Item(kept.Id)!.Deleted);
        Assert.Null(await recoverable.GetAsync(kept.Id, Token));
        Assert.StartsWith("Dropbox didn't delete refused.txt for good: only Dropbox for teams allows it.", e.Message);
        Assert.Null(fixture.Dropbox.Item(gone.Id));
    }

    [Fact]
    public async Task Names_AreTakenIgnoringCase_AndOverwriteKeepsTheFilesIdAndName()
    {
        using var fixture = new DropboxFixture();
        using var storage = fixture.Storage(new JsonObject());
        var first = await storage.WriteAsync(null, "Report.txt", new MemoryStream("one"u8.ToArray()), null, Token);
        var folder = await storage.CreateFolderAsync(null, "Sub", Token);

        var taken = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "REPORT.TXT", new MemoryStream([1]), null, Token));
        var second = await storage.WriteAsync(null, "report.TXT", new MemoryStream("two!"u8.ToArray()), new StorageWriteOptions { Overwrite = true }, Token);
        var onFolder = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "sub", new MemoryStream([1]), new StorageWriteOptions { Overwrite = true }, Token));
        var folderTaken = await Assert.ThrowsAsync<FileStorageException>(() => storage.CreateFolderAsync(null, "SUB", Token));
        var moveTaken = await Assert.ThrowsAsync<FileStorageException>(() => storage.MoveAsync(folder, null, "report.txt", Token));
        var recased = await storage.MoveAsync(folder, null, "SUB", Token);
        var badName = await Assert.ThrowsAsync<FileStorageException>(() => storage.WriteAsync(null, "a/b", new MemoryStream([1]), null, Token));

        Assert.Equal("Report.txt is already there.", taken.Message);
        Assert.Equal((first.Id, "Report.txt", 4L), (second.Id, second.Name, second.Size!.Value));
        Assert.NotEqual(first.ETag, second.ETag);
        Assert.Equal("Sub is a folder: it can't be replaced with content.", onFolder.Message);
        Assert.Equal("Sub is already there.", folderTaken.Message);
        Assert.Equal("Report.txt is already there.", moveTaken.Message);
        Assert.Equal(("/SUB", folder.Id), (recased.Path, recased.Id));
        Assert.StartsWith("'a/b' can't be a file or folder name in Dropbox", badName.Message);
    }

    [Fact]
    public async Task MovingAndCopying_StayInTheStorage_AndAFolderCantGoInsideItself()
    {
        using var fixture = new DropboxFixture();
        var root = fixture.Dropbox.AddFolder(fixture.PatsSpace, "/Gears");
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
    public async Task ListingPagesGoOnFromDropboxsCursor()
    {
        using var fixture = new DropboxFixture();
        for (var i = 0; i < 5; i++)
            fixture.Dropbox.AddFile(fixture.PatsSpace, $"/f{i}.txt", [1]);
        using var storage = fixture.Storage(new JsonObject());

        List<string> names = [];
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await storage.ListAsync(null, cursor, 2, Token);
            names.AddRange(page.Entries.Select(e => e.Name));
            cursor = page.Cursor;
            pages++;
        }
        while (cursor != null);

        Assert.Equal(3, pages);
        Assert.Equal(["f0.txt", "f1.txt", "f2.txt", "f3.txt", "f4.txt"], names);
    }

    [Fact]
    public async Task TheChangeFeed_SaysWhatChangedUnderTheFolder_PageByPage()
    {
        using var fixture = new DropboxFixture();
        var box = fixture.Dropbox;
        var space = fixture.PatsSpace;
        var root = box.AddFolder(space, "/Gears");
        box.AddFolder(space, "/Elsewhere");
        box.ChangesPageSize = 3;
        using var storage = fixture.Storage(new JsonObject { ["folder"] = root });
        var start = await storage.ChangesAsync(null, Token);
        Assert.Empty(start.Changes);

        var written = await storage.WriteAsync(null, "a.txt", new MemoryStream("a"u8.ToArray()), null, Token);
        var renamed = await storage.WriteAsync(null, "b.txt", new MemoryStream("b"u8.ToArray()), null, Token);
        var folder = await storage.CreateFolderAsync(null, "Sub", Token);
        var inside = await storage.WriteAsync(folder.Id, "c.txt", new MemoryStream("c"u8.ToArray()), null, Token);
        var leaving = await storage.WriteAsync(null, "leaving.txt", new MemoryStream("l"u8.ToArray()), null, Token);
        box.Change(written.Id, "changed"u8.ToArray());
        box.AddFile(space, "/Elsewhere/outside.txt", "x"u8.ToArray());
        await storage.MoveAsync(renamed, null, "b2.txt", Token);
        await storage.MoveAsync(folder, null, "Renamed", Token);
        using (var client = DropboxClient.For(fixture.PatSignIn, fixture.Services))
            await client.MoveAsync(leaving.Id, "/Elsewhere/left.txt", Token);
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
        Assert.Equal("/b2.txt", last[renamed.Id].Entry!.Path);
        Assert.Equal("/Renamed/c.txt", last[inside.Id].Entry!.Path);
        Assert.Equal(StorageChangeKind.Removed, last[leaving.Id].Kind);
        Assert.Equal(StorageChangeKind.Removed, last[deleted.Id].Kind);
        Assert.DoesNotContain(changes, c => c.Entry?.Name == "outside.txt");
        Assert.Empty((await storage.ChangesAsync(since, Token)).Changes);
        box.ExpireCursors();
        Assert.StartsWith("Dropbox's change cursor has expired",
            (await Assert.ThrowsAsync<FileStorageException>(() => storage.ChangesAsync(since, Token))).Message);
    }
    #endregion

    #region Picker
    [Fact]
    public async Task ThePicker_FindsTopFolders_AndFoldersBySearch_InEitherSpace()
    {
        using var fixture = new DropboxFixture();
        var box = fixture.Dropbox;
        var projects = box.AddFolder(fixture.PatsSpace, "/Projects");
        var gears = box.AddFolder(fixture.PatsSpace, "/Projects/Gears");
        box.AddFile(fixture.PatsSpace, "/Projects/gears notes.txt", [1]);
        var teamGears = box.AddFolder(fixture.Team, "/Gears Team");

        var top = await fixture.Options(new JsonObject { ["credential"] = "pat" });
        var found = await fixture.Options(new JsonObject { ["credential"] = "pat" }, "gears");
        var team = await fixture.Options(new JsonObject { ["credential"] = "sam", ["space"] = "Team" }, "gears");
        var noTeam = await Assert.ThrowsAsync<GearsException>(() => fixture.Options(new JsonObject { ["credential"] = "pat", ["space"] = "Team" }));

        Assert.Equal([(projects, "Projects", "/Projects")], top.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal([(gears, "Gears", "/Projects/Gears")], found.Items.Select(i => (i.Value, i.Label, i.Description)));
        Assert.Equal([teamGears], team.Items.Select(i => i.Value));
        Assert.Equal("pat@example.test has no team space: pick Personal.", noTeam.Message);
    }
    #endregion

    #region Node
    [Fact]
    public async Task TheNode_MakesASharedLink_OrGivesTheOneThereIs()
    {
        using var fixture = new DropboxFixture();
        var doc = fixture.Dropbox.AddFile(fixture.PatsSpace, "/Reports/Q1.pdf", "pdf"u8.ToArray());
        var input = new WorkState();
        input.Set("doc", doc);

        var linked = await ConnectorTestKit.RunNodeAsync<DropboxShareLinkNode>(fixture.Services,
            new DropboxShareLinkSettings { Credential = "pat", File = "{{ doc }}" }, input, Token);
        var again = await ConnectorTestKit.RunNodeAsync<DropboxShareLinkNode>(fixture.Services,
            new DropboxShareLinkSettings { Credential = "pat", File = "reports/q1.PDF", Access = DropboxLinkAccess.Editor }, token: Token);
        var team = await ConnectorTestKit.RunNodeAsync<DropboxShareLinkNode>(fixture.Services,
            new DropboxShareLinkSettings { Credential = "pat", File = "/Reports", Audience = DropboxLinkAudience.Team }, token: Token);
        var missing = await ConnectorTestKit.RunNodeAsync<DropboxShareLinkNode>(fixture.Services,
            new DropboxShareLinkSettings { Credential = "pat", File = "/nothing.txt" }, token: Token);

        Assert.Equal("Shared Q1.pdf with a link for anyone with it.", linked.Result.Message);
        var url = linked.State.Values["link"]!["url"]!.GetValue<string>();
        Assert.StartsWith("https://www.dropbox.fake.test/scl/fi/", url);
        Assert.Equal(("public", "viewer"), (fixture.Dropbox.Item(doc)!.Link!.Value.Audience, fixture.Dropbox.Item(doc)!.Link!.Value.Access));
        Assert.Equal(url, again.State.Values["link"]!["url"]!.GetValue<string>());
        Assert.Equal(NodeOutcome.Failure, team.Result.Outcome);
        Assert.Equal("Dropbox has no /nothing.txt, or the sign-in can't see it.", missing.Result.Message);
    }

    [Fact]
    public async Task AnExecuteStep_MakesNoLink()
    {
        using var fixture = new DropboxFixture(dryRun: true);
        var doc = fixture.Dropbox.AddFile(fixture.PatsSpace, "/plan.txt", [1]);

        var linked = await ConnectorTestKit.RunNodeAsync<DropboxShareLinkNode>(fixture.Services, new DropboxShareLinkSettings { Credential = "pat", File = doc }, token: Token);

        Assert.Equal($"A link to {doc} for anyone with it would be made (an Execute step makes nothing).", linked.Result.Message);
        Assert.Null(fixture.Dropbox.Item(doc)!.Link);
    }
    #endregion
}
