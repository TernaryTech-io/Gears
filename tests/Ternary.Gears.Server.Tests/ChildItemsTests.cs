using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Child items on a real SQLite project: a project's Record item, and child Model items that follow
/// its has-manys to its tasks (the key its targets hold, through an inverse) and its notes (a
/// single-sided has-many), read by the project's key, paged like any rows. A many-to-many (its
/// members, through the join table EF made) isn't one a child can follow yet, and a Model item
/// includes only has-ones. Then record('Model', key): a page reads only the models it names.
/// Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class ChildItemsTests
{
    [Fact]
    public async Task A_record_items_child_items_read_its_related_records()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Include Many", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        object Text(string name) => new { name, type = "String", nullable = false, required = true, maxLength = 100 };
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Project", properties = new[] { Text("Title") },
                    relations = new object[]
                    {
                        new { name = "Tasks", kind = "HasMany", target = "Task", inverseProperty = "Project" },
                        new { name = "Notes", kind = "HasMany", target = "Note" },
                        new { name = "Members", kind = "HasMany", target = "Person", inverseProperty = "Projects", inverseRelation = "ToMany" }
                    }
                },
                new
                {
                    name = "Task", properties = new[] { Text("Summary") },
                    relations = new object[] { new { name = "Project", kind = "HasOne", target = "Project", inverseProperty = "Tasks" } }
                },
                new { name = "Note", properties = new[] { Text("Body") }, relations = Array.Empty<object>() },
                new
                {
                    name = "Person", properties = new[] { Text("Name") },
                    relations = new object[] { new { name = "Projects", kind = "HasMany", target = "Project", inverseProperty = "Members", inverseRelation = "ToMany" } }
                }
            }
        });

        // The keys and join table as EF made them, as the Query Builder's schema gives them.
        var querySchema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema"));
        var projectRelations = querySchema.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Project")
            .GetProperty("relations").EnumerateArray().ToDictionary(r => r.GetProperty("name").GetString()!);
        var noteKey = projectRelations["Notes"].GetProperty("on")[0].GetProperty("to").GetString();
        var link = projectRelations["Members"].GetProperty("link");
        var (table, projectColumn, personColumn) = (link.GetProperty("table").GetString(), link.GetProperty("from").GetProperty("to").GetString(),
            link.GetProperty("to").GetProperty("from").GetString());

        // Apollo: two tasks, a note, two members. Gemini: a member. Big: 101 tasks. Quiet: nothing.
        static string Key(int n) => $"X'{n:x2}0000000000000000000000'";
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new
        {
            text = $"""
                INSERT INTO "Project" ("Id", "Title", "Version") VALUES ({Key(1)}, 'Apollo', '1'), ({Key(2)}, 'Gemini', '1'), ({Key(3)}, 'Big', '1'), ({Key(4)}, 'Quiet', '1');
                INSERT INTO "Task" ("Id", "Summary", "ProjectId", "Version") VALUES ({Key(11)}, 'Launch', {Key(1)}, '1'), ({Key(12)}, 'Land', {Key(1)}, '1');
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 101)
                  INSERT INTO "Task" ("Id", "Summary", "ProjectId", "Version") SELECT randomblob(12), 'Step ' || i, {Key(3)}, '1' FROM n;
                INSERT INTO "Note" ("Id", "Body", "{noteKey}", "Version") VALUES ({Key(21)}, 'Go for launch', {Key(1)}, '1');
                INSERT INTO "Person" ("Id", "Name", "Version") VALUES ({Key(31)}, 'Ann', '1'), ({Key(32)}, 'Bo', '1');
                INSERT INTO "{table}" ("{projectColumn}", "{personColumn}") VALUES ({Key(1)}, {Key(31)}), ({Key(1)}, {Key(32)}), ({Key(2)}, {Key(32)});
                """,
            allowWrites = true
        }, Json));

        // What a child item can follow from a Project: its has-manys, by the project's Id; from a Task, its has-one back.
        // A many-to-many isn't one yet, so a Person has none.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/page-builder/data"));
        string Related(string model) => string.Join(", ", schema.GetProperty("sources")[0].GetProperty("models").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == model).GetProperty("related").EnumerateArray()
            .Select(i => $"{i.GetProperty("name").GetString()}:{i.GetProperty("target").GetString()}:{i.GetProperty("key").GetString()}:{i.GetProperty("targetKey").GetString()}:{i.GetProperty("many").GetBoolean()}"));
        Assert.Equal($"Tasks:Task:Id:ProjectId:True, Notes:Note:Id:{noteKey}:True", Related("Project"));
        Assert.Equal("Project:Project:ProjectId:Id:False", Related("Task"));
        Assert.Equal("", Related("Person"));

        // The page: the projects, and one project's Record item with its tasks and notes as child items. A Model item
        // includes has-ones only, and a child follows a relation its parent's model has.
        var pages = $"/api/projects/{id}/pages";
        object Child(string name, string model, string relation) => new { id = $"d-{name}", name, kind = "model", model, parent = "d-project", relation };
        object ProjectPage(params object[] more) => new
        {
            page = new
            {
                name = "Projects", @params = new[] { new { name = "id", type = "text" } },
                data = (object[])[
                    new { id = "d-projects", name = "projects", kind = "model", model = "Project" },
                    new { id = "d-people", name = "people", kind = "model", model = "Person" },
                    new { id = "d-project", name = "project", kind = "record", model = "Project", recordId = "{{ page.params.id }}" },
                    Child("tasks", "Task", "Tasks"), Child("notes", "Note", "Notes"), .. more],
                components = Array.Empty<object>()
            }
        };
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Projects", ProjectPage(new { id = "d-x", name = "withTasks", model = "Project", include = new[] { "Tasks" } }), Json),
            400, "validation", "It includes Tasks, but Project has no has-one relations it can include");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Projects", ProjectPage(Child("members", "Person", "Members")), Json),
            400, "validation", "Project has no relation Members a child item can follow. It has Tasks, Notes.");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Projects", ProjectPage(), Json));

        // A Viewer reads them as the page does: each child by its parent's key, sent as $parent.
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var data = $"/api/projects/{id}/environments/development/page-data";
        async Task<JsonElement> ReadAsync(string item, object? parent = null, int take = 25) => await Ok<JsonElement>(await viewer.PostAsJsonAsync(data,
            new { page = "Projects", item, skip = 0, take, values = parent is null ? null : new Dictionary<string, object> { ["$parent"] = parent } }, Json));
        static List<string?> Column(JsonElement result, string name)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ToString())];
        }
        Dictionary<string, string> KeysOf(JsonElement result, string by)
            => Column(result, by).Zip(Column(result, "Id")).ToDictionary(p => p.First!, p => p.Second!);
        var keys = KeysOf(await ReadAsync("projects"), "Title");

        Assert.Equal(["Land", "Launch"], Column(await ReadAsync("tasks", keys["Apollo"]), "Summary").Order());
        Assert.Equal(["Go for launch"], Column(await ReadAsync("notes", keys["Apollo"]), "Body"));
        Assert.Empty(Column(await ReadAsync("tasks", keys["Gemini"]), "Summary"));
        Assert.Empty(Column(await ReadAsync("notes", keys["Quiet"]), "Body"));
        // The page sends the parent's record; the relation's field is taken from it. What keeps a task under it comes back.
        var byRecord = await ReadAsync("tasks", new Dictionary<string, object> { ["Id"] = keys["Apollo"], ["Title"] = "Apollo" });
        Assert.Equal(["Land", "Launch"], Column(byRecord, "Summary").Order());
        var child = byRecord.GetProperty("child");
        Assert.Equal(("Tasks", true, "Id", "ProjectId", keys["Apollo"]), (child.GetProperty("relation").GetString(), child.GetProperty("many").GetBoolean(),
            child.GetProperty("key").GetString(), child.GetProperty("targetKey").GetString(), child.GetProperty("value").GetString()));
        // Without its parent's key, nothing, and nothing to keep a new one to.
        var orphan = await ReadAsync("tasks");
        Assert.Empty(Column(orphan, "Summary"));
        Assert.True(orphan.GetProperty("child").TryGetProperty("value", out var none) is false || none.ValueKind == JsonValueKind.Null);
        // A page at a time, with the total.
        var big = await ReadAsync("tasks", keys["Big"]);
        Assert.Equal((25, 101), (big.GetProperty("rows").GetArrayLength(), big.GetProperty("total").GetInt32()));
        // A task's own fields, with its key back to the project.
        var launch = await ReadAsync("tasks", keys["Apollo"]);
        Assert.All(Column(launch, "ProjectId"), key => Assert.Equal(keys["Apollo"], key));
        var launchId = KeysOf(launch, "Summary")["Launch"];

        // record('Model', key) (Related-Records-Plan step 5): a page names the models it reads, and
        // its readers read only those, by key. One naming a model there isn't doesn't save.
        object PageReading(string name, string title) => new
        {
            page = new { name, @params = new[] { new { name = "person", type = "text" } }, props = new { title }, data = Array.Empty<object>(), components = Array.Empty<object>() }
        };
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Bad", PageReading("Bad", "{{ record('Robot', page.params.person).Name }}"), Json),
            400, "validation", "record reads Robot, and Project Database has no model Robot");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Bad", PageReading("Bad", "{{ record('Person', page.params.person, 'CRM').Name }}"), Json),
            400, "validation", "there's no External Data Source CRM");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Bad", PageReading("Bad", "{{ record(page.params.person, 'x') }}"), Json),
            400, "validation", "record's model is written as text");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Person", PageReading("Person", "{{ record('Person', page.params.person).Name }}"), Json));

        var record = $"/api/projects/{id}/environments/development/page-data/record";
        var people = await Ok<JsonElement>(await viewer.PostAsJsonAsync(record, new
        {
            page = "Person", model = "Person", keys = new[] { KeysOf(await ReadAsync("people"), "Name")["Bo"], "nobody" }
        }, Json));
        // Bo's key: Bo, and no record for a key there isn't.
        Assert.Equal(["Bo"], people.GetProperty("records").EnumerateObject().Select(p => p.Value.GetProperty("Name").GetString()));
        // Not a model the page names, nor without a page (that's the canvas's, for Builders).
        await Problem(await viewer.PostAsJsonAsync(record, new { page = "Person", model = "Task", keys = new[] { "x" } }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync(record, new { model = "Person", keys = new[] { "x" } }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync(record, new { page = "Nowhere", model = "Person", keys = new[] { "x" } }, Json), 404, "not_found");
        var canvas = await Ok<JsonElement>(await owner.PostAsJsonAsync(record, new { model = "Task", keys = new[] { launchId } }, Json));
        Assert.Equal("Launch", canvas.GetProperty("records").EnumerateObject().Single().Value.GetProperty("Summary").GetString());
        await ProblemSays(await owner.PostAsJsonAsync(record, new { model = "Task", keys = Enumerable.Range(0, 101).Select(i => $"k{i}") }, Json),
            400, "validation", "at most 100");
    }

    /// <summary>Asserts a problem response with this status and error code, whose message says <paramref name="says"/>.</summary>
    private static async Task ProblemSays(HttpResponseMessage response, int status, string error, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Contains(says, body, StringComparison.Ordinal);
    }
}
