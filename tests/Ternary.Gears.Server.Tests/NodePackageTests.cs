using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Ternary.Data;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Node projects, step 1 (decisions 25, 29 and 30): a developer creates a node project with
/// <c>gears nodes new</c>, writes a node type and pushes it with <c>gears nodes push</c>. The
/// server keeps the package in <c>.gears/nodes</c> once the Worker it generates outside the
/// repository builds with it and lists its node types, and the palette has them. A package with
/// no node types isn't kept; one can be replaced and removed. The project has no Worker of its
/// own. Real builds; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1, or
/// GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class NodePackageTests
{
    [Fact]
    public async Task A_pushed_node_package_is_kept_in_git_once_the_worker_lists_its_node_types()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Node Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Person", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
        Assert.False(WorkerProject.Exists(workspace.Root(project), project.RootNamespace));

        var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
        var config = new CliConfig { DefaultServer = "http://localhost", Servers = { ["http://localhost"] = new ServerCredential(token, "dev@ternary.local") } };
        var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
        var cancel = TestContext.Current.CancellationToken;
        var work = Path.Combine(Path.GetTempPath(), "ternary-gears-nodes", Guid.NewGuid().ToString("N"));
        try
        {
            // gears nodes new: the server's template, linked to the project.
            Assert.True(await cli.NodesNewAsync(work, "Acme.Nodes", null, "node-shop", null, cancel) == 0, output.ToString());
            var nodes = Path.Combine(work, "Acme.Nodes");
            Assert.True(File.Exists(Path.Combine(nodes, "Acme.Nodes.csproj")));
            Assert.Contains("namespace Acme.Nodes.Nodes;", File.ReadAllText(Path.Combine(nodes, "Nodes", "GreetingNode.cs")));
            Assert.Contains(id, File.ReadAllText(Path.Combine(nodes, NodeProjectLink.FileName)));
            await Problem(await viewer.GetAsync($"/api/projects/{id}/nodes/template?name=Acme.Nodes"), 403, "forbidden");
            await Problem(await owner.GetAsync($"/api/projects/{id}/nodes/template?name=not%20a%20name"), 400, "validation");

            // A second node type, then gears nodes push: packed, built into the Worker, listed and committed.
            File.WriteAllText(Path.Combine(nodes, "Nodes", "ShoutNode.cs"), """
                using Ternary.Gears.Pipelines;

                namespace Acme.Nodes.Nodes;

                [NodeType("Shout", Kind = NodeKind.Transform)]
                public sealed class ShoutNode : Node<NoSettings>
                {
                    public override Task<NodeResult> RunAsync(NodeContext context)
                    {
                        context.State.Set("greeting", context.State.Get<string>("greeting")?.ToUpperInvariant());
                        return Task.FromResult(Success());
                    }
                }
                """);
            Assert.True(await cli.NodesPushAsync(nodes, null, cancel) == 0, output.ToString());
            Assert.Contains("Adding Acme.Nodes 1.0.0.", output.ToString());
            Assert.Contains("Acme.Nodes's node types: Greeting, ShoutNode.", output.ToString());

            var head = await workspace.HeadAsync(project, cancel);
            Assert.NotNull(await workspace.ReadBytesAtAsync(project, head, ".gears/nodes/Acme.Nodes.nupkg", cancel));
            Assert.Equal("Push the node package Acme.Nodes 1.0.0", (await workspace.LogAsync(project, 1, cancel))[0].Subject);
            var catalog = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
            Assert.Equal(head, catalog.GetProperty("commit").GetString());
            var greeting = catalog.GetProperty("nodeTypes").EnumerateArray().Single(t => t.GetProperty("key").GetString() == "Greeting");
            Assert.Equal(("Acme.Nodes", false, "Transform"), (greeting.GetProperty("assembly").GetString(), greeting.GetProperty("standard").GetBoolean(), greeting.GetProperty("kind").GetString()));
            Assert.Contains(catalog.GetProperty("nodeTypes").EnumerateArray(), t => t.GetProperty("key").GetString() == "Import" && t.GetProperty("standard").GetBoolean());
            var packages = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes/packages"));
            var listed = Assert.Single(packages.EnumerateArray());
            Assert.Equal(("Acme.Nodes", "1.0.0"), (listed.GetProperty("id").GetString(), listed.GetProperty("version").GetString()));
            Assert.Equal(["Greeting", "ShoutNode"], listed.GetProperty("nodeTypes").EnumerateArray().Select(t => t.GetString()));
            // The Worker it was built with is outside the repository.
            Assert.True(File.Exists(GeneratedWorker.ProjectFile(workspace.GeneratedWorkerFolder(project, EnvironmentSlug.Development), project.RootNamespace)));
            Assert.False(WorkerProject.Exists(workspace.Root(project), project.RootNamespace));

            // Only Builders push; what isn't a node package is refused at once.
            var packed = Directory.CreateTempSubdirectory("gears-pack-").FullName;
            var pack = await Processes.RunAsync("dotnet", ["pack", Path.Combine(nodes, "Acme.Nodes.csproj"), "-c", "Release", "-o", packed, "-nologo", "-v", "quiet"], nodes, token: cancel);
            Assert.True(pack.Succeeded, pack.Text);
            var bytes = File.ReadAllBytes(Directory.GetFiles(packed, "*.nupkg").Single());
            await Problem(await viewer.PostAsync($"/api/projects/{id}/nodes/packages", Package(bytes)), 403, "forbidden");
            await Problem(await owner.PostAsync($"/api/projects/{id}/nodes/packages", Package("hello"u8.ToArray())), 400, "validation");

            // A package with no node types isn't kept: the run fails and the head is where it was.
            File.Delete(Path.Combine(nodes, "Nodes", "GreetingNode.cs"));
            File.Delete(Path.Combine(nodes, "Nodes", "ShoutNode.cs"));
            File.WriteAllText(Path.Combine(nodes, "Nodes", "Helper.cs"), "namespace Acme.Nodes.Nodes;\n\npublic static class Helper { public static int Answer => 42; }\n");
            output.GetStringBuilder().Clear();
            Assert.Equal(1, await cli.NodesPushAsync(nodes, null, cancel));
            Assert.Contains("Acme.Nodes has no node types", output.ToString());
            Assert.Contains("Nothing was kept.", output.ToString());
            Assert.Equal(head, await workspace.HeadAsync(project, cancel));
            Assert.Equal(await workspace.ReadBytesAtAsync(project, head, ".gears/nodes/Acme.Nodes.nupkg", cancel),
                await File.ReadAllBytesAsync(Path.Combine(workspace.Root(project), ".gears", "nodes", "Acme.Nodes.nupkg"), cancel));

            // A new version replaces the old one.
            File.Delete(Path.Combine(nodes, "Nodes", "Helper.cs"));
            File.WriteAllText(Path.Combine(nodes, "Nodes", "WaveNode.cs"), """
                using Ternary.Gears.Pipelines;

                namespace Acme.Nodes.Nodes;

                [NodeType("Wave")]
                public sealed class WaveNode : Node<NoSettings>
                {
                    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success("Waved."));
                }
                """);
            var csproj = Path.Combine(nodes, "Acme.Nodes.csproj");
            File.WriteAllText(csproj, File.ReadAllText(csproj).Replace("<Version>1.0.0</Version>", "<Version>1.1.0</Version>"));
            output.GetStringBuilder().Clear();
            Assert.True(await cli.NodesPushAsync(nodes, null, cancel) == 0, output.ToString());
            Assert.Contains("Replacing Acme.Nodes 1.0.0 with 1.1.0.", output.ToString());
            output.GetStringBuilder().Clear();
            Assert.Equal(0, await cli.NodesPackagesAsync(nodes, cancel));
            Assert.Contains("1.1.0", output.ToString());
            Assert.Contains("WaveNode", output.ToString());
            Assert.DoesNotContain("Greeting", output.ToString());

            // The palette (step 3): each node type says its package, and the package its node types.
            var palette = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
            Assert.Equal("Acme.Nodes", palette.GetProperty("nodeTypes").EnumerateArray().Single(t => t.GetProperty("key").GetString() == "WaveNode").GetProperty("package").GetString());
            var inPalette = Assert.Single(palette.GetProperty("packages").EnumerateArray());
            Assert.Equal(("Acme.Nodes", "1.1.0", true), (inPalette.GetProperty("id").GetString(), inPalette.GetProperty("version").GetString(), inPalette.GetProperty("read").GetBoolean()));
            var released = await workspace.ReadBytesAtAsync(project, await workspace.HeadAsync(project, cancel), ".gears/nodes/Acme.Nodes.nupkg", cancel);

            // Removed, its node types leave the palette.
            await Problem(await viewer.DeleteAsync($"/api/projects/{id}/nodes/packages/Acme.Nodes"), 403, "forbidden");
            await Problem(await owner.DeleteAsync($"/api/projects/{id}/nodes/packages/Nowhere.Nodes"), 404, "not_found");
            Assert.True(await cli.NodesRemoveAsync(nodes, "Acme.Nodes", cancel) == 0, output.ToString());
            Assert.Empty((await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes/packages"))).EnumerateArray());
            catalog = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
            Assert.DoesNotContain(catalog.GetProperty("nodeTypes").EnumerateArray(), t => t.GetProperty("assembly").GetString() == "Acme.Nodes");
            Assert.Null(await workspace.ReadBytesAtAsync(project, await workspace.HeadAsync(project, cancel), ".gears/nodes/Acme.Nodes.nupkg", cancel));

            // No build needed: the same file committed again (as a code push would bring it) is in the palette at once,
            // and a pipeline that uses its node type checks clean.
            var nodesFolder = Path.Combine(workspace.Root(project), ".gears", "nodes");
            Directory.CreateDirectory(nodesFolder);
            await File.WriteAllBytesAsync(Path.Combine(nodesFolder, "Acme.Nodes.nupkg"), released!, cancel);
            var user = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsUser>(q => q.ToList()).First();
            await workspace.CommitAsync(project, user, "Bring the package back", null, cancel);
            palette = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
            Assert.True(palette.GetProperty("packages").EnumerateArray().Single().GetProperty("read").GetBoolean());
            Assert.Contains(palette.GetProperty("nodeTypes").EnumerateArray(), t => t.GetProperty("key").GetString() == "WaveNode");
            var checks = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/check", new
            {
                pipeline = new { name = "waves", nodes = new[] { new { id = "wave", type = "WaveNode" } }, connections = Array.Empty<object>() }
            }, Json));
            Assert.DoesNotContain(checks.EnumerateArray(), i => i.GetProperty("message").GetString()!.Contains("no node type", StringComparison.OrdinalIgnoreCase));

            // A package no Worker has been built with is there, waiting to be read.
            await File.WriteAllBytesAsync(Path.Combine(nodesFolder, "Acme.Nodes.nupkg"), bytes, cancel);
            await workspace.CommitAsync(project, user, "Another build of the package", null, cancel);
            palette = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
            var waiting = palette.GetProperty("packages").EnumerateArray().Single();
            Assert.Equal(("Acme.Nodes", "1.0.0", false), (waiting.GetProperty("id").GetString(), waiting.GetProperty("version").GetString(), waiting.GetProperty("read").GetBoolean()));
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/nodes/refresh", null)));
            palette = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
            Assert.True(palette.GetProperty("packages").EnumerateArray().Single().GetProperty("read").GetBoolean());
            Assert.Contains(palette.GetProperty("nodeTypes").EnumerateArray(), t => t.GetProperty("key").GetString() == "Greeting");
            Directory.Delete(packed, recursive: true);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private static ByteArrayContent Package(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }
}
