using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>Records an import of the item's record, as Import does: created for an item with a source record, changed otherwise.</summary>
[NodeType("Save", Key = "test-save")]
public sealed class TestSave : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var name = context.State.Get<string>("name") ?? "?";
        var created = context.Source is not null;
        context.RecordImport(new SourceRef("Order", name), created, created ? null : new JsonObject { ["name"] = name.ToLowerInvariant() });
        return Task.FromResult(Success());
    }
}

/// <summary>
/// A5 step 3: a node's items rerun with the state they had there (they and everything after
/// them replaced), or rolled back to their state before it (with the imports after it, for the
/// server to undo). The run's counts count only what stands; old runs' states are deleted after
/// their pipeline's time.
/// </summary>
public sealed class ReplaysTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ChangeCase).Assembly);

    /// <summary>upper (name in capitals) → check (account Ok) → save (an import) → seen.</summary>
    private static (PipelineRuntime Runtime, Seen Seen, PipelineDefinition Pipeline, TestClock Clock) Build(IWorkStore? store = null)
    {
        var pipeline = new PipelineDefinition
        {
            Name = "loans",
            Nodes =
            [
                new NodeDefinition { Id = "upper", Type = "ChangeCase", Settings = new JsonObject { ["field"] = "name" } },
                new NodeDefinition { Id = "check", Type = "check-account" },
                new NodeDefinition { Id = "save", Type = "test-save" },
                new NodeDefinition { Id = "seen", Type = "RecordItems" }
            ],
            Connections =
            [
                new NodeConnection { From = "upper", To = "check" }, new NodeConnection { From = "check", To = "save" },
                new NodeConnection { From = "save", To = "seen" }
            ]
        };
        var seen = new Seen();
        var clock = new TestClock(new DateTime(2026, 11, 21, 9, 0, 0, DateTimeKind.Utc));
        var runtime = new PipelineRuntime(store ?? new InMemoryWorkStore(), Types, [pipeline], new ServiceCollection().AddSingleton(seen).BuildServiceProvider(),
            time: clock);
        return (runtime, seen, pipeline, clock);
    }

    private static async Task DrainAsync(PipelineRuntime runtime)
    {
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
    }

    private static WorkSeed Loan(string name) => new(WorkState.Of(new Loan { Name = name, Account = " 7 " }), new SourceRef("Row", name));

    private static async Task<int> Count(IWorkStore store, Guid runId, string node, WorkStatus status)
        => (await store.GetNodeCountsAsync(runId)).Where(c => c.NodeId == node && c.Status == status).Sum(c => c.Count);

    [Fact]
    public async Task A_rerun_sends_a_nodes_items_again_with_their_state_there_and_replaces_what_came_after()
    {
        var (runtime, seen, _, _) = Build();
        var store = runtime.Store;
        var run = await runtime.StartAsync("loans", [Loan("ada"), Loan("bea")]);
        await DrainAsync(runtime);
        Assert.Equal(2, seen.Count);
        var (checkItems, _) = await store.GetNodeItemsAsync(run.Id, "check", null, 0, 10);
        var ada = checkItems.Single(i => i.SourceId == "ada");

        // Ada's from check: check, save and seen run again for her; Bea's are left as they were.
        var plan = await Replays.PlanAsync(store, run.Id, "check", [ada.Id], rollBack: false);
        Assert.Equal((1, 2, 0), (plan.Items.Count, plan.After.Count, plan.Skipped));
        Assert.Single(plan.Imports);
        Assert.Equal(1, await Replays.RerunAsync(store, plan, "server", "Ada Lovelace", DateTime.UtcNow));
        Assert.Equal(RunStatus.Running, (await store.GetRunAsync(run.Id))!.Status);
        await DrainAsync(runtime);

        Assert.Equal(3, seen.Count);
        foreach (var node in new[] { "check", "save", "seen" })
            Assert.Equal((2, 1), (await Count(store, run.Id, node, WorkStatus.Done), await Count(store, run.Id, node, WorkStatus.Replaced)));
        // The new item arrived as the old one had: after upper, in capitals, its account untrimmed.
        var again = (await store.GetNodeItemsAsync(run.Id, "check", WorkStatus.Done, 0, 10)).Items.Single(i => i.SourceId == "ada");
        Assert.Equal(ada.ParentId, again.ParentId);
        var input = await WorkStates.InputOfAsync(store, again);
        Assert.Equal(("ADA", " 7 "), (input.Get<string>("name"), input.Get<string>("account")));
        Assert.Equal("Run again by Ada Lovelace.", (await store.GetItemAsync(ada.Id))!.Message);
        // The canvas and the field totals count what stands: two each, not three.
        Assert.Contains(new OutputCount("check", "Success", 2), await store.GetOutputCountsAsync(run.Id));
        Assert.Equal(2, (await store.GetFieldCountsAsync(run.Id)).Where(c => c.NodeId == "check" && c.Field == "Account").Sum(c => c.Count));
        Assert.Equal(RunStatus.Completed, (await store.GetRunAsync(run.Id))!.Status);
    }

    [Fact]
    public async Task A_rollback_returns_items_to_before_the_node_with_their_imports_to_undo_and_they_can_be_rerun()
    {
        var (runtime, seen, _, _) = Build();
        var store = runtime.Store;
        var run = await runtime.StartAsync("loans", [Loan("ada"), Loan("bea")]);
        await DrainAsync(runtime);
        Assert.Equal(2, (await store.GetRunLineageAsync(run.Id)).Count(l => l.Kind == LineageKind.Import));

        // Every item at check: both, with what came after; the imports newest first, each created.
        var plan = await Replays.PlanAsync(store, run.Id, "check", null, rollBack: true);
        Assert.Equal((2, 4), (plan.Items.Count, plan.After.Count));
        Assert.Equal(["ADA", "BEA"], plan.Imports.Select(i => i.TargetId).Order());
        Assert.All(plan.Imports, i => Assert.True(i.TargetCreated));
        Assert.Equal(2, await Replays.RollBackAsync(store, plan, "server", "Ada Lovelace", DateTime.UtcNow));

        foreach (var node in new[] { "check", "save", "seen" })
            Assert.Equal(2, await Count(store, run.Id, node, WorkStatus.RolledBack));
        Assert.DoesNotContain(await store.GetRunLineageAsync(run.Id), l => l.Kind == LineageKind.Import);
        Assert.DoesNotContain(await store.GetFieldCountsAsync(run.Id), c => c.NodeId == "check" && c.Count != 0);
        Assert.All(await store.GetOutputCountsAsync(run.Id), o => Assert.Equal("upper", o.NodeId));
        // Rolled back already: a second rollback has nothing to do.
        Assert.Empty((await Replays.PlanAsync(store, run.Id, "check", null, rollBack: true)).Items);

        // Rerun from check: they go through again, and the imports are made again.
        var rerun = await Replays.PlanAsync(store, run.Id, "check", null, rollBack: false);
        Assert.Equal((2, 0), (rerun.Items.Count, rerun.After.Count));
        await Replays.RerunAsync(store, rerun, "server", "Ada Lovelace", DateTime.UtcNow);
        await DrainAsync(runtime);
        Assert.Equal(4, seen.Count);
        Assert.Equal(2, (await store.GetRunLineageAsync(run.Id)).Count(l => l.Kind == LineageKind.Import));
    }

    [Fact]
    public async Task A_change_keeps_the_values_before_and_running_items_after_refuse_a_rerun()
    {
        var (runtime, _, _, _) = Build();
        var store = runtime.Store;
        var run = await runtime.StartAsync("loans", [new WorkSeed(WorkState.Of(new JsonObject { ["name"] = "cy", ["account"] = "1" }))]);
        await DrainAsync(runtime);
        var import = Assert.Single(await store.GetRunLineageAsync(run.Id), l => l.Kind == LineageKind.Import);
        Assert.False(import.TargetCreated);
        Assert.Equal("""{"name":"cy"}""", import.Before);

        // An item after the node running (a worker has it): neither is allowed until it's done.
        var save = (await store.GetNodeItemsAsync(run.Id, "seen", null, 0, 10)).Items.Single();
        await store.SetStatusAsync([save.Id], WorkStatus.Running, null, DateTime.UtcNow, "w", []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Replays.PlanAsync(store, run.Id, "upper", null, rollBack: false));
        // A chosen item that isn't at the node is refused.
        await Assert.ThrowsAsync<ArgumentException>(() => Replays.PlanAsync(store, run.Id, "upper", [save.Id], rollBack: true));
    }

    [Fact]
    public async Task Old_runs_states_are_deleted_after_their_pipelines_time_and_open_ones_kept()
    {
        var (runtime, _, pipeline, clock) = Build();
        pipeline.KeepStatesDays = 7;
        var store = runtime.Store;
        var old = await runtime.StartAsync("loans", [Loan("ada")]);
        await DrainAsync(runtime);
        Assert.NotEmpty(await store.GetStatesAsync([.. (await store.GetRunItemsAsync(old.Id)).Select(i => i.Id)]));
        Assert.Equal(0, await runtime.DeleteOldStatesAsync());

        clock.Advance(TimeSpan.FromDays(8));
        var fresh = await runtime.StartAsync("loans", [Loan("bea")]);
        await DrainAsync(runtime);
        Assert.Equal(1, await runtime.DeleteOldStatesAsync());
        Assert.Empty(await store.GetStatesAsync([.. (await store.GetRunItemsAsync(old.Id)).Select(i => i.Id)]));
        Assert.NotNull((await store.GetRunAsync(old.Id))!.StatesDeleted);
        // Its items and counts stay; the fresh run keeps its states.
        Assert.Equal(4, (await store.GetRunItemsAsync(old.Id)).Count);
        Assert.NotEmpty(await store.GetStatesAsync([.. (await store.GetRunItemsAsync(fresh.Id)).Select(i => i.Id)]));
        Assert.Equal(0, await runtime.DeleteOldStatesAsync());
    }
}
