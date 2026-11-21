using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// A rerun at scale on SQLite (A5's exit): a Map's 100,000 items, with a gate's and a save's
/// after each, rerun from the Map. Each part is timed. It runs when GEARS_REPLAY_ROWS says how many
/// rows (100000 for the exit's), and is skipped otherwise: it takes a few minutes.
/// </summary>
[Trait("Category", "Scale")]
public sealed class ReplayScaleTests(SqliteWorkStoreHost host, ITestOutputHelper output) : IClassFixture<SqliteWorkStoreHost>
{
    private static int Rows => int.TryParse(Environment.GetEnvironmentVariable("GEARS_REPLAY_ROWS"), out var rows) && rows > 0 ? rows : 0;

    [Fact]
    public async Task A_maps_hundred_thousand_items_are_rerun_with_those_after_them()
    {
        Assert.SkipWhen(Rows == 0, "Set GEARS_REPLAY_ROWS (100000 for the exit's) to time a rerun at scale.");
        var store = host.Store;
        var pipeline = $"p{Guid.NewGuid():N}";
        var run = new WorkRun { Pipeline = pipeline, Started = DateTime.UtcNow, Status = RunStatus.Completed };
        await store.CreateRunAsync(run);
        var now = DateTime.UtcNow;
        WorkItem Item(string node, Guid? parent, int i) => new()
        {
            RunId = run.Id, Pipeline = pipeline, NodeId = node, Status = WorkStatus.Done, Output = "Success", ParentId = parent, Depth = 0,
            SourceType = "Customer", SourceId = i.ToString(), Created = now, Finished = now
        };
        var read = Item("read", null, 0);
        await store.EnqueueAsync([read], [new StateEntry { ItemId = read.Id, Kind = StateKind.Whole, Json = "{}" }]);
        var clock = Stopwatch.StartNew();
        for (var start = 0; start < Rows; start += 5000)
        {
            List<WorkItem> items = [];
            List<StateEntry> states = [];
            for (var i = start; i < Math.Min(start + 5000, Rows); i++)
            {
                var map = Item("map", read.Id, i);
                var gate = Item("gate", map.Id, i);
                var save = Item("save", gate.Id, i);
                items.AddRange([map, gate, save]);
                var values = new JsonObject { ["Customer"] = $"Customer {i}", ["Account"] = $"A-{i}", ["Balance"] = i % 1000 };
                states.Add(new StateEntry { ItemId = map.Id, Input = true, Kind = StateKind.Whole, Json = WorkState.Of(values, "Customer").ToJson() });
                var mapped = WorkState.Of(new JsonObject { ["Holder"] = $"Customer {i}", ["Label"] = $"Customer {i}", ["Balance"] = i % 1000 }, "StatementLine");
                mapped.SetField("Holder", FieldResult.Ok("Customer"));
                mapped.SetField("Label", FieldResult.Ok("Customer"));
                states.Add(new StateEntry { ItemId = map.Id, Kind = StateKind.Whole, Json = mapped.ToJson() });
                states.Add(new StateEntry { ItemId = save.Id, Kind = StateKind.Patch, Json = """{"values":{"record":{"Id":"x"}}}""" });
            }
            await store.EnqueueAsync(items, states);
        }
        output.WriteLine($"{Rows:N0} rows set up in {clock.Elapsed.TotalSeconds:N1} s");

        clock.Restart();
        var plan = await Replays.PlanAsync(store, run.Id, "map", null, rollBack: false);
        output.WriteLine($"Plan: {plan.Items.Count:N0} items, {plan.After.Count:N0} after, {plan.Imports.Count:N0} imports, in {clock.Elapsed.TotalSeconds:N1} s");
        Assert.Equal((Rows, Rows * 2), (plan.Items.Count, plan.After.Count));

        // Its parts, timed apart (as RerunAsync does them).
        clock.Restart();
        await WorkStates.InputsOfAsync(store, plan.Items);
        output.WriteLine($"  inputs: {clock.Elapsed.TotalSeconds:N1} s");
        clock.Restart();
        await WorkStates.OutputsOfAsync(store, [.. plan.All]);
        output.WriteLine($"  outputs (to take back their counts): {clock.Elapsed.TotalSeconds:N1} s");
        clock.Restart();
        Assert.Equal(Rows, await Replays.RerunAsync(store, plan, "server", "Fixer", DateTime.UtcNow));
        output.WriteLine($"Rerun: {clock.Elapsed.TotalSeconds:N1} s");
        Assert.Equal(Rows, (await store.GetNodeItemsAsync(run.Id, "map", WorkStatus.Queued, 0, 1)).Total);
    }
}
