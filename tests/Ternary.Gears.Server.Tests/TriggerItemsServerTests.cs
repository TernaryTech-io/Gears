using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Trigger-Models-Plan step 3: what a trigger with a model sends, made from Development's models
/// (anyone on the project may ask; nothing is saved), and the File Explorer's real items holding
/// a classified file's fields, as the test data shows them.
/// </summary>
[Trait("Category", "Integration")]
public class TriggerItemsServerTests
{
    [Fact]
    public async Task A_trigger_says_what_it_sends_from_its_model_and_explorer_items_hold_their_fields()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Trigger Items", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveFileCategoriesAsync(owner, id, "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Customer", properties = new object[] { new { name = "Name", type = "String", maxLength = 100 }, new { name = "Email", type = "String", maxLength = 200, check = "Email" } } },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } }
            }
        });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var items = $"/api/projects/{id}/automation/trigger-items";

        var manual = await Ok<JsonElement>(await viewer.PostAsJsonAsync(items, new { type = "ManualTrigger", settings = new { model = "Customer" }, count = 3, seed = 4 }, Json));
        Assert.Equal(("Customer", 3), (manual.GetProperty("model").GetString(), manual.GetProperty("items").GetArrayLength()));
        Assert.EndsWith("@example.com", manual.GetProperty("sends").GetProperty("Email").GetString());
        // The same seed, the same records.
        var again = await Ok<JsonElement>(await viewer.PostAsJsonAsync(items, new { type = "ManualTrigger", settings = new { model = "Customer" }, count = 3, seed = 4 }, Json));
        Assert.Equal(manual.GetProperty("items").GetRawText(), again.GetProperty("items").GetRawText());

        var explorer = await Ok<JsonElement>(await viewer.PostAsJsonAsync(items, new { type = "ExplorerActionTrigger", settings = new { takes = "files", fileType = "Contract" }, count = 1 }, Json));
        Assert.True(explorer.GetProperty("sends").GetProperty("file").GetProperty("fields").TryGetProperty("Counterparty", out _));
        await Problem(await viewer.PostAsJsonAsync(items, new { type = "ManualTrigger", settings = new { model = "Nowhere" } }, Json), 400, "validation");
        await Problem(await viewer.PostAsJsonAsync(items, new { type = "ScheduleTrigger", settings = new { } }, Json), 400, "validation");

        // A classified file, as an Explorer action is given it: with its fields.
        var values = Uri.EscapeDataString("""{ "Counterparty": "Acme Holdings" }""");
        var lease = (await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/files?fileName=lease.pdf&fileType=Contract&values={values}",
            new ByteArrayContent(Encoding.UTF8.GetBytes("lease"))))).GetProperty("id").GetString()!;
        var memo = (await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/files?fileName=memo.txt",
            new ByteArrayContent(Encoding.UTF8.GetBytes("memo"))))).GetProperty("id").GetString()!;
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var described = await app.Services.GetRequiredService<FileExplorer>().DescribeAsync(project, EnvironmentSlug.Development, null, [lease, memo]);
        Assert.Equal("Acme Holdings", described[0]["file"]!["fields"]!["Counterparty"]!.GetValue<string>());
        Assert.Null(described[1]["file"]!["fields"]);
    }
}
