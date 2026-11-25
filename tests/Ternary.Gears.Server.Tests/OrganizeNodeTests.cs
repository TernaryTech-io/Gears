using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S5 step 3: the Organize nodes in a workflow on the server. A file is given a
/// file type with its fields, metadata and tags; Match files links it to the Project its name
/// names (PRJ-{Number}_*.pdf), and one that names none leaves by No match; Unlink and Link to record
/// take the link off and put it back, the file going Orphaned and Attached.
/// </summary>
public class OrganizeNodeTests
{
    private const string Csv = "Number;Name\n1042;Bridge\n2001;Tunnel\n";

    [Fact]
    public async Task Files_are_typed_tagged_and_matched_to_their_records_by_their_names()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Works", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var env = $"/api/projects/{id}/environments/development";
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/{Uri.EscapeDataString("Project List")}?fileName=projects.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        object[] Columns(bool columns) =>
        [
            new { name = "Number", type = "String", maxLength = 20, column = columns ? 0 : (int?)null },
            new { name = "Name", type = "String", maxLength = 100, column = columns ? 1 : (int?)null }
        ];
        await SaveFileCategoriesAsync(owner, id, "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "ProjectRecord", properties = Columns(false) },
                new { name = "Project", source = "Project List", projectModel = "ProjectRecord", properties = Columns(true) },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } }
            },
            dataSources = new[] { new { name = "Project List", kind = "Csv", csv = new { separator = ";" }, fileName = "projects.csv" } }
        });
        async Task<JsonElement> RunAsync(object workflow, object? values = null)
        {
            var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow, values }, Json));
            return await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{run.GetProperty("id").GetString()}"));
        }
        static object Flow(string name, params (string Id, string Type, object Settings)[] nodes)
            => new
            {
                name,
                nodes = new object[] { new { id = "start", type = "ManualTrigger", settings = (object)new { } } }
                    .Concat(nodes.Select(n => (object)new { id = n.Id, type = n.Type, settings = n.Settings })).ToArray(),
                connections = nodes.Select((n, i) => new { from = i == 0 ? "start" : nodes[i - 1].Id, output = "Success", to = n.Id }).ToArray()
            };
        static JsonElement Outcome(JsonElement run, string node)
            => run.GetProperty("trace").EnumerateArray().Single(s => s.GetProperty("node").GetString() == node).GetProperty("outcomes")[0];

        // The projects, read into the Project Database.
        Assert.Equal("Completed", (await RunAsync(Flow("import", ("read", "DataSource", new { source = "Project List", models = new[] { "Project" } }))))
            .GetProperty("status").GetString());

        var files = $"{env}/files";
        var plan = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=PRJ-1042_plan.pdf", new ByteArrayContent("plan"u8.ToArray())))).GetProperty("id").GetString()!;
        var other = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=memo.pdf", new ByteArrayContent("memo"u8.ToArray())))).GetProperty("id").GetString()!;
        var organize = Flow("organize",
            ("type", "SetFileType", new { type = "Contract", values = new[] { new { name = "Counterparty", value = "{{ file.name }}" } } }),
            ("meta", "SetMetadata", new { values = new[] { new { name = "Owner", value = "Ops" } } }),
            ("tags", "SetTags", new { tags = new[] { "plans", "{{ 'site' }}" } }),
            ("match", "MatchFiles", new { pattern = "PRJ-{Number}_*.pdf", model = "ProjectRecord", property = "Drawing" }));

        var run = await RunAsync(organize, new { file = new { id = plan, name = "PRJ-1042_plan.pdf" } });
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal("PRJ-1042_plan.pdf is a Contract.", Outcome(run, "type").GetProperty("message").GetString());
        Assert.Equal("1 keys set on PRJ-1042_plan.pdf.", Outcome(run, "meta").GetProperty("message").GetString());
        Assert.StartsWith("PRJ-1042_plan.pdf is linked to ProjectRecord ", Outcome(run, "match").GetProperty("message").GetString());
        var typed = await Ok<JsonElement>(await owner.GetAsync($"{files}/{plan}/type"));
        Assert.Equal(("Contract", "PRJ-1042_plan.pdf"), (typed.GetProperty("type").GetString(), typed.GetProperty("values").GetProperty("Counterparty").GetString()));
        async Task<JsonElement> FileAsync(string fileId) => (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Single(f => f.GetProperty("id").GetString() == fileId);
        Assert.Equal(["plans", "site"], (await FileAsync(plan)).GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Order());
        Assert.Contains("Attached", (await FileAsync(plan)).GetProperty("status").GetString());
        var project = run.GetProperty("trace").EnumerateArray().Last().GetProperty("items")[0].GetProperty("state").GetProperty("values").GetProperty("matched")[0].GetString()!;

        // A name that names no record leaves by No match (and ends there).
        var unmatched = await RunAsync(organize, new { file = new { id = other, name = "memo.pdf" } });
        Assert.Equal(("No match", "memo.pdf doesn't fit PRJ-{Number}_*.pdf."), (Outcome(unmatched, "match").GetProperty("output").GetString(),
            Outcome(unmatched, "match").GetProperty("message").GetString()));

        // Unlinked: the file's last link goes, so it's Orphaned; linked by hand again, Attached.
        var link = new { model = "ProjectRecord", record = "{{ project }}", property = "Drawing" };
        Assert.Equal("Completed", (await RunAsync(Flow("unlink", ("off", "UnlinkFile", link)), new { file = new { id = plan }, project }))
            .GetProperty("status").GetString());
        Assert.Contains("Orphaned", (await FileAsync(plan)).GetProperty("status").GetString());
        var relinked = await RunAsync(Flow("link", ("on", "LinkToRecord", link)), new { file = new { id = plan }, project });
        Assert.Equal($"PRJ-1042_plan.pdf is linked to ProjectRecord {project}.", Outcome(relinked, "on").GetProperty("message").GetString());
        Assert.Contains("Attached", (await FileAsync(plan)).GetProperty("status").GetString());

        // What's refused: a record that isn't there, Gears' own metadata.
        var missing = await RunAsync(Flow("bad-link", ("on", "LinkToRecord", link)), new { file = new { id = plan }, project = other });
        Assert.Equal(("Failure", $"There's no ProjectRecord {other}."), (Outcome(missing, "on").GetProperty("outcome").GetString(), Outcome(missing, "on").GetProperty("message").GetString()));
        var own = await RunAsync(Flow("bad-meta", ("meta", "SetMetadata", new { values = new[] { new { name = "source.title", value = "x" } } })),
            new { file = new { id = plan } });
        Assert.Equal("source.title is kept by Gears: a node can't set it.", Outcome(own, "meta").GetProperty("message").GetString());
    }
}
