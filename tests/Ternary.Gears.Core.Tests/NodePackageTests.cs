using System.IO.Compression;
using System.Text;
using Ternary.Data;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Node projects, step 1 (decisions 29 and 30): what the server checks in a pushed node package
/// before keeping it in <c>.gears/nodes</c>, and the Worker it generates outside the repository
/// with the packages' assemblies. No builds.
/// </summary>
public class NodePackageTests
{
    private const string CoreDependency = """<dependency id="Ternary.Gears.Core" version="1.0.0-dev.1" exclude="Build,Analyzers" />""";

    private static byte[] Nupkg(string id = "Acme.Nodes", string version = "1.2.0", string dependencies = $"""<group targetFramework="net10.0">{CoreDependency}<dependency id="Humanizer.Core" version="2.14.1" /></group>""",
        params (string Path, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), Encoding.UTF8);
                writer.Write(text);
            }
            Add($"{id}.nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata><id>{id}</id><version>{version}</version><dependencies>{dependencies}</dependencies></metadata>
                </package>
                """);
            foreach (var (path, text) in files.Length > 0 ? files : [("lib/net10.0/Acme.Nodes.dll", "assembly"), ("lib/net10.0/Acme.Nodes.pdb", "symbols")])
                Add(path, text);
        }
        return stream.ToArray();
    }

    [Fact]
    public void A_node_package_is_read_from_its_nuspec_and_files()
    {
        var package = NodePackageFile.Read(Nupkg(), "Shop");
        Assert.Equal(("Acme.Nodes", "1.2.0", "net10.0", "1.0.0-dev.1"), (package.Id, package.Version, package.Framework, package.CoreVersion));
        Assert.Equal(["Acme.Nodes.dll"], package.Assemblies);
        // The Worker supplies Ternary.Gears.Core; the rest it references.
        Assert.Equal([new NodePackageDependency("Humanizer.Core", "2.14.1")], package.Dependencies);

        // The long framework name dotnet pack can write, and a netstandard library.
        var older = NodePackageFile.Read(Nupkg(dependencies: $"""<group targetFramework=".NETStandard2.0">{CoreDependency}</group>""",
            files: [("lib/netstandard2.0/Acme.Nodes.dll", "assembly")]), "Shop");
        Assert.Equal(("netstandard2.0", "1.0.0-dev.1"), (older.Framework, older.CoreVersion));
    }

    [Theory]
    [InlineData("not a zip", "That isn't a NuGet package (.nupkg).")]
    [InlineData("no core", "doesn't use Ternary.Gears.Core, so it has no node types")]
    [InlineData("reserved", "is a name Gears uses for its own packages or the project's")]
    [InlineData("project's own", "is a name Gears uses for its own packages or the project's")]
    [InlineData("bad id", "isn't a package id the server takes")]
    [InlineData("bad version", "isn't a package version")]
    [InlineData("no lib", "has no assemblies (lib/). Is it a class library?")]
    [InlineData("other framework", "has no assemblies for net10.0 (its lib/ has net472)")]
    [InlineData("takes a gears assembly", "has Ternary.Gears.Core.dll, which is the name of one of Gears' assemblies")]
    public void A_package_the_worker_cant_use_is_refused_and_says_why(string problem, string message)
    {
        var bytes = problem switch
        {
            "not a zip" => Encoding.UTF8.GetBytes("hello"),
            "no core" => Nupkg(dependencies: """<group targetFramework="net10.0"><dependency id="Humanizer.Core" version="2.14.1" /></group>"""),
            "reserved" => Nupkg(id: "Ternary.Gears.Extras"),
            "project's own" => Nupkg(id: "Shop.Models"),
            "bad id" => Nupkg(id: "acme nodes"),
            "bad version" => Nupkg(version: "latest"),
            "no lib" => Nupkg(files: [("content/readme.txt", "hello")]),
            "other framework" => Nupkg(files: [("lib/net472/Acme.Nodes.dll", "assembly")]),
            _ => Nupkg(files: [("lib/net10.0/Acme.Nodes.dll", "assembly"), ("lib/net10.0/Ternary.Gears.Core.dll", "engine")])
        };
        var refused = Assert.Throws<GearsException>(() => NodePackageFile.Read(bytes, "Shop"));
        Assert.Equal(GearsError.Validation, refused.Error);
        Assert.Contains(message, refused.Message);
    }

    [Fact]
    public void Only_the_packages_own_assemblies_are_taken_out_and_never_outside_their_folder()
    {
        var bytes = Nupkg(files: [("lib/net10.0/Acme.Nodes.dll", "assembly"), ("lib/net10.0/Acme.Nodes.xml", "docs"), ("lib/net10.0/run.ps1", "script"),
            ("lib/net9.0/Acme.Nodes.dll", "older"), ("lib/net10.0/de/Acme.Nodes.resources.dll", "satellite"), ("tools/install.ps1", "script")]);
        var package = NodePackageFile.Read(bytes, "Shop");
        var folder = Directory.CreateTempSubdirectory("gears-nodes-").FullName;
        try
        {
            NodePackageFile.Extract(bytes, package, Path.Combine(folder, "Acme.Nodes"));
            Assert.Equal(["Acme.Nodes.dll", "Acme.Nodes.xml"], Directory.GetFiles(Path.Combine(folder, "Acme.Nodes")).Select(Path.GetFileName).Order());
            Assert.Equal("assembly", File.ReadAllText(Path.Combine(folder, "Acme.Nodes", "Acme.Nodes.dll")));
            Assert.Single(Directory.GetFileSystemEntries(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_generated_worker_references_the_checkouts_models_and_the_packages_assemblies()
    {
        var source = Directory.CreateTempSubdirectory("gears-source-").FullName;
        var target = Directory.CreateTempSubdirectory("gears-worker-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), source, "Shop",
                new Dictionary<string, string> { ["provider"] = "Sqlite", ["ternaryDataVersion"] = "1.0.0-dev.7" },
                path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            Directory.CreateDirectory(Path.Combine(source, ".gears", "nodes"));
            File.WriteAllBytes(Path.Combine(source, ".gears", "nodes", "Acme.Nodes.nupkg"), Nupkg());
            File.WriteAllBytes(Path.Combine(source, ".gears", "nodes", "Broken.nupkg"), Encoding.UTF8.GetBytes("hello"));

            var written = GeneratedWorker.Write(Templates, source, target, "Shop", DataSourceProvider.Sqlite, [], "9.9.9");
            Assert.Equal(["Acme.Nodes"], written.Packages.Select(p => p.Id));
            Assert.Equal(["Broken.nupkg: That isn't a NuGet package (.nupkg)."], written.Problems);

            var project = File.ReadAllText(GeneratedWorker.ProjectFile(target, "Shop"));
            var models = Path.Combine(source, "src", "Shop.Models", "Shop.Models.csproj").Replace('\\', '/');
            Assert.Contains($"<ProjectReference Include=\"{models}\" />", project);
            // The checkout's engine version, not the fallback.
            Assert.Contains("<PackageReference Include=\"Ternary.Gears.Core\" Version=\"1.0.0-dev.7\" />", project);
            Assert.Contains("<PackageReference Include=\"Humanizer.Core\" Version=\"2.14.1\" />", project);
            Assert.Contains("<HintPath>nodes/Acme.Nodes/Acme.Nodes.dll</HintPath>", project);
            Assert.Contains(".gears/pipelines/*.json", project);
            Assert.DoesNotContain("The repository's Worker", project);
            var worker = Path.GetDirectoryName(GeneratedWorker.ProjectFile(target, "Shop"))!;
            Assert.True(File.Exists(Path.Combine(worker, "nodes", "Acme.Nodes", "Acme.Nodes.dll")));
            Assert.Contains("namespace Shop.Worker;", File.ReadAllText(Path.Combine(worker, "GearsWorker.cs")));
            Assert.Contains("IGearsNodeServices", File.ReadAllText(Path.Combine(worker, "GearsWorker.cs")));
            Assert.Contains("GearsWorker.RunAsync(args)", File.ReadAllText(Path.Combine(worker, "Program.cs")));
            // Nothing above the folder applies to its build.
            Assert.Contains("<ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>", File.ReadAllText(Path.Combine(target, "Directory.Packages.props")));
            Assert.Contains("key=\"gears\"", File.ReadAllText(Path.Combine(target, "nuget.config")));

            // Written again with nothing changed, it touches nothing; a removed package's assemblies go.
            var stamp = File.GetLastWriteTimeUtc(GeneratedWorker.ProjectFile(target, "Shop"));
            GeneratedWorker.Write(Templates, source, target, "Shop", DataSourceProvider.Sqlite, [], "9.9.9");
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(GeneratedWorker.ProjectFile(target, "Shop")));
            File.Delete(Path.Combine(source, ".gears", "nodes", "Acme.Nodes.nupkg"));
            Assert.Empty(GeneratedWorker.Write(Templates, source, target, "Shop", DataSourceProvider.Sqlite, [], "9.9.9").Packages);
            Assert.False(Directory.Exists(Path.Combine(worker, "nodes", "Acme.Nodes")));
            Assert.DoesNotContain("Node packages", File.ReadAllText(GeneratedWorker.ProjectFile(target, "Shop")));

            // A Worker still in the repository: its own code is compiled in, without its Gears-owned files.
            WorkerProject.Add(Templates, source, "Shop", DataSourceProvider.Sqlite, "1.0.0-dev.7");
            GeneratedWorker.Write(Templates, source, target, "Shop", DataSourceProvider.Sqlite, [], "9.9.9");
            project = File.ReadAllText(GeneratedWorker.ProjectFile(target, "Shop"));
            Assert.Contains("The repository's Worker", project);
            Assert.Contains("Shop.Worker/Program.cs", project);
        }
        finally
        {
            Directory.Delete(source, recursive: true);
            Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void The_generated_worker_has_a_class_per_code_node_and_drops_the_ones_for_nodes_that_are_gone()
    {
        var source = Directory.CreateTempSubdirectory("gears-source-").FullName;
        var target = Directory.CreateTempSubdirectory("gears-worker-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), source, "Shop",
                new Dictionary<string, string> { ["provider"] = "Sqlite", ["ternaryDataVersion"] = "1.0.0-dev.7" },
                path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            var pipelines = Directory.CreateDirectory(Path.Combine(source, ".gears", "pipelines")).FullName;
            void Save(params string[] nodes) => File.WriteAllText(Path.Combine(pipelines, "orders.json"), new Pipelines.PipelineDefinition
            {
                Name = "orders",
                Nodes = [.. nodes.Select(id => new Pipelines.NodeDefinition { Id = id, Type = "Code",
                    Settings = new System.Text.Json.Nodes.JsonObject { ["code"] = $"(NodeContext context) => Success(\"{id}\")" } })]
            }.ToJson());
            File.WriteAllText(Path.Combine(pipelines, "broken.json"), "{ not json");
            Save("stamp", "check");

            GeneratedWorker.Write(Templates, source, target, "Shop", DataSourceProvider.Sqlite, [], "9.9.9");
            var folder = Path.Combine(Path.GetDirectoryName(GeneratedWorker.ProjectFile(target, "Shop"))!, "CodeNodes");
            Assert.Equal([Pipelines.Standard.CodeNodes.FileName("orders", "check"), Pipelines.Standard.CodeNodes.FileName("orders", "stamp")],
                Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            var stamp = File.ReadAllText(Path.Combine(folder, Pipelines.Standard.CodeNodes.FileName("orders", "stamp")));
            Assert.Contains("namespace Shop.Worker.GeneratedCode;", stamp);
            Assert.Contains("[CodeFor(\"orders\", \"stamp\")]", stamp);
            Assert.Contains("#line 1 \"orders.stamp.code\"\n(NodeContext context) => Success(\"stamp\")\n#line default", stamp);
            // The Worker registers what it finds.
            Assert.Contains("CodeBodies.FromAssemblies", File.ReadAllText(Path.Combine(target, "src", "Shop.Worker", "GearsWorker.cs")));

            Save("stamp");
            GeneratedWorker.Write(Templates, source, target, "Shop", DataSourceProvider.Sqlite, [], "9.9.9");
            Assert.Equal([Pipelines.Standard.CodeNodes.FileName("orders", "stamp")], Directory.GetFiles(folder).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(source, recursive: true);
            Directory.Delete(target, recursive: true);
        }
    }

    // A NuGet folder source finds {Id}.{Version}.nupkg only: the Worker and app restore kept packages
    // from .gears/nodes, so they're kept under that name, and ones kept as {Id}.nupkg are renamed.
    [Fact]
    public void Kept_packages_are_named_with_their_version()
    {
        var root = Directory.CreateTempSubdirectory("gears-kept-").FullName;
        try
        {
            var nodes = Directory.CreateDirectory(Path.Combine(root, ".gears", "nodes")).FullName;
            File.WriteAllBytes(Path.Combine(nodes, "Acme.Nodes.nupkg"), Nupkg());
            File.WriteAllBytes(Path.Combine(nodes, "Broken.nupkg"), Encoding.UTF8.GetBytes("hello"));

            Assert.Equal(["Acme.Nodes.nupkg"], NodePackageFile.NameKept(root));
            Assert.Equal(["Acme.Nodes.1.2.0.nupkg", "Broken.nupkg"], Directory.GetFiles(nodes).Select(Path.GetFileName).Order());
            Assert.Empty(NodePackageFile.NameKept(root));

            // A newer version replaces the older one's file.
            var bytes = Nupkg(version: "1.3.0");
            NodePackageFile.Keep(root, NodePackageFile.Read(bytes, "Shop"), bytes);
            Assert.Equal(["Acme.Nodes.1.3.0.nupkg", "Broken.nupkg"], Directory.GetFiles(nodes).Select(Path.GetFileName).Order());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Project-Build-Plan step 4a: the move (decision 9) of a project whose Worker Gears generated,
    // with a node project and its package, a package from elsewhere (decision 12), and a Code node.
    [Fact]
    public void A_generated_workers_project_gets_the_worker_in_its_code_referencing_its_node_projects()
    {
        var root = Directory.CreateTempSubdirectory("gears-move-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Shop",
                new Dictionary<string, string> { ["provider"] = "Sqlite", ["ternaryDataVersion"] = "1.0.0-dev.7" },
                path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            var nodes = Directory.CreateDirectory(Path.Combine(root, ".gears", "nodes")).FullName;
            File.WriteAllBytes(Path.Combine(nodes, "Acme.Nodes.nupkg"), Nupkg());
            File.WriteAllBytes(Path.Combine(nodes, "Other.Nodes.nupkg"), Nupkg("Other.Nodes", "2.0.1", files: [("lib/net10.0/Other.Nodes.dll", "assembly")]));
            var acme = Directory.CreateDirectory(Path.Combine(root, "nodes", "Acme.Nodes")).FullName;
            File.WriteAllText(Path.Combine(acme, "Acme.Nodes.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>Acme.Nodes</PackageId></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(acme, "Acme.Nodes.Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            Directory.CreateDirectory(Path.Combine(root, ".gears", "pipelines"));
            File.WriteAllText(Path.Combine(root, ".gears", "pipelines", "orders.json"), new Pipelines.PipelineDefinition
            {
                Name = "orders",
                Nodes = [new Pipelines.NodeDefinition { Id = "stamp", Type = "Code", Settings = new System.Text.Json.Nodes.JsonObject { ["code"] = "(NodeContext context) => Success()" } }]
            }.ToJson());

            List<string> log = [];
            Assert.True(WorkerProject.Ensure(Templates, root, "Shop", DataSourceProvider.Sqlite, "1.0.0-dev.7", [], log.Add));
            Assert.True(WorkerProject.IsCurrent(root, "Shop"));
            Assert.Contains(log, l => l.Contains("Added the Worker to the repository"));
            Assert.Contains(log, l => l.Contains("Acme.Nodes: its node project in nodes/ is referenced now"));
            var worker = WorkerProject.Folder(root, "Shop");
            Assert.True(File.Exists(Path.Combine(worker, "Program.cs")));
            Assert.True(File.Exists(Path.Combine(worker, "CodeNodes", Pipelines.Standard.CodeNodes.FileName("orders", "stamp"))));

            // The package whose node project is here went; the other stays, from a local source.
            Assert.Equal(["Other.Nodes.nupkg"], Directory.GetFiles(nodes).Select(Path.GetFileName));
            var config = File.ReadAllText(Path.Combine(root, "nuget.config"));
            Assert.Contains("<add key=\"gears-nodes\" value=\".gears/nodes\" />", config);
            // The config maps packages to sources, so the kept one is mapped to it (nuget.org has the rest).
            Assert.Matches("<packageSource key=\"gears-nodes\">\\s*<package pattern=\"Other.Nodes\" />\\s*</packageSource>", config);
            Assert.Equal(["nodes/Acme.Nodes/Acme.Nodes.csproj"], WorkerProject.NodeProjects(root).Select(p => p.Path));
            var targets = File.ReadAllText(Path.Combine(worker, WorkerProject.TargetsFile));
            Assert.Contains(WorkerProject.LayoutMarker, targets);
            Assert.Contains(@"<ProjectReference Include=""$(MSBuildThisFileDirectory)..\..\nodes\Acme.Nodes\Acme.Nodes.csproj"" />", targets);
            Assert.Contains(@"<PackageReference Include=""Other.Nodes"" VersionOverride=""2.0.1"" />", targets);
            Assert.DoesNotContain("Tests.csproj", targets);
            Assert.DoesNotContain("GEARS_NODE_REFERENCES", targets);
            var solution = File.ReadAllText(Path.Combine(root, "Shop.slnx"));
            Assert.Contains("src/Shop.Worker/Shop.Worker.csproj", solution);
            Assert.Contains("<Project Path=\"nodes/Acme.Nodes/Acme.Nodes.csproj\" />", solution);

            // Again, nothing changes.
            Assert.False(WorkerProject.Ensure(Templates, root, "Shop", DataSourceProvider.Sqlite, "1.0.0-dev.7", []));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A Worker in the repository from before decision 30 (project-tracker's): its Gears files are
    // brought up to date; the developer's files and Program.cs stay.
    [Fact]
    public void An_older_worker_in_the_code_is_brought_into_the_current_layout_and_keeps_its_own_files()
    {
        var root = Directory.CreateTempSubdirectory("gears-move-").FullName;
        try
        {
            TemplateEngine.Instantiate(Path.Combine(Templates, "gears-solution"), root, "Shop",
                new Dictionary<string, string> { ["provider"] = "Sqlite", ["ternaryDataVersion"] = "1.0.0-dev.7" },
                path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
            WorkerProject.Add(Templates, root, "Shop", DataSourceProvider.Sqlite, "1.0.0-dev.7");
            var worker = WorkerProject.Folder(root, "Shop");
            File.WriteAllText(Path.Combine(worker, WorkerProject.TargetsFile), "<Project />");
            File.WriteAllText(Path.Combine(worker, "GearsWork.cs"), "// an older one");
            File.WriteAllText(Path.Combine(worker, "Program.cs"), "// mine");
            Directory.CreateDirectory(Path.Combine(worker, "Nodes"));
            File.WriteAllText(Path.Combine(worker, "Nodes", "Mine.cs"), "// my node type");
            Assert.False(WorkerProject.IsCurrent(root, "Shop"));

            List<string> log = [];
            Assert.True(WorkerProject.Ensure(Templates, root, "Shop", DataSourceProvider.Sqlite, "1.0.0-dev.7", [], log.Add));
            Assert.True(WorkerProject.IsCurrent(root, "Shop"));
            Assert.Contains(log, l => l.Contains("into the current layout"));
            Assert.Contains("AddPipelineStore", File.ReadAllText(Path.Combine(worker, "GearsWork.cs")));
            Assert.Equal("// mine", File.ReadAllText(Path.Combine(worker, "Program.cs")));
            Assert.Equal("// my node type", File.ReadAllText(Path.Combine(worker, "Nodes", "Mine.cs")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string GearsRoot { get; } = FindUp(AppContext.BaseDirectory);

    private static string Templates => Path.Combine(GearsRoot, "src", "Ternary.Gears.Templates", "content");

    private static string FindUp(string from)
    {
        for (var dir = new DirectoryInfo(from); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ternary.Gears.slnx")))
                return dir.FullName;
        throw new DirectoryNotFoundException($"No Ternary.Gears.slnx above {from}.");
    }
}
