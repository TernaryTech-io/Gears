using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S8 step 2: the Move nodes in a workflow on the server. A Contract (with its
/// Counterparty) is copied, and the copy has its own fields; List files finds the App files, Move
/// file puts them in a Path storage's folder by their type, and Verify file checks them there.
/// </summary>
public class MoveNodeServerTests
{
    [Fact]
    public async Task Files_are_copied_with_their_fields_and_moved_to_a_path_storage()
    {
        var share = Path.Combine(Path.GetTempPath(), $"gears-move-nodes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Moves", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var env = $"/api/projects/{id}/environments/development";
            await SaveFileCategoriesAsync(owner, id, "Legal");
            await SaveModelAsync(owner, id, new
            {
                models = new object[] { new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } } }
            });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Share/location", new { settings = new { root = share } }, Json));
            async Task<JsonElement> RunAsync(object workflow, object? values = null)
            {
                var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow, values }, Json));
                return await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{run.GetProperty("id").GetString()}"));
            }
            static object Flow(string name, params (string Id, string Type, object Settings, string Output)[] nodes)
                => new
                {
                    name,
                    nodes = new object[] { new { id = "start", type = "ManualTrigger", settings = (object)new { } } }
                        .Concat(nodes.Select(n => (object)new { id = n.Id, type = n.Type, settings = n.Settings })).ToArray(),
                    connections = nodes.Select((n, i) => new { from = i == 0 ? "start" : nodes[i - 1].Id, output = i == 0 ? "Success" : nodes[i - 1].Output, to = n.Id }).ToArray()
                };
            static IEnumerable<JsonElement> Outcomes(JsonElement run, string node)
                => run.GetProperty("trace").EnumerateArray().Where(s => s.GetProperty("node").GetString() == node).SelectMany(s => s.GetProperty("outcomes").EnumerateArray());

            var files = $"{env}/files";
            var contract = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=lease.pdf&fileType=Contract&values={Uri.EscapeDataString("""{"Counterparty":"Acme"}""")}",
                new ByteArrayContent("the lease"u8.ToArray())))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=memo.txt", new ByteArrayContent("a memo"u8.ToArray())));

            // A copy has the type and its own record of the fields.
            var copied = await RunAsync(Flow("copy", ("copy", "CopyFile", new { folder = "/Copies", name = "copy-{{ file.name }}" }, "Success")), new { file = new { id = contract } });
            Assert.Equal("Completed", copied.GetProperty("status").GetString());
            var outcome = Outcomes(copied, "copy").Single();
            Assert.Equal(("Success", "lease.pdf copied to App files/Copies as copy-lease.pdf."),
                (outcome.GetProperty("outcome").GetString(), outcome.GetProperty("message").GetString()));
            var copy = (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Single(f => f.GetProperty("fileName").GetString() == "copy-lease.pdf").GetProperty("id").GetString()!;
            var fields = await Ok<JsonElement>(await owner.GetAsync($"{files}/{copy}/type"));
            Assert.Equal(("Contract", "Acme"), (fields.GetProperty("type").GetString(), fields.GetProperty("values").GetProperty("Counterparty").GetString()));

            // Every App file to the share, by type; then checked there.
            var moved = await RunAsync(Flow("tier",
                ("list", "ListFiles", new { storage = "App files" }, "Files"),
                ("move", "MoveFile", new { storage = "Share", folder = "/{{ file.fileType ?? 'Other' }}" }, "Success"),
                ("verify", "VerifyFile", new { }, "Success")));
            Assert.Equal("Completed", moved.GetProperty("status").GetString());
            Assert.Equal("3 files found.", Outcomes(moved, "list").Single().GetProperty("message").GetString());
            Assert.Equal(3, Outcomes(moved, "verify").Count(o => o.GetProperty("outcome").GetString() == "Success"));
            Assert.Equal("the lease", await File.ReadAllTextAsync(Path.Combine(share, "Contract", "lease.pdf")));
            Assert.Equal("the lease", await File.ReadAllTextAsync(Path.Combine(share, "Contract", "copy-lease.pdf")));
            Assert.Equal("a memo", await File.ReadAllTextAsync(Path.Combine(share, "Other", "memo.txt")));
            // Moved, the file keeps its id and fields.
            Assert.Equal("Acme", (await Ok<JsonElement>(await owner.GetAsync($"{files}/{contract}/type"))).GetProperty("values").GetProperty("Counterparty").GetString());
        }
        finally
        {
            try { Directory.Delete(share, true); } catch (IOException) { }
        }
    }
}
