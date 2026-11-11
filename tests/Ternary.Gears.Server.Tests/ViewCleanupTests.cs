using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The retired View builder's views are removed from a project, with their places in the menu (the
/// Page Builder's pages stay), as one commit that leaves Development applied; a second run finds
/// nothing. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class ViewCleanupTests
{
    [Fact]
    public async Task The_View_builders_views_and_their_menu_places_are_removed()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Old Views", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Dashboard", new { page = new { name = "Dashboard" } }, Json));

        // What the View builder left: views and a page, committed, and the page in the menu.
        var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
        var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        var project = db.Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var user = db.Find<GearsUser>(q => q.ToList()).First();
        var folder = Path.Combine(workspace.Root(project), ".gears", "views");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "Notes.json"), """{ "kind": "page", "name": "Notes", "order": 0, "items": [] }""");
        await File.WriteAllTextAsync(Path.Combine(folder, "Note table.json"), """{ "kind": "table", "name": "Note table", "model": "Note" }""");
        await File.WriteAllTextAsync(Path.Combine(workspace.Root(project), ".gears", "navigation.json"),
            """{ "menu": [{ "name": "Notes", "children": [{ "name": "Dashboard", "children": [] }] }], "hidden": ["Notes"], "access": {} }""");
        var withViews = await workspace.CommitAsync(project, user, "Views from the View builder", null);
        var environments = app.Services.GetRequiredService<EnvironmentService>();
        environments.MarkApplied(project, EnvironmentSlug.Development, withViews);

        var cleanup = app.Services.GetRequiredService<ViewCleanup>();
        Assert.Contains("Old Views", await cleanup.RunAsync());
        Assert.False(Directory.Exists(folder));
        // The menu keeps the Page Builder's page, moved up from under the removed one.
        var builder = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/app-builder"));
        var menu = builder.GetProperty("navigation").GetProperty("menu");
        Assert.Equal("Dashboard", Assert.Single(menu.EnumerateArray()).GetProperty("name").GetString());
        Assert.Empty(builder.GetProperty("navigation").GetProperty("hidden").EnumerateArray());
        // One commit, applied to Development, with the views gone from it.
        var head = await workspace.HeadAsync(project);
        Assert.NotEqual(withViews, head);
        Assert.Equal(head, environments.Info(project, EnvironmentSlug.Development).AppliedCommit);
        Assert.Empty(await workspace.ReadFilesAtAsync(project, head, ViewCleanup.Folder));
        Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pages"))).GetProperty("pages").EnumerateArray());

        // Nothing left to do.
        Assert.Empty(await cleanup.RunAsync());
        Assert.Equal(head, await workspace.HeadAsync(project));
    }
}
