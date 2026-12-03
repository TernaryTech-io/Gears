using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S8 step 5: Run workflow… in the File Explorer. A workflow with an Explorer
/// action trigger (Editors and up, Contracts only) tags each file it's run on. A Viewer doesn't
/// see it and can't run it; a file of another type, or a folder, is refused; each file runs once.
/// </summary>
public class ExplorerActionTests
{
    [Fact]
    public async Task An_explorer_action_runs_its_workflow_on_each_file_chosen_for_those_its_role_allows()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Actions", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var env = $"/api/projects/{id}/environments/development";
        await SaveFileCategoriesAsync(owner, id, "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[] { new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } } }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow = new
        {
            name = "review",
            nodes = new object[]
            {
                new { id = "picked", type = "ExplorerActionTrigger", settings = (object)new { label = "Mark reviewed", role = "Editor", takes = "Files", fileTypes = new[] { "Contract" } } },
                new { id = "tag", type = "SetTags", settings = (object)new { tags = new[] { "reviewed" } } }
            },
            connections = new[] { new { from = "picked", output = "Success", to = "tag" } }
        } }, Json));
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var files = $"{env}/files";
        async Task<string> UploadAsync(string name, string? type = null)
            => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}{(type is null ? "" : $"&fileType={type}")}", new ByteArrayContent(Encoding.UTF8.GetBytes(name)))))
                .GetProperty("id").GetString()!;
        var lease = await UploadAsync("lease.pdf", "Contract");
        var deed = await UploadAsync("deed.pdf", "Contract");
        var memo = await UploadAsync("memo.txt");
        var folder = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/explorer/folders", new { drive = "", name = "Legal" }, Json))).GetProperty("id").GetString()!;
        async Task<string[]> TagsAsync(string file) => [.. (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray()
            .Single(f => f.GetProperty("id").GetString() == file).GetProperty("tags").EnumerateArray().Select(t => t.GetString()!)];

        // The Editor sees it, by its label; the Viewer doesn't.
        var listed = Assert.Single((await Ok<JsonElement>(await editor.GetAsync($"{env}/explorer/actions"))).EnumerateArray());
        Assert.Equal(("workflow", "review", "Mark reviewed", "Files"), (listed.GetProperty("kind").GetString(), listed.GetProperty("automation").GetString(),
            listed.GetProperty("label").GetString(), listed.GetProperty("takes").GetString()));
        Assert.Empty((await Ok<JsonElement>(await viewer.GetAsync($"{env}/explorer/actions"))).EnumerateArray());

        // Run on two Contracts: a run each, and each is tagged.
        var result = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{env}/explorer/actions/run", new { kind = "workflow", name = "review", items = new[] { lease, deed } }, Json));
        Assert.Equal(["Completed", "Completed"], result.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("status").GetString()));
        Assert.Equal(["deed.pdf", "lease.pdf"], result.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("item").GetString()).Order());
        Assert.Equal(["reviewed"], await TagsAsync(lease));
        Assert.Equal(["reviewed"], await TagsAsync(deed));

        // What it doesn't take, and who may not run it.
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PostAsJsonAsync($"{env}/explorer/actions/run", new { kind = "workflow", name = "review", items = new[] { memo } }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PostAsJsonAsync($"{env}/explorer/actions/run", new { kind = "workflow", name = "review", items = new[] { folder } }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"{env}/explorer/actions/run", new { kind = "workflow", name = "review", items = new[] { lease } }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync($"{env}/explorer/actions/run", new { kind = "workflow", name = "nothing", items = new[] { lease } }, Json)).StatusCode);
        Assert.Empty(await TagsAsync(memo));
    }
}
