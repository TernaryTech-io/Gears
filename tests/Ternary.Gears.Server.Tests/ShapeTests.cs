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
/// Automation A4, step 1: shapes. A model with the Shape switch is saved to .gears/shapes.json
/// and gets a plain class in the Models library's Shapes/Generated, with its rules but nothing
/// about storage: no table, no migration, and no place among the models pages, queries and the
/// API see. Renaming and removing it touch only its file and class. Real builds; needs a package
/// feed (build/pack-local.ps1, or GEARS_PACKAGE_FEED).
/// </summary>
[Trait("Category", "Integration")]
public class ShapeTests
{
    private static object Person(params object[] more) => new
    {
        models = new object[]
        {
            new { name = "Person", properties = new object[] { new { name = "Name", type = "String", required = true, maxLength = 100 } } }
        }.Concat(more).ToArray()
    };

    private static object Document(string name = "Document") => new
    {
        name, shape = true, description = "A document in the target system.",
        properties = new object[]
        {
            new { name = "DocumentType", type = "String", required = true, maxLength = 40 },
            new { name = "PlanNumber", type = "String", maxLength = 20 },
            new { name = "Received", type = "Date", nullable = true },
            new { name = "Keywords", type = "String", array = true }
        }
    };

    [Fact]
    public async Task A_shape_has_a_class_and_no_table()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "No package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Archive", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, Person());
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var root = app.Services.GetRequiredService<ProjectWorkspace>().Root(project);
        var migrations = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories).Count(f => f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"));

        // What's wrong with a shape is refused, with its path.
        var refused = await owner.PutAsJsonAsync($"/api/projects/{id}/model", new
        {
            document = new
            {
                baseCommit = await HeadAsync(owner, id),
                models = new object[]
                {
                    new { name = "Person", originalName = "Person", properties = new object[] { new { name = "Name", originalName = "Name", type = "String", required = true, maxLength = 100 } } },
                    new { name = "Person", shape = true, properties = new object[] { new { name = "Id", type = "Int", key = 0 } } }
                }
            },
            confirmed = true
        }, Json);
        var issues = (await refused.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("path").GetString()).ToList();
        Assert.Contains("models[1].name", issues);
        Assert.Contains("models[1].properties[0].indexed", issues);

        // Saved: a file and a class, no migration.
        var head = await HeadAsync(owner, id);
        await SaveModelAsync(owner, id, new
        {
            baseCommit = head,
            models = new object[]
            {
                new { name = "Person", originalName = "Person", properties = new object[] { new { name = "Name", originalName = "Name", type = "String", required = true, maxLength = 100 } } },
                Document()
            }
        });
        var file = File.ReadAllText(Path.Combine(root, ".gears", "shapes.json"));
        Assert.Contains("\"name\": \"Document\"", file);
        Assert.DoesNotContain("\"shape\"", file); // being in the file is what makes it one
        var code = File.ReadAllText(Path.Combine(root, "src", "Archive.Models", "Shapes", "Generated", "Document.g.cs"));
        Assert.Contains("class Document", code);
        Assert.Contains("[Required]", code);
        Assert.Contains("[MaxLength(40)]", code);
        Assert.DoesNotContain("RecordBase", code);
        Assert.DoesNotContain("[Db", code);
        Assert.Equal(migrations, Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories).Count(f => f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")));

        // The Model Builder sees it as a shape; what reads the stored models doesn't see it.
        var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
        var shape = document.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Document");
        Assert.True(shape.GetProperty("shape").GetBoolean());
        Assert.Equal("Document", shape.GetProperty("originalName").GetString());
        Assert.DoesNotContain("class Document", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/code"))).GetRawText());
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema"));
        Assert.DoesNotContain("\"Document\"", schema.GetRawText());

        // Renamed, then removed: only its file and class change.
        document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
        var preview = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/model/preview", Rename(document, "Document", "TargetDocument"), Json));
        var change = Assert.Single(preview.GetProperty("changes").EnumerateArray());
        Assert.Equal(("Safe", "TargetDocument"), (change.GetProperty("risk").GetString(), change.GetProperty("target").GetString()));
        await SaveModelAsync(owner, id, Rename(document, "Document", "TargetDocument"));
        Assert.True(File.Exists(Path.Combine(root, "src", "Archive.Models", "Shapes", "Generated", "TargetDocument.g.cs")));
        Assert.False(File.Exists(Path.Combine(root, "src", "Archive.Models", "Shapes", "Generated", "Document.g.cs")));

        await SaveModelAsync(owner, id, new
        {
            baseCommit = await HeadAsync(owner, id),
            models = new object[] { new { name = "Person", originalName = "Person", properties = new object[] { new { name = "Name", originalName = "Name", type = "String", required = true, maxLength = 100 } } } }
        });
        Assert.False(File.Exists(Path.Combine(root, ".gears", "shapes.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "Archive.Models", "Shapes", "Generated")));
    }

    private static async Task<string?> HeadAsync(HttpClient client, string id)
        => (await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("baseCommit").GetString();

    /// <summary>The document read back, with one model renamed (its original name kept).</summary>
    private static JsonElement Rename(JsonElement document, string from, string to)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(document.GetRawText())!;
        foreach (var model in node["models"]!.AsArray())
            if ((string?)model!["name"] == from)
                model["name"] = to;
        return JsonDocument.Parse(node.ToJsonString()).RootElement;
    }
}
