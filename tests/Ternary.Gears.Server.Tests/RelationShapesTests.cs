using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Every relation shape the model designer offers builds, migrates and updates a SQLite database:
/// one-to-many pairs, many-to-many, and single-sided has one and has many. The shapes it doesn't
/// offer (records stored inline, one-to-one) are refused before saving. Real builds and
/// migrations; needs the local package feed. About a minute.
/// </summary>
[Trait("Category", "Integration")]
public class RelationShapesTests
{
    private static object Text(string name) => new { name, type = "String", nullable = true };

    private static object Relation(string name, string kind, string target, string? inverseProperty = null, string? inverseRelation = null, bool storeAsCollection = false)
        => new { name, kind, target, inverseProperty, inverseRelation, storeAsCollection };

    private static object Model(string name, object[] properties, object[] relations) => new { name, properties, relations };

    private static object Document(params object[] models) => new { models };

    [Fact]
    public async Task Offered_relation_shapes_build_and_migrate()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;

        var document = Document(
            // One-to-many: Customer.Orders ↔ Order.Customer, Order.Lines ↔ OrderLine.Order.
            Model("Customer", [Text("Name")], [Relation("Orders", "HasMany", "Order", "Customer", "ToOne")]),
            Model("Order", [Text("Number")],
            [
                Relation("Customer", "HasOne", "Customer", "Orders", "ToMany"),
                Relation("Lines", "HasMany", "OrderLine", "Order", "ToOne")
            ]),
            Model("OrderLine", [Text("Item")], [Relation("Order", "HasOne", "Order", "Lines", "ToMany")]),
            // Many-to-many.
            Model("Student", [Text("Name")], [Relation("Courses", "HasMany", "Course", "Students", "ToMany")]),
            Model("Course", [Text("Title")], [Relation("Students", "HasMany", "Student", "Courses", "ToMany")]),
            // Single-sided, both kinds.
            Model("Note", [Text("Text")],
            [
                Relation("Author", "HasOne", "Customer"),
                Relation("Mentions", "HasMany", "Course")
            ]),
            // A model named like a framework type: the app's Gears files import only ModelLibrary, so it builds.
            Model("Task", [Text("Title")], [Relation("Owner", "HasOne", "Customer")]));

        var preview = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/model/preview", document, Json));
        Assert.Equal(0, preview.GetProperty("issues").GetArrayLength());
        await SaveModelAsync(owner, id, document);

        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var relations = model.GetProperty("document").GetProperty("models").EnumerateArray()
            .SelectMany(m => m.GetProperty("relations").EnumerateArray().Select(r => $"{m.GetProperty("name").GetString()}.{r.GetProperty("name").GetString()}"))
            .Order().ToList();
        Assert.Equal(["Course.Students", "Customer.Orders", "Note.Author", "Note.Mentions", "Order.Customer", "Order.Lines", "OrderLine.Order", "Student.Courses", "Task.Owner"], relations);
    }

    [Fact]
    public async Task Shapes_the_designer_does_not_offer_are_refused()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;

        var document = Document(
            Model("Customer", [Text("Name")],
            [
                // Records stored inline need a JSON column.
                Relation("Products", "HasMany", "Product", storeAsCollection: true),
                // One-to-one.
                Relation("Profile", "HasOne", "Profile", "Customer", "ToOne")
            ]),
            Model("Product", [Text("Name")], []),
            Model("Profile", [Text("Bio")],
            [
                Relation("Customer", "HasOne", "Customer", "Profile", "ToOne"),
                // The other side must name this one back.
                Relation("Friend", "HasOne", "Customer", "Profile")
            ]));

        var preview = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/model/preview", document, Json));
        var issues = preview.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("message").GetString()!).ToList();
        Assert.Contains(issues, i => i.Contains("stored inline"));
        Assert.Contains(issues, i => i.Contains("One-to-one"));
        Assert.Contains(issues, i => i.Contains("must name Friend"));
    }
}
