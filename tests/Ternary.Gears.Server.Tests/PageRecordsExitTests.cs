using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A record page end to end. A Projects page goes to a Project page with <c>?id=</c>; it loads that
/// project (a Record item), titles itself <c>{{ project.record.Name }}</c>, lists its tasks through a
/// child item that follows the relation to them (none without a project; a relation it can't follow is
/// refused), and shows its files. A saved query "My recent tasks" is the reader's own (<c>{{ user.email }}</c>)
/// from the last 30 days (<c>{{ addDays(today, -30) }}</c>), worked out for whoever reads it. Records
/// made through the running app; reads as the app's pages make them. Real builds; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class PageRecordsExitTests
{
    [Fact]
    public async Task A_project_page_loads_its_project_its_tasks_and_files_and_my_tasks_are_mine()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Field Desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Project", relations = Array.Empty<object>(), properties = new object[] { new { name = "Name", type = "String", maxLength = 100, required = true } } },
                new
                {
                    name = "Task",
                    relations = new object[] { new { name = "Project", kind = "HasOne", target = "Project" } },
                    properties = new object[]
                    {
                        new { name = "Title", type = "String", maxLength = 100, required = true },
                        new { name = "Owner", type = "String", maxLength = 200, nullable = true },
                        new { name = "Due", type = "Date", nullable = true }
                    }
                }
            }
        });
        var env = $"/api/projects/{id}/environments/development";
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));

        // ---- Records, through the app ----
        const string api = "api/field-desk";
        async Task<string> MakeAsync(string model, object record)
        {
            var created = await owner.PostAsJsonAsync($"/apps/{id}/development/{api}/{model}", record, Json);
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            return JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").ToString();
        }
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        string Day(int days) => today.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var apollo = await MakeAsync("project", new { name = "Apollo" });
        var gemini = await MakeAsync("project", new { name = "Gemini" });
        await MakeAsync("task", new { title = "Survey", owner = "alan@example.com", due = Day(-5), projectId = apollo });
        await MakeAsync("task", new { title = "Archive", owner = "grace@example.com", due = Day(-60), projectId = apollo });
        await MakeAsync("task", new { title = "Wiring", owner = "alan@example.com", due = Day(-10), projectId = gemini });

        // ---- The pages ----
        var pages = $"/api/projects/{id}/pages";
        object Layout(int y) => new { x = 0, y, w = 12, h = 20 };
        var projectItem = new { id = "d-project", name = "project", kind = "record", model = "Project", recordId = "{{ page.params.id }}" };
        object Tasks(string relation = "Task.Project", string kind = "model")
            => new { id = "d-tasks", name = "tasks", kind, model = "Task", parent = "d-project", relation };
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Project", new
        {
            page = new
            {
                name = "Project", @params = new[] { new { name = "id", type = "text" } },
                props = new { title = "{{ project.record.Name }}" },
                data = new object[] { projectItem, Tasks() },
                components = new object[]
                {
                    new { id = "t", type = "table", name = "taskTable", layout = Layout(0), props = new { data = new { item = "tasks", pageSize = 25 } } },
                    new { id = "f", type = "recordFiles", name = "files", layout = Layout(20), props = new { model = "Project", record = "{{ project.record.Id }}" } }
                }
            }
        }, Json));
        // A child follows a relation of its parent's model, of its kind: a list of tasks is a Model item.
        object ProjectPage(object tasks) => new
        {
            page = new { name = "Project", @params = new[] { new { name = "id", type = "text" } }, data = new object[] { projectItem, tasks } }
        };
        static async Task RefusedAsync(HttpResponseMessage response, string says)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == System.Net.HttpStatusCode.BadRequest, body);
            Assert.Contains(says, body);
        }
        await RefusedAsync(await owner.PutAsJsonAsync($"{pages}/Project", ProjectPage(Tasks(relation: "Task.Owner")), Json),
            "Project has no relation Task.Owner a child item can follow. It has Task.Project.");
        await RefusedAsync(await owner.PutAsJsonAsync($"{pages}/Project", ProjectPage(Tasks(kind: "record")), Json),
            "Project.Task.Project is a list of Task: its child item is a Model item.");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Projects", new
        {
            page = new
            {
                name = "Projects",
                data = new[] { new { id = "d-projects", name = "projects", model = "Project" } },
                components = new object[]
                {
                    new
                    {
                        id = "t", type = "table", name = "projectTable", layout = Layout(0), props = new { data = new { item = "projects", pageSize = 25 } },
                        events = new[] { new { id = "go", @event = "rowClick", action = "goTo", @params = new { page = "Project", values = new { id = "{{ projectTable.selectedRow.Id }}" } } } }
                    }
                }
            }
        }, Json));
        var mine = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "My recent tasks", shared = true, mode = "Builder",
            definition = JsonSerializer.Serialize(new
            {
                source = "Task", columns = new[] { "Title", "Due" },
                filter = new
                {
                    kind = "group", logic = "And",
                    children = new object[]
                    {
                        new { kind = "condition", field = "Owner", @operator = "Equals", value = "{{ user.email }}" },
                        new { kind = "condition", field = "Due", @operator = "GreaterThanOrEqual", value = "{{ addDays(today, -30) }}" }
                    }
                }
            }, Json)
        }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Mine", new
        {
            page = new { name = "Mine", data = new[] { new { id = "d-mine", name = "mine", kind = "query", query = mine } } }
        }, Json));

        // ---- Read as the app's pages read ----
        var data = $"{env}/page-data";
        static List<string?> Column(JsonElement result, string name)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ValueKind == JsonValueKind.Null ? null : r[index].ToString())];
        }
        async Task<JsonElement> ReadAsync(HttpClient who, string page, string item, object? values = null)
            => await Ok<JsonElement>(await who.PostAsJsonAsync(data, new { page, item, values, skip = 0, take = 25, timeZone = "UTC" }, Json));

        // The Projects page lists them; a row's click goes to the Project page with its id.
        Assert.Equal(["Apollo", "Gemini"], Column(await ReadAsync(owner, "Projects", "projects"), "Name").Order());

        // The Project page with ?id=Apollo's: its record, and its tasks by the record's Id (the page sends it as $parent); none without a project.
        var project = await ReadAsync(owner, "Project", "project", new Dictionary<string, object> { ["$record"] = apollo });
        Assert.Equal(["Apollo"], Column(project, "Name"));
        Assert.Equal(["Archive", "Survey"], Column(await ReadAsync(owner, "Project", "tasks", new Dictionary<string, object> { ["$parent"] = apollo }), "Title").Order());
        Assert.Equal(["Wiring"], Column(await ReadAsync(owner, "Project", "tasks", new Dictionary<string, object> { ["$parent"] = gemini }), "Title"));
        Assert.Empty(Column(await ReadAsync(owner, "Project", "tasks"), "Title"));
        Assert.Empty(Column(await ReadAsync(owner, "Project", "project", new Dictionary<string, object> { ["$record"] = "000000000000000000000000" }), "Name"));

        // Its files: one uploaded and linked to Apollo is the Record files component's.
        var file = (await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName=charter.pdf", new ByteArrayContent(Encoding.UTF8.GetBytes("charter"))))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/files/{file}/links", new { model = "Project", record = apollo }, Json));
        var files = await Ok<JsonElement>(await owner.GetAsync($"{env}/files/linked?model=Project&record={apollo}"));
        Assert.Equal("charter.pdf", files.EnumerateArray().Single().GetProperty("file").GetProperty("fileName").GetString());

        // The app has the page, as saved: its Record item, and the child item kept to it.
        var runtime = await Ok<JsonElement>(await owner.GetAsync($"{env}/runtime"));
        var projectPage = runtime.GetProperty("pages").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Project");
        Assert.Equal("record", projectPage.GetProperty("data")[0].GetProperty("kind").GetString());
        Assert.Equal(("d-project", "Task.Project"), (projectPage.GetProperty("data")[1].GetProperty("parent").GetString(),
            projectPage.GetProperty("data")[1].GetProperty("relation").GetString()));

        // My recent tasks: each reader's own, from the last 30 days.
        var alan = await MemberAsync(app, owner, id, "alan@example.com", "Viewer");
        var grace = await MemberAsync(app, owner, id, "grace@example.com", "Viewer");
        Assert.Equal(["Survey", "Wiring"], Column(await ReadAsync(alan, "Mine", "mine"), "Title").Order());
        // Grace's is 60 days old.
        Assert.Empty(Column(await ReadAsync(grace, "Mine", "mine"), "Title"));
    }
}
