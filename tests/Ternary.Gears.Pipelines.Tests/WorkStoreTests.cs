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
}
