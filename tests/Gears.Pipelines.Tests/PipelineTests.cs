using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Gears.Pipelines;

namespace Gears.Pipelines.Tests;

public class DefinitionTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ChangeCase).Assembly);

    [Fact]
    public void Node_types_are_found_with_their_outputs_and_settings()
    {
        var change = Types.Find("ChangeCase")!;
        Assert.Equal("Change case", change.Name);
        Assert.Equal("Transform & Map", change.Category);
        Assert.Equal(["Success", "Failure"], change.Outputs);
        var field = Assert.Single(change.Settings, s => s.Name == "field");
        Assert.Equal("text", field.Type);
        Assert.Equal("Field", field.Label);
        Assert.True(field.Required);
        Assert.Equal("boolean", change.Settings.Single(s => s.Name == "upper").Type);

        var check = Types.Find("check-account")!;
        Assert.Equal(["Success", "Failure", "Missing"], check.Outputs);
        Assert.Empty(check.Settings);
        Assert.True(Types.Find("Reshape")!.ChangesShape);
    }

    [Fact]
    public void A_definition_reads_and_writes_as_json()
    {
        var pipeline = PipelineDefinition.Parse("""
            {
              "name": "loans",
              "stages": [{ "id": "transform", "name": "Transform & Map" }],
              "nodes": [
                { "id": "upper", "type": "ChangeCase", "stage": "transform", "settings": { "field": "account", "upper": false }, "retry": { "attempts": 5, "delaySeconds": 10 } },
                { "id": "check", "type": "check-account", "worker": "validate" }
              ],
              "connections": [{ "from": "upper", "to": "check" }]
            }
            """);
        Assert.Equal("default", pipeline.Node("upper")!.Worker);
        Assert.Equal(5, pipeline.Node("upper")!.Retry.Attempts);
        Assert.Equal("Success", pipeline.Connections[0].Output);
        Assert.Equal(["upper"], pipeline.EntryNodes().Select(n => n.Id));
        Assert.Empty(PipelineChecks.Check(pipeline, Types));

        var again = PipelineDefinition.Parse(pipeline.ToJson());
        Assert.Equal("account", again.Node("upper")!.Settings["field"]!.GetValue<string>());
        Assert.Equal("validate", again.Node("check")!.Worker);
        // Without groups, the file doesn't mention them.
        Assert.DoesNotContain("groups", pipeline.ToJson());
    }

    [Fact]
    public void Groups_are_kept_and_change_nothing_about_a_run()
    {
        var pipeline = PipelineDefinition.Parse("""
            {
              "name": "tidy",
              "nodes": [{ "id": "upper", "type": "ChangeCase" }],
              "connections": [],
              "groups": [{ "id": "group-1", "label": "Clean up", "x": 16, "y": 24, "width": 480, "height": 240, "color": "blue" }]
            }
            """);
        Assert.Empty(PipelineChecks.Check(pipeline, Types));
        var group = Assert.Single(PipelineDefinition.Parse(pipeline.ToJson()).Groups!);
        Assert.Equal(("group-1", "Clean up", 16d, 24d, 480d, 240d, "blue"), (group.Id, group.Label, group.X, group.Y, group.Width, group.Height, group.Color));
    }

    [Fact]
    public void Standard_node_types_have_kinds_for_the_canvas()
    {
        var standard = Gears.Hosting.NodeCatalogs.Standard;
        Assert.All(standard, t => Assert.True(t.Standard));
        Assert.Equal(
            [("AddToPipeline", "Core"), ("Analyze", "Core"), ("Branch", "Flow"), ("Code", "Core"), ("Conversion", "Transform"), ("CopyFile", "Core"), ("DataSource", "Core"), ("DeleteFile", "Core"), ("Email", "App"), ("ExplorerActionTrigger", "Trigger"), ("ExternalApi", "App"), ("ExternalDatabase", "App"),
                ("FileArrivedTrigger", "Trigger"), ("FileChangedTrigger", "Trigger"), ("FileMissingTrigger", "Trigger"), ("FinishSearchRebuild", "Core"), ("Gate", "HumanReview"), ("Gather", "Flow"), ("HttpRequest", "App"), ("Import", "Core"), ("IndexForSearch", "Core"), ("LinkToRecord", "Core"), ("ListFiles", "Core"), ("ManualTrigger", "Trigger"), ("Map", "Transform"), ("MatchFiles", "Core"), ("MoveFile", "Core"), ("Notify", "App"), ("PageActionTrigger", "Trigger"), ("ReadFilesForSearch", "Core"), ("ReadProperties", "Core"), ("ReadRecordsForSearch", "Core"),
                ("RecordChangedTrigger", "Trigger"), ("RecordFiles", "Core"), ("RenameFile", "Core"), ("Respond", "Core"), ("Rule", "Flow"), ("ScanStorage", "Core"), ("ScheduleTrigger", "Trigger"), ("Script", "Core"), ("SearchChangesTrigger", "Trigger"), ("SetFileType", "Core"), ("SetMetadata", "Core"), ("SetTags", "Core"), ("SetValues", "Transform"),
                ("TakeSearchChanges", "Core"), ("UnlinkFile", "Core"), ("Unzip", "Core"), ("Validate", "HumanReview"), ("VerifyFile", "Core"), ("WebHookTrigger", "Trigger"), ("Zip", "Core")],
            standard.Select(t => (t.Key, t.Kind)));
    }

    [Fact]
    public void Checks_find_what_would_stop_a_run()
    {
        var pipeline = new PipelineDefinition
        {
            Name = "broken",
            Nodes =
            [
                new() { Id = "a", Type = "ChangeCase", Settings = new JsonObject { ["upper"] = "very" } },
                new() { Id = "a", Type = "Increment" },
                new() { Id = "b", Type = "Gone" },
                new() { Id = "c", Type = "Increment", Retry = new() { Attempts = 0 } }
            ],
            Connections =
            [
                new() { From = "a", Output = "Missing", To = "c" },
                new() { From = "c", To = "nowhere" }
            ]
        };
        var issues = PipelineChecks.Check(pipeline, Types);
        Assert.Contains(issues, i => i.Path == "nodes[a].settings");
        Assert.Contains(issues, i => i.Message.Contains("Two nodes have the id a"));
        Assert.Contains(issues, i => i.Path == "nodes[b]" && i.Message.Contains("no node type Gone"));
        Assert.Contains(issues, i => i.Path == "nodes[c]" && i.Message.Contains("at least once"));
        Assert.Contains(issues, i => i.Path == "connections[0]" && i.Message.Contains("no output Missing"));
        Assert.Contains(issues, i => i.Path == "connections[1]" && i.Message.Contains("nowhere"));
        Assert.All(issues, i => Assert.Equal(IssueSeverity.Error, i.Severity));
        Assert.Throws<InvalidOperationException>(() => new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], new ServiceCollection().BuildServiceProvider()));
    }

    [Fact]
    public void Names_must_suit_files_and_catalog_issues_are_marked()
    {
        Assert.True(PipelineChecks.IsName("loans-2026_q4"));
        Assert.False(PipelineChecks.IsName("two words"));
        Assert.False(PipelineChecks.IsName("a/b"));
        Assert.False(PipelineChecks.IsName("-dash-first"));
        Assert.False(PipelineChecks.IsName(new string('x', 65)));

        var pipeline = new PipelineDefinition
        {
            Name = "marked",
            Nodes = [new() { Id = "a", Type = "ChangeCase" }, new() { Id = "b", Type = "Gone" }, new() { Id = "bad id", Type = "Increment" }],
            Connections = [new() { From = "a", Output = "Missing", To = "b" }]
        };
        var issues = PipelineChecks.Check(pipeline, Types);
        Assert.Equal("node-type", issues.Single(i => i.Path == "nodes[b]").Code);
        Assert.Equal("output", issues.Single(i => i.Path == "connections[0]").Code);
        Assert.Null(issues.Single(i => i.Path == "nodes[bad id]").Code);

        // Without a catalog, the node types and outputs aren't checked; the file still is.
        var unchecked_ = PipelineChecks.Check(pipeline, (Func<string, NodeTypeShape?>?)null);
        Assert.Equal(["nodes[bad id]"], unchecked_.Select(i => i.Path));
    }

    [Fact]
    public void Retries_wait_longer_each_time()
    {
        var retry = new RetryPolicy { DelaySeconds = 10 };
        Assert.Equal(TimeSpan.FromSeconds(10), retry.DelayAfter(1));
        Assert.Equal(TimeSpan.FromSeconds(20), retry.DelayAfter(2));
        Assert.Equal(TimeSpan.FromSeconds(40), retry.DelayAfter(3));
    }
}

public class StateTests
{
    [Fact]
    public void A_merge_patch_holds_only_what_changed()
    {
        var before = JsonNode.Parse("""{ "a": 1, "b": { "c": 2, "d": 3 }, "e": [1, 2], "gone": true }""");
        var after = JsonNode.Parse("""{ "a": 1, "b": { "c": 2, "d": 4 }, "e": [1, 2, 3], "new": "x" }""");
        var patch = MergePatch.Diff(before, after)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "gone": null, "b": { "d": 4 }, "e": [1, 2, 3], "new": "x" }"""), patch));
        Assert.True(JsonNode.DeepEquals(after, MergePatch.Apply(before, patch)));
        Assert.True(MergePatch.IsEmpty(MergePatch.Diff(after, after.DeepClone())));
    }

    [Fact]
    public void A_state_holds_values_a_shape_and_field_results()
    {
        var state = WorkState.Of(new Loan { Name = "Ada", Account = "42", Pages = 2 });
        Assert.Equal("Loan", state.Shape);
        Assert.Equal("Ada", state.Get<string>("name"));
        state.SetField("DocDate", FieldResult.NeedsReview("No date.", "AddedOn"));
        state.SetField("Account", FieldResult.Ok("Account"));
        Assert.True(state.NeedsReview);

        var again = WorkState.Parse(state.ToJson());
        Assert.Equal(FieldStatus.NeedsReview, again.Fields["docdate"].Status);
        Assert.Equal("AddedOn", again.Fields["DocDate"].Source);
        Assert.Equal(2, again.Read<Loan>().Pages);
        again.SetField("DocDate", null);
        Assert.False(again.NeedsReview);
    }
}

public class WorkerTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ChangeCase).Assembly);

    private static (PipelineRuntime Runtime, Seen Seen, TestClock Clock) Runtime(params PipelineDefinition[] pipelines)
    {
        var seen = new Seen();
        var services = new ServiceCollection().AddSingleton(seen).BuildServiceProvider();
        var clock = new TestClock(new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc));
        return (new PipelineRuntime(new InMemoryWorkStore(), Types, pipelines, services, time: clock), seen, clock);
    }

    private static PipelineDefinition Chain(string name, params (string Id, string Type)[] nodes) => new()
    {
        Name = name,
        Nodes = [.. nodes.Select(n => new NodeDefinition { Id = n.Id, Type = n.Type, Retry = new() { Attempts = 3, DelaySeconds = 30 } })],
        Connections = [.. nodes.Zip(nodes.Skip(1)).Select(p => new NodeConnection { From = p.First.Id, To = p.Second.Id })]
    };

    private static WorkSeed Seed(Loan loan) => new(WorkState.Of(loan), new SourceRef("Loan", loan.Name ?? "?"));

    private static async Task Drain(PipelineWorker worker)
    {
        while (await worker.RunOnceAsync() > 0) { }
    }

    [Fact]
    public async Task Items_go_node_to_node_and_each_stores_what_it_changed()
    {
        var pipeline = Chain("loans", ("upper", "ChangeCase"), ("check", "check-account"), ("record", "RecordItems"));
        pipeline.Node("upper")!.Settings = new JsonObject { ["field"] = "name" };
        var (runtime, seen, _) = Runtime(pipeline);
        var run = await runtime.StartAsync("loans", [Seed(new() { Name = "ada", Account = " 42 " }), Seed(new() { Name = "bob", Account = "7" })], "test");

        await Drain(runtime.Worker(new WorkerSettings()));

        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        Assert.Equal(6, items.Count);
        Assert.All(items, i => Assert.Equal(WorkStatus.Done, i.Status));
        Assert.Equal(2, seen.Count);

        var last = items.First(i => i.NodeId == "record" && i.SourceId == "ada");
        var state = await WorkStates.OutputOfAsync(runtime.Store, last);
        Assert.Equal("ADA", state.Get<string>("name"));
        Assert.Equal("42", state.Get<string>("account"));
        Assert.Equal(FieldStatus.Ok, state.Fields["Account"].Status);

        // Upper stored a patch of the name alone; Record changed nothing, so stored nothing.
        var upper = items.First(i => i.NodeId == "upper" && i.SourceId == "ada");
        var stored = Assert.Single(await runtime.Store.GetStatesAsync(upper.Id), s => !s.Input);
        Assert.Equal(StateKind.Patch, stored.Kind);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "values": { "name": "ADA" } }"""), JsonNode.Parse(stored.Json)));
        Assert.Empty(await runtime.Store.GetStatesAsync(last.Id));
        Assert.Equal(upper.Id, items.First(i => i.NodeId == "check" && i.SourceId == "ada").ParentId);
    }

    [Fact]
    public async Task Outputs_route_items_and_skips_reviews_and_failures_end_them()
    {
        var pipeline = new PipelineDefinition
        {
            Name = "routes",
            Nodes =
            [
                new() { Id = "check", Type = "check-account" },
                new() { Id = "ok", Type = "RecordItems" },
                new() { Id = "missing", Type = "ChangeCase" }
            ],
            Connections = [new() { From = "check", To = "ok" }, new() { From = "check", Output = "Missing", To = "missing" }]
        };
        var (runtime, _, _) = Runtime(pipeline);
        var run = await runtime.StartAsync("routes",
        [
            Seed(new() { Name = "has", Account = "1" }),
            Seed(new() { Name = "lacks" }),
            Seed(new() { Name = "review", Account = "2" }),
            Seed(new() { Name = "fail", Account = "3" })
        ]);
        await Drain(runtime.Worker(new WorkerSettings()));

        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        Assert.Equal("Missing", items.Single(i => i.NodeId == "check" && i.SourceId == "lacks").Output);
        var missing = items.Single(i => i.NodeId == "missing");
        Assert.Equal("lacks", missing.SourceId);
        Assert.Equal(WorkStatus.Done, missing.Status);
        Assert.True((await WorkStates.OutputOfAsync(runtime.Store, missing)).NeedsReview);
        Assert.Equal(WorkStatus.Review, items.Single(i => i.NodeId == "ok" && i.SourceId == "review").Status);
        var failed = items.Single(i => i.NodeId == "ok" && i.SourceId == "fail");
        Assert.Equal((WorkStatus.Failed, "Not like this.", 1), (failed.Status, failed.Message, failed.Attempt));
    }

    [Fact]
    public async Task Emitted_items_start_with_their_own_state()
    {
        var pipeline = new PipelineDefinition
        {
            Name = "split",
            Nodes = [new() { Id = "split", Type = "SplitPages" }, new() { Id = "page", Type = "RecordItems" }],
            Connections = [new() { From = "split", Output = "Page", To = "page" }]
        };
        var (runtime, seen, _) = Runtime(pipeline);
        var run = await runtime.StartAsync("split", [Seed(new() { Name = "deed", Pages = 3 })]);
        await Drain(runtime.Worker(new WorkerSettings()));

        var pages = (await runtime.Store.GetRunItemsAsync(run.Id)).Where(i => i.NodeId == "page").ToList();
        Assert.Equal(3, pages.Count);
        Assert.Equal(["deed#1", "deed#2", "deed#3"], pages.Select(p => p.SourceId).Order());
        var split = (await runtime.Store.GetRunItemsAsync(run.Id)).Single(i => i.NodeId == "split");
        Assert.All(pages, p => Assert.Equal(split.Id, p.ParentId));
        var state = await WorkStates.InputOfAsync(runtime.Store, pages[0]);
        Assert.Equal("Page", state.Shape);
        Assert.Equal("deed", state.Get<string>("of"));
        Assert.Null(state.Get<string>("account"));
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public async Task A_node_that_throws_is_tried_again_after_a_growing_wait_then_fails()
    {
        var pipeline = Chain("retry", ("record", "RecordItems"));
        var (runtime, seen, clock) = Runtime(pipeline);
        seen.ThrowTimes = 5;
        var run = await runtime.StartAsync("retry", [Seed(new() { Name = "throw" })]);
        var worker = runtime.Worker(new WorkerSettings());

        Assert.Equal(1, await worker.RunOnceAsync());
        var item = (await runtime.Store.GetRunItemsAsync(run.Id)).Single();
        Assert.Equal((WorkStatus.Queued, 2), (item.Status, item.Attempt));
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddSeconds(30), item.NotBefore);
        Assert.Equal(0, await worker.RunOnceAsync()); // still waiting

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await worker.RunOnceAsync());
        item = (await runtime.Store.GetRunItemsAsync(run.Id)).Single();
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddSeconds(60), item.NotBefore);

        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(1, await worker.RunOnceAsync());
        item = (await runtime.Store.GetRunItemsAsync(run.Id)).Single();
        Assert.Equal((WorkStatus.Failed, 3, "Failed on try 3."), (item.Status, item.Attempt, item.Message));
        Assert.Equal(3, seen.Items[item.Id]);
    }

    [Fact]
    public async Task A_retry_that_succeeds_carries_on()
    {
        var pipeline = Chain("recover", ("record", "RecordItems"), ("upper", "ChangeCase"));
        pipeline.Node("upper")!.Settings = new JsonObject { ["field"] = "name" };
        var (runtime, seen, clock) = Runtime(pipeline);
        seen.ThrowTimes = 1;
        var run = await runtime.StartAsync("recover", [Seed(new() { Name = "throw" })]);
        var worker = runtime.Worker(new WorkerSettings());
        await worker.RunOnceAsync();
        clock.Advance(TimeSpan.FromMinutes(1));
        await Drain(worker);

        var upper = (await runtime.Store.GetRunItemsAsync(run.Id)).Single(i => i.NodeId == "upper");
        Assert.Equal("THROW", (await WorkStates.OutputOfAsync(runtime.Store, upper)).Get<string>("name"));
    }

    [Fact]
    public async Task Workers_racing_never_run_the_same_item()
    {
        var pipeline = Chain("race", ("slow", "Slow"));
        var (runtime, seen, _) = Runtime(pipeline);
        await runtime.StartAsync("race", Enumerable.Range(0, 400).Select(i => Seed(new() { Name = $"n{i}" })));
        var settings = new WorkerSettings { BatchSize = 25, Concurrency = 4 };
        var workers = Enumerable.Range(0, 4).Select(_ => runtime.Worker(settings)).ToList();

        await Task.WhenAll(workers.Select(w => Task.Run(() => Drain(w))));

        Assert.Equal(400, seen.Count);
        Assert.All(seen.Items.Values, n => Assert.Equal(1, n));
    }

    [Fact]
    public async Task A_lease_that_runs_out_sends_the_item_back_and_the_old_result_is_dropped()
    {
        var pipeline = Chain("lease", ("record", "RecordItems"));
        var (runtime, seen, clock) = Runtime(pipeline);
        var run = await runtime.StartAsync("lease", [Seed(new() { Name = "ada" })]);
        var store = runtime.Store;

        // A worker claims the item and stops (its host died).
        var dead = await store.ClaimAsync(new WorkClaim("dead", new HashSet<string> { "lease/record" }, 10, clock.GetUtcNow().UtcDateTime, clock.GetUtcNow().UtcDateTime.AddMinutes(5)));
        var item = Assert.Single(dead);
        var other = runtime.Worker(new WorkerSettings());
        Assert.Equal(0, await other.RunOnceAsync()); // still held

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(1, await other.RunOnceAsync());
        Assert.Equal(WorkStatus.Done, (await store.GetItemAsync(item.Id))!.Status);

        // The first worker comes back and tries to save: it no longer holds the item.
        item.Status = WorkStatus.Failed;
        Assert.False(await store.CompleteAsync(new WorkCompletion("dead", item, [], [])));
        Assert.Equal(WorkStatus.Done, (await store.GetItemAsync(item.Id))!.Status);
        Assert.Equal(1, seen.Count);
        Assert.Single(await store.GetRunItemsAsync(run.Id));
    }

    [Fact]
    public async Task States_are_stored_whole_where_the_shape_changes_and_every_tenth_hop()
    {
        var nodes = Enumerable.Range(1, 12).Select(i => ($"inc{i}", "Increment")).Prepend(("reshape", "Reshape")).ToArray();
        var pipeline = Chain("long", nodes);
        var (runtime, _, _) = Runtime(pipeline);
        var run = await runtime.StartAsync("long", [Seed(new() { Name = "ada" })]);
        await Drain(runtime.Worker(new WorkerSettings()));

        var items = await runtime.Store.GetRunItemsAsync(run.Id);
        async Task<StateKind> Kind(string node) => (await runtime.Store.GetStatesAsync(items.Single(i => i.NodeId == node).Id)).Single(s => !s.Input).Kind;
        Assert.Equal(StateKind.Whole, await Kind("reshape"));
        Assert.Equal(StateKind.Patch, await Kind("inc1"));
        Assert.Equal(StateKind.Patch, await Kind("inc9"));
        Assert.Equal(StateKind.Whole, await Kind("inc10"));
        Assert.Equal(StateKind.Patch, await Kind("inc11"));

        var last = await WorkStates.OutputOfAsync(runtime.Store, items.Single(i => i.NodeId == "inc12"));
        Assert.Equal(12, last.Get<int>("count"));
        Assert.Equal(("Document", "ada"), (last.Shape, last.Get<string>("title")));
        var middle = await WorkStates.OutputOfAsync(runtime.Store, items.Single(i => i.NodeId == "inc5"));
        Assert.Equal(5, middle.Get<int>("count"));
    }

    [Fact]
    public async Task A_run_needs_its_entry_node_when_there_are_several()
    {
        var pipeline = new PipelineDefinition
        {
            Name = "two",
            Nodes = [new() { Id = "a", Type = "Increment" }, new() { Id = "b", Type = "Increment" }]
        };
        var (runtime, _, _) = Runtime(pipeline);
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.StartAsync("two", [Seed(new() { Name = "x" })]));
        var run = await runtime.StartAsync("two", [Seed(new() { Name = "x" }) with { Node = "b" }]);
        Assert.Equal("b", (await runtime.Store.GetRunItemsAsync(run.Id)).Single().NodeId);
    }
}
