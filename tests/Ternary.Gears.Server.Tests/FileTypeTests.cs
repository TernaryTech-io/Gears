using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S5 step 2: file types. A model marked as a file type (Contract) is kept as
/// <c>[DbFileType]</c>; a file is given the type and its fields, kept as the type's record keyed by
/// the file's id; the catalog names the type; Unclassified takes it off. Viewers read, Editors classify.
/// </summary>
public class FileTypeTests
{
    [Fact]
    public async Task A_file_is_given_a_file_type_with_its_fields_and_can_be_unclassified_again()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Legal", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveFileCategoriesAsync(owner, id, "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Note", properties = new object[] { new { name = "Text", type = "String", maxLength = 100 } } },
                new
                {
                    name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[]
                    {
                        new { name = "Counterparty", type = "String", maxLength = 100, nullable = true },
                        new { name = "Value", type = "Decimal", nullable = true }
                    }
                }
            }
        });
        var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
        Assert.True(document.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Contract").GetProperty("fileType").GetBoolean());

        var files = $"/api/projects/{id}/environments/development/files";
        var file = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=lease.pdf", new ByteArrayContent(Encoding.UTF8.GetBytes("lease"))))).GetProperty("id").GetString()!;
        var type = $"{files}/{file}/type";
        var unclassified = await Ok<JsonElement>(await owner.GetAsync(type));
        Assert.Equal(("Unclassified", JsonValueKind.Null), (unclassified.GetProperty("type").GetString(), unclassified.GetProperty("values").ValueKind));

        // Classified: its fields are the type's record for the file; the catalog names the type.
        var set = await Ok<JsonElement>(await owner.PutAsJsonAsync(type, new { type = "Contract", values = new { counterparty = "Acme", value = 1250.5m } }, Json));
        Assert.Equal(("Contract", "Acme", 1250.5m), (set.GetProperty("type").GetString(), set.GetProperty("values").GetProperty("Counterparty").GetString(),
            set.GetProperty("values").GetProperty("Value").GetDecimal()));
        Assert.Equal("Contract", (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Single(f => f.GetProperty("id").GetString() == file)
            .GetProperty("fileType").GetString());
        var changed = await Ok<JsonElement>(await owner.PutAsJsonAsync(type, new { type = "Contract", values = new { counterparty = "Acme Ltd" } }, Json));
        Assert.Equal(("Acme Ltd", 1250.5m), (changed.GetProperty("values").GetProperty("Counterparty").GetString(), changed.GetProperty("values").GetProperty("Value").GetDecimal()));

        // What's refused: no such type, a value that doesn't fit, a Viewer classifying.
        await Problem(await owner.PutAsJsonAsync(type, new { type = "Note" }, Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(type, new { type = "Contract", values = new { value = "lots" } }, Json), 400, "validation");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        Assert.Equal("Contract", (await Ok<JsonElement>(await viewer.GetAsync(type))).GetProperty("type").GetString());
        await Problem(await viewer.PutAsJsonAsync(type, new { type = "Unclassified" }, Json), 403, "forbidden");
        await Problem(await owner.GetAsync($"{files}/{Guid.NewGuid():N}/type"), 404, "not_found");

        // Unclassified again: its record goes, and the catalog names no type.
        var off = await Ok<JsonElement>(await owner.PutAsJsonAsync(type, new { type = "Unclassified" }, Json));
        Assert.Equal("Unclassified", off.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Null, (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Single(f => f.GetProperty("id").GetString() == file)
            .GetProperty("fileType").ValueKind);
        var again = await Ok<JsonElement>(await owner.PutAsJsonAsync(type, new { type = "Contract" }, Json));
        Assert.Equal(JsonValueKind.Null, again.GetProperty("values").GetProperty("Counterparty").ValueKind);
    }
}
