using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Node projects step 5: the Code node. Gears generates a class for each Code node around its C#
/// (decision 23); compiled as the Worker's build compiles it, the node runs it over each item. The
/// server's check finds a mistake with its line in the node's code.
/// </summary>
public sealed class CodeNodeTests
{
    private const string Namespace = "Shop";

    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(CodeNode).Assembly, typeof(KeepStates).Assembly);

    // What the Worker builds with: the framework, the engine, and a Models project (one model).
    private static readonly Lazy<CSharpCompilation> Models = new(() =>
    {
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var references = ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(typeof(CodeNode).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        return CSharpCompilation.Create("Shop.Worker", [
                CSharpSyntaxTree.ParseText("namespace Shop.Models { public sealed class Order { public string? Number { get; set; } } }", options, "Order.cs"),
                CSharpSyntaxTree.ParseText("global using System; global using System.Linq; global using System.Threading.Tasks; global using System.Collections.Generic;", options, "Usings.cs")],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    });

    private static PipelineDefinition Pipeline(params (string Id, string Code)[] nodes)
    {
        var pipeline = new PipelineDefinition { Name = "orders" };
        foreach (var (id, code) in nodes)
            pipeline.Nodes.Add(new NodeDefinition { Id = id, Type = CodeNode.Key, Settings = new JsonObject { ["code"] = code, ["outputs"] = new JsonArray("Big") } });
        pipeline.Nodes.Add(new NodeDefinition { Id = "keep", Type = "KeepStates", Settings = new JsonObject { ["model"] = "kept" } });
        pipeline.Nodes.Add(new NodeDefinition { Id = "big", Type = "KeepStates", Settings = new JsonObject { ["model"] = "big" } });
        for (var i = 0; i < nodes.Length; i++)
            pipeline.Connections.Add(new NodeConnection { From = nodes[i].Id, Output = "Success", To = i + 1 < nodes.Length ? nodes[i + 1].Id : "keep" });
        pipeline.Connections.Add(new NodeConnection { From = nodes[^1].Id, Output = "Big", To = "big" });
        return pipeline;
    }

    /// <summary>The generated classes, compiled into an assembly of their own.</summary>
    private static Assembly Build(PipelineDefinition pipeline)
    {
        var trees = CodeNodes.Of(pipeline).Select(c => CSharpSyntaxTree.ParseText(CodeNodes.Source(Namespace, pipeline.Name, c.Node.Id, c.Code),
            (CSharpParseOptions)Models.Value.SyntaxTrees.First().Options, CodeNodes.FileName(pipeline.Name, c.Node.Id)));
        using var image = new MemoryStream();
        var emitted = Models.Value.AddSyntaxTrees(trees).Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return new AssemblyLoadContext("code-nodes", isCollectible: true).LoadFromStream(image);
    }

    private static async Task<KeptStates> RunAsync(PipelineDefinition pipeline, CodeBodies? bodies, params JsonObject[] items)
        => (await RunWithItemsAsync(pipeline, bodies, items)).Kept;

    private static async Task<(KeptStates Kept, IReadOnlyList<WorkItem> Items)> RunWithItemsAsync(PipelineDefinition pipeline, CodeBodies? bodies,
        params JsonObject[] items)
    {
        var kept = new KeptStates();
        var services = new ServiceCollection().AddSingleton(kept);
        if (bodies is not null)
            services.AddSingleton(bodies);
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services.BuildServiceProvider());
        var run = await runtime.StartAsync(pipeline.Name, items.Select(i => new WorkSeed(WorkState.Of(i))));
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
        return (kept, await runtime.Store.GetRunItemsAsync(run.Id));
    }

    [Fact]
    public async Task The_generated_class_runs_the_nodes_code_sync_or_async_with_the_models_and_outputs()
    {
        var pipeline = Pipeline(
            ("stamp", """
                (NodeContext context) =>
                {
                    var order = new Models.Order { Number = context.State.Get<string>("number")?.Trim() };
                    context.State.Set("number", order.Number);
                    context.State.Set("stamped", true);
                    return Success();
                }
                """),
            ("route", """
                async (NodeContext context) =>
                {
                    await Task.Yield();
                    return context.State.Get<int>("total") > 100 ? Output("Big") : Success();
                }
                """));
        Assert.Empty(CodeNodes.Check(Models.Value, Namespace, pipeline));
        var bodies = CodeBodies.FromAssemblies(Build(pipeline));
        Assert.Equal(2, bodies.Count);

        var kept = await RunAsync(pipeline, bodies,
            new JsonObject { ["number"] = " N-1 ", ["total"] = 20 }, new JsonObject { ["number"] = "N-2", ["total"] = 500 });
        var small = Assert.Single(kept.States, s => s.Model == "kept");
        Assert.Equal("N-1", (string?)small.Values["number"]);
        Assert.True((bool?)small.Values["stamped"]);
        Assert.Equal("N-2", (string?)Assert.Single(kept.States, s => s.Model == "big").Values["number"]);
    }

    [Fact]
    public void The_check_finds_a_mistake_with_its_line_in_the_nodes_code()
    {
        var pipeline = Pipeline(("stamp", """
            (NodeContext context) =>
            {
                context.State.Set("n", missing);
                return Success();
            }
            """));
        var issue = Assert.Single(CodeNodes.Check(Models.Value, Namespace, pipeline));
        Assert.Equal("nodes[stamp].settings.code", issue.Path);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("code", issue.Code);
        Assert.StartsWith("Line 3: ", issue.Message);
        Assert.Contains("missing", issue.Message);
        Assert.Contains("CS0103", issue.Message);

        // A body that returns nothing doesn't fit the node.
        Assert.NotEmpty(CodeNodes.Check(Models.Value, Namespace, Pipeline(("stamp", "(NodeContext context) => { }"))));
        // The template compiles as it is.
        var template = new PipelineDefinition { Name = "t", Nodes = [new NodeDefinition { Id = "c", Type = CodeNode.Key }] };
        Assert.Empty(CodeNodes.Check(Models.Value, Namespace, template));
    }

    [Fact]
    public async Task Without_its_generated_class_the_node_fails_and_says_why()
    {
        var pipeline = Pipeline(("stamp", CodeNodes.Template));
        // Outside the Worker (no generated classes at all).
        var outside = await RunWithItemsAsync(pipeline, null, new JsonObject());
        Assert.Empty(outside.Kept.States);
        Assert.Equal("Code nodes run only in the Worker.", Assert.Single(outside.Items).Message);
        // A Worker built before the node was added.
        var built = await RunWithItemsAsync(pipeline, CodeBodies.FromAssemblies(typeof(CodeNodeTests).Assembly), new JsonObject());
        Assert.Empty(built.Kept.States);
        Assert.Contains("build it again", Assert.Single(built.Items).Message);

        // Its type: in Core, so offered without a build, but only for the Worker; outputs from its setting.
        var type = Types.Find("code")!;
        Assert.True(type.WorkerOnly);
        Assert.Equal("outputs", type.OutputsFrom);
        Assert.Equal("code", type.Settings.Single(s => s.Name == "code").Picks);
    }

    [Fact]
    public void Class_names_keep_apart_pipelines_and_nodes_that_differ_only_in_punctuation()
    {
        Assert.NotEqual(CodeNodes.ClassName("a-b", "c"), CodeNodes.ClassName("a_b", "c"));
        // Found in any case, as the runtime finds pipelines and nodes.
        Assert.Equal(CodeNodes.ClassName("Orders", "Stamp")[^8..], CodeNodes.ClassName("orders", "stamp")[^8..]);
        Assert.Matches("^Code_a_b_c_[0-9a-f]{8}$", CodeNodes.ClassName("a-b", "c"));
    }
}
