using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Page data format 4 end to end (Page-Data-Plan step 4.4), on a real app:
/// <list type="bullet">
/// <item>a Projects page lists the projects (a Model item, in a table);</item>
/// <item>a Project page reads the project its address names (a Record item by <c>?id=</c>), its client (a child
/// Record item, through Client) and its tasks (a child Model item, through Task.Project, in an Editable table).
/// A task added there takes the project's key, as the read said, and belongs to it;</item>
/// <item>a Client page lists the client's orders (a child Model item, through Order.Client);</item>
/// <item>the project refreshes every 30 seconds; an interval under 5 seconds is refused;</item>
/// <item>a TaskList module's data input (a Model item of Task) reads as the page item its Module component gives it, a
/// project's tasks, where it's placed; given none, it reads nothing; a page item of another model is refused (Page-Data-Plan
/// Phase 5).</item>
/// </list>
/// Each child reads with its parent's whole record, sent as <c>$parent</c>, as the app's pages send it. Records made
/// through the running app. Real builds; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class PageDataExitTests
{
    [Fact]
    public async Task Projects_their_client_and_tasks_and_a_clients_orders_read_through_child_items()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Agency", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        object Text(string name) => new { name, type = "String", maxLength = 100, required = true };
        object HasOne(string target) => new { name = target, kind = "HasOne", target };
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Client", relations = Array.Empty<object>(), properties = new[] { Text("Name") } },
                new { name = "Project", relations = new[] { HasOne("Client") }, properties = new[] { Text("Title") } },
                new { name = "Task", relations = new[] { HasOne("Project") }, properties = new[] { Text("Summary") } },
                new { name = "Order", relations = new[] { HasOne("Client") }, properties = new[] { Text("Number") } }
            }
        });
        var env = $"/api/projects/{id}/environments/development";
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));

        // ---- Records, through the app ----
        const string api = "api/agency";
        async Task<string> MakeAsync(string model, object record)
        {
            var created = await owner.PostAsJsonAsync($"/apps/{id}/development/{api}/{model}", record, Json);
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            return JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").ToString();
        }
        var acme = await MakeAsync("client", new { name = "Acme Ltd" });
        var globex = await MakeAsync("client", new { name = "Globex" });
        var apollo = await MakeAsync("project", new { title = "Apollo", clientId = acme });
        var gemini = await MakeAsync("project", new { title = "Gemini" });
        await MakeAsync("task", new { summary = "Launch", projectId = apollo });
        await MakeAsync("task", new { summary = "Wiring", projectId = gemini });
        await MakeAsync("order", new { number = "A-1", clientId = acme });
        await MakeAsync("order", new { number = "A-2", clientId = acme });
        await MakeAsync("order", new { number = "G-1", clientId = globex });

        // ---- The pages ----
        var pages = $"/api/projects/{id}/pages";
        object Layout(int y) => new { x = 0, y, w = 12, h = 20 };
        object Table(string type, string name, string item, int y) => new { id = name, type, name, layout = Layout(y), props = new { data = new { item, pageSize = 25 } } };
        object ProjectPage(int refreshSeconds) => new
        {
            page = new
            {
                name = "Project", @params = new[] { new { name = "id", type = "text" } },
                props = new { title = "{{ project.record.Title }} for {{ projectClient.record.Name ?? 'no one' }}" },
                data = new object[]
                {
                    new { id = "d-project", name = "project", kind = "record", model = "Project", recordId = "{{ page.params.id }}", refreshSeconds },
                    new { id = "d-client", name = "projectClient", kind = "record", model = "Client", parent = "d-project", relation = "Client" },
                    new { id = "d-tasks", name = "projectTasks", kind = "model", model = "Task", parent = "d-project", relation = "Task.Project" }
                },
                components = new[] { Table("editableTable", "taskTable", "projectTasks", 0) }
            }
        };
        // An interval under 5 seconds is refused; every 30 seconds is kept.
        var tooOften = await owner.PutAsJsonAsync($"{pages}/Project", ProjectPage(3), Json);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, tooOften.StatusCode);
        Assert.Contains("seconds, or never (0)", await tooOften.Content.ReadAsStringAsync());
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Project", ProjectPage(30), Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Projects", new
        {
            page = new
            {
                name = "Projects",
                data = new[] { new { id = "d-projects", name = "projects", kind = "model", model = "Project" } },
                components = new[] { Table("table", "projectTable", "projects", 0) }
            }
        }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Client", new
        {
            page = new
            {
                name = "Client", @params = new[] { new { name = "id", type = "text" } },
                data = new object[]
                {
                    new { id = "d-client", name = "client", kind = "record", model = "Client", recordId = "{{ page.params.id }}" },
                    new { id = "d-orders", name = "clientOrders", kind = "model", model = "Order", parent = "d-client", relation = "Order.Client" }
                },
                components = new[] { Table("table", "orderTable", "clientOrders", 0) }
            }
        }, Json));

        // ---- Read as the app's pages read ----
        var data = $"{env}/page-data";
        static List<string?> Column(JsonElement result, string name)
        {
            var index = Names(result).IndexOf(name);
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ValueKind == JsonValueKind.Null ? null : r[index].ToString())];
        }
        static List<string?> Names(JsonElement result) => [.. result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString())];
        // A Record item's record, as the page keeps it: by field.
        static Dictionary<string, object?> RecordOf(JsonElement result)
        {
            var row = result.GetProperty("rows")[0];
            return Names(result).Select((n, i) => (n!, row[i].ValueKind == JsonValueKind.Null ? null : (object?)row[i].ToString())).ToDictionary();
        }
        async Task<JsonElement> ReadAsync(string page, string item, object? values = null)
            => await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { page, item, component = (string?)null, values, skip = 0, take = 25, timeZone = "UTC" }, Json));
        Dictionary<string, object?> Parent(Dictionary<string, object?> record) => new() { ["$parent"] = record };

        // The Projects page.
        Assert.Equal(["Apollo", "Gemini"], Column(await ReadAsync("Projects", "projects"), "Title").Order());

        // The Project page with ?id=Apollo's: its record, then its client and tasks through it.
        var project = RecordOf(await ReadAsync("Project", "project", new Dictionary<string, object> { ["$record"] = apollo }));
        Assert.Equal("Apollo", project["Title"]);
        var client = await ReadAsync("Project", "projectClient", Parent(project));
        Assert.Equal(["Acme Ltd"], Column(client, "Name"));
        var tasks = await ReadAsync("Project", "projectTasks", Parent(project));
        Assert.Equal(["Launch"], Column(tasks, "Summary"));
        // What keeps a new task under it: the key pointing back, and its value.
        var child = tasks.GetProperty("child");
        Assert.Equal(("Task.Project", true, "ProjectId", apollo), (child.GetProperty("relation").GetString(), child.GetProperty("many").GetBoolean(),
            child.GetProperty("targetKey").GetString(), child.GetProperty("value").GetString()));

        // The Editable table adds a task with that key: it's Apollo's, not Gemini's.
        await MakeAsync("task", new Dictionary<string, object> { ["summary"] = "Land", [JsonNamingPolicy.CamelCase.ConvertName(child.GetProperty("targetKey").GetString()!)] = child.GetProperty("value").GetString()! });
        Assert.Equal(["Land", "Launch"], Column(await ReadAsync("Project", "projectTasks", Parent(project)), "Summary").Order());
        var geminiRecord = RecordOf(await ReadAsync("Project", "project", new Dictionary<string, object> { ["$record"] = gemini }));
        Assert.Equal(["Wiring"], Column(await ReadAsync("Project", "projectTasks", Parent(geminiRecord)), "Summary"));

        // Gemini has no client: its child Record item reads none. Without a project, its children read nothing.
        Assert.Empty(Column(await ReadAsync("Project", "projectClient", Parent(geminiRecord)), "Name"));
        Assert.Empty(Column(await ReadAsync("Project", "projectTasks"), "Summary"));
        Assert.Empty(Column(await ReadAsync("Project", "projectClient"), "Name"));

        // The Client page: Acme's orders, and Globex's.
        var acmeRecord = RecordOf(await ReadAsync("Client", "client", new Dictionary<string, object> { ["$record"] = acme }));
        Assert.Equal(["A-1", "A-2"], Column(await ReadAsync("Client", "clientOrders", Parent(acmeRecord)), "Number").Order());
        var globexRecord = RecordOf(await ReadAsync("Client", "client", new Dictionary<string, object> { ["$record"] = globex }));
        Assert.Equal(["G-1"], Column(await ReadAsync("Client", "clientOrders", Parent(globexRecord)), "Number"));

        // ---- A module's data input, given the page's project's tasks ----
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/modules/TaskList", new
        {
            module = new
            {
                name = "TaskList", width = 12, height = 20,
                data = new[] { new { id = "m-rows", name = "rows", kind = "model", model = "Task", input = true } },
                components = new[] { Table("table", "rowTable", "rows", 0) }
            },
            originalName = (string?)null
        }, Json));
        object Board(object dataInputs) => new
        {
            page = new
            {
                name = "Board", @params = new[] { new { name = "id", type = "text" } },
                data = new object[]
                {
                    new { id = "d-project", name = "project", kind = "record", model = "Project", recordId = "{{ page.params.id }}" },
                    new { id = "d-tasks", name = "projectTasks", kind = "model", model = "Task", parent = "d-project", relation = "Task.Project" }
                },
                components = new object[]
                {
                    new { id = "m1", type = "module", name = "tasks1", layout = Layout(0), props = new { module = "TaskList", dataInputs } },
                    new { id = "m2", type = "module", name = "tasks2", layout = Layout(20), props = new { module = "TaskList" } }
                }
            }
        };
        // A page item of another model is refused.
        var wrong = await owner.PutAsJsonAsync($"{pages}/Board", Board(new { rows = "project" }), Json);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("is Task rows: project is a Record of Project", await wrong.Content.ReadAsStringAsync());
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Board", Board(new { rows = "projectTasks" }), Json));
        async Task<JsonElement> ReadInputAsync(string component, object? values)
            => await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { page = "TaskList", module = "TaskList", item = "rows", component = "rowTable", values,
                placement = new { page = "Board", component }, skip = 0, take = 25, timeZone = "UTC" }, Json));
        // As the module's table reads it on Board?id=Apollo's: the page's item's values, its project.
        Assert.Equal(["Land", "Launch"], Column(await ReadInputAsync("tasks1", Parent(project)), "Summary").Order());
        Assert.Equal(["Wiring"], Column(await ReadInputAsync("tasks1", Parent(geminiRecord)), "Summary"));
        // Given none, it reads nothing; placed by no such component, it's not found.
        Assert.Empty(Column(await ReadInputAsync("tasks2", Parent(project)), "Summary"));
        var nowhere = await owner.PostAsJsonAsync(data, new { page = "TaskList", module = "TaskList", item = "rows", component = "rowTable",
            placement = new { page = "Board", component = "tasks9" }, skip = 0, take = 25 }, Json);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, nowhere.StatusCode);

        // The app has the Project page as saved: its refresh interval and its child items.
        var runtime = await Ok<JsonElement>(await owner.GetAsync($"{env}/runtime"));
        var saved = runtime.GetProperty("pages").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Project");
        Assert.Equal(30, saved.GetProperty("data")[0].GetProperty("refreshSeconds").GetInt32());
        Assert.Equal(["d-project", "d-project"], saved.GetProperty("data").EnumerateArray().Skip(1).Select(i => i.GetProperty("parent").GetString()));
    }
}
