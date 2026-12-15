using System.Text.RegularExpressions;
using Ternary.Data;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// A project's Worker (<c>src/{Namespace}.Worker</c>): the host that runs its pipelines, in the
/// repository (Project-Build-Plan decision 4). Gears owns its project file, <c>GearsWorker.cs</c>,
/// <c>GearsWork.cs</c>, <c>GearsWork.Data.cs</c>, <c>GearsWorkDatabases.cs</c>, the Code nodes'
/// classes (<c>CodeNodes/</c>) and <c>Directory.Build.targets</c>, which references the node
/// projects in <c>nodes/</c> and the packages kept in <c>.gears/nodes</c>. <c>Program.cs</c> is
/// the developer's: written only when it's missing.
/// </summary>
public static partial class WorkerProject
{
    /// <summary>The Worker's folder in the template.</summary>
    public const string TemplateFolder = "src/GearsApp.Worker/";

    /// <summary>Its files Gears keeps current, as template paths.</summary>
    public static readonly IReadOnlyList<string> OwnedFiles = ["src/GearsApp.Worker/GearsWorker.cs", "src/GearsApp.Worker/GearsWork.cs", "src/GearsApp.Worker/GearsVault.cs", "src/GearsApp.Worker/GearsApp.Worker.csproj"];

    /// <summary>Its targets, which Gears writes with the node references (<see cref="Targets"/>).</summary>
    public const string TargetsFile = "Directory.Build.targets";

    /// <summary>What marks a Worker in the repository's current layout (its targets set it).</summary>
    public const string LayoutMarker = "<GearsWorkerLayout>2</GearsWorkerLayout>";

    /// <summary>The node projects' folder, from the repository's root.</summary>
    public const string NodesFolder = "nodes";

    /// <summary>
    /// Whether the Worker in <paramref name="root"/> is in the current layout: Gears builds and runs
    /// it where it is. A checkout of an older commit isn't, and gets the Worker Gears generates.
    /// </summary>
    public static bool IsCurrent(string root, string rootNamespace)
    {
        var targets = Path.Combine(Folder(root, rootNamespace), TargetsFile);
        return Exists(root, rootNamespace) && File.Exists(targets) && File.ReadAllText(targets).Contains(LayoutMarker, StringComparison.Ordinal);
    }

    /// <summary>
    /// Brings the repository's Worker into the current layout and keeps it current (decision 9):
    /// adds it when there's none (a Worker Gears generated), brings an older one's Gears files up to
    /// date (its other files stay), writes the Code nodes' classes and the node references, and
    /// drops the packages in <c>.gears/nodes</c> whose node project is in <c>nodes/</c>. Returns
    /// whether anything changed; <paramref name="log"/> hears what moved.
    /// </summary>
    public static bool Ensure(string templatesPath, string root, string rootNamespace, DataSourceProvider provider, string ternaryDataVersion,
        IReadOnlyList<Modeling.DataSourceOptions> sources, Action<string>? log = null)
    {
        var changed = false;
        var moving = !IsCurrent(root, rootNamespace);
        if (!Exists(root, rootNamespace))
        {
            Add(templatesPath, root, rootNamespace, provider, ternaryDataVersion);
            log?.Invoke($"  Added the Worker to the repository (src/{rootNamespace}.Worker): Gears no longer generates it outside.");
            changed = true;
        }
        else if (moving)
            log?.Invoke($"  Brought the Worker in src/{rootNamespace}.Worker into the current layout; its own files stay.");
        AddToSolution(root, rootNamespace);
        AddPackages(root, ternaryDataVersion);
        changed |= AddShippedConnectors(root, rootNamespace);
        changed |= Refresh(templatesPath, root, rootNamespace, provider);
        changed |= WriteDatabases(root, rootNamespace, sources);

        // A package whose node project is here is built from it now.
        var projects = NodeProjects(root);
        changed |= AddNodesToSolution(root, rootNamespace, projects);
        foreach (var file in PackageFiles(root))
        {
            if (Package(file, rootNamespace) is not { } package
                || !projects.Any(p => p.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase)))
                continue;
            File.Delete(file);
            log?.Invoke($"  {package.Id}: its node project in {NodesFolder}/ is referenced now, so its package in {NodePackageFile.Folder} went.");
            changed = true;
        }
        var kept = PackageFiles(root).Select(f => Package(f, rootNamespace)).OfType<NodePackage>().ToList();
        if (kept.Count > 0 && AddPackageSource(root, [.. kept.Select(p => p.Id)]))
        {
            log?.Invoke($"  {NodePackageFile.Folder} is a package source in nuget.config, for the packages without a node project here: {string.Join(", ", kept.Select(p => p.Id))}.");
            changed = true;
        }
        changed |= WriteText(Path.Combine(Folder(root, rootNamespace), TargetsFile), Targets(templatesPath, root, rootNamespace, provider, projects, kept));
        changed |= WriteCodeNodes(root, Folder(root, rootNamespace), rootNamespace);
        return changed;
    }

    /// <summary>A node project in <c>nodes/</c>: its project file (from the root, with <c>/</c>) and the package id it has.</summary>
    public sealed record NodeProject(string Path, string PackageId);

    /// <summary>
    /// The node projects in <c>nodes/</c>: each folder's project files, but not its tests
    /// (<c>*.Tests.csproj</c>), with their package id (<c>PackageId</c>, or the file's name).
    /// </summary>
    public static IReadOnlyList<NodeProject> NodeProjects(string root)
    {
        var nodes = Path.Combine(root, NodesFolder);
        if (!Directory.Exists(nodes))
            return [];
        return [.. Directory.EnumerateDirectories(nodes).Order(StringComparer.OrdinalIgnoreCase)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.csproj").Order(StringComparer.OrdinalIgnoreCase))
            .Where(f => !f.EndsWith(".Tests.csproj", StringComparison.OrdinalIgnoreCase))
            .Select(f => new NodeProject(Path.GetRelativePath(root, f).Replace('\\', '/'),
                PackageIdElement().Match(File.ReadAllText(f)) is { Success: true } id ? id.Groups[1].Value.Trim() : Path.GetFileNameWithoutExtension(f)))];
    }

    /// <summary>The packages kept in <c>.gears/nodes</c> (decision 12), and the files there that aren't usable packages.</summary>
    public static GeneratedWorkerPackages KeptPackages(string root, string rootNamespace)
    {
        List<NodePackage> packages = [];
        List<string> problems = [];
        foreach (var file in PackageFiles(root))
        {
            try { packages.Add(NodePackageFile.Read(File.ReadAllBytes(file), rootNamespace)); }
            catch (GearsException ex) { problems.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return new GeneratedWorkerPackages(packages, problems);
    }

    private static IEnumerable<string> PackageFiles(string root)
    {
        var folder = Path.Combine(root, NodePackageFile.Folder.Replace('/', Path.DirectorySeparatorChar));
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.nupkg").Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
    }

    private static NodePackage? Package(string file, string rootNamespace)
    {
        try { return NodePackageFile.Read(File.ReadAllBytes(file), rootNamespace); }
        catch (GearsException) { return null; }
    }

    /// <summary>
    /// The Worker's <c>Directory.Build.targets</c>: the template's (the project's definitions, and
    /// the layout's marker) with a project reference to each node project and a package reference
    /// to each kept package.
    /// </summary>
    private static string Targets(string templatesPath, string root, string rootNamespace, DataSourceProvider provider, IReadOnlyList<NodeProject> projects,
        IReadOnlyList<NodePackage> packages)
    {
        var text = TemplateEngine.Render(Path.Combine(templatesPath, "gears-solution"), $"{TemplateFolder}{TargetsFile}", rootNamespace,
            new Dictionary<string, string> { ["provider"] = provider.ToString() });
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var items = string.Concat(projects.Select(p => $"    <ProjectReference Include=\"$(MSBuildThisFileDirectory)..\\..\\{Escape(p.Path.Replace('/', '\\'))}\" />{newline}"))
            + string.Concat(packages.Select(p => $"    <PackageReference Include=\"{Escape(p.Id)}\" VersionOverride=\"{Escape(p.Version)}\" />{newline}"));
        return text.Replace($"    <!-- GEARS_NODE_REFERENCES -->{newline}", items, StringComparison.Ordinal);
    }

    /// <summary>
    /// Adds <c>.gears/nodes</c> to <c>nuget.config</c>'s sources (decision 12), and maps each kept
    /// package's id to it where the config maps packages to sources (a generated one does, and an
    /// unmapped package would be looked for on nuget.org only). Returns whether it changed.
    /// </summary>
    private static bool AddPackageSource(string root, IReadOnlyList<string> ids)
    {
        var file = Path.Combine(root, "nuget.config");
        if (!File.Exists(file))
            return false;
        var text = File.ReadAllText(file);
        var original = text;
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        if (!text.Contains("key=\"gears-nodes\"", StringComparison.Ordinal) && text.IndexOf("</packageSources>", StringComparison.Ordinal) is var sources and >= 0)
            text = text.Insert(sources, $"  <add key=\"gears-nodes\" value=\"{NodePackageFile.Folder}\" />{newline}  ");
        if (text.IndexOf("</packageSourceMapping>", StringComparison.Ordinal) is var mapping and >= 0)
        {
            const string open = "<packageSource key=\"gears-nodes\">";
            if (!text.Contains(open, StringComparison.Ordinal))
            {
                text = text.Insert(mapping, $"  {open}{newline}    </packageSource>{newline}  ");
            }
            var at = text.IndexOf(open, StringComparison.Ordinal) + open.Length;
            var end = text.IndexOf("</packageSource>", at, StringComparison.Ordinal);
            var section = text[at..end];
            var missing = ids.Where(id => !section.Contains($"pattern=\"{Escape(id)}\"", StringComparison.OrdinalIgnoreCase)).ToList();
            if (missing.Count > 0)
                text = text.Insert(at, string.Concat(missing.Select(id => $"{newline}      <package pattern=\"{Escape(id)}\" />")));
        }
        if (text == original)
            return false;
        File.WriteAllText(file, text);
        return true;
    }

    /// <summary>
    /// Writes a class per Code node of the pipelines in <paramref name="source"/> into the Worker's
    /// <c>CodeNodes</c> (decision 23), and deletes the ones for nodes that are gone. A pipeline that
    /// isn't a readable file has none. Returns whether anything changed.
    /// </summary>
    public static bool WriteCodeNodes(string source, string worker, string rootNamespace)
    {
        var changed = false;
        var folder = Path.Combine(worker, Pipelines.Standard.CodeNodes.Folder.Replace('/', Path.DirectorySeparatorChar));
        HashSet<string> written = new(StringComparer.OrdinalIgnoreCase);
        var pipelines = Path.Combine(source, PipelinesFolder.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(pipelines))
            foreach (var file in Directory.EnumerateFiles(pipelines, "*.json"))
            {
                Pipelines.PipelineDefinition pipeline;
                try { pipeline = Pipelines.PipelineDefinition.Parse(File.ReadAllText(file)); }
                catch (System.Text.Json.JsonException) { continue; }
                foreach (var (node, code) in Pipelines.Standard.CodeNodes.Of(pipeline))
                {
                    var name = Pipelines.Standard.CodeNodes.FileName(pipeline.Name, node.Id);
                    changed |= WriteText(Path.Combine(folder, name), Pipelines.Standard.CodeNodes.Source(rootNamespace, pipeline.Name, node.Id, code));
                    written.Add(name);
                }
            }
        if (Directory.Exists(folder))
            foreach (var stale in Directory.EnumerateFiles(folder, "*.cs").Where(f => !written.Contains(Path.GetFileName(f))))
            {
                File.Delete(stale);
                changed = true;
            }
        return changed;
    }

    private static string Escape(string value)
        => System.Security.SecurityElement.Escape(value.Replace("%", "%25").Replace("$", "%24").Replace("@", "%40").Replace(";", "%3B").Replace("'", "%27"))!;

    private static bool WriteText(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return true;
    }

    [GeneratedRegex(@"<PackageId>([^<]+)</PackageId>")]
    private static partial Regex PackageIdElement();

    /// <summary>The work tables' data source and provider, written for the project's provider.</summary>
    public const string DataFile = "GearsWork.Data.cs";

    /// <summary>The vault's data source and provider in the Worker (beside the template's <c>GearsVault.cs</c>).</summary>
    public const string VaultDataFile = "GearsVault.Data.cs";

    /// <summary>Where the pipelines are kept, from the repository's root.</summary>
    public const string PipelinesFolder = ".gears/pipelines";

    /// <summary>The Worker's folder.</summary>
    public static string Folder(string root, string rootNamespace) => Path.Combine(root, "src", $"{rootNamespace}.Worker");

    /// <summary>Whether the project has a Worker.</summary>
    public static bool Exists(string root, string rootNamespace)
        => File.Exists(Path.Combine(Folder(root, rootNamespace), $"{rootNamespace}.Worker.csproj"));

    /// <summary>
    /// Adds the Worker: its files from the template, its data source for the project's provider,
    /// its line in the solution, and its packages in <c>Directory.Packages.props</c> (older
    /// projects' don't have them). Does nothing to a project that has one.
    /// </summary>
    /// <param name="templatesPath">The folder with the <c>gears-solution</c> template.</param>
    /// <param name="root">The repository (or checkout).</param>
    /// <param name="rootNamespace">The project's namespace.</param>
    /// <param name="provider">The project's provider.</param>
    /// <param name="ternaryDataVersion">The Ternary.Data version, which the runtime package shares.</param>
    /// <returns>Whether anything changed.</returns>
    public static bool Add(string templatesPath, string root, string rootNamespace, DataSourceProvider provider, string ternaryDataVersion)
    {
        if (Exists(root, rootNamespace))
            return false;
        TemplateEngine.Instantiate(Path.Combine(templatesPath, "gears-solution"), root, rootNamespace,
            new Dictionary<string, string> { ["provider"] = provider.ToString() },
            path => path.StartsWith(TemplateFolder, StringComparison.Ordinal));
        WriteData(root, rootNamespace, provider);
        AddToSolution(root, rootNamespace);
        AddPackages(root, ternaryDataVersion);
        return true;
    }

    /// <summary>
    /// Brings the Worker's Gears-owned files up to the current template (and writes a missing
    /// <c>Program.cs</c>). Returns whether anything changed. The targets and the Code nodes are
    /// <see cref="Ensure"/>'s, which a checkout in the current layout has committed.
    /// </summary>
    public static bool Refresh(string templatesPath, string root, string rootNamespace, DataSourceProvider provider)
    {
        if (!Exists(root, rootNamespace))
            return false;
        var template = Path.Combine(templatesPath, "gears-solution");
        var parameters = new Dictionary<string, string> { ["provider"] = provider.ToString() };
        string Local(string path) => Path.Combine(root, path.Replace("GearsApp", rootNamespace).Replace('/', Path.DirectorySeparatorChar));
        var changed = false;
        foreach (var path in OwnedFiles)
            changed |= WriteText(Local(path), TemplateEngine.Render(template, path, rootNamespace, parameters));
        var program = Local($"{TemplateFolder}Program.cs");
        if (!File.Exists(program))
            changed |= WriteText(program, TemplateEngine.Render(template, $"{TemplateFolder}Program.cs", rootNamespace, parameters));
        var data = WriteData(root, rootNamespace, provider);
        return MoveOffOldPackages(root, rootNamespace) | data || changed;
    }

    /// <summary>The packages Gears' own were once called, and what they're called now.</summary>
    private static readonly (string Old, string New)[] RenamedPackages =
    [
        // The engine moved into Ternary.Gears.Core.
        ("Ternary.Gears.Runtime", "Ternary.Gears.Core"),
        // Integrations were renamed connectors (Connectors-Plan C1).
        ("Ternary.Gears.Integrations.S3", "Ternary.Gears.Connectors.S3")
    ];

    /// <summary>
    /// A Worker from before one of Gears' packages was renamed (<see cref="RenamedPackages"/>)
    /// references it by its old name: it references the new one now, in its project and the
    /// package versions.
    /// </summary>
    internal static bool MoveOffOldPackages(string root, string rootNamespace)
    {
        var changed = false;
        foreach (var file in new[] { Path.Combine(Folder(root, rootNamespace), $"{rootNamespace}.Worker.csproj"), Path.Combine(root, "Directory.Packages.props") })
        {
            if (!File.Exists(file))
                continue;
            var text = File.ReadAllText(file);
            var moved = RenamedPackages.Aggregate(text, Moved);
            if (moved == text)
                continue;
            File.WriteAllText(file, moved);
            changed = true;
        }
        return changed;
    }

    // The old name becomes the new one; a line with the old one goes when the new one's there too.
    private static string Moved(string text, (string Old, string New) package)
    {
        if (!text.Contains($"\"{package.Old}\"", StringComparison.Ordinal))
            return text;
        return text.Contains($"\"{package.New}\"", StringComparison.Ordinal)
            ? Regex.Replace(text, $@"[ \t]*<Package(Reference|Version)\s+Include=""{Regex.Escape(package.Old)}""[^>]*/>[ \t]*\r?\n?", "")
            : text.Replace($"\"{package.Old}\"", $"\"{package.New}\"", StringComparison.Ordinal);
    }

    /// <summary>The Worker's registration of the Database Data Sources (<see cref="Modeling.DatabaseCode.WorkerRegistration"/>).</summary>
    public const string DatabasesFile = "GearsWorkDatabases.cs";

    /// <summary>Writes <see cref="DatabasesFile"/> for <paramref name="sources"/> when the project has a Worker. Returns whether it changed.</summary>
    public static bool WriteDatabases(string root, string rootNamespace, IReadOnlyList<Modeling.DataSourceOptions> sources)
    {
        if (!Exists(root, rootNamespace))
            return false;
        var path = Path.Combine(Folder(root, rootNamespace), DatabasesFile);
        var text = Modeling.DatabaseCode.WorkerRegistration(rootNamespace, sources);
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return false;
        File.WriteAllText(path, text);
        return true;
    }

    /// <summary>Whether <see cref="DatabasesFile"/> is what <paramref name="sources"/> make (or there's no Worker).</summary>
    public static bool DatabasesAreCurrent(string root, string rootNamespace, IReadOnlyList<Modeling.DataSourceOptions> sources)
    {
        if (!Exists(root, rootNamespace))
            return true;
        var path = Path.Combine(Folder(root, rootNamespace), DatabasesFile);
        return File.Exists(path) && File.ReadAllText(path) == Modeling.DatabaseCode.WorkerRegistration(rootNamespace, sources);
    }

    /// <summary>The text of <see cref="DataFile"/>.</summary>
    public static string DataClasses(string rootNamespace, DataSourceProvider provider)
        => ProviderDataFile.Text($"{rootNamespace}.Worker", provider, "GearsWorkDb", "GearsWorkProvider", "IGearsWorkRecord", "work tables'", "GearsWork.cs");

    /// <summary>The text of <see cref="VaultDataFile"/>.</summary>
    public static string VaultDataClasses(string rootNamespace, DataSourceProvider provider)
        => ProviderDataFile.Text($"{rootNamespace}.Worker", provider, "GearsVaultDb", "GearsVaultProvider", "IGearsVaultRecord", "vault's", "GearsVault.cs");

    private static bool WriteData(string root, string rootNamespace, DataSourceProvider provider)
    {
        var work = ProviderDataFile.Write(Path.Combine(Folder(root, rootNamespace), DataFile), DataClasses(rootNamespace, provider));
        var vault = ProviderDataFile.Write(Path.Combine(Folder(root, rootNamespace), VaultDataFile), VaultDataClasses(rootNamespace, provider));
        return work | vault;
    }

    /// <summary>Adds the node projects the solution doesn't list to its <c>/nodes/</c> folder, so an IDE shows them. Returns whether it changed.</summary>
    private static bool AddNodesToSolution(string root, string rootNamespace, IReadOnlyList<NodeProject> projects)
    {
        var solution = Path.Combine(root, $"{rootNamespace}.slnx");
        if (!File.Exists(solution))
            return false;
        var text = File.ReadAllText(solution);
        var missing = projects.Where(p => !text.Contains($"\"{p.Path}\"", StringComparison.Ordinal)).ToList();
        if (missing.Count == 0)
            return false;
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = string.Concat(missing.Select(p => $"    <Project Path=\"{Escape(p.Path)}\" />{newline}"));
        const string folder = "<Folder Name=\"/nodes/\">";
        var at = text.IndexOf(folder, StringComparison.Ordinal);
        text = at >= 0
            ? text.Insert(text.IndexOf('\n', at) + 1, lines)
            : text.Replace("</Solution>", $"  {folder}{newline}{lines}  </Folder>{newline}</Solution>");
        File.WriteAllText(solution, text);
        return true;
    }

    private static void AddToSolution(string root, string rootNamespace)
    {
        var solution = Path.Combine(root, $"{rootNamespace}.slnx");
        if (!File.Exists(solution))
            return;
        var text = File.ReadAllText(solution);
        var line = $"src/{rootNamespace}.Worker/{rootNamespace}.Worker.csproj";
        if (text.Contains(line, StringComparison.Ordinal))
            return;
        var api = $"    <Project Path=\"src/{rootNamespace}.Api/{rootNamespace}.Api.csproj\" />";
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        text = text.Contains(api, StringComparison.Ordinal)
            ? text.Replace(api, $"{api}{newline}    <Project Path=\"{line}\" />")
            : text.Replace("</Solution>", $"  <Project Path=\"{line}\" />{newline}</Solution>");
        File.WriteAllText(solution, text);
    }

    /// <summary>
    /// Gives the package versions the ones the Worker and the app reference when they're missing:
    /// the engine, each connector shipped with Gears (at <paramref name="ternaryDataVersion"/>),
    /// and Hosting. Returns whether it changed.
    /// </summary>
    internal static bool AddPackages(string root, string ternaryDataVersion)
    {
        var file = Path.Combine(root, "Directory.Packages.props");
        if (!File.Exists(file))
            return false;
        var text = File.ReadAllText(file);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        List<string> lines = [];
        if (!text.Contains("\"Ternary.Gears.Core\"", StringComparison.Ordinal))
            lines.Add($"    <PackageVersion Include=\"Ternary.Gears.Core\" Version=\"{ternaryDataVersion}\" />");
        foreach (var shipped in GeneratedWorker.ShippedConnectorPackages)
            if (!text.Contains($"\"{shipped}\"", StringComparison.Ordinal))
                lines.Add($"    <PackageVersion Include=\"{shipped}\" Version=\"{ternaryDataVersion}\" />");
        if (!text.Contains("\"Microsoft.Extensions.Hosting\"", StringComparison.Ordinal))
            lines.Add($"    <PackageVersion Include=\"Microsoft.Extensions.Hosting\" Version=\"{ProjectWorkspace.FrameworkPackages["Microsoft.Extensions.Hosting"]}\" />");
        if (lines.Count == 0)
            return false;
        var end = LastItemGroupEnd().Match(text);
        if (!end.Success)
            return false;
        text = text.Insert(end.Index, string.Join(newline, lines) + newline);
        File.WriteAllText(file, text);
        return true;
    }

    /// <summary>
    /// A Worker from before a connector was shipped with Gears (SMB and SFTP, Connectors-Plan C8) references
    /// the ones there were: it references each now, beside them. Returns whether it changed.
    /// </summary>
    internal static bool AddShippedConnectors(string root, string rootNamespace)
    {
        var file = Path.Combine(Folder(root, rootNamespace), $"{rootNamespace}.Worker.csproj");
        if (!File.Exists(file))
            return false;
        var text = File.ReadAllText(file);
        var last = GeneratedWorker.ShippedConnectorPackages
            .Select(p => Regex.Match(text, $@"^([ \t]*)<PackageReference\s+Include=""{Regex.Escape(p)}""[^>]*/>[ \t]*\r?\n", RegexOptions.Multiline))
            .Where(m => m.Success).MaxBy(m => m.Index);
        var missing = GeneratedWorker.ShippedConnectorPackages.Where(p => !text.Contains($"\"{p}\"", StringComparison.Ordinal)).ToList();
        // A Worker that references none of them was made that way: it's left alone.
        if (last is null || missing.Count == 0)
            return false;
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        text = text.Insert(last.Index + last.Length, string.Concat(missing.Select(p => $"{last.Groups[1].Value}<PackageReference Include=\"{p}\" />{newline}")));
        File.WriteAllText(file, text);
        return true;
    }

    [GeneratedRegex(@"[ \t]*</ItemGroup>", RegexOptions.RightToLeft)]
    private static partial Regex LastItemGroupEnd();
}
