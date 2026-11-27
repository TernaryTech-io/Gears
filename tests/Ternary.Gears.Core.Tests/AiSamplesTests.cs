using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 5: sample data as the AI writes it. A model's samples checked against the
/// draft's model (fields it has, values its types take, required ones, refs that link to samples
/// there are, dataset values there are), saved to <c>.gears/samples</c>, listed in the overview,
/// checked again when the model changes, and loaded in the order their links need.
/// </summary>
public class AiSamplesTests
{
    private static AiDraft Draft()
    {
        var draft = new AiDraft(new GearsProject { Name = "Field Desk", Provider = DataSourceProvider.SqlLite }, new ModelDocument(), new(StringComparer.Ordinal));
        new[]
        {
            AiTools.SaveModel(draft, new AiModel { Name = "Customer", Properties = [new() { Name = "Name", Type = PropertyType.String, Required = true, MaxLength = 20 }, new() { Name = "Vip", Type = PropertyType.Bool }] }),
            AiTools.SaveModel(draft, new AiModel
            {
                Name = "Job",
                Properties = [new() { Name = "Title", Type = PropertyType.String, Required = true, MaxLength = 200 }, new() { Name = "Due", Type = PropertyType.Date, Nullable = true },
                    new() { Name = "Price", Type = PropertyType.Decimal, Nullable = true, Precision = 18, Scale = 2 }],
                Relations = [new() { Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer" }]
            })
        }.ToList().ForEach(r => Assert.True(r.Saved, string.Join("\n", r.Issues)));
        draft.Model.Datasets.Add(new DatasetModel { Name = "JobStatus", Values = [new() { Value = "open" }, new() { Value = "done" }] });
        draft.Model.Models[1].Relations.Add(new RelationModel { Name = "Status", Kind = RelationKind.HasOne, Target = "JobStatus" });
        return draft;
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Samples_are_checked_against_the_model_and_link_by_ref()
    {
        var draft = Draft();
        // Jobs first: their customers' refs aren't there yet.
        var early = AiTools.SaveSamples(draft, "Job", Json("""[ { "Title": "Fix the boiler", "Customer": "acme", "Status": "open" } ]"""));
        Assert.False(early.Saved);
        Assert.Contains(early.Issues, i => i.Contains("no Customer sample has as its ref", StringComparison.Ordinal));

        Assert.True(AiTools.SaveSamples(draft, "customer", Json("""[ { "ref": "acme", "Name": "Acme Plumbing", "Vip": true }, { "ref": "birch", "Name": "Birch & Co" } ]""")).Saved);
        var jobs = AiTools.SaveSamples(draft, "Job", Json("""
            [ { "Title": "Fix the boiler", "Due": "2026-12-03", "Price": 120.5, "Customer": "acme", "Status": "open" },
              { "Title": "Fit a sink", "Customer": "birch", "Status": "done" } ]
            """));
        Assert.True(jobs.Saved, string.Join("\n", jobs.Issues));
        Assert.Equal(2, AiSampleFiles.Records(draft.Files[AiSampleFiles.PathOf("Job")]).Count);
        Assert.Contains("Sample data: Customer (2), Job (2).", AiTools.Overview(draft));
        Assert.Equal(["Add the model Customer", "Add the model Job", "Add the sample data for Customer", "Add the sample data for Job"], draft.Changes);

        // What doesn't fit, each said.
        string[] Issues(string model, string json) => [.. AiTools.SaveSamples(draft, model, Json(json)).Issues];
        Assert.Contains("Customer sample 1: Customer has no property or relation Colour", Issues("Customer", """[ { "Name": "A", "Colour": "red" } ]""")[0]);
        Assert.Contains("Name is at most 20 characters.", Issues("Customer", """[ { "Name": "A name far too long to fit" } ]""")[0]);
        Assert.Contains("Name is required.", Issues("Customer", """[ { "Vip": false } ]""")[0]);
        Assert.Contains("Vip is true or false.", Issues("Customer", """[ { "Name": "A", "Vip": "yes" } ]""")[0]);
        Assert.Contains("Due is a date: YYYY-MM-DD.", Issues("Job", """[ { "Title": "T", "Due": "3 Dec", "Customer": "acme" } ]""")[0]);
        Assert.Contains("Price is a number.", Issues("Job", """[ { "Title": "T", "Price": "lots" } ]""")[0]);
        Assert.Contains("Status must be one of JobStatus's values: open, done.", Issues("Job", """[ { "Title": "T", "Status": "lost" } ]""")[0]);
        Assert.Contains("Gears gives each record its Id", Issues("Customer", """[ { "Id": "1", "Name": "A" } ]""")[0]);
        Assert.Contains("the ref a is another sample's too.", Issues("Customer", """[ { "ref": "a", "Name": "A" }, { "ref": "a", "Name": "B" } ]""")[0]);
        Assert.Contains("There's no model named Van.", Issues("Van", """[ {} ]""")[0]);
        Assert.Contains("a list of objects", Issues("Customer", """{ "Name": "A" }""")[0]);

        // Removing what others link to: refused.
        var tools = AiTools.Models(draft).ToDictionary(t => t.Name);
        Assert.Contains("other samples link to them", JsonSerializer.Serialize(tools["remove_samples"].InvokeAsync(new(new Dictionary<string, object?> { ["model"] = "Customer" })).AsTask().Result, AiSpecs.Json));
    }

    [Fact]
    public async Task A_model_change_that_breaks_the_samples_is_caught_and_they_load_in_order()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var draft = Draft();
        var turn = new AiDraft(host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite), draft.Model, new(StringComparer.Ordinal));
        AiTools.SaveSamples(turn, "Customer", Json("""[ { "ref": "acme", "Name": "Acme", "Vip": true } ]"""));
        AiTools.SaveSamples(turn, "Job", Json("""[ { "Title": "Fix the boiler", "Customer": "acme" } ]"""));
        var checker = host.Services.GetRequiredService<AiChecker>();
        Assert.Empty(await checker.AllAsync(turn));

        // Vip goes from Customer; its sample still has one.
        var customer = AiSpecs.Of(turn.Model.Models.First(m => m.Name == "Customer"));
        customer.Properties.RemoveAll(p => p.Name == "Vip");
        Assert.True(AiTools.SaveModel(turn, customer).Saved);
        Assert.Contains(await checker.AllAsync(turn), i => i.StartsWith("Sample data: Customer sample 1: Customer has no property or relation Vip", StringComparison.Ordinal));

        // Customers before the jobs that point at them, whatever the order asked.
        Assert.Equal(["Customer", "Job"], AiSamples.Order(turn.Model, ["Job", "Customer"]));
        Assert.Contains("samples", AiReference.TopicList);
        Assert.Contains("\"ref\": \"acme\"", AiReference.Topic("samples"));
    }
}
