using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Trigger-Models-Plan step 3: test data by rules (types, names, limits, datasets; the same seed the
/// same records), and the items each trigger with a model sends, made of it.
/// </summary>
public sealed class TriggerItemsTests
{
    private static ModelDocument Document() => new()
    {
        Datasets = [new DatasetModel { Name = "ExpenseStatus", Values = [new DatasetValue { Value = "pending", Display = "Pending" }, new DatasetValue { Value = "approved", Display = "Approved" }] }],
        Models =
        [
            new RecordModel
            {
                Name = "Expense",
                Properties =
                [
                    new PropertyModel { Name = "Title", Type = PropertyType.String, Required = true, MaxLength = 12 },
                    new PropertyModel { Name = "Amount", Type = PropertyType.Decimal, Minimum = "10", Maximum = "20", Scale = 2 },
                    new PropertyModel { Name = "SubmitterEmail", Type = PropertyType.String, Check = TextCheck.Email },
                    new PropertyModel { Name = "Spent", Type = PropertyType.Date },
                    new PropertyModel { Name = "Billable", Type = PropertyType.Bool },
                    new PropertyModel { Name = "Tags", Type = PropertyType.String, Array = true },
                    new PropertyModel { Name = "StatusId", Type = PropertyType.String, Nullable = true }
                ],
                Relations = [new RelationModel { Name = "Status", Kind = RelationKind.HasOne, Target = "ExpenseStatus" }]
            },
            new RecordModel { Name = "Customer", Properties = [new PropertyModel { Name = "Name", Type = PropertyType.String }, new PropertyModel { Name = "City", Type = PropertyType.String }] },
            new RecordModel { Name = "Receipt", FileType = true, Properties = [new PropertyModel { Name = "Vendor", Type = PropertyType.String }, new PropertyModel { Name = "Total", Type = PropertyType.Decimal }] },
            new RecordModel { Name = "Statement", Shape = true, Properties = [new PropertyModel { Name = "PlanNumber", Type = PropertyType.String, MaxLength = 20 }] }
        ]
    };

    private static RecordModel Model(ModelDocument document, string name) => document.Models.Single(m => m.Name == name);

    [Fact]
    public void Test_records_follow_their_properties_and_the_same_seed_makes_the_same_ones()
    {
        var document = Document();
        var expenses = new TestRecords(document, seed: 7).Make(Model(document, "Expense"), 5);
        Assert.Equal(5, expenses.Count);
        Assert.All(expenses, e =>
        {
            Assert.Equal(32, e["Id"]!.GetValue<string>().Length);
            Assert.InRange(e["Title"]!.GetValue<string>().Length, 1, 12);
            Assert.InRange(e["Amount"]!.GetValue<decimal>(), 10m, 20m);
            Assert.Matches(@"^[a-z]+\.[a-z]+@example\.com$", e["SubmitterEmail"]!.GetValue<string>());
            Assert.True(DateOnly.TryParseExact(e["Spent"]!.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
            Assert.Equal(2, e["Tags"]!.AsArray().Count);
            // A dataset's key: one of its values.
            Assert.Contains(e["StatusId"]!.GetValue<string>(), new[] { "pending", "approved" });
        });
        Assert.Equal([true, false, true, false, true], expenses.Select(e => e["Billable"]!.GetValue<bool>()));

        Assert.Equal(expenses.Select(e => e.ToJsonString()), new TestRecords(document, seed: 7).Make(Model(document, "Expense"), 5).Select(e => e.ToJsonString()));
        Assert.NotEqual(expenses.Select(e => e.ToJsonString()), new TestRecords(document, seed: 8).Make(Model(document, "Expense"), 5).Select(e => e.ToJsonString()));

        // A person's name looks like one; a shape has no key; at most 50.
        var customer = new TestRecords(document).Make(Model(document, "Customer"), 1)[0];
        Assert.Matches(@"^[A-Z][a-z]+ [A-Z][a-z]+$", customer["Name"]!.GetValue<string>());
        Assert.False(new TestRecords(document).Make(Model(document, "Statement"), 1)[0].ContainsKey("Id"));
        Assert.Equal(TestRecords.MaxCount, new TestRecords(document).Make(Model(document, "Customer"), 500).Count);
    }

    [Fact]
    public void Each_trigger_puts_its_records_as_it_sends_real_ones()
    {
        var document = Document();
        JsonObject Settings(string model) => new() { ["model"] = model };

        var manual = TriggerItems.Make(document, "ManualTrigger", Settings("customer"), 3, 1, pipeline: false);
        Assert.Equal(("Customer", 3), (manual.Model, manual.Items.Count));
        Assert.Equal(manual.Items[0].ToJsonString(), manual.Sends!.ToJsonString());

        // Once per row (the default): an item per row, the row's values; once for all rows: one item holding them.
        var page = TriggerItems.Make(document, "PageActionTrigger", Settings("Expense"), 4, 1, pipeline: false);
        Assert.Equal(4, page.Items.Count);
        Assert.NotNull(page.Items[0]["Title"]);
        var together = TriggerItems.Make(document, "PageActionTrigger", new JsonObject { ["model"] = "Expense", ["runs"] = "onceForAllRows" }, 4, 1, pipeline: true);
        Assert.Equal(4, Assert.Single(together.Items)["rows"]!.AsArray().Count);

        var changed = TriggerItems.Make(document, "RecordChangedTrigger", new JsonObject { ["model"] = "Expense", ["change"] = "updated" }, 2, 1, pipeline: false);
        var first = changed.Items[0];
        Assert.Equal(("Expense", "Updated", 1, 1), (first["model"]!.GetValue<string>(), first["change"]!.GetValue<string>(), first["ids"]!.AsArray().Count, first["records"]!.AsArray().Count));
        Assert.Equal(first["records"]![0]!["Id"]!.GetValue<string>(), first["ids"]![0]!.GetValue<string>());

        // A file of the type, with its fields; folders when it takes folders; any file when no type is chosen.
        var file = TriggerItems.Make(document, "ExplorerActionTrigger", new JsonObject { ["takes"] = "files", ["fileType"] = "Receipt" }, 2, 1, pipeline: false).Items[0]["file"]!;
        Assert.Equal("Receipt", file["fileType"]!.GetValue<string>());
        Assert.Equal(["Vendor", "Total"], file["fields"]!.AsObject().Select(p => p.Key));
        Assert.NotNull(TriggerItems.Make(document, "ExplorerActionTrigger", new JsonObject { ["takes"] = "folders" }, 1, 1, pipeline: false).Items[0]["folder"]);
        var any = TriggerItems.Make(document, "ExplorerActionTrigger", new JsonObject { ["takes"] = "files" }, 2, 1, pipeline: false);
        Assert.Equal((null, 2), (any.Model, any.Items.Count));
        Assert.Null(any.Items[0]["file"]!["fields"]);

        // No model chosen: nothing yet, and why. One that isn't there, or a trigger without a model: refused.
        var none = TriggerItems.Make(document, "ManualTrigger", [], 3, 1, pipeline: false);
        Assert.Equal((0, "Choose its model to see what it sends and make test data."), (none.Items.Count, none.Note));
        Assert.Contains("no model, file type or shape Nowhere", Assert.Throws<GearsException>(() => TriggerItems.Make(document, "ManualTrigger", Settings("Nowhere"), 1, 1, false)).Message);
        Assert.Throws<GearsException>(() => TriggerItems.Make(document, "ScheduleTrigger", [], 1, 1, false));
    }
}
