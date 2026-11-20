using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Node projects step 4: Add to pipeline. An item added to a pipeline joins its open run of added
/// items, and that pipeline's workers take it with their next batch; once that run has finished,
/// the next items start a new one. The adding item goes on at once.
/// </summary>
public sealed class AddToPipelineTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(AddToPipelineNode).Assembly, typeof(KeepStates).Assembly);

    private sealed class Holder { public PipelineRuntime? Runtime { get; set; } }

    /// <summary>"orders" adds each item's <c>body</c> to "shipping", which keeps what it gets.</summary>
    private static (PipelineRuntime Runtime, KeptStates Kept) Build(bool dryRun = false, bool reachable = true)
    {
        PipelineDefinition orders = new()
        {
            Name = "orders",
            Nodes = [new NodeDefinition { Id = "add", Type = "AddToPipeline", Settings = new JsonObject { ["pipeline"] = "shipping", ["from"] = "body" } },
                new NodeDefinition { Id = "after", Type = "KeepStates", Settings = new JsonObject { ["model"] = "orders" } }],
            Connections = [new NodeConnection { From = "add", Output = "Success", To = "after" }]
        };
        PipelineDefinition shipping = new()
        {
            Name = "shipping",
            Nodes = [new NodeDefinition { Id = "ship", Type = "KeepStates", Settings = new JsonObject { ["model"] = "shipping" } }]
        };
        var kept = new KeptStates();
        var holder = new Holder();
        var services = new ServiceCollection().AddSingleton(kept).AddSingleton(new NodeRunOptions { DryRun = dryRun });
        if (reachable)
            services.AddSingleton<IGearsPipelines>(_ => new RuntimePipelines(holder.Runtime!));
        holder.Runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [orders, shipping], services.BuildServiceProvider());
        return (holder.Runtime, kept);
    }

    private static async Task DrainAsync(PipelineRuntime runtime)
    {
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
    }

    private static WorkSeed Order(string number, string? source = null)
        => new(WorkState.Of(new JsonObject { ["body"] = new JsonObject { ["number"] = number } }), source is null ? null : new SourceRef("Order", source));

    [Fact]
    public async Task Added_items_join_the_pipelines_open_run_and_a_finished_one_makes_way_for_a_new_run()
    {
        var (runtime, _) = Build();
        var first = await runtime.AddAsync("shipping", [new WorkSeed(WorkState.Of(new JsonObject { ["n"] = 1 }))]);
        var second = await runtime.AddAsync("SHIPPING", [new WorkSeed(WorkState.Of(new JsonObject { ["n"] = 2 }))]);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(PipelineRuntime.AddedBy, first.StartedBy);
        Assert.Equal(2, (await runtime.Store.GetRunItemsAsync(first.Id)).Count);

        await DrainAsync(runtime);
        Assert.Equal(RunStatus.Completed, (await runtime.Store.GetRunAsync(first.Id))!.Status);
        var third = await runtime.AddAsync("shipping", [new WorkSeed(WorkState.Of(new JsonObject { ["n"] = 3 }))]);
        Assert.NotEqual(first.Id, third.Id);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => runtime.AddAsync("nowhere", [new WorkSeed(WorkState.Of([]))]));
    }

    [Fact]
    public async Task A_pipeline_adds_its_items_to_another_which_takes_them_with_its_next_batch()
    {
        var (runtime, kept) = Build();
        var run = await runtime.StartAsync("orders", [Order("N-1", "1"), Order("N-2", "2")]);
        await DrainAsync(runtime);

        var shipped = kept.States.Where(s => s.Model == "shipping").ToList();
        Assert.Equal(["N-1", "N-2"], shipped.Select(s => (string?)s.Values["number"]).Order());
        // Each keeps its source record.
        Assert.Equal(["1", "2"], shipped.Select(s => s.Source!.Id).Order());
        // The orders went on, each saying where it went: one run of shipping for both.
        var after = kept.States.Where(s => s.Model == "orders").ToList();
        Assert.Equal(2, after.Count);
        var runs = after.Select(s => (string?)s.Values["added"]!["run"]).Distinct().ToList();
        var added = Guid.Parse(Assert.Single(runs)!);
        Assert.Equal(("shipping", PipelineRuntime.AddedBy), ((string?)after[0].Values["added"]!["pipeline"], (await runtime.Store.GetRunAsync(added))!.StartedBy));
        Assert.NotEqual(run.Id, added);
        Assert.Equal(RunStatus.Completed, (await runtime.Store.GetRunAsync(added))!.Status);
    }

    /// <summary>The message the item got at the add node.</summary>
    private static async Task<string?> AddedAsync(PipelineRuntime runtime, WorkSeed seed)
    {
        var run = await runtime.StartAsync("orders", [seed]);
        await DrainAsync(runtime);
        return (await runtime.Store.GetRunItemsAsync(run.Id)).Single(i => i.NodeId == "add").Message;
    }

    [Fact]
    public async Task An_execute_step_adds_nothing_and_what_cant_be_added_fails_and_says_why()
    {
        var (dry, dryKept) = Build(dryRun: true);
        Assert.Equal("Not added: an Execute step adds nothing. A run adds this item to shipping.", await AddedAsync(dry, Order("N-1")));
        Assert.Empty(dryKept.States.Where(s => s.Model == "shipping"));

        var (runtime, _) = Build();
        Assert.Equal("The item has no values in body to add.", await AddedAsync(runtime, new WorkSeed(WorkState.Of(new JsonObject { ["number"] = "N-1" }))));
        var (unreachable, _) = Build(reachable: false);
        Assert.Equal("Pipelines can't be reached from here.", await AddedAsync(unreachable, Order("N-1")));
    }
}
