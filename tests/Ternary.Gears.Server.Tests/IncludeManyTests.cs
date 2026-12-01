using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A data item including has-many relations (Related-Records-Plan step 2) on a real SQLite project:
/// a project's tasks (the key its targets hold, through an inverse), its notes (a single-sided has
/// many) and its members (a many-to-many, through the join table EF made), each by the row's key,
/// at most 100 per row with whether there are more. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class IncludeManyTests
{
    [Fact]
    public async Task A_data_item_includes_its_has_many_relations_as_lists()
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

        // What a Project's item can include: its has-manys, by the row's Id; a Task's has-one back.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/page-builder/data"));
        string Includes(string model) => string.Join(", ", schema.GetProperty("sources")[0].GetProperty("models").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == model).GetProperty("includes").EnumerateArray()
            .Select(i => $"{i.GetProperty("name").GetString()}:{i.GetProperty("target").GetString()}:{i.GetProperty("key").GetString()}:{i.GetProperty("many").GetBoolean()}"));
        Assert.Equal("Tasks:Task:Id:True, Notes:Note:Id:True, Members:Person:Id:True", Includes("Project"));
        Assert.Equal("Project:Project:ProjectId:False", Includes("Task"));
        Assert.Equal("Projects:Project:Id:True", Includes("Person"));

        // The page saves with them, and a Viewer reads the lists.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Projects", new
        {
            page = new
            {
                name = "Projects",
                data = new[] { new { id = "d-projects", name = "projects", model = "Project", filters = Array.Empty<object>(), include = new[] { "Tasks", "Notes", "Members" } } },
                components = Array.Empty<object>()
            }
        }, Json));
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var read = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data",
            new { page = "Projects", item = "projects", skip = 0, take = 25 }, Json));
        var titles = read.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
        var keys = read.GetProperty("rows").EnumerateArray()
            .ToDictionary(r => r[titles.IndexOf("Title")].GetString()!, r => r[titles.IndexOf("Id")].ToString());
        var included = read.GetProperty("included");
        List<string?> Field(string relation, string project, string field)
            => included.GetProperty(relation).GetProperty("values").TryGetProperty(keys[project], out var list)
                ? [.. list.GetProperty("records").EnumerateArray().Select(r => r.GetProperty(field).GetString()).Order()]
                : [];
        bool More(string relation, string project) => included.GetProperty(relation).GetProperty("values").GetProperty(keys[project]).GetProperty("more").GetBoolean();

        Assert.Equal(["Land", "Launch"], Field("Tasks", "Apollo", "Summary"));
        Assert.False(More("Tasks", "Apollo"));
        Assert.Equal(["Go for launch"], Field("Notes", "Apollo", "Body"));
        Assert.Equal(["Ann", "Bo"], Field("Members", "Apollo", "Name"));
        Assert.Equal(["Bo"], Field("Members", "Gemini", "Name"));
        Assert.Empty(Field("Tasks", "Gemini", "Summary"));
        Assert.Empty(Field("Members", "Quiet", "Name"));
        // A task's own fields, without the join's name; its key back to the project too.
        var launch = included.GetProperty("Tasks").GetProperty("values").GetProperty(keys["Apollo"]).GetProperty("records").EnumerateArray()
            .Single(r => r.GetProperty("Summary").GetString() == "Launch");
        Assert.Equal(keys["Apollo"], launch.GetProperty("ProjectId").ToString());
        // At most 100 a row, and it says there are more.
        Assert.Equal(100, Field("Tasks", "Big", "Summary").Count);
        Assert.True(More("Tasks", "Big"));

        // record('Model', key) (Related-Records-Plan step 5): a page names the models it reads, and
        // its readers read only those, by key. One naming a model there isn't doesn't save.
        var pages = $"/api/projects/{id}/pages";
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
            page = "Person", model = "Person", keys = new[] { Key31Text(), "nobody" }
        }, Json));
        string Key31Text() => read.GetProperty("included").GetProperty("Members").GetProperty("values").GetProperty(keys["Gemini"])
            .GetProperty("records")[0].GetProperty("Id").ToString();
        // Bo's key (Gemini's one member): Bo, and no record for a key there isn't.
        Assert.Equal(["Bo"], people.GetProperty("records").EnumerateObject().Select(p => p.Value.GetProperty("Name").GetString()));
        // Not a model the page names, nor without a page (that's the canvas's, for Builders).
        await Problem(await viewer.PostAsJsonAsync(record, new { page = "Person", model = "Task", keys = new[] { "x" } }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync(record, new { model = "Person", keys = new[] { "x" } }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync(record, new { page = "Nowhere", model = "Person", keys = new[] { "x" } }, Json), 404, "not_found");
        var canvas = await Ok<JsonElement>(await owner.PostAsJsonAsync(record, new { model = "Task", keys = new[] { launch.GetProperty("Id").ToString() } }, Json));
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
