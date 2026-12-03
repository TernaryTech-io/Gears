using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Pipelines.Tests;

public sealed class SqliteWorkStoreTests(SqliteWorkStoreHost host) : WorkStoreTests<SqliteWorkStoreHost>(host);

public sealed class PgSqlWorkStoreTests(PgSqlWorkStoreHost host) : WorkStoreTests<PgSqlWorkStoreHost>(host);

public sealed class MsSqlWorkStoreTests(MsSqlWorkStoreHost host) : WorkStoreTests<MsSqlWorkStoreHost>(host);

/// <summary>The database store, the same on every provider. Each test uses its own pipeline name, so they share a database.</summary>
public abstract class WorkStoreTests<THost>(THost host) : IClassFixture<THost> where THost : WorkStoreHost
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ChangeCase).Assembly);

    private (PipelineRuntime Runtime, Seen Seen, TestClock Clock) Runtime(PipelineDefinition pipeline)
    {
        Assert.SkipWhen(host.Unavailable is not null, host.Unavailable ?? "");
        var seen = new Seen();
        var services = new ServiceCollection().AddSingleton(seen).BuildServiceProvider();
        var clock = new TestClock(new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc));
        return (new PipelineRuntime(host.Store, Types, [pipeline], services, time: clock), seen, clock);
    }

    private static PipelineDefinition Chain(params (string Id, string Type)[] nodes) => new()
    {
        Name = $"p{Guid.NewGuid():N}",
        Nodes = [.. nodes.Select(n => new NodeDefinition { Id = n.Id, Type = n.Type })],
        Connections = [.. nodes.Zip(nodes.Skip(1)).Select(p => new NodeConnection { From = p.First.Id, To = p.Second.Id })]
    };

    private static WorkSeed Seed(Loan loan) => new(WorkState.Of(loan), new SourceRef("Loan", loan.Name ?? "?"));

    private static async Task Drain(PipelineWorker worker)
    {
        while (await worker.RunOnceAsync() > 0) { }
    }

    [Fact]
    public async Task A_run_goes_through_its_nodes_with_states_stored()
    {
        var pipeline = Chain(("upper", "ChangeCase"), ("check", "check-account"), ("split", "SplitPages"), ("page", "RecordItems"));
        pipeline.Node("upper")!.Settings = new JsonObject { ["field"] = "name" };
        pipeline.Connections[2].Output = "Page";
        var (runtime, seen, _) = Runtime(pipeline);

        var run = await runtime.StartAsync(pipeline.Name, [Seed(new() { Name = "deed", Account = " 9 ", Pages = 2 })], "tester", "abc123");
        var stored = await runtime.Store.GetRunAsync(run.Id);
        Assert.Equal((pipeline.Name, "tester", "abc123"), (stored!.Pipeline, stored.StartedBy, stored.Commit));

        await Drain(runtime.Worker(new WorkerSettings()));

        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        Assert.Equal(5, items.Count);
        Assert.All(items, i => Assert.Equal(WorkStatus.Done, i.Status));
        Assert.Equal(2, seen.Count);
        var check = items.Single(i => i.NodeId == "check");
        var after = await WorkStates.OutputOfAsync(runtime.Store, check);
        Assert.Equal(("DEED", "9"), (after.Get<string>("name"), after.Get<string>("account")));
        Assert.Equal(FieldStatus.Ok, after.Fields["Account"].Status);
        var page = items.First(i => i.NodeId == "page");
        Assert.Equal("Page", (await WorkStates.InputOfAsync(runtime.Store, page)).Shape);
        Assert.StartsWith("DEED#", page.SourceId);
        Assert.Equal(DateTimeKind.Utc, page.Created.Kind);
    }

    [Fact]
    public async Task Workers_racing_on_the_database_never_run_the_same_item()
    {
        var pipeline = Chain(("slow", "Slow"));
        var (runtime, seen, _) = Runtime(pipeline);
        await runtime.StartAsync(pipeline.Name, Enumerable.Range(0, 300).Select(i => Seed(new() { Name = $"n{i}" })));
        var settings = new WorkerSettings { BatchSize = 20, Concurrency = 4 };
        var workers = Enumerable.Range(0, 4).Select(_ => runtime.Worker(settings)).ToList();

        await Task.WhenAll(workers.Select(w => Task.Run(() => Drain(w))));

        Assert.Equal(300, seen.Count);
        Assert.All(seen.Items.Values, n => Assert.Equal(1, n));
    }

    [Fact]
    public async Task An_expired_lease_is_released_and_a_late_result_is_refused()
    {
        var pipeline = Chain(("record", "RecordItems"));
        var (runtime, seen, clock) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, [Seed(new() { Name = "ada" })]);
        var store = runtime.Store;
        var now = clock.GetUtcNow().UtcDateTime;

        var dead = Assert.Single(await store.ClaimAsync(new WorkClaim("dead", new HashSet<string> { $"{pipeline.Name}/record" }, 10, now, now.AddMinutes(5))));
        Assert.Equal(1, await store.RenewAsync("dead", [dead.Id], now.AddMinutes(5)));
        Assert.Equal(0, await store.RenewAsync("someone else", [dead.Id], now.AddMinutes(50)));
        var other = runtime.Worker(new WorkerSettings());
        Assert.Equal(0, await other.RunOnceAsync());

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(1, await other.RunOnceAsync());
        dead.Status = WorkStatus.Failed;
        Assert.False(await store.CompleteAsync(new WorkCompletion("dead", dead, [], [])));
        var item = Assert.Single(await store.GetRunItemsAsync(run.Id));
        Assert.Equal(WorkStatus.Done, item.Status);
        Assert.Null(item.LeaseOwner);
        Assert.Equal(1, seen.Count);
    }

    [Fact]
    public async Task A_retry_waits_in_the_database_until_its_time()
    {
        var pipeline = Chain(("record", "RecordItems"));
        var (runtime, seen, clock) = Runtime(pipeline);
        seen.ThrowTimes = 1;
        var run = await runtime.StartAsync(pipeline.Name, [Seed(new() { Name = "throw" })]);
        var worker = runtime.Worker(new WorkerSettings());

        Assert.Equal(1, await worker.RunOnceAsync());
        var item = Assert.Single(await runtime.Store.GetRunItemsAsync(run.Id));
        Assert.Equal((WorkStatus.Queued, 2, "Failed on try 1."), (item.Status, item.Attempt, item.Message));
        Assert.Equal(0, await worker.RunOnceAsync());
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(1, await worker.RunOnceAsync());
        Assert.Equal(WorkStatus.Done, Assert.Single(await runtime.Store.GetRunItemsAsync(run.Id)).Status);
    }

    [Fact]
    public async Task A_large_batch_is_claimed_in_slices()
    {
        var pipeline = Chain(("inc", "Increment"));
        var (runtime, _, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, Enumerable.Range(0, 1200).Select(i => Seed(new() { Name = $"n{i}" })));
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 1200, Concurrency = 8 });

        Assert.Equal(1200, await worker.RunOnceAsync());
        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        Assert.Equal(1200, items.Count(i => i.Status == WorkStatus.Done));
    }
    [Fact]
    public async Task A_rerun_replaces_what_came_after_and_a_rollback_removes_its_imports_and_old_states_go()
    {
        var pipeline = Chain(("check", "check-account"), ("save", "test-save"), ("record", "RecordItems"));
        pipeline.KeepStatesDays = 3;
        var (runtime, seen, clock) = Runtime(pipeline);
        var store = runtime.Store;
        var run = await runtime.StartAsync(pipeline.Name, [Seed(new() { Name = "ada", Account = " 1 " }), Seed(new() { Name = "bea", Account = "2" })]);
        await Drain(runtime.Worker(new WorkerSettings()));

        // Rerun from check for every item: six replaced, two new, and the counts count what stands.
        var rerun = await Replays.PlanAsync(store, run.Id, "check", null, rollBack: false);
        Assert.Equal((2, 4, 2), (rerun.Items.Count, rerun.After.Count, rerun.Imports.Count));
        Assert.Equal(2, await Replays.RerunAsync(store, rerun, "server", "Ada", clock.GetUtcNow().UtcDateTime));
        await Drain(runtime.Worker(new WorkerSettings()));
        Assert.Equal(4, seen.Count);
        var counts = await store.GetNodeCountsAsync(run.Id);
        Assert.Equal(6, counts.Where(c => c.Status == WorkStatus.Replaced).Sum(c => c.Count));
        Assert.Contains(new OutputCount("check", "Success", 2), await store.GetOutputCountsAsync(run.Id));
        Assert.Equal(2, (await store.GetFieldCountsAsync(run.Id)).Where(c => c.NodeId == "check").Sum(c => c.Count));
        var again = (await store.GetNodeItemsAsync(run.Id, "check", WorkStatus.Done, 0, 10)).Items;
        Assert.Equal(" 1 ", (await WorkStates.InputsOfAsync(store, again)).Values.Select(s => s.Get<string>("account")).Single(a => a!.Trim() == "1"));

        // Roll back the save of one: it and what came after, with its import's link (which knew it created the record).
        var save = (await store.GetNodeItemsAsync(run.Id, "save", WorkStatus.Done, 0, 10)).Items.Single(i => i.SourceId == "ada");
        var back = await Replays.PlanAsync(store, run.Id, "save", [save.Id], rollBack: true);
        Assert.True(Assert.Single(back.Imports).TargetCreated);
        Assert.Equal(1, await Replays.RollBackAsync(store, back, "server", "Ada", clock.GetUtcNow().UtcDateTime));
        Assert.Equal(WorkStatus.RolledBack, (await store.GetItemAsync(save.Id))!.Status);
        Assert.Empty(await store.GetItemLineageAsync([save.Id]));
        // The replaced first saves keep their links; the rerun's save of ada lost its own.
        var into = await store.GetImportsIntoAsync("Order", ["ada", "bea"]);
        Assert.Equal((1, 2), (into.Count(l => l.TargetId == "ada"), into.Count(l => l.TargetId == "bea")));
        Assert.DoesNotContain(into, l => l.ItemId == save.Id);

        // Three days on, the run's states go; its items stay.
        clock.Advance(TimeSpan.FromDays(4));
        Assert.Equal([run.Id], await store.DeleteStatesAsync(pipeline.Name, clock.GetUtcNow().UtcDateTime.AddDays(-3), clock.GetUtcNow().UtcDateTime));
        Assert.Empty(await store.GetStatesAsync([.. (await store.GetRunItemsAsync(run.Id)).Select(i => i.Id)]));
        Assert.NotNull((await store.GetRunAsync(run.Id))!.StatesDeleted);
        Assert.Empty(await store.DeleteStatesAsync(pipeline.Name, clock.GetUtcNow().UtcDateTime, clock.GetUtcNow().UtcDateTime));
    }
    [Fact]
    public async Task A_runs_profile_adds_up_its_batches_and_keeps_the_extremes()
    {
        var pipeline = Chain(("profile", "test-profile"));
        var (runtime, _, _) = Runtime(pipeline);
        var run = await runtime.StartAsync(pipeline.Name, [.. new[] { ("ada", 3), ("bea", 9), ("ada", 1), ("cy", 4), ("ada", 12) }
            .Select(l => Seed(new() { Name = l.Item1, Pages = l.Item2 }))]);
        // Two at a time, so the profile rows are added to and their extremes moved.
        await Drain(runtime.Worker(new WorkerSettings { BatchSize = 2 }));

        var profile = await runtime.Store.GetProfileAsync(run.Id, "profile");
        Assert.Equal(5, profile.Single(p => p.Property == "name" && p.Kind == ProfileKind.Seen).Count);
        Assert.Equal(3, profile.Single(p => p.Property == "name" && p.Kind == ProfileKind.Value && p.Key == "ada").Count);
        Assert.Equal(("1", "12"), (profile.Single(p => p.Kind == ProfileKind.Min).Key, profile.Single(p => p.Kind == ProfileKind.Max).Key));
        Assert.Empty(await runtime.Store.GetProfileAsync(run.Id, "elsewhere"));
    }
}
