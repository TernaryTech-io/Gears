using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>A target shape: a loan as the archive system wants it.</summary>
public class TestLoanTarget
{
    [Required, MaxLength(10)]
    public string AccountNumber { get; set; } = string.Empty;

    public decimal? Amount { get; set; }

    public DateOnly? Opened { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    public string? Branch { get; set; }

    public string? Keyword { get; set; }
}

/// <summary>
/// Automation A4, step 3: the Conversion node converts listed properties with Converters assigned
/// on the node; the Map node shapes each item like its target, property by property (sources in
/// order, a template, a fixed value, Converters, max lengths), with a field result for each.
/// </summary>
public sealed class TransformNodeTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(MapNode).Assembly, typeof(KeepStates).Assembly);

    private static readonly GearsDefinitions Definitions = new()
    {
        Converters = new ConvertersFile
        {
            Converters =
            [
                new ConverterDefinition { Name = "German money", Output = PropertyType.Decimal, Culture = "de-DE" },
                new ConverterDefinition { Name = "German date", Output = PropertyType.Date, DateFormats = ["dd.MM.yyyy"] }
            ]
        }
    };

    private static async Task<List<(string Model, JsonObject Values, JsonObject? Fields, SourceRef? Source)>> RunAsync(JsonObject map, params JsonObject[] rows)
    {
        var kept = new KeptStates();
        var pipeline = new PipelineDefinition
        {
            Name = $"map-{Guid.NewGuid():N}"[..16],
            Nodes =
            [
                new NodeDefinition
                {
                    Id = "convert", Type = "Conversion", Settings = new JsonObject
                    {
                        ["model"] = "LoanRow",
                        ["conversions"] = new JsonArray(
                            new JsonObject { ["property"] = "Amt", ["converters"] = new JsonArray("German money") },
                            new JsonObject { ["property"] = "Opened", ["converters"] = new JsonArray("German date") })
                    }
                },
                new NodeDefinition { Id = "map", Type = "Map", Settings = map },
                new NodeDefinition { Id = "keep", Type = "KeepStates", Settings = new JsonObject { ["model"] = "TestLoanTarget" } }
            ],
            Connections = [new NodeConnection { From = "convert", To = "map" }, new NodeConnection { From = "map", To = "keep" }]
        };
        Assert.Empty(PipelineChecks.Check(pipeline, Types));
        var services = new ServiceCollection().AddSingleton(Definitions).AddSingleton(kept)
            .AddSingleton(sp => new GearsModels(sp, [], [typeof(TestLoanTarget)])).BuildServiceProvider();
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services);
        await runtime.StartAsync(pipeline.Name, [.. rows.Select(r => new WorkSeed(WorkState.Of(r), null))]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
        return [.. kept.States];
    }

    private static JsonObject Mapping(bool trim = false) => new()
    {
        ["from"] = "LoanRow", ["target"] = nameof(TestLoanTarget), ["trimToMaxLength"] = trim,
        ["mappings"] = new JsonArray(
            new JsonObject { ["target"] = "AccountNumber", ["sources"] = new JsonArray("Acct", "Account") },
            new JsonObject { ["target"] = "Amount", ["sources"] = new JsonArray("Amt") },
            new JsonObject { ["target"] = "Title", ["template"] = "Plan {Plan} for {Name}" },
            new JsonObject { ["target"] = "Branch", ["value"] = "Main" },
            new JsonObject { ["target"] = "Keyword", ["ignore"] = true })
    };

    [Fact]
    public async Task Values_are_converted_and_mapped_to_the_target_with_a_result_for_each_field()
    {
        var states = await RunAsync(Mapping(),
            new JsonObject { ["Account"] = "A-1", ["Amt"] = "1.234,50", ["Opened"] = "31.01.2026", ["Plan"] = "77", ["Name"] = "Ada", ["Extra"] = "dropped" });
        var (_, values, fields, _) = Assert.Single(states);

        // Shaped like the target: only its properties, typed.
        Assert.Equal(["AccountNumber", "Amount", "Opened", "Title", "Branch"], values.Select(v => v.Key));
        Assert.Equal(("A-1", 1234.5m, "2026-01-31", "Plan 77 for Ada", "Main"),
            ((string?)values["AccountNumber"], (decimal?)values["Amount"], (string?)values["Opened"], (string?)values["Title"], (string?)values["Branch"]));
        Assert.Equal("Ok: ", (string?)fields!["AccountNumber"]);
        Assert.Equal("Ignored: It doesn't apply to these records.", (string?)fields["Keyword"]);
        Assert.Equal(["AccountNumber", "Amount", "Branch", "Keyword", "Opened", "Title"], fields.Select(f => f.Key).Order());
    }

    [Fact]
    public async Task What_wont_read_or_fit_needs_review_and_long_text_can_be_trimmed()
    {
        var row = new JsonObject { ["Account"] = "ACCOUNT-TOO-LONG", ["Amt"] = "lots", ["Plan"] = "", ["Name"] = "Bob" };
        var (_, values, fields, _) = Assert.Single(await RunAsync(Mapping(), (JsonObject)row.DeepClone()));
        Assert.Equal("NeedsReview: 'lots' can't be read as a number.", (string?)fields!["Amount"]); // Conversion kept "lots"; Map can't read it as a number
        Assert.Equal("lots", (string?)values["Amount"]);
        Assert.Equal("NeedsReview: It's 16 characters; at most 10 fit.", (string?)fields["AccountNumber"]);
        Assert.Equal("Ignored: No value.", (string?)fields["Opened"]);
        Assert.Equal("Plan  for Bob", (string?)values["Title"]);

        (_, values, fields, _) = Assert.Single(await RunAsync(Mapping(trim: true), (JsonObject)row.DeepClone()));
        Assert.Equal(("ACCOUNT-TO", "Ok: "), ((string?)values["AccountNumber"], (string?)fields!["AccountNumber"]));

        // A required value nothing fills.
        var missing = new JsonObject { ["from"] = "LoanRow", ["target"] = nameof(TestLoanTarget), ["mappings"] = new JsonArray() };
        (_, _, fields, _) = Assert.Single(await RunAsync(missing, new JsonObject { ["Name"] = "Cy" }));
        Assert.Equal("NeedsReview: It's required, but AccountNumber is empty.", (string?)fields!["AccountNumber"]);
    }
}
