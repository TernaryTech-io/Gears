using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ternary.Data;

namespace Ternary.Gears.Workspaces;

/// <summary>A node package the generated Worker was written with, and what was wrong with one it couldn't use.</summary>
public sealed record GeneratedWorkerPackages(IReadOnlyList<NodePackage> Packages, IReadOnlyList<string> Problems);

/// <summary>
/// The Worker Gears generates outside the repository (decision 30): for an environment's
/// checkout, a host with the engine (Ternary.Gears.Core), the project's models, its pipelines and
/// definitions, and the node packages in <c>.gears/nodes</c>, whose assemblies it references
/// directly (so a package pushed again at the same version is never an old copy from NuGet's
/// cache). Nothing in it is anyone's to edit: it's written again for each build.
/// </summary>
public static partial class GeneratedWorker
{
    /// <summary>The Worker's project file in <paramref name="folder"/>.</summary>
    public static string ProjectFile(string folder, string rootNamespace)
        => Path.Combine(folder, "src", $"{rootNamespace}.Worker", $"{rootNamespace}.Worker.csproj");

    /// <summary>The template files it's made of (the in-repository Worker's own), as template paths.</summary>
    private static readonly string[] TemplateFiles = ["src/GearsApp.Worker/GearsWorker.cs", "src/GearsApp.Worker/GearsWork.cs"];

    /// <summary>The Gears-owned files of a Worker in the repository, which the generated one has its own of.</summary>
    private static readonly string[] OwnedInRepository = ["GearsWorker.cs", "GearsWork.cs", WorkerProject.DataFile, WorkerProject.DatabasesFile, "Program.cs"];

    /// <summary>
    /// Writes the Worker into <paramref name="folder"/> for the checkout in <paramref name="source"/>.
    /// Files that are already right aren't touched, so builds stay incremental.
    /// </summary>
    /// <param name="templatesPath">The folder with the <c>gears-solution</c> template.</param>
    /// <param name="source">The repository or an environment's checkout.</param>
    /// <param name="folder">Where the Worker is written.</param>
    /// <param name="rootNamespace">The project's namespace.</param>
    /// <param name="provider">The project's provider.</param>
    /// <param name="sources">The External Data Sources at that commit (for the Database Data Sources' registration).</param>
    /// <param name="fallbackVersion">The Ternary.Gears.Core version when the checkout's package versions don't give one.</param>
    /// <returns>The node packages it uses, and the ones it couldn't.</returns>
    public static GeneratedWorkerPackages Write(string templatesPath, string source, string folder, string rootNamespace, DataSourceProvider provider,
        IReadOnlyList<Modeling.DataSourceOptions> sources, string fallbackVersion)
    {
        source = Path.GetFullPath(source);
        folder = Path.GetFullPath(folder);
        var worker = Path.GetDirectoryName(ProjectFile(folder, rootNamespace))!;
        Directory.CreateDirectory(worker);

        // Nothing above the folder (the server's own build files) applies to the Worker.
        WriteIfChanged(Path.Combine(folder, "Directory.Build.props"), """
            <Project>
              <!-- Written by Gears for the Worker it generates. Changes here are lost. -->
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <NoWarn>$(NoWarn);CS8618</NoWarn>
              </PropertyGroup>
            </Project>

            """);
        WriteIfChanged(Path.Combine(folder, "Directory.Build.targets"), "<Project />\n");
        WriteIfChanged(Path.Combine(folder, "Directory.Packages.props"), """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
              </PropertyGroup>
            </Project>

            """);
        var nugetConfig = Path.Combine(source, "nuget.config");
        if (File.Exists(nugetConfig))
            WriteIfChanged(Path.Combine(folder, "nuget.config"), File.ReadAllText(nugetConfig));

        // The host's code: the template's, then the files written for the project.
        var staging = Path.Combine(folder, ".template");
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        TemplateEngine.Instantiate(Path.Combine(templatesPath, "gears-solution"), staging, rootNamespace,
            new Dictionary<string, string> { ["provider"] = provider.ToString() }, path => TemplateFiles.Contains(path));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(staging, "src", $"{rootNamespace}.Worker")))
            WriteIfChanged(Path.Combine(worker, Path.GetFileName(file)), File.ReadAllText(file));
        Directory.Delete(staging, recursive: true);
        WriteIfChanged(Path.Combine(worker, WorkerProject.DataFile), WorkerProject.DataClasses(rootNamespace, provider));
        WriteIfChanged(Path.Combine(worker, WorkerProject.DatabasesFile), Modeling.DatabaseCode.WorkerRegistration(rootNamespace, sources));
        WriteIfChanged(Path.Combine(worker, "Program.cs"), $$"""
            // <auto-generated>
            //     Written by Gears: the Worker it generates to run the project's pipelines. Changes here are lost.
            // </auto-generated>
            using {{rootNamespace}}.Worker;

            return await GearsWorker.RunAsync(args);

            """);

        WriteCodeNodes(source, worker, rootNamespace);

        var packages = WritePackages(source, worker, rootNamespace);
        var versions = Versions(source);
        WriteIfChanged(ProjectFile(folder, rootNamespace), Project(source, rootNamespace, packages.Packages,
            versions.Core ?? fallbackVersion, versions.Hosting ?? "10.0.12"));
        return packages;
    }

    /// <summary>
    /// A class per Code node of the checkout's pipelines, in <c>CodeNodes</c> (decision 23);
    /// the ones for nodes that are gone are deleted. A pipeline that isn't a readable file has none.
    /// </summary>
    private static void WriteCodeNodes(string source, string worker, string rootNamespace)
    {
        var folder = Path.Combine(worker, Pipelines.Standard.CodeNodes.Folder.Replace('/', Path.DirectorySeparatorChar));
        HashSet<string> written = new(StringComparer.OrdinalIgnoreCase);
        var pipelines = Path.Combine(source, WorkerProject.PipelinesFolder.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(pipelines))
            foreach (var file in Directory.EnumerateFiles(pipelines, "*.json"))
            {
                Pipelines.PipelineDefinition pipeline;
                try { pipeline = Pipelines.PipelineDefinition.Parse(File.ReadAllText(file)); }
                catch (System.Text.Json.JsonException) { continue; }
                foreach (var (node, code) in Pipelines.Standard.CodeNodes.Of(pipeline))
                {
                    Directory.CreateDirectory(folder);
                    var name = Pipelines.Standard.CodeNodes.FileName(pipeline.Name, node.Id);
                    WriteIfChanged(Path.Combine(folder, name), Pipelines.Standard.CodeNodes.Source(rootNamespace, pipeline.Name, node.Id, code));
                    written.Add(name);
                }
            }
        if (Directory.Exists(folder))
            foreach (var stale in Directory.EnumerateFiles(folder, "*.cs").Where(f => !written.Contains(Path.GetFileName(f))))
                File.Delete(stale);
    }

    /// <summary>Takes each package's assemblies out into <c>nodes/{Id}</c>, again only when the package changed.</summary>
    private static GeneratedWorkerPackages WritePackages(string source, string worker, string rootNamespace)
    {
        var nodes = Path.Combine(worker, "nodes");
        List<NodePackage> packages = [];
        List<string> problems = [];
        var files = Directory.Exists(Path.Combine(source, NodePackageFile.Folder))
            ? Directory.EnumerateFiles(Path.Combine(source, NodePackageFile.Folder), "*.nupkg").Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            NodePackage package;
            try { package = NodePackageFile.Read(bytes, rootNamespace); }
            catch (GearsException ex)
            {
                problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
                continue;
            }
            if (packages.Any(p => p.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add($"{Path.GetFileName(file)}: another file has {package.Id} too.");
                continue;
            }
            var target = Path.Combine(nodes, package.Id);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            var stamp = Path.Combine(target, ".package");
            if (!File.Exists(stamp) || File.ReadAllText(stamp) != hash)
            {
                NodePackageFile.Extract(bytes, package, target);
                File.WriteAllText(stamp, hash);
            }
            packages.Add(package);
        }
        // A removed package's assemblies go too.
        if (Directory.Exists(nodes))
            foreach (var stale in Directory.EnumerateDirectories(nodes).Where(d => !packages.Any(p => p.Id.Equals(Path.GetFileName(d), StringComparison.OrdinalIgnoreCase))))
                Directory.Delete(stale, recursive: true);
        return new GeneratedWorkerPackages(packages, problems);
    }

    private static string Project(string source, string rootNamespace, IReadOnlyList<NodePackage> packages, string coreVersion, string hostingVersion)
    {
        string Path_(params string[] parts) => Escape(Path.Combine([source, .. parts]).Replace('\\', '/'));
        var text = new StringBuilder();
        text.Append("<Project Sdk=\"Microsoft.NET.Sdk.Worker\">\n\n")
            .Append("  <!--\n")
            .Append("    Written by Gears: the Worker it generates to run the project's pipelines, with the node\n")
            .Append("    packages in .gears/nodes. Changes here are lost.\n")
            .Append("  -->\n\n")
            .Append("  <PropertyGroup>\n")
            .Append("    <RootNamespace>").Append(rootNamespace).Append(".Worker</RootNamespace>\n")
            .Append("    <AssemblyName>").Append(rootNamespace).Append(".Worker</AssemblyName>\n")
            .Append("    <GearsSource>").Append(Path_()).Append("</GearsSource>\n")
            .Append("  </PropertyGroup>\n\n")
            .Append("  <ItemGroup>\n")
            .Append("    <ProjectReference Include=\"").Append(Path_("src", $"{rootNamespace}.Models", $"{rootNamespace}.Models.csproj")).Append("\" />\n")
            .Append("  </ItemGroup>\n\n")
            .Append("  <ItemGroup>\n")
            .Append("    <PackageReference Include=\"Ternary.Gears.Core\" Version=\"").Append(Escape(coreVersion)).Append("\" />\n")
            .Append("    <PackageReference Include=\"Microsoft.Extensions.Hosting\" Version=\"").Append(Escape(hostingVersion)).Append("\" />\n");
        // A node project in the repository that uses the models by type depends on them: the Worker has their project.
        foreach (var dependency in packages.SelectMany(p => p.Dependencies)
            .Where(d => !d.Id.Equals($"{rootNamespace}.Models", StringComparison.OrdinalIgnoreCase))
            .GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            // Two packages that want the same one: the later version (NuGet takes the highest a range allows).
            text.Append("    <PackageReference Include=\"").Append(Escape(dependency.Key)).Append("\" Version=\"")
                .Append(Escape(dependency.Select(d => d.Version).MaxBy(LowerBound)!)).Append("\" />\n");
        text.Append("  </ItemGroup>\n");

        if (packages.Count > 0)
        {
            text.Append("\n  <ItemGroup Label=\"Node packages\">\n");
            foreach (var package in packages)
                foreach (var assembly in package.Assemblies)
                    text.Append("    <Reference Include=\"").Append(Escape(Path.GetFileNameWithoutExtension(assembly))).Append("\">\n")
                        .Append("      <HintPath>nodes/").Append(Escape(package.Id)).Append('/').Append(Escape(assembly)).Append("</HintPath>\n")
                        .Append("      <Private>true</Private>\n")
                        .Append("    </Reference>\n");
            text.Append("  </ItemGroup>\n");
        }

        // A Worker still in the repository (from before decision 30): its own node types, until they move to a node package.
        if (WorkerProject.Exists(source, rootNamespace))
        {
            var excluded = string.Join(';', OwnedInRepository.Select(f => Path_("src", $"{rootNamespace}.Worker", f))
                .Append(Path_("src", $"{rootNamespace}.Worker", "bin") + "/**").Append(Path_("src", $"{rootNamespace}.Worker", "obj") + "/**"));
            text.Append("\n  <ItemGroup Label=\"The repository's Worker\">\n")
                .Append("    <Compile Include=\"").Append(Path_("src", $"{rootNamespace}.Worker")).Append("/**/*.cs\" Exclude=\"").Append(excluded).Append("\" />\n")
                .Append("  </ItemGroup>\n");
        }

        text.Append("\n  <ItemGroup>\n")
            .Append("    <!-- What the Worker runs and reads: the pipelines and definitions at the checkout's commit. -->\n")
            .Append("    <None Include=\"$(GearsSource)/.gears/pipelines/*.json\" Link=\"pipelines/%(Filename)%(Extension)\" CopyToOutputDirectory=\"PreserveNewest\" />\n");
        foreach (var definition in new[] { "converters.json", "datasources.json", "shapes.json" })
            text.Append("    <None Include=\"$(GearsSource)/.gears/").Append(definition).Append("\" Condition=\"Exists('$(GearsSource)/.gears/").Append(definition)
                .Append("')\" Link=\"gears/").Append(definition).Append("\" CopyToOutputDirectory=\"PreserveNewest\" />\n");
        text.Append("  </ItemGroup>\n\n</Project>\n");
        return text.ToString();
    }

    /// <summary>The checkout's Ternary.Gears.Core version (or Ternary.Data's, which it shares) and its hosting version.</summary>
    private static (string? Core, string? Hosting) Versions(string source)
    {
        var props = Path.Combine(source, "Directory.Packages.props");
        if (!File.Exists(props))
            return (null, null);
        var text = File.ReadAllText(props);
        string? Version(string id) => PackageVersion().Matches(text).FirstOrDefault(m => m.Groups[1].Value.Equals(id, StringComparison.OrdinalIgnoreCase))?.Groups[2].Value;
        return (Version("Ternary.Gears.Core") ?? Version("Ternary.Data.Core"), Version("Microsoft.Extensions.Hosting"));
    }

    /// <summary>A version or range's lowest version (<c>[1.2.0, )</c> → 1.2.0), for picking the later of two.</summary>
    private static System.Version LowerBound(string range)
    {
        var lower = range.Trim().TrimStart('[', '(').Split(',')[0].Split('-', '+')[0].Trim();
        return System.Version.TryParse(lower.Contains('.') ? lower : lower + ".0", out var version) ? version : new System.Version(0, 0);
    }

    /// <summary>A value for a project file: MSBuild's special characters escaped, then XML's.</summary>
    private static string Escape(string value)
        => System.Security.SecurityElement.Escape(value.Replace("%", "%25").Replace("$", "%24").Replace("@", "%40").Replace(";", "%3B").Replace("'", "%27"))!;

    private static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [GeneratedRegex(@"<PackageVersion\s+Include=""([^""]+)""\s+Version=""([^""]*)""")]
    private static partial Regex PackageVersion();
}
