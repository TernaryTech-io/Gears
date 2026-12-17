using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Pipelines.Tests;

public sealed class MemoryEngineTests : EngineTests
{
    protected override IWorkStore Store() => new InMemoryWorkStore();
}

public sealed class SqliteEngineTests(SqliteWorkStoreHost host) : HostedEngineTests<SqliteWorkStoreHost>(host);

public sealed class PgSqlEngineTests(PgSqlWorkStoreHost host) : HostedEngineTests<PgSqlWorkStoreHost>(host);

public sealed class MsSqlEngineTests(MsSqlWorkStoreHost host) : HostedEngineTests<MsSqlWorkStoreHost>(host);

public abstract class HostedEngineTests<THost>(THost host) : EngineTests, IClassFixture<THost> where THost : WorkStoreHost
{
    protected override IWorkStore Store()
    {
        Assert.SkipWhen(host.Unavailable is not null, host.Unavailable ?? "");
        return host.Store;
    }
}

/// <summary>
/// Barriers, sets, hand-off, lineage, waits, cancelling, counts and registration: the same on
/// every store. Each test has its own pipeline name, so the database ones share a database.
/// </summary>
public abstract class EngineTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ChangeCase).Assembly);

    protected abstract IWorkStore Store();

    private (PipelineRuntime Runtime, Seen Seen, TestClock Clock) Runtime(PipelineDefinition pipeline)
    {
        var store = Store();
        var seen = new Seen();
        var services = new ServiceCollection().AddSingleton(seen).BuildServiceProvider();
        var clock = new TestClock(new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc));
        return (new PipelineRuntime(store, Types, [pipeline], services, time: clock), seen, clock);
    }

    private static PipelineDefinition Chain(params (string Id, string Type)[] nodes) => new()
    {
        Name = $"p{Guid.NewGuid():N}",
        Nodes = [.. nodes.Select(n => new NodeDefinition { Id = n.Id, Type = n.Type })],
        Connections = [.. nodes.Zip(nodes.Skip(1)).Select(p => new NodeConnection { From = p.First.Id, To = p.Second.Id })]
    };

    private static WorkSeed Seed(string name, string? account = null) => new(WorkState.Of(new Loan { Name = name, Account = account }), new SourceRef("Loan", name));

    private static async Task Drain(PipelineWorker worker)
    {
        while (await worker.RunOnceAsync() > 0) { }
    }

    [Fact]
    public async Task A_barrier_combines_a_runs_items_once_everything_before_it_is_done()
    {
        var pipeline = Chain(("upper", "ChangeCase"), ("combine", "CombineByAccount"), ("set", "RecordItems"));
        pipeline.Node("upper")!.Settings = new JsonObject { ["field"] = "name" };
        pipeline.Connections[1].Output = "Set";
        var (runtime, seen, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, [Seed("ada", "A"), Seed("bob", "A"), Seed("cy", "B"), Seed("dee", "B"), Seed("eve", "C")]);

        // Two at a time: the barrier mustn't run until all five have passed Upper.
        await Drain(runtime.Worker(new WorkerSettings { BatchSize = 2 }));

        Assert.Equal([5], seen.Sets);
        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        var sets = items.Where(i => i.NodeId == "set").ToList();
        Assert.Equal(["A", "B", "C"], sets.Select(s => s.SourceId).Order());
        Assert.All(sets, s => Assert.Equal(("LoanSet", WorkStatus.Done), (s.SourceType, s.Status)));
        var a = await WorkStates.InputOfAsync(runtime.Store, sets.Single(s => s.SourceId == "A"));
        Assert.Equal(["ADA", "BOB"], a.Values["names"]!.AsArray().Select(n => n!.GetValue<string>()).Order());

        var lineage = await runtime.Store.GetRunLineageAsync(run.Id);
        Assert.Equal(5, lineage.Count(l => l.Kind == LineageKind.Combine));
        var combineOfAda = items.Single(i => i.NodeId == "combine" && i.SourceId == "ada");
        Assert.Equal(sets.Single(s => s.SourceId == "A").Id, lineage.Single(l => l.ItemId == combineOfAda.Id).TargetItemId);
        Assert.Equal(RunStatus.Completed, (await runtime.Store.GetRunAsync(run.Id))!.Status);
    }

    [Fact]
    public async Task A_run_started_by_hand_begins_at_the_one_manual_trigger_when_there_are_several_entries()
    {
        // An index pipeline's shape: a schedule and a Manual trigger (Scan now), both into the scan.
        var pipeline = new PipelineDefinition
        {
            Name = $"p{Guid.NewGuid():N}",
            Nodes = [new() { Id = "hourly", Type = "ScheduleTrigger" }, new() { Id = "scan-now", Type = "ManualTrigger" }, new() { Id = "upper", Type = "ChangeCase" }],
            Connections = [new() { From = "hourly", To = "upper" }, new() { From = "scan-now", To = "upper" }]
        };
        // The triggers are Gears' own node types, so this registry has them too.
        var types = NodeTypeRegistry.FromAssemblies(typeof(ChangeCase).Assembly, typeof(Ternary.Gears.Pipelines.Standard.ManualTriggerNode).Assembly);
        var services = new ServiceCollection().AddSingleton(new Seen()).BuildServiceProvider();
        var runtime = new PipelineRuntime(Store(), types, [pipeline], services);

        var run = await runtime.StartAsync(pipeline.Name, [Seed("a")]);

        var queued = Assert.Single(await runtime.Store.GetNodeCountsAsync(run.Id));
        Assert.Equal("scan-now", queued.NodeId);

        // Two schedules and no Manual trigger: it can't tell, and says how to start one by hand.
        var scheduled = new PipelineDefinition
        {
            Name = $"p{Guid.NewGuid():N}",
            Nodes = [new() { Id = "hourly", Type = "ScheduleTrigger" }, new() { Id = "daily", Type = "ScheduleTrigger" }, new() { Id = "upper", Type = "ChangeCase" }],
            Connections = [new() { From = "hourly", To = "upper" }, new() { From = "daily", To = "upper" }]
        };
        var other = new PipelineRuntime(Store(), types, [scheduled], services);
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => other.StartAsync(scheduled.Name, [Seed("b")]));
        Assert.EndsWith("or add a Manual trigger to start it by hand.", refused.Message);
    }

    [Fact]
    public async Task A_batch_node_takes_each_batch_and_records_where_items_were_written()
    {
        var pipeline = Chain(("import", "BulkImport"));
        var (runtime, seen, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, Enumerable.Range(0, 7).Select(i => Seed($"{pipeline.Name}-{i}")));
        await Drain(runtime.Worker(new WorkerSettings { BatchSize = 3 }));

        Assert.Equal([1, 3, 3], seen.Sets.Order());
        var imports = (await runtime.Store.GetRunLineageAsync(run.Id)).Where(l => l.Kind == LineageKind.Import).ToList();
        Assert.Equal(7, imports.Count);
        var first = Assert.Single(await runtime.Store.GetLineageAsync("Loan", $"{pipeline.Name}-0"));
        Assert.Equal(("Target", $"t-{pipeline.Name}-0"), (first.TargetType, first.TargetId));
    }

    [Fact]
    public async Task A_hand_off_carries_the_item_on_as_another_record()
    {
        var pipeline = Chain(("map", "MapToDocument"), ("record", "RecordItems"));
        var (runtime, _, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, [Seed("ada")]);
        await Drain(runtime.Worker(new WorkerSettings()));

        var record = (await runtime.Store.GetRunItemsAsync(run.Id)).Single(i => i.NodeId == "record");
        Assert.Equal(("Document", "doc-ada"), (record.SourceType, record.SourceId));
        var link = Assert.Single(await runtime.Store.GetRunLineageAsync(run.Id));
        Assert.Equal((LineageKind.HandOff, "Loan", "ada", "Document", "doc-ada"), (link.Kind, link.SourceType, link.SourceId, link.TargetType, link.TargetId));
    }

    [Fact]
    public async Task An_item_can_wait_for_its_queue_to_be_quiet_or_for_a_time()
    {
        var quiet = Chain(("wait", "WaitOnce"), ("record", "RecordItems"));
        var (runtime, _, clock) = Runtime(quiet);
        var run = await runtime.StartAsync(quiet.Name, [Seed("ada"), Seed("bob")]);
        var worker = runtime.Worker(new WorkerSettings());

        Assert.Equal(2, await worker.RunOnceAsync());
        Assert.All((await runtime.Store.GetRunItemsAsync(run.Id)).Where(i => i.NodeId == "wait"), i => Assert.Equal((WorkStatus.Delayed, 1), (i.Status, i.Attempt)));
        Assert.Equal(2, await worker.RunOnceAsync()); // nothing to claim, so the delayed are queued again
        await Drain(worker);
        Assert.Equal(2, (await runtime.Store.GetRunItemsAsync(run.Id)).Count(i => i.NodeId == "record" && i.Status == WorkStatus.Done));

        var timed = Chain(("wait", "WaitOnce"));
        timed.Node("wait")!.Settings = new JsonObject { ["timed"] = true };
        (runtime, _, clock) = Runtime(timed);
        run = await runtime.StartAsync(timed.Name, [Seed("cy")]);
        worker = runtime.Worker(new WorkerSettings());
        Assert.Equal(1, await worker.RunOnceAsync());
        var waiting = Assert.Single(await runtime.Store.GetRunItemsAsync(run.Id));
        Assert.Equal((WorkStatus.Queued, clock.GetUtcNow().UtcDateTime.AddMinutes(1)), (waiting.Status, waiting.NotBefore));
        Assert.Equal(0, await worker.RunOnceAsync());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await worker.RunOnceAsync());
        Assert.Equal(WorkStatus.Done, Assert.Single(await runtime.Store.GetRunItemsAsync(run.Id)).Status);
    }

    [Fact]
    public async Task A_retry_can_wait_for_quiet_instead_of_a_time()
    {
        var pipeline = Chain(("record", "RecordItems"));
        pipeline.Node("record")!.Retry = new RetryPolicy { Attempts = 2, WhenQuiet = true };
        var (runtime, seen, _) = Runtime(pipeline);
        seen.ThrowTimes = 1;
        var run = await runtime.StartAsync(pipeline.Name, [Seed("throw")]);
        var worker = runtime.Worker(new WorkerSettings());

        await worker.RunOnceAsync();
        var item = Assert.Single(await runtime.Store.GetRunItemsAsync(run.Id));
        Assert.Equal((WorkStatus.Delayed, 2, (DateTime?)null), (item.Status, item.Attempt, item.NotBefore));
        await Drain(worker);
        Assert.Equal(WorkStatus.Done, Assert.Single(await runtime.Store.GetRunItemsAsync(run.Id)).Status);
    }

    [Fact]
    public async Task Cancelling_a_run_stops_what_hasnt_started()
    {
        var pipeline = Chain(("slow", "Slow"), ("record", "RecordItems"));
        var (runtime, seen, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, Enumerable.Range(0, 10).Select(i => Seed($"n{i}")));
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 3 });
        Assert.Equal(3, await worker.RunOnceAsync());

        Assert.Equal(10, await runtime.CancelAsync(run.Id)); // 7 at Slow, 3 queued at Record
        await Drain(worker);

        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        Assert.Equal(3, items.Count(i => i.NodeId == "slow" && i.Status == WorkStatus.Done));
        Assert.Equal(7, items.Count(i => i.NodeId == "slow" && i.Status == WorkStatus.Cancelled));
        Assert.All(items.Where(i => i.NodeId == "record"), i => Assert.Equal(WorkStatus.Cancelled, i.Status));
        Assert.Equal(3, seen.Count);
        Assert.Equal(RunStatus.Cancelled, (await runtime.Store.GetRunAsync(run.Id))!.Status);
    }

    [Fact]
    public async Task Counts_show_each_node_and_each_fields_results()
    {
        var pipeline = Chain(("check", "check-account"), ("record", "RecordItems"));
        var (runtime, _, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, [Seed("a", "1"), Seed("b", "2"), Seed("c", "3"), Seed("d"), Seed("e")]);
        var worker = runtime.Worker(new WorkerSettings { SaveEvery = 2 });
        await Drain(worker);

        var nodes = await runtime.Store.GetNodeCountsAsync(run.Id);
        Assert.Equal(5, nodes.Single(n => n.NodeId == "check" && n.Status == WorkStatus.Done).Count);
        Assert.Equal(3, nodes.Single(n => n.NodeId == "record" && n.Status == WorkStatus.Done).Count);

        var fields = await runtime.Store.GetFieldCountsAsync(run.Id);
        Assert.Equal(3, fields.Single(f => f is { NodeId: "check", Field: "Account", Status: FieldStatus.Ok }).Count);
        Assert.Equal(2, fields.Single(f => f is { NodeId: "check", Field: "Account", Status: FieldStatus.NeedsReview }).Count);
        Assert.Equal(3, fields.Single(f => f is { NodeId: "record", Field: "Account", Status: FieldStatus.Ok }).Count);
        Assert.DoesNotContain(fields, f => f is { NodeId: "record", Status: FieldStatus.NeedsReview });

        var host = Assert.Single(await runtime.Store.GetHostsAsync(), h => h.Owner == worker.Owner);
        Assert.Equal((WorkerSettings.DefaultName, Environment.MachineName), (host.Worker, host.Machine));
    }
}
