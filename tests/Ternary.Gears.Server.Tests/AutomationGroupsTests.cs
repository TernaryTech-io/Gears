using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Pipelines' and workflows' groups (.gears/groups.json): System first in each (Gears' own, fixed),
/// the project's groups in order, items moved between them, each change committed at once; a
/// renamed pipeline keeps its place, a deleted one leaves its group.
/// </summary>
public class AutomationGroupsTests
{
    private static object Pipeline(string name) => new { pipeline = new { name, nodes = new object[] { new { id = "a", type = "Code", settings = (object)new { code = "(NodeContext context) => Success()" } } }, connections = Array.Empty<object>() } };

    [Fact]
    public async Task Pipelines_are_grouped_moved_and_kept_in_their_group_through_a_rename()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Grouped", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        foreach (var name in new[] { "orders", "customers", "cleanup" })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Pipeline(name), Json));
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var groups = $"/api/projects/{id}/automation-groups/pipelines";
        static List<(string, string[])> Read(JsonElement state) => [.. state.GetProperty("groups").EnumerateArray()
            .Select(g => (g.GetProperty("name").GetString()!, g.GetProperty("items").EnumerateArray().Select(i => i.GetString()!).ToArray()))];

        // At first: only System, empty, in both lists.
        Assert.Equal([("System", Array.Empty<string>())], Read(await Ok<JsonElement>(await viewer.GetAsync(groups))));
        Assert.Equal([("System", Array.Empty<string>())], Read(await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/automation-groups/workflows"))));

        // Two groups, with items in order.
        object Body(params (string Name, string[] Items)[] list) => new { groups = list.Select(g => new { name = g.Name, items = g.Items }) };
        await Problem(await viewer.PutAsJsonAsync(groups, Body(("System", []), ("Imports", ["orders"])), Json), 403, "forbidden");
        var state = Read(await Ok<JsonElement>(await owner.PutAsJsonAsync(groups, Body(("System", []), ("Imports", ["orders", "customers"]), ("Upkeep", ["cleanup"])), Json)));
        Assert.Equal([("System", []), ("Imports", ["orders", "customers"]), ("Upkeep", ["cleanup"])], state.Select(g => (g.Item1, g.Item2)).ToList(), new GroupComparer());

        // The rules: System stays and stays Gears'; names; items that exist, once.
        await Problem(await owner.PutAsJsonAsync(groups, Body(("Imports", ["orders"])), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(groups, Body(("System", ["orders"])), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(groups, Body(("System", []), ("Ungrouped", ["orders"])), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(groups, Body(("System", []), ("A", ["orders"]), ("a", [])), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(groups, Body(("System", []), ("A", ["orders"]), ("B", ["orders"])), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(groups, Body(("System", []), ("A", ["nowhere"])), Json), 400, "validation");

        // Committed on Development, as the file; no build waits for it.
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
        Assert.Equal("Arrange the pipelines' groups", (await workspace.LogAsync(project, 1))[0].Subject);
        Assert.Contains("\"Imports\"", File.ReadAllText(Path.Combine(workspace.Root(project), ".gears", "groups.json")));
        Assert.Equal(0, (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"))).GetProperty("saves").GetInt32());

        // A renamed pipeline keeps its place; a deleted one leaves its group.
        var orders = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines/orders"));
        var renamed = JsonSerializer.SerializeToNode(orders.GetProperty("pipeline"), Json)!.AsObject();
        renamed["name"] = "sales";
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pipelines/orders", new { pipeline = renamed }, Json));
        await Ok<JsonElement>(await owner.DeleteAsync($"/api/projects/{id}/pipelines/cleanup"));
        state = Read(await Ok<JsonElement>(await viewer.GetAsync(groups)));
        Assert.Equal([("System", []), ("Imports", ["sales", "customers"]), ("Upkeep", [])], state.Select(g => (g.Item1, g.Item2)).ToList(), new GroupComparer());
    }

    private sealed class GroupComparer : IEqualityComparer<(string, string[])>
    {
        public bool Equals((string, string[]) x, (string, string[]) y) => x.Item1 == y.Item1 && x.Item2.SequenceEqual(y.Item2);
        public int GetHashCode((string, string[]) obj) => obj.Item1.GetHashCode();
    }
}
