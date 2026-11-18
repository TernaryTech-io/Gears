using System.Diagnostics;
using System.Text.Json;
using Ternary.Data;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// A generated project's Worker (Automation A2, step 1): added from the template, it builds
/// with two node types and a pipeline, describes them, and runs the pipeline on SQLite through
/// its gears-work commands. Real builds; needs a package feed with Ternary.Gears.Runtime
/// (build/pack-local.ps1, or GEARS_PACKAGE_FEED for another folder).
/// </summary>
[Trait("Category", "Integration")]
public class WorkerProjectTests
{
    [Fact]
    public void A_project_gets_a_worker_only_when_its_added()
    {
        var root = Directory.CreateTempSubdirectory("gears-worker-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Demo",
                new Dictionary<string, string> { ["provider"] = "SqlLite" }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            Assert.False(WorkerProject.Exists(root, "Demo"));
            Assert.DoesNotContain("Worker", File.ReadAllText(Path.Combine(root, "Demo.slnx")));

            Assert.True(WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.SqlLite, "1.2.3"));
            Assert.True(WorkerProject.Exists(root, "Demo"));
            var worker = WorkerProject.Folder(root, "Demo");
            Assert.True(File.Exists(Path.Combine(worker, "Program.cs")));
            Assert.Contains("namespace Demo.Worker;", File.ReadAllText(Path.Combine(worker, "GearsWorker.cs")));
            var work = File.ReadAllText(Path.Combine(worker, "GearsWork.cs"));
            Assert.Contains("UseSqlLiteDataSource(typeof(IGearsWorkRecord)", work);
            Assert.Contains("DataSourceProvider.SqlLite", work);
            Assert.Contains("SqlLiteDataSource<GearsWorkDb, IGearsWorkRecord>", File.ReadAllText(Path.Combine(worker, WorkerProject.DataFile)));
            Assert.Contains("src/Demo.Worker/Demo.Worker.csproj", File.ReadAllText(Path.Combine(root, "Demo.slnx")));

            // Adding again changes nothing; a refresh brings back a Gears-owned file, and leaves Program.cs.
            Assert.False(WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.SqlLite, "1.2.3"));
            File.WriteAllText(Path.Combine(worker, "GearsWorker.cs"), "// changed");
            File.WriteAllText(Path.Combine(worker, "Program.cs"), "// mine");
            Assert.True(WorkerProject.Refresh(Templates, root, "Demo", DataSourceProvider.SqlLite));
            Assert.Contains("class GearsWorker", File.ReadAllText(Path.Combine(worker, "GearsWorker.cs")));
            Assert.Equal("// mine", File.ReadAllText(Path.Combine(worker, "Program.cs")));
            Assert.False(WorkerProject.Refresh(Templates, root, "Demo", DataSourceProvider.SqlLite));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void An_older_projects_packages_get_the_runtime()
    {
        var root = Directory.CreateTempSubdirectory("gears-worker-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Demo",
                new Dictionary<string, string> { ["provider"] = "PgSql", ["ternaryDataVersion"] = "1.2.3" }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            var props = Path.Combine(root, "Directory.Packages.props");
            // As a project made before the Worker existed.
            File.WriteAllLines(props, File.ReadAllLines(props).Where(l => !l.Contains("Ternary.Gears.Runtime") && !l.Contains("Microsoft.Extensions.Hosting")));
            WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.PgSql, "1.2.3");
            var text = File.ReadAllText(props);
            Assert.Contains("<PackageVersion Include=\"Ternary.Gears.Runtime\" Version=\"1.2.3\" />", text);
            Assert.Contains("<PackageVersion Include=\"Microsoft.Extensions.Hosting\"", text);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_worker_builds_describes_its_node_types_and_runs_a_pipeline()
    {
        var feed = Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 } given ? given : Path.Combine(GearsRoot, "artifacts", "packages");
        var runtime = Directory.Exists(feed) ? Directory.EnumerateFiles(feed, "Ternary.Gears.Runtime.*.nupkg").Order().LastOrDefault() : null;
        Assert.SkipWhen(runtime is null, "No Ternary.Gears.Runtime in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var version = Path.GetFileNameWithoutExtension(runtime!)["Ternary.Gears.Runtime.".Length..];

        var root = Directory.CreateTempSubdirectory("gears-worker-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Demo", new Dictionary<string, string>
            {
                ["provider"] = "SqlLite",
                ["ternaryDataVersion"] = version,
                ["packageFeed"] = feed
            }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.SqlLite, version);
            var worker = WorkerProject.Folder(root, "Demo");
            Directory.CreateDirectory(Path.Combine(worker, "Nodes"));
            File.WriteAllText(Path.Combine(worker, "Nodes", "DemoNodes.cs"), """
                using Ternary.Gears.Pipelines;

                namespace Demo.Worker.Nodes;

                public sealed class GreetSettings
                {
                    public string Greeting { get; set; } = "Hello";
                }

                [NodeType("Greet", Category = "Transform & Map", Description = "Greets the item's name.")]
                public sealed class Greet : Node<GreetSettings>
                {
                    public override Task<NodeResult> RunAsync(NodeContext context)
                    {
                        context.State.Set("greeting", $"{Settings.Greeting}, {context.State.Get<string>("name") ?? "world"}!");
                        return Task.FromResult(Success());
                    }
                }

                [NodeType("Split names", Category = "Organize")]
                [Outputs("Name")]
                public sealed class SplitNames : Node<NoSettings>
                {
                    public override Task<NodeResult> RunAsync(NodeContext context)
                    {
                        foreach (var name in context.State.Get<string[]>("names") ?? [])
                            context.Emit(WorkState.Of(new System.Text.Json.Nodes.JsonObject { ["name"] = name }), "Name", new SourceRef("Person", name));
                        return Task.FromResult(Success());
                    }
                }
                """);
            Directory.CreateDirectory(Path.Combine(root, ".gears", "pipelines"));
            File.WriteAllText(Path.Combine(root, ".gears", "pipelines", "greetings.json"), """
                {
                  "name": "greetings",
                  "nodes": [
                    { "id": "split", "type": "SplitNames", "stage": "organize" },
                    { "id": "greet", "type": "Greet", "stage": "transform", "settings": { "greeting": "Good morning" } }
                  ],
                  "connections": [{ "from": "split", "output": "Name", "to": "greet" }]
                }
                """);

            var build = await RunAsync(root, "dotnet", "build", Path.Combine(worker, "Demo.Worker.csproj"), "--nologo", "-v", "q");
            Assert.True(build.ExitCode == 0, build.Output);
            var dll = Directory.EnumerateFiles(Path.Combine(worker, "bin"), "Demo.Worker.dll", SearchOption.AllDirectories).First();
            var database = Path.Combine(root, "demo.db");

            async Task<JsonElement> Work(params string[] args)
            {
                var result = await RunAsync(root, "dotnet", [dll, "gears-work", .. args], new Dictionary<string, string>
                {
                    ["TernaryData__DataSources__Database__Provider"] = "SqlLite",
                    ["TernaryData__DataSources__Database__ConnectionString"] = $"Data Source={database}"
                });
                var line = result.Output.Split('\n').Last(l => l.TrimStart().StartsWith('{'));
                Assert.True(result.ExitCode == 0, result.Output);
                return JsonDocument.Parse(line).RootElement;
            }

            var described = await Work("describe");
            var all = described.GetProperty("nodeTypes").EnumerateArray().ToList();
        // The standard nodes (the runtime's own) are in every Worker's catalog; the project's are the rest.
        Assert.Contains(all, t => t.GetProperty("key").GetString() == "DataSource" && t.GetProperty("assembly").GetString() == "Ternary.Gears.Runtime");
        var types = all.Where(t => t.GetProperty("assembly").GetString() != "Ternary.Gears.Runtime").ToList();
            Assert.Equal(["Greet", "SplitNames"], types.Select(t => t.GetProperty("key").GetString()));
            var greet = types[0];
            Assert.Equal(("Greet", "Transform & Map", "Demo.Worker"), (greet.GetProperty("name").GetString(), greet.GetProperty("category").GetString(), greet.GetProperty("assembly").GetString()));
            Assert.Equal("greeting", greet.GetProperty("settings")[0].GetProperty("name").GetString());
            Assert.Contains("Name", types[1].GetProperty("outputs").EnumerateArray().Select(o => o.GetString()));
            var pipeline = Assert.Single(described.GetProperty("pipelines").EnumerateArray());
            Assert.Equal("greetings", pipeline.GetProperty("name").GetString());
            Assert.Empty(pipeline.GetProperty("issues").EnumerateArray());

            var run = (await Work("start", "greetings", "--values", """{"names":["Ada","Bob"]}""")).GetProperty("runId").GetString()!;
            Assert.Equal(3, (await Work("drain")).GetProperty("items").GetInt32());
            var status = await Work("status", run);
            Assert.Equal("Completed", status.GetProperty("status").GetString());
            var nodes = status.GetProperty("nodes").EnumerateArray().ToList();
            Assert.Contains(nodes, n => n.GetProperty("nodeId").GetString() == "greet" && n.GetProperty("status").GetString() == "Done" && n.GetProperty("count").GetInt32() == 2);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static string GearsRoot { get; } = FindUp(AppContext.BaseDirectory, d => File.Exists(Path.Combine(d, "Ternary.Gears.slnx")));

    private static string Templates => Path.Combine(GearsRoot, "src", "Ternary.Gears.Templates", "content");

    private static string FindUp(string from, Func<string, bool> found)
    {
        for (var dir = new DirectoryInfo(from); dir is not null; dir = dir.Parent)
            if (found(dir.FullName))
                return dir.FullName;
        throw new DirectoryNotFoundException($"Nothing above {from} matches.");
    }

    private static Task<(int ExitCode, string Output)> RunAsync(string folder, string file, params string[] args)
        => RunAsync(folder, file, args, new Dictionary<string, string>());

    private static async Task<(int ExitCode, string Output)> RunAsync(string folder, string file, string[] args, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("TernaryData__", StringComparison.Ordinal) || k.StartsWith("Gears__", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(name);
        foreach (var (name, value) in environment)
            start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }
}
