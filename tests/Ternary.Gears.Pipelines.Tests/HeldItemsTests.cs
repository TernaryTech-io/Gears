using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// A5 step 2 (decision 35): the Gate node holds items for a person, and held items are approved
/// (going on, with any corrections), rejected (failing), or corrected and run again by their node.
/// An item taken for a decision can't be taken again.
/// </summary>
public sealed class HeldItemsTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(GateNode).Assembly, typeof(KeepStates).Assembly);

    /// <summary>gate (holds totals over 100) → check (total must be at most 1000) → kept; Failure from either → failed.</summary>
    private static (PipelineRuntime Runtime, KeptStates Kept, PipelineDefinition Pipeline) Build()
    {
        var pipeline = new PipelineDefinition
        {
            Name = "orders",
            Nodes =
            [
                new NodeDefinition { Id = "gate", Type = "Gate", Settings = new JsonObject { ["condition"] = "{{ total > 100 }}", ["message"] = "{{ number }} is big." } },
                new NodeDefinition { Id = "check", Type = "Rule", Settings = new JsonObject { ["condition"] = "{{ total <= 1000 }}", ["field"] = "total" } },
                new NodeDefinition { Id = "kept", Type = "KeepStates", Settings = new JsonObject { ["model"] = "kept" } },
                new NodeDefinition { Id = "failed", Type = "KeepStates", Settings = new JsonObject { ["model"] = "failed" } }
            ],
            Connections =
            [
                new NodeConnection { From = "gate", Output = "Success", To = "check" }, new NodeConnection { From = "check", Output = "Success", To = "kept" },
                new NodeConnection { From = "gate", Output = "Failure", To = "failed" }
            ]
        };
        var kept = new KeptStates();
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], new ServiceCollection().AddSingleton(kept).BuildServiceProvider());
        return (runtime, kept, pipeline);
    }

    private static async Task DrainAsync(PipelineRuntime runtime)
    {
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
    }

    private static WorkSeed Order(string number, int total) => new(WorkState.Of(new JsonObject { ["number"] = number, ["total"] = total }));

    /// <summary>Decides the items held at a node as a person would through the server: take them, decide, save.</summary>
    private static async Task<int> DecideAsync(PipelineRuntime runtime, PipelineDefinition pipeline, Guid runId, string node, HeldDecision decision,
        JsonObject? corrections = null, string? reason = null)
    {
        var store = runtime.Store;
        var (held, _) = await store.GetNodeItemsAsync(runId, node, WorkStatus.Review, 0, 100);
        var taken = await store.TakeHeldAsync([.. held.Select(i => i.Id)], "reviewer", DateTime.UtcNow.AddMinutes(5));
        // Taken once: nobody else can take them now.
        Assert.Empty(await store.TakeHeldAsync([.. held.Select(i => i.Id)], "someone else", DateTime.UtcNow.AddMinutes(5)));
        var inputs = await WorkStates.InputsOfAsync(store, taken);
        var outputs = await WorkStates.OutputsOfAsync(store, taken);
        var saved = await store.CompleteAsync("reviewer", [.. taken.Select(i => HeldItems.Decide(pipeline, i, inputs[i.Id], outputs[i.Id], decision,
            "reviewer", "Ada", DateTime.UtcNow, corrections, reason))]);
        await store.SetRunStatusAsync(runId, RunStatus.Completed, RunStatus.Running);
        return saved.Count;
    }

    [Fact]
    public async Task A_gate_holds_what_its_condition_picks_and_an_approval_sends_it_on_corrected()
    {
        var (runtime, kept, pipeline) = Build();
        var run = await runtime.StartAsync("orders", [Order("N-1", 20), Order("N-2", 500)]);
        await DrainAsync(runtime);
        Assert.Equal(["N-1"], kept.States.Where(s => s.Model == "kept").Select(s => (string?)s.Values["number"]));
        var held = Assert.Single((await runtime.Store.GetNodeItemsAsync(run.Id, "gate", WorkStatus.Review, 0, 10)).Items);
        Assert.Equal("N-2 is big.", held.Message);
        Assert.Equal([new HeldCount(run.Id, "orders", "gate", 1)], await runtime.Store.GetHeldCountsAsync(null));

        // Approved with its number corrected: it goes on by Success, and the rule passes it.
        Assert.Equal(1, await DecideAsync(runtime, pipeline, run.Id, "gate", HeldDecision.Approve, new JsonObject { ["Number"] = "N-2b" }));
        await DrainAsync(runtime);
        Assert.Single(kept.States, s => s.Model == "kept" && (string?)s.Values["number"] == "N-2b");
        Assert.Equal("Approved by Ada, with Number corrected.", (await runtime.Store.GetItemAsync(held.Id))!.Message);
        Assert.Empty(await runtime.Store.GetHeldCountsAsync(null));
        Assert.Equal(RunStatus.Completed, (await runtime.Store.GetRunAsync(run.Id))!.Status);
    }

    [Fact]
    public async Task A_rejected_item_fails_by_failure_with_the_reason()
    {
        var (runtime, kept, pipeline) = Build();
        var run = await runtime.StartAsync("orders", [Order("N-3", 900)]);
        await DrainAsync(runtime);
        Assert.Equal(1, await DecideAsync(runtime, pipeline, run.Id, "gate", HeldDecision.Reject, reason: "Not ours"));
        await DrainAsync(runtime);
        Assert.Equal(["N-3"], kept.States.Where(s => s.Model == "failed").Select(s => (string?)s.Values["number"]));
        var item = (await runtime.Store.GetNodeItemsAsync(run.Id, "gate", null, 0, 10)).Items.Single();
        Assert.Equal((WorkStatus.Failed, "Rejected by Ada: Not ours"), (item.Status, item.Message));
    }

    [Fact]
    public async Task A_corrected_item_is_run_again_by_its_node_with_the_corrected_value()
    {
        var (runtime, kept, pipeline) = Build();
        // Through the gate (approved), then held by the rule: 5000 is too much.
        var run = await runtime.StartAsync("orders", [Order("N-4", 5000)]);
        await DrainAsync(runtime);
        await DecideAsync(runtime, pipeline, run.Id, "gate", HeldDecision.Approve);
        await DrainAsync(runtime);
        var held = Assert.Single((await runtime.Store.GetNodeItemsAsync(run.Id, "check", WorkStatus.Review, 0, 10)).Items);

        // Corrected to 50: the rule runs it again, and it passes.
        Assert.Equal(1, await DecideAsync(runtime, pipeline, run.Id, "check", HeldDecision.Retry, new JsonObject { ["total"] = 50 }));
        await DrainAsync(runtime);
        var passed = Assert.Single(kept.States, s => s.Model == "kept");
        Assert.Equal(50, (int?)passed.Values["total"]);
        var corrected = (await runtime.Store.GetItemAsync(held.Id))!;
        Assert.Equal((WorkStatus.Done, HeldItems.Corrected, "Corrected by Ada, with total corrected."), (corrected.Status, corrected.Output, corrected.Message));
        // The rule's own result for the field: Ok now.
        Assert.StartsWith("Ok", (string?)passed.Fields!["total"]);
    }

    [Fact]
    public void An_approval_by_failure_is_refused()
    {
        var (_, _, pipeline) = Build();
        var item = new WorkItem { Pipeline = "orders", NodeId = "gate", Status = WorkStatus.Running };
        Assert.Throws<ArgumentException>(() => HeldItems.Decide(pipeline, item, new WorkState(), new WorkState(), HeldDecision.Approve, "r", "Ada", DateTime.UtcNow,
            approveBy: "Failure"));
    }
}
