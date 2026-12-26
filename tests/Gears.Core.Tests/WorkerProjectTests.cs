using System.Diagnostics;
using System.Text.Json;
using Gears.Data;
using Gears.Workspaces;

namespace Gears.Core.Tests;

/// <summary>
/// A generated project's Worker (Automation A2, step 1): added from the template, it builds
/// with two node types and a pipeline, describes them, and runs the pipeline on SQLite through
/// its gears-work commands. Real builds; needs a package feed with Gears.Core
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
                new Dictionary<string, string> { ["provider"] = "Sqlite" }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            Assert.False(WorkerProject.Exists(root, "Demo"));
            Assert.DoesNotContain("Worker", File.ReadAllText(Path.Combine(root, "Demo.slnx")));

            Assert.True(WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.Sqlite, "1.2.3"));
            Assert.True(WorkerProject.Exists(root, "Demo"));
            var worker = WorkerProject.Folder(root, "Demo");
            Assert.True(File.Exists(Path.Combine(worker, "Program.cs")));
            Assert.Contains("namespace Demo.Worker;", File.ReadAllText(Path.Combine(worker, "GearsWorker.cs")));
            var work = File.ReadAllText(Path.Combine(worker, "GearsWork.cs"));
            Assert.Contains("UseSqliteDataSource(typeof(IGearsWorkRecord)", work);
            Assert.Contains("DataSourceProvider.Sqlite", work);
            Assert.Contains("SqliteDataSource<GearsWorkDb, IGearsWorkRecord>", File.ReadAllText(Path.Combine(worker, WorkerProject.DataFile)));
            // The Worker reads the environment's vault: its record and data source, beside it.
            Assert.Contains("UseSqliteDataSource(typeof(IGearsVaultRecord)", File.ReadAllText(Path.Combine(worker, "GearsVault.cs")));
            Assert.Contains("SqliteDataSource<GearsVaultDb, IGearsVaultRecord>", File.ReadAllText(Path.Combine(worker, WorkerProject.VaultDataFile)));
            Assert.Contains("Gears.Connectors.S3", File.ReadAllText(Path.Combine(worker, "Demo.Worker.csproj")));
            Assert.Contains("src/Demo.Worker/Demo.Worker.csproj", File.ReadAllText(Path.Combine(root, "Demo.slnx")));

            // Adding again changes nothing; a refresh brings back a Gears-owned file, and leaves Program.cs.
            Assert.False(WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.Sqlite, "1.2.3"));
            File.WriteAllText(Path.Combine(worker, "GearsWorker.cs"), "// changed");
            File.WriteAllText(Path.Combine(worker, "Program.cs"), "// mine");
            Assert.True(WorkerProject.Refresh(Templates, root, "Demo", DataSourceProvider.Sqlite));
            Assert.Contains("class GearsWorker", File.ReadAllText(Path.Combine(worker, "GearsWorker.cs")));
            Assert.Equal("// mine", File.ReadAllText(Path.Combine(worker, "Program.cs")));
            Assert.False(WorkerProject.Refresh(Templates, root, "Demo", DataSourceProvider.Sqlite));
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
                new Dictionary<string, string> { ["provider"] = "PgSql", ["gearsDataVersion"] = "1.2.3" }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            var props = Path.Combine(root, "Directory.Packages.props");
            // As a project made before the Worker existed.
            File.WriteAllLines(props, File.ReadAllLines(props).Where(l => !l.Contains("Gears.Core") && !l.Contains("Microsoft.Extensions.Hosting")));
            WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.PgSql, "1.2.3");
            var text = File.ReadAllText(props);
            Assert.Contains("<PackageVersion Include=\"Gears.Core\" Version=\"1.2.3\" />", text);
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
        var runtime = Directory.Exists(feed) ? Directory.EnumerateFiles(feed, "Gears.Core.*.nupkg").Order().LastOrDefault() : null;
        Assert.SkipWhen(runtime is null, "No Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var version = Path.GetFileNameWithoutExtension(runtime!)["Gears.Core.".Length..];

        var root = Directory.CreateTempSubdirectory("gears-worker-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Demo", new Dictionary<string, string>
            {
                ["provider"] = "Sqlite",
                ["gearsDataVersion"] = version,
                ["packageFeed"] = feed
            }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            WorkerProject.Add(Templates, root, "Demo", DataSourceProvider.Sqlite, version);
            var worker = WorkerProject.Folder(root, "Demo");
            Directory.CreateDirectory(Path.Combine(worker, "Nodes"));
            File.WriteAllText(Path.Combine(worker, "Nodes", "DemoNodes.cs"), """
                using Gears.Pipelines;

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

            var build = await RunAsync(root, "dotnet", "build", Path.Combine(worker, "Demo.Worker.csproj"), "--nologo", "-v", "q", "-nodeReuse:false", "-maxCpuCount:4");
            Assert.True(build.ExitCode == 0, build.Output);
            var dll = Directory.EnumerateFiles(Path.Combine(worker, "bin"), "Demo.Worker.dll", SearchOption.AllDirectories).First();
            var database = Path.Combine(root, "demo.db");

            async Task<JsonElement> Work(params string[] args)
            {
                var result = await RunAsync(root, "dotnet", [dll, "gears-work", .. args], new Dictionary<string, string>
                {
                    ["TernaryData__DataSources__Database__Provider"] = "Sqlite",
                    ["TernaryData__DataSources__Database__ConnectionString"] = $"Data Source={database}"
                });
                var line = result.Output.Split('\n').Last(l => l.TrimStart().StartsWith('{'));
                Assert.True(result.ExitCode == 0, result.Output);
                return JsonDocument.Parse(line).RootElement;
            }

            var described = await Work("describe");
            var all = described.GetProperty("nodeTypes").EnumerateArray().ToList();
        // The standard nodes (the runtime's own) are in every Worker's catalog; the project's are the rest.
        Assert.Contains(all, t => t.GetProperty("key").GetString() == "DataSource" && t.GetProperty("assembly").GetString() == "Gears.Core");
        // So are the shipped connectors' (S3; SMB, SFTP, WebDAV, Elasticsearch and OpenSearch have no nodes), tagged with their connector, and described with it.
        var s3 = Assert.Single(all, t => t.GetProperty("key").GetString() == "S3CreateBucket");
        Assert.Equal("s3", s3.GetProperty("connector").GetString());
        var connectors = described.GetProperty("connectors").EnumerateArray().ToList();
        Assert.Equal(["elasticsearch", "opensearch", "s3", "sftp", "smb", "webdav"], connectors.Select(c => c.GetProperty("key").GetString()));
        Assert.Equal("elasticsearch", connectors[0].GetProperty("credentials")[0].GetProperty("key").GetString());
        Assert.Equal("Elasticsearch", connectors[0].GetProperty("searchEngines")[0].GetProperty("kind").GetString());
        Assert.Equal("opensearch", connectors[1].GetProperty("credentials")[0].GetProperty("key").GetString());
        Assert.Equal("OpenSearch", connectors[1].GetProperty("searchEngines")[0].GetProperty("kind").GetString());
        Assert.Equal("s3", connectors[2].GetProperty("credentials")[0].GetProperty("key").GetString());
        Assert.Equal("Smb", connectors[4].GetProperty("storages")[0].GetProperty("kind").GetString());
        Assert.Equal("Sftp", connectors[3].GetProperty("storages")[0].GetProperty("kind").GetString());
        Assert.Equal("WebDav", connectors[5].GetProperty("storages")[0].GetProperty("kind").GetString());
        var types = all.Where(t => t.GetProperty("assembly").GetString() is not ("Gears.Core" or "Gears.Connectors.S3")).ToList();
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

    // Project-Build-Plan step 4b: build/build-script.ps1 builds a project on its own, runs its node
    // projects' tests (failing on a failed one, as the Studio's Build does), and publishes the API
    // and the Worker with the node project.
    [Fact]
    public async Task The_build_script_tests_the_node_projects_and_publishes_the_api_and_the_worker()
    {
        var feed = Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 } given ? given : Path.Combine(GearsRoot, "artifacts", "packages");
        var runtime = Directory.Exists(feed) ? Directory.EnumerateFiles(feed, "Gears.Core.*.nupkg").Order().LastOrDefault() : null;
        Assert.SkipWhen(runtime is null, "No Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var version = Path.GetFileNameWithoutExtension(runtime!)["Gears.Core.".Length..];
        var shell = OperatingSystem.IsWindows() ? "powershell" : "pwsh";

        var root = Directory.CreateTempSubdirectory("gears-script-").FullName;
        try
        {
            var parameters = new Dictionary<string, string> { ["provider"] = "Sqlite", ["gearsDataVersion"] = version, ["packageFeed"] = feed };
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Demo", parameters,
                path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(root, "build", "build-script.ps1")));
            // As Gears makes a project: the vault's data source for its provider.
            Vault.VaultAppFiles.WriteData(Path.Combine(root, "src", "Demo.Api"), "Demo", DataSourceProvider.Sqlite);

            // A node project with a node type, and its tests beside it (their own versions, as the node project has).
            var nodes = Path.Combine(root, "nodes", "Demo.Nodes");
            var nodeParameters = new Dictionary<string, string>(parameters);
            foreach (var (key, value) in ConnectorTemplateOptions.NodesOnly.Parameters("Demo.Nodes"))
                nodeParameters[key] = value;
            TemplateEngine.Instantiate(Path.Combine(Templates, ProjectWorkspace.ConnectorTemplate), nodes, "Demo.Nodes", nodeParameters);
            var tests = Directory.CreateDirectory(Path.Combine(root, "nodes", "Demo.Nodes.Tests")).FullName;
            foreach (var props in new[] { "Directory.Build.props", "Directory.Packages.props" })
                File.Copy(Path.Combine(nodes, props), Path.Combine(tests, props));
            File.WriteAllText(Path.Combine(tests, "Demo.Nodes.Tests.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <IsPackable>false</IsPackable>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                    <PackageReference Include="xunit.v3" Version="3.2.2" />
                    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                  </ItemGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Demo.Nodes\Demo.Nodes.csproj" />
                  </ItemGroup>
                </Project>
                """);
            void Test(bool passes) => File.WriteAllText(Path.Combine(tests, "GreetingTests.cs"), $$"""
                using Xunit;
                namespace Demo.Nodes.Tests;
                public class GreetingTests
                {
                    [Fact]
                    public void Greets() => Assert.True({{(passes ? "true" : "false")}}, "The greeting is wrong.");
                }
                """);
            Test(passes: false);
            Assert.True(WorkerProject.Ensure(Templates, root, "Demo", DataSourceProvider.Sqlite, version, []));
            Assert.Equal(["nodes/Demo.Nodes/Demo.Nodes.csproj"], WorkerProject.NodeProjects(root).Select(p => p.Path));

            // A failed node test fails the build, here and in the Studio's Build.
            var failed = await RunAsync(root, shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine("build", "build-script.ps1"), "-NoPublish", "-MaxCpuCount", "4");
            Assert.True(failed.ExitCode != 0, failed.Output);
            Assert.True(failed.Output.Contains("Test Demo.Nodes.Tests.csproj failed"), failed.Output);
            var workspace = new ProjectWorkspace(Microsoft.Extensions.Options.Options.Create(new WorkspaceOptions { PackageFeed = feed }));
            Assert.Equal((1, false), await workspace.TestNodeProjectsAsync(root, null));

            // Fixed: tested, then the API and the Worker (with the node project) are published.
            Test(passes: true);
            Assert.Equal((1, true), await workspace.TestNodeProjectsAsync(root, null));
            var built = await RunAsync(root, shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine("build", "build-script.ps1"), "-MaxCpuCount", "4");
            Assert.True(built.ExitCode == 0, built.Output);
            Assert.True(File.Exists(Path.Combine(root, "artifacts", "api", "Demo.Api.dll")));
            Assert.True(File.Exists(Path.Combine(root, "artifacts", "worker", "Demo.Worker.dll")));
            Assert.True(File.Exists(Path.Combine(root, "artifacts", "worker", "Demo.Nodes.dll")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string GearsRoot { get; } = FindUp(AppContext.BaseDirectory, d => File.Exists(Path.Combine(d, "Gears.slnx")));

    private static string Templates => Path.Combine(GearsRoot, "src", "Templates", "content");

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
