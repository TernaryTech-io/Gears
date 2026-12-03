using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Viewer-Plan step 3: share links. A public link opens with no sign-in while its sharer can
/// still see the file; a signed-in one only for people who can see it; links expire, are revoked,
/// stop with the file or the public switch, and go with the project. Real builds; needs the
/// local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileShareServerTests
{
    [Fact]
    public async Task Links_open_as_shared_and_stop_when_they_should()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shared desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var outsider = await MemberAsync(app, owner, null, "outsider@example.com", null);
        var anyone = app.CreateClient();
        var files = $"/api/projects/{id}/environments/development/files";
        var notes = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=notes.txt", new ByteArrayContent(Encoding.UTF8.GetBytes("Remember the milk."))))).GetProperty("id").GetString()!;

        async Task<(string Id, string Token)> ShareAsync(HttpClient client, bool isPublic, int? days)
        {
            var made = await Ok<JsonElement>(await client.PostAsJsonAsync($"{files}/{notes}/shares", new { @public = isPublic, expiresInDays = days }, Json));
            return (made.GetProperty("share").GetProperty("id").GetString()!, made.GetProperty("token").GetString()!);
        }
        static async Task Gone(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("This link no longer works.", await response.Content.ReadAsStringAsync());
        }

        // A Viewer shares publicly, for 7 days: anyone opens it, with nothing about the project.
        var (publicId, publicToken) = await ShareAsync(viewer, true, 7);
        var shown = await Ok<JsonElement>(await anyone.GetAsync($"/api/shares/{publicToken}"));
        Assert.Equal("notes.txt", shown.GetProperty("name").GetString());
        Assert.Equal(18, shown.GetProperty("size").GetInt64());
        Assert.True(shown.GetProperty("public").GetBoolean());
        Assert.False(shown.TryGetProperty("project", out _));
        var content = await anyone.GetAsync($"/api/shares/{publicToken}/content");
        Assert.Equal("Remember the milk.", await content.Content.ReadAsStringAsync());
        Assert.Equal("no-store", content.Headers.CacheControl?.ToString());
        var part = new HttpRequestMessage(HttpMethod.Get, $"/api/shares/{publicToken}/content");
        part.Headers.Range = new RangeHeaderValue(0, 7);
        var partial = await anyone.SendAsync(part);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal("Remember", await partial.Content.ReadAsStringAsync());
        // The download asks for it as an attachment.
        Assert.Equal("attachment", (await anyone.GetAsync($"/api/shares/{publicToken}/content?download=true")).Content.Headers.ContentDisposition?.DispositionType);

        // A signed-in link: no one signed in is asked to; someone off the project can't; the owner can.
        var (signedId, signedToken) = await ShareAsync(viewer, false, null);
        await Problem(await anyone.GetAsync($"/api/shares/{signedToken}"), 401, "unauthorized");
        await Problem(await outsider.GetAsync($"/api/shares/{signedToken}/content"), 403, "forbidden");
        Assert.Equal("Remember the milk.", await owner.GetStringAsync($"/api/shares/{signedToken}/content"));

        // Only the expiries offered; a deleted file or one that isn't there can't be shared.
        await Problem(await viewer.PostAsJsonAsync($"{files}/{notes}/shares", new { @public = false, expiresInDays = 3 }, Json), 400, "validation");
        await Problem(await viewer.PostAsJsonAsync($"{files}/nothing/shares", new { @public = false }, Json), 404, "not_found");

        // The lists: a Viewer sees their own, the owner everyone's; opens are counted.
        var (ownersId, ownersToken) = await ShareAsync(owner, true, 30);
        var mine = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/shares"));
        Assert.Equal([signedId, publicId], mine.EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        var all = await Ok<JsonElement>(await owner.GetAsync($"{files}/{notes}/shares"));
        Assert.Equal(3, all.GetArrayLength());
        var counted = all.EnumerateArray().Single(s => s.GetProperty("id").GetString() == publicId);
        Assert.Equal(1, counted.GetProperty("opens").GetInt32());
        Assert.Equal("viewer", counted.GetProperty("createdBy").GetString());
        Assert.False(counted.GetProperty("mine").GetBoolean());
        Assert.Equal("Active", counted.GetProperty("state").GetString());
        Assert.DoesNotContain("token", all.ToString(), StringComparison.OrdinalIgnoreCase);

        // Revoking: not someone else's, unless a Builder; then it's gone at once.
        await Problem(await viewer.DeleteAsync($"/api/projects/{id}/shares/{ownersId}"), 403, "forbidden");
        Assert.Equal("Revoked", (await Ok<JsonElement>(await owner.DeleteAsync($"/api/projects/{id}/shares/{ownersId}"))).GetProperty("state").GetString());
        await Gone(await anyone.GetAsync($"/api/shares/{ownersToken}"));
        await Gone(await anyone.GetAsync("/api/shares/not-a-token"));

        // Public links switched off: they stop (shown as Off), and can't be made; back on, they open again.
        // Builders switch them, as a commit with the project; a Viewer can't.
        var sharing = $"/api/projects/{id}/sharing";
        Assert.True((await Ok<JsonElement>(await viewer.GetAsync(sharing))).GetProperty("publicLinks").GetBoolean());
        await Problem(await viewer.PutAsJsonAsync(sharing, new { publicLinks = false }, Json), 403, "forbidden");
        var project = app.Services.GetRequiredService<ProjectService>().Find(Key.Parse(id));
        var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
        var before = await workspace.HeadAsync(project, TestContext.Current.CancellationToken);
        Assert.False((await Ok<JsonElement>(await owner.PutAsJsonAsync(sharing, new { publicLinks = false }, Json))).GetProperty("publicLinks").GetBoolean());
        Assert.False(SharingSettings.Read(workspace.Root(project)).PublicLinks);
        Assert.NotEqual(before, await workspace.HeadAsync(project, TestContext.Current.CancellationToken));
        await Gone(await anyone.GetAsync($"/api/shares/{publicToken}"));
        Assert.Equal("Off", (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/shares"))).EnumerateArray()
            .Single(s => s.GetProperty("id").GetString() == publicId).GetProperty("state").GetString());
        await Problem(await viewer.PostAsJsonAsync($"{files}/{notes}/shares", new { @public = true, expiresInDays = 7 }, Json), 403, "forbidden");
        Assert.Equal("Remember the milk.", await viewer.GetStringAsync($"/api/shares/{signedToken}/content"));
        await Ok<JsonElement>(await owner.PutAsJsonAsync(sharing, new { publicLinks = true }, Json));
        Assert.Equal("Remember the milk.", await anyone.GetStringAsync($"/api/shares/{publicToken}/content"));

        // An expired link stops.
        var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        var expiring = db.Find<GearsFileShare>(q => q.ToList()).Single(s => s.Id.ToString() == publicId);
        var (laterId, laterToken) = await ShareAsync(viewer, true, 1);
        var later = db.Find<GearsFileShare>(q => q.ToList()).Single(s => s.Id.ToString() == laterId);
        later.Expires = DateTime.UtcNow.AddMinutes(-1);
        db.Update(later);
        await Gone(await anyone.GetAsync($"/api/shares/{laterToken}"));

        // A sharer who leaves the project takes their public links with them.
        var viewerId = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .Single(m => m.GetProperty("email").GetString() == "viewer@example.com").GetProperty("userId").GetString()!;
        Assert.True((await owner.DeleteAsync($"/api/projects/{id}/members/{viewerId}")).IsSuccessStatusCode);
        await Gone(await anyone.GetAsync($"/api/shares/{publicToken}"));
        Assert.Equal("Remember the milk.", await owner.GetStringAsync($"/api/shares/{signedToken}/content"));

        // A deleted file's links stop.
        Assert.True((await owner.DeleteAsync($"{files}/{notes}")).IsSuccessStatusCode);
        await Gone(await owner.GetAsync($"/api/shares/{signedToken}/content"));

        // The project's links go with it.
        Assert.NotEmpty(db.Find<GearsFileShare>(q => q.ToList()).Where(s => s.ProjectId == id && s.Id == expiring.Id));
        Assert.True((await owner.DeleteAsync($"/api/projects/{id}")).IsSuccessStatusCode);
        Assert.Empty(db.Find<GearsFileShare>(q => q.ToList()).Where(s => s.ProjectId == id));
    }
}
