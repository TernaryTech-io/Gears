using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>Saved queries: private until shared; a shared one changes only by its author or an Owner.</summary>
public class SavedQueryTests
{
    [Fact]
    public async Task Queries_are_private_until_shared_and_change_only_by_their_author_or_an_owner()
    {
        using var host = new GearsHost(Ternary.Gears.Licensing.Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Shop", null, DataSourceProvider.SqlLite);
        var viewer = host.Users.Create("viewer@example.com", "Viewer", "correct horse battery");
        var editor = host.Users.Create("editor@example.com", "Editor", "correct horse battery");
        host.Projects.SetMember(admin, project.Id, viewer.Id, ProjectRole.Viewer);
        host.Projects.SetMember(admin, project.Id, editor.Id, ProjectRole.Editor);
        var queries = host.Services.GetRequiredService<SavedQueryService>();
        var asViewer = host.Projects.Get(viewer, project.Id);
        var asEditor = host.Projects.Get(editor, project.Id);
        var asOwner = host.Projects.Get(admin, project.Id);

        var mine = queries.Create(asViewer, viewer, new SavedQueryInput("Cheap products", false, SavedQueryMode.Editor, EnvironmentKind.Development, "SELECT 1"));
        Assert.True(mine.Mine && mine.CanEdit);
        Assert.Empty(queries.List(asEditor, editor));

        // Shared: everyone sees it; another member can't change it, its author and an Owner can.
        queries.Update(asViewer, viewer, mine.Query.Id, new SavedQueryInput("Cheap products", true, SavedQueryMode.Editor, EnvironmentKind.Development, "SELECT 2"));
        var seen = Assert.Single(queries.List(asEditor, editor));
        Assert.Equal(("Viewer", false, false), (seen.OwnerName, seen.Mine, seen.CanEdit));
        var refused = Assert.Throws<GearsException>(() => queries.Delete(asEditor, editor, mine.Query.Id));
        Assert.Equal(GearsError.Forbidden, refused.Error);
        Assert.True(Assert.Single(queries.List(asOwner, admin)).CanEdit);

        queries.Delete(asOwner, admin, mine.Query.Id);
        Assert.Empty(queries.List(asViewer, viewer));
    }
}
