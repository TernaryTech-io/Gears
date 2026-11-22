using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Automation A4, step 4: the Rule node holds, fails or sends on the items its expression doesn't
/// hold for; the Validate node checks items against their target's class (its DataAnnotations and
/// types) and holds those with fields needing review; Map fills a property from an expression.
/// </summary>
public sealed class CorrectionNodeTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(RuleNode).Assembly, typeof(KeepStates).Assembly);

    private static async Task<(IReadOnlyList<NodeCount> Counts, List<(string Model, JsonObject Values, JsonObject? Fields, SourceRef? Source)> Kept)> RunAsync(
        PipelineDefinition pipeline, params JsonObject[] rows)
    {
        var kept = new KeptStates();
        Assert.Empty(PipelineChecks.Check(pipeline, Types));
        var services = new ServiceCollection().AddSingleton(new GearsDefinitions()).AddSingleton(kept)
            .AddSingleton(sp => new GearsModels(sp, [], [typeof(TestLoanTarget)])).BuildServiceProvider();
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services);
        var run = await runtime.StartAsync(pipeline.Name, [.. rows.Select(r => new WorkSeed(WorkState.Of(r, nameof(TestLoanTarget)), null))]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
        return (await runtime.Store.GetNodeCountsAsync(run.Id), [.. kept.States]);
    }

    private static PipelineDefinition Checks(string otherwise = "review") => new()
    {
        Name = $"check-{Guid.NewGuid():N}"[..16],
        Nodes =
        [
            new NodeDefinition
            {
                Id = "rule", Type = "Rule", Settings = new JsonObject
                {
                    ["condition"] = "{{ Amount > 0 }}", ["field"] = "Amount", ["message"] = "{{ Amount }} isn't a positive amount.", ["otherwise"] = otherwise
                }
            },
            new NodeDefinition { Id = "validate", Type = "Validate", Settings = new JsonObject { ["otherwise"] = otherwise } },
            new NodeDefinition { Id = "keep", Type = "KeepStates", Settings = new JsonObject { ["model"] = "good" } },
            new NodeDefinition { Id = "broken", Type = "KeepStates", Settings = new JsonObject { ["model"] = "broken" } }
        ],
        Connections =
        [
            new NodeConnection { From = "rule", To = "validate" }, new NodeConnection { From = "validate", To = "keep" },
            new NodeConnection { From = "rule", Output = "Broken", To = "broken" }, new NodeConnection { From = "validate", Output = "Broken", To = "broken" }
        ]
    };

    private static JsonObject Loan(string account, decimal amount, string? title = "A loan")
        => new() { ["AccountNumber"] = account, ["Amount"] = amount, ["Title"] = title };

    private static int Count(IReadOnlyList<NodeCount> counts, string node, WorkStatus status)
        => counts.Where(c => c.NodeId == node && c.Status == status).Sum(c => c.Count);

    [Fact]
    public async Task Items_that_break_a_rule_or_their_targets_rules_are_held_for_review()
    {
        var (counts, kept) = await RunAsync(Checks(),
            Loan("A-1", 5), Loan("A-2", -1), Loan("A-3", 7, title: null), Loan("ACCOUNT-TOO-LONG", 9));
        Assert.Equal(1, Count(counts, "rule", WorkStatus.Review));     // A-2's amount
        Assert.Equal(2, Count(counts, "validate", WorkStatus.Review)); // A-3's title, and the long account
        var (_, values, fields, _) = Assert.Single(kept);
        Assert.Equal(("A-1", "Ok: "), ((string?)values["AccountNumber"], (string?)fields!["Amount"]));
    }

    [Fact]
    public async Task Items_can_be_sent_out_of_broken_instead_and_say_why()
    {
        var (counts, kept) = await RunAsync(Checks("broken"), Loan("A-1", 5), Loan("A-2", -1), Loan("ACCOUNT-TOO-LONG", 9));
        Assert.Equal(0, counts.Where(c => c.Status == WorkStatus.Review).Sum(c => c.Count));
        var broken = kept.Where(k => k.Model == "broken").OrderBy(k => (string?)k.Values["AccountNumber"]).ToList();
        Assert.Equal(2, broken.Count);
        Assert.Equal("NeedsReview: -1 isn't a positive amount.", (string?)broken[0].Fields!["Amount"]);
        Assert.Contains("maximum length of '10'", (string?)broken[1].Fields!["AccountNumber"]);
        Assert.Single(kept, k => k.Model == "good");
    }

    [Fact]
    public async Task A_rule_that_doesnt_read_fails_and_map_fills_from_an_expression()
    {
        var bad = Checks();
        bad.Node("rule")!.Settings["condition"] = "{{ Amount > }}";
        var (counts, _) = await RunAsync(bad, Loan("A-1", 5));
        Assert.Equal(1, Count(counts, "rule", WorkStatus.Failed));

        var map = new PipelineDefinition
        {
            Name = $"expr-{Guid.NewGuid():N}"[..16],
            Nodes =
            [
                new NodeDefinition
                {
                    Id = "map", Type = "Map", Settings = new JsonObject
                    {
                        ["target"] = nameof(TestLoanTarget),
                        ["mappings"] = new JsonArray(
                            new JsonObject { ["target"] = "Title", ["expression"] = "{{ upper(Name) + ' #' + Plan }}" },
                            new JsonObject { ["target"] = "Amount", ["expression"] = "{{ round(Amt * 1.1, 2) }}" })
                    }
                },
                new NodeDefinition { Id = "keep", Type = "KeepStates", Settings = new JsonObject { ["model"] = "mapped" } }
            ],
            Connections = [new NodeConnection { From = "map", To = "keep" }]
        };
        var (_, kept) = await RunAsync(map, new JsonObject { ["AccountNumber"] = "A-1", ["Name"] = "ada", ["Plan"] = 7, ["Amt"] = 10 });
        var (_, values, _, _) = Assert.Single(kept);
        Assert.Equal(("ADA #7", 11m), ((string?)values["Title"], (decimal?)values["Amount"]));
    }

    [Fact]
    public void A_choice_setting_lists_its_options_and_default()
    {
        var otherwise = NodeTypeRegistry.FromAssemblies(typeof(RuleNode).Assembly).Find("Rule")!.Settings.Single(f => f.Name == "otherwise");
        Assert.Equal(("choice", "review"), (otherwise.Type, (string?)otherwise.Default));
        Assert.Equal(["review", "fail", "broken", "skip"], otherwise.Options!);
    }
}
