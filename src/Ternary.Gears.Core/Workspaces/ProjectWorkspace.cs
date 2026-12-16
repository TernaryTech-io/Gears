using System.Text.Json;
using Microsoft.Extensions.Options;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>The result of one <c>gears-db</c> category line.</summary>
public sealed record DatabaseStep(string Category, string Operation, bool Succeeded, bool Changed, string? Message = null, string[]? Pending = null, string? Script = null);

/// <summary>
/// A project's git repository on the server: the generated solution, <c>.gears/model.json</c>
/// (the spec) and the developer's code. Creates it from the <c>gears-solution</c> template,
/// writes generated code, builds, runs database commands in the generated app, and commits.
/// </summary>
/// <remarks>Not thread-safe per project: <see cref="BuildQueue"/> runs one job per project at a time.</remarks>
public sealed partial class ProjectWorkspace(IOptions<WorkspaceOptions> options)
{
    /// <summary>The spec's path in the repository.</summary>
    public const string SpecPath = ".gears/model.json";

    /// <summary>The header line in generated model files (D2: developers may edit declarations).</summary>
    public const string HeaderNote = "Edit model declarations here or in the Gears Studio; Gears reads them back. Put behavior in the partial class file.";

    private WorkspaceOptions Options => options.Value;

    /// <summary>The folder with Gears' templates (gears-solution, gears-connector).</summary>
    public string TemplatesPath => Options.TemplatesPath;

    /// <summary>The repository folder of <paramref name="project"/>.</summary>
    public string Root(GearsProject project) => Path.GetFullPath(Path.Combine(Options.RepositoriesPath, project.Slug));

    /// <summary>The model library's folder.</summary>
    public string ModelsFolder(GearsProject project) => ModelsFolder(project, Root(project));

    private static string ModelsFolder(GearsProject project, string root) => Path.Combine(root, "src", $"{project.RootNamespace}.Models");

    /// <summary>Where <paramref name="kind"/>'s checkout of its pinned commit lives (Testing and Production).</summary>
    public string DeploymentFolder(GearsProject project, EnvironmentSlug kind)
        => Path.GetFullPath(Path.Combine(Options.DeploymentsPath, project.Slug, kind.ToString().ToLowerInvariant()));

    /// <summary>The spec's assembly name, matching the model library project.</summary>
    public static string AssemblyName(GearsProject project) => $"{project.RootNamespace}.Models";

    /// <summary>Whether the repository exists.</summary>
    public bool Exists(GearsProject project) => Directory.Exists(Path.Combine(Root(project), ".git"));

    /// <summary>
    /// Creates the repository from the template, with an empty spec, and commits it. Does nothing
    /// when it exists.
    /// </summary>
    /// <returns>The head commit.</returns>
    public async Task<string> EnsureCreatedAsync(GearsProject project, GearsUser author, Action<string>? log, CancellationToken token = default)
    {
        if (Exists(project))
            return await HeadAsync(project, token);
        var root = Root(project);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new GearsException(GearsError.Conflict, $"The folder {root} exists but isn't a Gears repository. Move it away first.");

        CheckFeed();
        log?.Invoke($"Creating the repository at {root} from the gears-solution template.");
        TemplateEngine.Instantiate(Path.Combine(Options.TemplatesPath, "gears-solution"), root, project.RootNamespace, new Dictionary<string, string>
        {
            ["provider"] = project.Provider.ToString(),
            ["ternaryDataVersion"] = TernaryDataVersion(),
            ["packageFeed"] = Feed()
        // The Worker is written by WorkerProject.Ensure (with its targets and data source).
        }, path => !path.StartsWith(WorkerProject.TemplateFolder, StringComparison.Ordinal));
        Vault.VaultAppFiles.WriteData(Path.Combine(root, "src", $"{project.RootNamespace}.Api"), project.RootNamespace, project.Provider);
        ApiProject.WriteTargets(Options.TemplatesPath, root, project.RootNamespace, project.Provider);
        WorkerProject.Ensure(Options.TemplatesPath, root, project.RootNamespace, project.Provider, TernaryDataVersion(), []);
        var spec = CodeAssembly.Create(AssemblyName(project)).WithVersion(1, 0, 0).AsRecordLibrary();
        WriteSpec(project, spec);

        await GitAsync(project, ["init", "--initial-branch=main"], log, token);
        await CommitAsync(project, author, "Create project from the gears-solution template", log, token);
        return await HeadAsync(project, token);
    }

    /// <summary>
    /// Brings the files Gears runs itself up to the current template, so older projects get new
    /// commands: the API host's <c>GearsDb.cs</c> (which the save, update and promote runs call)
    /// <c>GearsHost.cs</c> (which lets only Gears' proxy reach a hosted app), and the vault's
    /// <c>GearsVault.cs</c> and <c>GearsVault.Data.cs</c> (for the project's provider), and the Models library's <c>ModelLibrary.cs</c>
    /// (which keeps Database Data Sources off the project database). Also adds the
    /// template's <c>.gitattributes</c> (LF line endings for generated files) when the project has
    /// none. Returns whether anything changed.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The checkout to refresh: the repository by default, or an environment's (uncommitted there).</param>
    /// <param name="log">Hears what the repository's Worker move did (Project-Build-Plan decision 9).</param>
    /// <remarks>
    /// The repository's Worker is brought into the current layout (<see cref="WorkerProject.Ensure"/>).
    /// A checkout's is refreshed only when its commit has that layout already; an older one gets the
    /// Worker Gears generates.
    /// </remarks>
    public bool RefreshInfrastructure(GearsProject project, string? folder = null, Action<string>? log = null)
    {
        CheckFeed();
        var repository = folder is null || Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) == Path.GetFullPath(Root(project)).TrimEnd(Path.DirectorySeparatorChar);
        folder ??= Root(project);
        // Template paths, and where they land in this project.
        string[] owned = ["src/GearsApp.Api/GearsDb.cs", "src/GearsApp.Api/GearsHost.cs", $"src/GearsApp.Api/{Vault.VaultAppFiles.Source}",
            // Since Database Data Sources (step 6): it keeps their interfaces off the project database.
            "src/GearsApp.Models/ModelLibrary.cs",
            // Since Project-Build-Plan step 4b: the project builds on its own (gears build, CI).
            BuildScript,
            // Since File-Storage-Plan S3 step 3b: the app's files and storages.
            $"src/GearsApp.Api/{ApiProject.StorageFile}"];
        string Local(string path) => Path.Combine(folder, path.Replace("GearsApp", project.RootNamespace).Replace('/', Path.DirectorySeparatorChar));
        var api = Path.Combine(folder, "src", $"{project.RootNamespace}.Api");
        var attributes = Path.Combine(folder, ".gitattributes");
        string? Read(string file) => File.Exists(file) ? File.ReadAllText(file) : null;
        var before = owned.Select(f => Read(Local(f))).ToList();
        var addAttributes = !File.Exists(attributes);
        TemplateEngine.Instantiate(Path.Combine(Options.TemplatesPath, "gears-solution"), folder, project.RootNamespace,
            new Dictionary<string, string> { ["provider"] = project.Provider.ToString() },
            path => owned.Contains(path) || addAttributes && path == ".gitattributes");
        var vaultData = Vault.VaultAppFiles.WriteData(api, project.RootNamespace, project.Provider);
        vaultData |= ApiProject.WriteTargets(Options.TemplatesPath, folder, project.RootNamespace, project.Provider);
        // What the build script publishes isn't committed (projects made before it).
        var ignore = Path.Combine(folder, ".gitignore");
        var ignored = false;
        if (File.Exists(ignore) && !File.ReadAllLines(ignore).Any(l => l.Trim() is "artifacts/" or "artifacts" or "/artifacts/"))
        {
            File.WriteAllText(ignore, File.ReadAllText(ignore).TrimEnd('\r', '\n') + "\n# What build/build-script.ps1 publishes.\nartifacts/\n");
            ignored = true;
        }
        // Kept packages under the name a NuGet folder source finds (they were {Id}.nupkg before).
        var renamed = NodePackageFile.NameKept(folder);
        foreach (var file in renamed)
            log?.Invoke($"  {NodePackageFile.Folder}/{file} is named with its version now, so the Worker and app restore it.");
        var worker = renamed.Count > 0;
        if (repository)
            worker |= WorkerProject.Ensure(Options.TemplatesPath, folder, project.RootNamespace, project.Provider, TernaryDataVersion(), ReadDataSourcesIn(folder), log);
        else if (WorkerProject.IsCurrent(folder, project.RootNamespace))
        {
            worker |= WorkerProject.Refresh(Options.TemplatesPath, folder, project.RootNamespace, project.Provider);
            worker |= WorkerProject.WriteDatabases(folder, project.RootNamespace, ReadDataSourcesIn(folder));
        }
        return vaultData || worker || ignored || !owned.Select(f => Read(Local(f))).SequenceEqual(before) || addAttributes && File.Exists(attributes);
    }

    /// <summary>
    /// The framework packages a project's code pins beside Ternary.Data's (the solution template's
    /// <c>Directory.Packages.props</c>, and the Worker's), at the least versions Ternary.Data needs.
    /// <see cref="UpdatePackages"/> raises a project's to these.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FrameworkPackages { get; } = new Dictionary<string, string>
    {
        ["Microsoft.Extensions.Hosting"] = "10.0.15",
        ["Microsoft.EntityFrameworkCore.Design"] = "10.0.15"
    };

    /// <summary>
    /// Moves the project's Ternary.Data packages (in <c>Directory.Packages.props</c>) to the version
    /// new projects get, so older projects get its features, such as the query route the app
    /// runtime uses. Also points <c>nuget.config</c>'s <c>gears</c> source at the current
    /// <see cref="WorkspaceOptions.PackageFeed"/>: it's written when the project is made, so a feed
    /// that moved since (a renamed folder, a real feed, another machine) wouldn't have the version.
    /// Returns what changed, for the log ("Updated Ternary.Data to …"), or <see langword="null"/>
    /// when both were current.
    /// </summary>
    public string? UpdatePackages(GearsProject project, string? folder = null)
    {
        folder ??= Root(project);
        List<string> changed = [];
        // A Worker in the code from before one of Gears' packages was renamed (the engine into
        // Ternary.Gears.Core, the S3 integration into Ternary.Gears.Connectors.S3): its project
        // and the package versions both name the new one, or the build fails (NU1010).
        if (WorkerProject.MoveOffOldPackages(folder, project.RootNamespace))
            changed.Add("Moved the Worker onto the renamed Gears packages.");
        var config = Path.Combine(folder, "nuget.config");
        if (File.Exists(config))
        {
            var feed = Feed();
            var text = File.ReadAllText(config);
            var updated = GearsFeed().Replace(text, m => $"{m.Groups[1].Value}{System.Security.SecurityElement.Escape(feed)}{m.Groups[2].Value}", 1);
            if (updated != text)
            {
                File.WriteAllText(config, updated);
                changed.Add($"Pointed nuget.config at the package feed {feed}.");
            }
        }
        var file = Path.Combine(folder, "Directory.Packages.props");
        if (File.Exists(file))
        {
            var version = TernaryDataVersion();
            var text = File.ReadAllText(file);
            // Workers from before the engine moved into Ternary.Gears.Core named its old package.
            var updated = TernaryDataPackage().Replace(text.Replace("\"Ternary.Gears.Runtime\"", "\"Ternary.Gears.Core\"", StringComparison.Ordinal),
                m => $"{m.Groups[1].Value}{version}{m.Groups[2].Value}");
            // The connectors shipped with Gears move with the engine too.
            foreach (var shipped in GeneratedWorker.ShippedConnectorPackages)
                updated = new System.Text.RegularExpressions.Regex($"(<PackageVersion\\s+Include=\"{System.Text.RegularExpressions.Regex.Escape(shipped)}\"\\s+Version=\")[^\"]*(\")")
                    .Replace(updated, m => $"{m.Groups[1].Value}{version}{m.Groups[2].Value}");
            if (updated != text)
                changed.Add($"Updated Ternary.Data to {version}.");
            // The framework packages a project pins move up with Ternary.Data, never down: Ternary.Data
            // needs at least its own versions of them (a lower pin is a build error, NU1605).
            foreach (var (package, least) in FrameworkPackages)
            {
                var pinned = new System.Text.RegularExpressions.Regex($"(<PackageVersion\\s+Include=\"{System.Text.RegularExpressions.Regex.Escape(package)}\"\\s+Version=\")([^\"]+)(\")");
                var raised = pinned.Replace(updated, m => System.Version.TryParse(m.Groups[2].Value, out var at) && at < System.Version.Parse(least)
                    ? $"{m.Groups[1].Value}{least}{m.Groups[3].Value}" : m.Value, 1);
                if (raised == updated)
                    continue;
                updated = raised;
                changed.Add($"Updated {package} to {least}.");
            }
            if (updated != text)
                File.WriteAllText(file, updated);
            // A connector shipped since the project was made (SMB) is referenced by the app's targets, which are written again.
            if (WorkerProject.AddPackages(folder, version))
                changed.Add("Added the packages of the connectors shipped with Gears.");
            // Node projects keep their own versions, but the engine moves with the project's.
            foreach (var node in WorkerProject.NodeProjects(folder))
            {
                var path = Path.Combine(folder, node.Path.Replace('/', Path.DirectorySeparatorChar));
                var project_ = File.ReadAllText(path);
                var moved = NodeCorePackage().Replace(project_, m => $"{m.Groups[1].Value}{version}{m.Groups[2].Value}");
                if (moved == project_)
                    continue;
                File.WriteAllText(path, moved);
                changed.Add($"Updated {node.Path}'s Ternary.Gears.Core to {version}.");
            }
        }
        return changed.Count == 0 ? null : string.Join(" ", changed);
    }

    // Ternary.Data's packages, and the engine the Worker uses (Ternary.Gears.Core), which shares their version.
    [System.Text.RegularExpressions.GeneratedRegex(@"(<PackageVersion\s+Include=""Ternary\.(?:Data\.[^""]+|Gears\.Core)""\s+Version="")[^""]*("")")]
    private static partial System.Text.RegularExpressions.Regex TernaryDataPackage();

    // A node project's own reference to the engine.
    [System.Text.RegularExpressions.GeneratedRegex(@"(<PackageReference\s+Include=""Ternary\.Gears\.Core""\s+Version="")[^""]*("")")]
    private static partial System.Text.RegularExpressions.Regex NodeCorePackage();

    /// <summary>The <c>gears</c> source's value in a generated <c>nuget.config</c>.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(<add\s+key=""gears""\s+value="")[^""]*("")")]
    private static partial System.Text.RegularExpressions.Regex GearsFeed();

    /// <summary>
    /// Moves a deleted project's repository to <c>.deleted/</c> under the repositories folder, so
    /// it can be recovered and its slug reused.
    /// </summary>
    public void Archive(GearsProject project)
    {
        // Deployments are checkouts of the repository; they're rebuilt when needed.
        var deployments = Path.GetFullPath(Path.Combine(Options.DeploymentsPath, project.Slug));
        try
        {
            if (Directory.Exists(deployments))
                Directory.Delete(deployments, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A file is still in use; the folder is left for an administrator.
        }
        var root = Root(project);
        if (!Directory.Exists(root))
            return;
        var archive = Path.Combine(Path.GetFullPath(Options.RepositoriesPath), ".deleted", $"{project.Slug}-{DateTime.UtcNow:yyyyMMddHHmmss}");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        Directory.Move(root, archive);
    }

    /// <summary>The spec at the working copy (the head, between jobs).</summary>
    public CodeAssembly ReadSpec(GearsProject project)
        => CodeSpecJson.LoadFile(Path.Combine(Root(project), SpecPath)).GetValueOrThrow();

    /// <summary>Writes <paramref name="spec"/> to <see cref="SpecPath"/>.</summary>
    public void WriteSpec(GearsProject project, CodeAssembly spec)
    {
        var path = Path.Combine(Root(project), SpecPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CodeSpecJson.SaveFile(spec, path);
    }

    private static readonly JsonSerializerOptions DatasetJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The datasets' options (<see cref="Modeling.Datasets.Path"/>); empty when there are none.</summary>
    public IReadOnlyList<Modeling.DatasetOptions> ReadDatasets(GearsProject project) => ReadDatasetsIn(Root(project));

    /// <summary>The datasets' options in a checkout (<see cref="CheckoutAsync"/>); empty when there are none.</summary>
    public IReadOnlyList<Modeling.DatasetOptions> ReadDatasetsIn(string folder)
    {
        var path = Path.Combine(folder, Modeling.Datasets.Path);
        return File.Exists(path) ? JsonSerializer.Deserialize<List<Modeling.DatasetOptions>>(File.ReadAllText(path), DatasetJson) ?? [] : [];
    }

    /// <summary>The datasets' options at <paramref name="commit"/>; empty when it has none.</summary>
    public async Task<IReadOnlyList<Modeling.DatasetOptions>> ReadDatasetsAtAsync(GearsProject project, string commit, CancellationToken token = default)
        => await ReadBytesAtAsync(project, commit, Modeling.Datasets.Path, token) is { } bytes
            ? JsonSerializer.Deserialize<List<Modeling.DatasetOptions>>(bytes, DatasetJson) ?? []
            : [];

    /// <summary>The external data sources (<see cref="Modeling.ExternalDataSources.Path"/>); empty when there are none.</summary>
    public IReadOnlyList<Modeling.DataSourceOptions> ReadDataSources(GearsProject project) => ReadDataSourcesIn(Root(project));

    /// <summary>The external data sources in a checkout (<see cref="CheckoutAsync"/>); empty when there are none.</summary>
    public IReadOnlyList<Modeling.DataSourceOptions> ReadDataSourcesIn(string folder)
    {
        var path = Path.Combine(folder, Modeling.ExternalDataSources.Path);
        return File.Exists(path) ? JsonSerializer.Deserialize<List<Modeling.DataSourceOptions>>(File.ReadAllText(path), DatasetJson) ?? [] : [];
    }

    /// <summary>The external data sources at <paramref name="commit"/>; empty when it has none.</summary>
    public async Task<IReadOnlyList<Modeling.DataSourceOptions>> ReadDataSourcesAtAsync(GearsProject project, string commit, CancellationToken token = default)
        => await ReadBytesAtAsync(project, commit, Modeling.ExternalDataSources.Path, token) is { } bytes
            ? JsonSerializer.Deserialize<List<Modeling.DataSourceOptions>>(bytes, DatasetJson) ?? []
            : [];

    /// <summary>Writes the external data sources; with none, removes the file.</summary>
    public void WriteDataSources(GearsProject project, IReadOnlyList<Modeling.DataSourceOptions> sources)
    {
        var path = Path.Combine(Root(project), Modeling.ExternalDataSources.Path);
        if (sources.Count == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(sources, DatasetJson).ReplaceLineEndings("\n") + "\n");
    }

    /// <summary>The shapes (<see cref="Modeling.Shapes.Path"/>); empty when there are none.</summary>
    public IReadOnlyList<Modeling.RecordModel> ReadShapes(GearsProject project) => ReadShapesIn(Root(project));

    /// <summary>The shapes in a checkout or a Worker's build folder; empty when there are none.</summary>
    public static IReadOnlyList<Modeling.RecordModel> ReadShapesIn(string folder)
    {
        var path = Path.Combine(folder, Modeling.Shapes.Path);
        return File.Exists(path) ? Modeling.Shapes.Parse(File.ReadAllText(path)) : [];
    }

    /// <summary>Writes the shapes; with none, removes the file.</summary>
    public void WriteShapes(GearsProject project, IReadOnlyList<Modeling.RecordModel> shapes)
    {
        var path = Path.Combine(Root(project), Modeling.Shapes.Path);
        if (shapes.Count == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Modeling.Shapes.Serialize(shapes));
    }

    /// <summary>
    /// Writes the shapes' classes (<see cref="Modeling.Shapes"/>) into the Models library's
    /// <c>Shapes/Generated</c>, deleting stale ones; with no shapes, the folder goes.
    /// </summary>
    /// <exception cref="GearsException">The code doesn't generate or can't be written.</exception>
    public CodeWriteResult WriteShapeCode(GearsProject project, IReadOnlyList<Modeling.RecordModel> shapes)
    {
        var target = ShapeFolder(project);
        if (shapes.Count == 0)
        {
            var result = new CodeWriteResult { Directory = target };
            if (Directory.Exists(target))
            {
                result.Deleted.AddRange(Directory.EnumerateFiles(target).Select(Path.GetFileName)!);
                Directory.Delete(target, recursive: true);
            }
            return result;
        }
        var generated = CSharpGenerator.Generate(Modeling.Shapes.Spec(AssemblyName(project), shapes, project.Provider),
            new CodeGenerationOptions { IncludeProject = false, IncludeScaffolds = false, HeaderNote = Modeling.Shapes.HeaderNote, EndOfLine = "\n" });
        if (!generated.Success)
            throw new GearsException(GearsError.Validation, $"The shapes' code doesn't generate: {generated}");
        var written = CodeWriter.WriteTo(target, generated.Value!, new CodeWriterOptions { WriteProject = false });
        return written.Success ? written.Value! : throw new GearsException(GearsError.Conflict, $"The shapes' code couldn't be written: {written}");
    }

    /// <summary>Whether the shapes' generated classes are there: a file per shape, and nothing with none.</summary>
    public bool ShapeCodeIsCurrent(GearsProject project, IReadOnlyList<Modeling.RecordModel> shapes)
    {
        var target = ShapeFolder(project);
        return shapes.Count == 0
            ? !Directory.Exists(target)
            : shapes.All(s => Directory.EnumerateFiles(target, $"{s.Name}*.cs").Any());
    }

    private string ShapeFolder(GearsProject project)
        => Path.Combine(ModelsFolder(project), Modeling.Shapes.Folder.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Writes the datasets' options; with none, removes the file.</summary>
    public void WriteDatasets(GearsProject project, IReadOnlyList<Modeling.DatasetOptions> datasets)
    {
        var path = Path.Combine(Root(project), Modeling.Datasets.Path);
        if (datasets.Count == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(datasets, DatasetJson).ReplaceLineEndings("\n") + "\n");
    }

    /// <summary>
    /// Generates the spec's C# into <c>Models/Generated</c> (stale generated files are deleted)
    /// and scaffolds a partial class file in <c>Models/</c> for each new record.
    /// </summary>
    /// <exception cref="GearsException">The spec doesn't generate (diagnostics in the message).</exception>
    public CodeWriteResult WriteCode(GearsProject project, CodeAssembly spec)
    {
        var generated = CSharpGenerator.Generate(spec, new CodeGenerationOptions { IncludeProject = false, HeaderNote = HeaderNote, EndOfLine = "\n" });
        if (!generated.Success)
            throw new GearsException(GearsError.Validation, $"The model doesn't generate: {generated}");
        var written = CodeWriter.WriteTo(Path.Combine(ModelsFolder(project), "Models", "Generated"), generated.Value!, new CodeWriterOptions
        {
            WriteProject = false,
            ScaffoldPartials = true,
            ScaffoldDirectory = ".."
        });
        return written.Success
            ? written.Value!
            : throw new GearsException(GearsError.Conflict, $"The generated code couldn't be written: {written}");
    }

    /// <summary>
    /// Writes the Database Data Sources' code (<see cref="DatabaseCode"/>): their records, interfaces
    /// and data sources into the Models library's <c>Data/Generated</c> (stale generated files
    /// deleted), the API's <c>GearsDatabases.cs</c>, and package references for providers beyond
    /// the project's. With no databases, the generated files go. Returns what was written, for the log.
    /// </summary>
    /// <exception cref="GearsException">The code doesn't generate or can't be written.</exception>
    public CodeWriteResult WriteDatabaseCode(GearsProject project, IReadOnlyList<Modeling.DataSourceOptions> sources, string? folder = null)
    {
        folder ??= Root(project);
        var databases = Modeling.DatabaseCode.Databases(sources);
        var target = Path.Combine(ModelsFolder(project, folder), Modeling.DatabaseCode.Folder.Replace('/', Path.DirectorySeparatorChar));
        var converters = Converters.ConverterSettings.Read(folder);
        var generated = CSharpGenerator.Generate(Modeling.DatabaseCode.Spec(AssemblyName(project), databases, converters),
            new CodeGenerationOptions { IncludeProject = false, IncludeScaffolds = false, HeaderNote = DatabaseHeaderNote, EndOfLine = "\n" });
        if (!generated.Success)
            throw new GearsException(GearsError.Validation, $"The Database Data Sources' code doesn't generate: {generated}");
        CodeWriteResult result;
        if (databases.Count == 0 && !Directory.Exists(target))
            result = new CodeWriteResult { Directory = target };
        else
        {
            var written = CodeWriter.WriteTo(target, generated.Value!, new CodeWriterOptions { WriteProject = false });
            result = written.Success ? written.Value! : throw new GearsException(GearsError.Conflict, $"The Database Data Sources' code couldn't be written: {written}");
        }

        // The Converters the databases' properties use, as C# beside them (step 6c).
        var conversions = Path.Combine(target, Modeling.DatabaseConversions.FileName);
        if (Modeling.DatabaseConversions.Code(project.RootNamespace, databases, converters) is { } conversionCode)
        {
            Directory.CreateDirectory(target);
            if (!File.Exists(conversions) || File.ReadAllText(conversions) != conversionCode)
            {
                File.WriteAllText(conversions, conversionCode);
                result.Written.Add(Modeling.DatabaseConversions.FileName);
            }
        }
        else if (File.Exists(conversions))
        {
            File.Delete(conversions);
            result.Deleted.Add(Modeling.DatabaseConversions.FileName);
        }

        var registration = Path.Combine(folder, "src", $"{project.RootNamespace}.Api", Modeling.DatabaseCode.RegistrationFile);
        if (databases.Count > 0)
        {
            var text = Modeling.DatabaseCode.Registration(project.RootNamespace, databases);
            if (!File.Exists(registration) || File.ReadAllText(registration) != text)
                File.WriteAllText(registration, text);
        }
        else if (File.Exists(registration))
            File.Delete(registration);
        AddProviderPackages(folder, project, Modeling.DatabaseCode.ExtraProviders(databases, project.Provider));
        // The Worker registers them too, for the External Database node.
        if (WorkerProject.WriteDatabases(folder, project.RootNamespace, sources))
            result.Written.Add(WorkerProject.DatabasesFile);
        return result;
    }

    /// <summary>
    /// Whether the API's <c>GearsDatabases.cs</c> is what <paramref name="sources"/> make (absent
    /// with no databases), so a save without changes still writes the code an older Gears didn't.
    /// </summary>
    public bool DatabaseCodeIsCurrent(GearsProject project, IReadOnlyList<Modeling.DataSourceOptions> sources)
    {
        var databases = Modeling.DatabaseCode.Databases(sources);
        var registration = Path.Combine(Root(project), "src", $"{project.RootNamespace}.Api", Modeling.DatabaseCode.RegistrationFile);
        var api = databases.Count == 0
            ? !File.Exists(registration)
            : File.Exists(registration) && File.ReadAllText(registration) == Modeling.DatabaseCode.Registration(project.RootNamespace, databases);
        return api && WorkerProject.DatabasesAreCurrent(Root(project), project.RootNamespace, sources);
    }

    /// <summary>The header note of the Database Data Sources' generated files.</summary>
    public const string DatabaseHeaderNote = "Written from .gears/datasources.json: the database's schema is the truth. Gears doesn't read changes here back.";

    /// <summary>
    /// The Models library's references to the Ternary.Data packages of the databases' providers
    /// (an <c>ItemGroup</c> Gears keeps, labelled <c>Gears databases</c>), and their versions in
    /// <c>Directory.Packages.props</c>, at the version the project's Ternary.Data.Core has.
    /// </summary>
    private void AddProviderPackages(string folder, GearsProject project, IReadOnlyList<DataSourceProvider> providers)
    {
        var csproj = Path.Combine(ModelsFolder(project, folder), $"{project.RootNamespace}.Models.csproj");
        if (File.Exists(csproj))
        {
            var text = File.ReadAllText(csproj);
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var group = DatabasePackages().Replace(text, "");
            if (providers.Count > 0)
            {
                var items = string.Concat(providers.Select(p => $"    <PackageReference Include=\"{Modeling.DatabaseCode.Package(p)}\" />{newline}"));
                var block = $"  <ItemGroup Label=\"Gears databases\">{newline}{items}  </ItemGroup>{newline}{newline}";
                var end = group.LastIndexOf("</Project>", StringComparison.Ordinal);
                group = end < 0 ? group : group[..end] + block + group[end..];
            }
            if (group != text)
                File.WriteAllText(csproj, group);
        }

        var props = Path.Combine(folder, "Directory.Packages.props");
        if (providers.Count == 0 || !File.Exists(props))
            return;
        var packages = File.ReadAllText(props);
        var version = CorePackageVersion().Match(packages) is { Success: true } match ? match.Groups[1].Value : TernaryDataVersion();
        var nl = packages.Contains("\r\n") ? "\r\n" : "\n";
        var added = packages;
        foreach (var provider in providers.Where(p => !packages.Contains($"Include=\"{Modeling.DatabaseCode.Package(p)}\"", StringComparison.Ordinal)))
        {
            var at = added.IndexOf("  </ItemGroup>", StringComparison.Ordinal);
            if (at >= 0)
                added = added[..at] + $"    <PackageVersion Include=\"{Modeling.DatabaseCode.Package(provider)}\" Version=\"{version}\" />{nl}" + added[at..];
        }
        if (added != packages)
            File.WriteAllText(props, added);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[ \t]*<ItemGroup Label=""Gears databases"">.*?</ItemGroup>\r?\n(\r?\n)?", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex DatabasePackages();

    [System.Text.RegularExpressions.GeneratedRegex(@"<PackageVersion\s+Include=""Ternary\.Data\.Core""\s+Version=""([^""]*)""")]
    private static partial System.Text.RegularExpressions.Regex CorePackageVersion();

    /// <summary><c>dotnet build</c> of the solution.</summary>
    public Task<ProcessResult> BuildAsync(GearsProject project, Action<string>? log, CancellationToken token = default)
        => BuildAsync(project, Root(project), log, token);

    /// <summary><c>dotnet build</c> of the solution checked out in <paramref name="folder"/>.</summary>
    public Task<ProcessResult> BuildAsync(GearsProject project, string folder, Action<string>? log, CancellationToken token = default)
        => DotnetAsync(folder, ["build", $"{project.RootNamespace}.slnx", "-nologo", "-v", "quiet", "-clp:NoSummary", "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);

    /// <summary>
    /// The node projects' tests in <paramref name="folder"/> (<c>nodes/**/*.Tests.csproj</c>, as
    /// <c>build/build-script.ps1</c> finds them), each run with <c>dotnet test</c>: the Studio's
    /// Build runs them as the script does (Project-Build-Plan decision 10). Returns how many test
    /// projects ran and whether they all passed.
    /// </summary>
    public async Task<(int Projects, bool Passed)> TestNodeProjectsAsync(string folder, Action<string>? log, CancellationToken token = default)
    {
        var nodes = Path.Combine(folder, WorkerProject.NodesFolder);
        if (!Directory.Exists(nodes))
            return (0, true);
        var tests = Directory.EnumerateFiles(nodes, "*.Tests.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var test in tests)
        {
            log?.Invoke($"Testing {Path.GetRelativePath(folder, test).Replace('\\', '/')}.");
            var result = await DotnetAsync(folder, ["test", test, "-nologo", "-v", "quiet", "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);
            if (!result.Succeeded)
                return (tests.Count, false);
        }
        return (tests.Count, true);
    }

    /// <summary>
    /// <c>dotnet build</c> of the API project alone (with the models it references), so the app
    /// starts whatever state the Worker and the node projects are in (Project-Build-Plan decision 3).
    /// </summary>
    public Task<ProcessResult> BuildApiAsync(GearsProject project, string folder, Action<string>? log, CancellationToken token = default)
        => DotnetAsync(folder, ["build", Path.Combine("src", $"{project.RootNamespace}.Api", $"{project.RootNamespace}.Api.csproj"), "-nologo", "-v", "quiet", "-clp:NoSummary",
            "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);

    /// <summary>
    /// Checks <paramref name="commit"/> out in <paramref name="kind"/>'s deployment folder: a git
    /// worktree of the project's repository, detached at the commit. Build output is kept between
    /// checkouts, so rebuilds are incremental.
    /// </summary>
    /// <returns>The folder.</returns>
    public async Task<string> CheckoutAsync(GearsProject project, EnvironmentSlug kind, string commit, Action<string>? log, CancellationToken token = default)
    {
        var folder = DeploymentFolder(project, kind);
        if (!File.Exists(Path.Combine(folder, ".git")))
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            await GitAsync(project, ["worktree", "prune"], null, token);
            await GitAsync(project, ["worktree", "add", "-q", "--detach", folder, commit], log, token);
            return folder;
        }
        await GitAsync(folder, ["checkout", "-q", "--force", "--detach", commit], log, token);
        await GitAsync(folder, ["clean", "-q", "-fd"], log, token);
        return folder;
    }

    /// <summary>
    /// <c>dotnet pack</c> of the node project in <paramref name="folder"/>: the result, and the
    /// package's bytes when it made one.
    /// </summary>
    public async Task<(ProcessResult Result, byte[]? Package)> PackNodeProjectAsync(string folder, Action<string>? log, CancellationToken token = default)
    {
        var output = Path.Combine(Path.GetTempPath(), "gears-pack", Guid.NewGuid().ToString("N"));
        try
        {
            var result = await DotnetAsync(folder, ["pack", "-c", "Release", "-o", output, "-nologo", "-v", "quiet", "-clp:NoSummary",
                "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);
            var file = Directory.Exists(output) ? Directory.GetFiles(output, "*.nupkg").FirstOrDefault() : null;
            return (result, result.Succeeded && file is not null ? await File.ReadAllBytesAsync(file, token) : null);
        }
        finally
        {
            if (Directory.Exists(output))
                Directory.Delete(output, recursive: true);
        }
    }

    /// <summary>Where Gears generates <paramref name="kind"/>'s Worker (<see cref="GeneratedWorker"/>).</summary>
    public string GeneratedWorkerFolder(GearsProject project, EnvironmentSlug kind)
        => Path.GetFullPath(Path.Combine(Options.WorkersPath, project.Slug, kind.ToString().ToLowerInvariant()));

    /// <summary>
    /// Builds <paramref name="kind"/>'s Worker for the checkout in <paramref name="source"/> (the
    /// repository, for Development): the checkout's own <c>src/{Project}.Worker</c>, where it is,
    /// when the checkout has the current layout (Project-Build-Plan step 4a); otherwise (a commit
    /// from before) the Worker Gears generates for it outside. Returns the build, the folder whose
    /// <c>src/{Project}.Worker</c> was built, and the node packages it has and couldn't use.
    /// </summary>
    public async Task<(ProcessResult Build, string Folder, GeneratedWorkerPackages Packages)> BuildWorkerAsync(GearsProject project, EnvironmentSlug kind,
        string source, Action<string>? log, CancellationToken token = default)
    {
        if (WorkerProject.IsCurrent(source, project.RootNamespace))
        {
            var kept = WorkerProject.KeptPackages(source, project.RootNamespace);
            var built = await DotnetAsync(source, ["build", GeneratedWorker.ProjectFile(source, project.RootNamespace), "-nologo", "-v", "quiet", "-clp:NoSummary",
                "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);
            return (built, source, kept);
        }
        var folder = GeneratedWorkerFolder(project, kind);
        var packages = GeneratedWorker.Write(Options.TemplatesPath, source, folder, project.RootNamespace, project.Provider, ReadDataSourcesIn(source), TernaryDataVersion());
        var build = await DotnetAsync(folder, ["build", GeneratedWorker.ProjectFile(folder, project.RootNamespace), "-nologo", "-v", "quiet", "-clp:NoSummary",
            "-nodeReuse:false", "-p:UseSharedCompilation=false"], null, log, token);
        return (build, folder, packages);
    }

    /// <summary>
    /// Runs <c>gears-work describe</c> in the generated Worker in <paramref name="folder"/>, which
    /// must be built (<see cref="BuildWorkerAsync"/>). It needs no database.
    /// </summary>
    public Task<ProcessResult> DescribeGeneratedWorkerAsync(GearsProject project, string folder, CancellationToken token = default)
        => DotnetAsync(folder, ["run", "--project", GeneratedWorker.ProjectFile(folder, project.RootNamespace), "--no-build", "--", "gears-work", "describe"],
            null, null, token);

    /// <summary>The template a connector or node project is made from.</summary>
    public const string ConnectorTemplate = "gears-connector";

    /// <summary>
    /// The files of a new connector named <paramref name="name"/> (the <c>gears-connector</c>
    /// template, with <paramref name="options"/>), at the engine version and package feed of the
    /// project's Worker. With <see cref="ConnectorTemplateOptions.NodesOnly"/> it's a plain node project.
    /// </summary>
    /// <exception cref="GearsException">The options don't go together (<see cref="ConnectorTemplateOptions.Problems"/>).</exception>
    public IReadOnlyList<(string Path, string Text)> ConnectorFiles(GearsProject project, string name, ConnectorTemplateOptions options)
    {
        if (options.Problems().FirstOrDefault() is { } problem)
            throw new GearsException(GearsError.Validation, problem);
        var folder = Path.Combine(Path.GetTempPath(), ConnectorTemplate, Guid.NewGuid().ToString("N"));
        try
        {
            var version = Exists(project) && File.Exists(Path.Combine(Root(project), "Directory.Packages.props"))
                && CorePackageVersion().Match(File.ReadAllText(Path.Combine(Root(project), "Directory.Packages.props"))) is { Success: true } match
                ? match.Groups[1].Value
                : TernaryDataVersion();
            var parameters = options.Parameters(name);
            parameters["ternaryDataVersion"] = version;
            parameters["packageFeed"] = Feed();
            var written = TemplateEngine.Instantiate(Path.Combine(Options.TemplatesPath, ConnectorTemplate), folder, name, parameters);
            return [.. written.Order(StringComparer.Ordinal).Select(path => (path.Replace('\\', '/'), File.ReadAllText(Path.Combine(folder, path))))];
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Runs <c>gears-db <paramref name="command"/></c> in the generated API host against
    /// <paramref name="connectionString"/>. The solution must be built.
    /// </summary>
    public Task<(ProcessResult Result, List<DatabaseStep> Steps)> DatabaseAsync(
        GearsProject project, string command, string? connectionString, Action<string>? log, CancellationToken token = default, params string[] arguments)
        => DatabaseInAsync(project, Root(project), command, connectionString, log, token, arguments);

    /// <summary>
    /// Runs <c>gears-db <paramref name="command"/></c> in the API host checked out in
    /// <paramref name="folder"/> (see <see cref="CheckoutAsync"/>). The solution must be built there.
    /// </summary>
    public async Task<(ProcessResult Result, List<DatabaseStep> Steps)> DatabaseInAsync(
        GearsProject project, string folder, string command, string? connectionString, Action<string>? log, CancellationToken token = default, params string[] arguments)
    {
        var migrations = Path.Combine(ModelsFolder(project, folder), "Migrations").Replace('\\', '/');
        string[] args = ["run", "--project", Path.Combine("src", $"{project.RootNamespace}.Api"), "--no-build", "--", "gears-db", command, .. arguments, "--migrations-root", migrations];
        var environment = new Dictionary<string, string?>
        {
            ["TernaryData__DataSources__Database__Provider"] = project.Provider.ToString(),
            ["TernaryData__DataSources__Database__ConnectionString"] = connectionString ?? string.Empty,
            // EF logs a failed connection when it checks whether a database exists before creating it.
            ["Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Connection"] = "None"
        };
        var result = await DotnetAsync(folder, args, environment, log, token);
        List<DatabaseStep> steps = [];
        foreach (var line in result.Output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('{')))
        {
            try
            {
                if (JsonSerializer.Deserialize<DatabaseStep>(line, new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { } step)
                {
                    steps.Add(step);
                    if (!step.Succeeded && step.Message is { } message)
                        log?.Invoke($"  {step.Category}: {message}");
                }
            }
            catch (JsonException)
            {
                // Some other JSON-looking log line.
            }
        }
        return (result, steps);
    }

    /// <summary>
    /// Writes datasets' values to the database (<c>gears-db datasets</c>) in the API host checked out
    /// in <paramref name="folder"/>, which must be built. Nothing runs when there's nothing to write.
    /// </summary>
    public async Task<(ProcessResult? Result, List<DatabaseStep> Steps)> SyncDatasetsAsync(GearsProject project, string folder,
        IReadOnlyList<Modeling.DatasetSync> syncs, string connectionString, Action<string>? log, CancellationToken token = default)
    {
        if (syncs.Count == 0)
            return (null, []);
        var file = Path.Combine(Path.GetTempPath(), "gears-datasets", $"{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(syncs, new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
        try
        {
            return await DatabaseInAsync(project, folder, "datasets", connectionString, log, token, file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Stages everything and commits as <paramref name="author"/>. Returns the new head, or the old one when nothing changed.</summary>
    public async Task<string> CommitAsync(GearsProject project, GearsUser author, string message, Action<string>? log, CancellationToken token = default)
    {
        await GitAsync(project, ["add", "-A"], log, token);
        var status = await GitAsync(project, ["status", "--porcelain"], null, token);
        if (string.IsNullOrWhiteSpace(status.Output))
            return await HeadAsync(project, token);
        await GitAsync(project, ["-c", $"user.name={author.Name}", "-c", $"user.email={author.Email}", "commit", "-q", "-m", message], log, token);
        return await HeadAsync(project, token);
    }

    /// <summary>The head commit's id.</summary>
    public async Task<string> HeadAsync(GearsProject project, CancellationToken token = default)
        => (await GitAsync(project, ["rev-parse", "HEAD"], null, token)).Output.Trim();

    /// <summary>Throws away uncommitted changes, going back to <paramref name="commit"/> (the head by default).</summary>
    public async Task ResetAsync(GearsProject project, Action<string>? log, CancellationToken token = default, string commit = "HEAD")
    {
        await GitAsync(project, ["reset", "-q", "--hard", commit], log, token);
        await GitAsync(project, ["clean", "-q", "-fd"], log, token);
    }

    /// <summary>The spec as committed at <paramref name="commit"/>.</summary>
    public async Task<CodeAssembly> ReadSpecAtAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var json = (await GitAsync(project, ["show", $"{commit}:{SpecPath}"], null, token)).Output;
        return CodeSpecJson.Deserialize(json).GetValueOrThrow();
    }

    /// <summary>
    /// The EF Core model snapshot of the project's migrations (<c>…ModelSnapshot.cs</c>): in the
    /// working copy, or at <paramref name="commit"/>. <see langword="null"/> when there's none (no
    /// build yet, or a provider without migrations).
    /// </summary>
    public async Task<string?> ReadModelSnapshotAsync(GearsProject project, string? commit = null, CancellationToken token = default)
    {
        var migrations = Path.Combine(ModelsFolder(project), "Migrations");
        if (commit is null)
            return Directory.Exists(migrations) && Directory.EnumerateFiles(migrations, "*ModelSnapshot.cs", SearchOption.AllDirectories).FirstOrDefault() is { } file
                ? await File.ReadAllTextAsync(file, token)
                : null;
        var folder = Path.GetRelativePath(Root(project), migrations).Replace('\\', '/');
        var path = (await GitAsync(project, ["ls-tree", "-r", "--name-only", commit, "--", folder], null, token)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(p => p.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal));
        return path is null ? null : (await GitAsync(project, ["show", $"{commit}:{path}"], null, token)).Output;
    }

    /// <summary>The files under <paramref name="folder"/> (relative to the repository) at <paramref name="commit"/>, by path; empty when there's none.</summary>
    /// <summary>Whether <paramref name="commit"/> has node projects (a project file under <c>nodes/</c>), without reading them.</summary>
    public async Task<bool> HasNodeProjectsAtAsync(GearsProject project, string commit, CancellationToken token = default)
        => (await GitAsync(project, ["ls-tree", "-r", "--name-only", commit, "--", WorkerProject.NodesFolder], null, token)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));

    /// <summary>The files' paths under <paramref name="folder"/> at <paramref name="commit"/>, from the repository's root, without reading them.</summary>
    public async Task<IReadOnlyList<string>> PathsAtAsync(GearsProject project, string commit, string folder, CancellationToken token = default)
        => (await GitAsync(project, ["ls-tree", "-r", "--name-only", commit, "--", folder], null, token)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task<IReadOnlyList<(string Path, string Text)>> ReadFilesAtAsync(GearsProject project, string commit, string folder, CancellationToken token = default)
    {
        var paths = (await GitAsync(project, ["ls-tree", "-r", "--name-only", commit, "--", folder], null, token)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<(string, string)> files = [];
        foreach (var path in paths)
            files.Add((path, (await GitAsync(project, ["show", $"{commit}:{path}"], null, token)).Output));
        return files;
    }

    /// <summary>
    /// The node packages in <c>.gears/nodes</c> at <paramref name="commit"/>: each file's path and
    /// git blob id, which changes exactly when its content does.
    /// </summary>
    public async Task<IReadOnlyList<(string Path, string Blob)>> NodePackagesAtAsync(GearsProject project, string commit, CancellationToken token = default)
        => [.. (await GitAsync(project, ["ls-tree", "-r", commit, "--", NodePackageFile.Folder], null, token)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('\t', 2))
            .Where(parts => parts.Length == 2 && parts[1].EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) && parts[0].Split(' ') is [_, "blob", _])
            .Select(parts => (parts[1], parts[0].Split(' ')[2]))];

    /// <summary>
    /// A file's bytes at <paramref name="commit"/> (images, say, which <see cref="ReadFilesAtAsync"/>
    /// would mangle as text); <see langword="null"/> when it isn't there.
    /// </summary>
    public async Task<byte[]?> ReadBytesAtAsync(GearsProject project, string commit, string path, CancellationToken token = default)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Options.Git)
        {
            WorkingDirectory = Root(project),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "cat-file", "blob", $"{commit}:{path}" })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)
            ?? throw new GearsException(GearsError.Conflict, "git could not start.");
        using var bytes = new MemoryStream();
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.StandardOutput.BaseStream.CopyToAsync(bytes, token);
        await process.WaitForExitAsync(token);
        await errors;
        return process.ExitCode == 0 ? bytes.ToArray() : null;
    }

    /// <summary>The paths that differ between two commits, relative to the repository.</summary>
    public async Task<IReadOnlyList<string>> ChangedFilesAsync(GearsProject project, string from, string to, CancellationToken token = default)
        => (await GitAsync(project, ["diff", "--name-only", from, to], null, token)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Writes a bundle of <c>main</c> to <paramref name="file"/>: everything, or only the commits
    /// after <paramref name="since"/>. Returns <see langword="false"/> when there's nothing after it.
    /// </summary>
    public async Task<bool> CreateBundleAsync(GearsProject project, string file, string? since, CancellationToken token = default)
    {
        var head = await HeadAsync(project, token);
        if (since == head)
            return false;
        // A base the server doesn't have (or isn't in main's history) gets the full history.
        var range = since is not null && await IsAncestorAsync(project, since, head, token) ? $"{since}..main" : "main";
        await GitAsync(project, ["bundle", "create", "-q", file, range], null, token);
        return true;
    }

    /// <summary>
    /// Fetches the <c>HEAD</c> of a pushed bundle into <c>refs/gears/incoming</c> and returns its
    /// commit. The bundle must build on commits the repository has.
    /// </summary>
    /// <exception cref="GearsException">The bundle is invalid or doesn't apply.</exception>
    public async Task<string> FetchBundleAsync(GearsProject project, string file, CancellationToken token = default)
    {
        var verify = await ProcessRunner.RunAsync(Options.Git, ["bundle", "verify", "-q", file], Root(project), null, Options.CommandTimeout, null, token);
        if (!verify.Succeeded)
            throw new GearsException(GearsError.Validation, $"The pushed bundle doesn't apply to this repository: {verify.Output.Trim()} Pull, then push again.");
        await GitAsync(project, ["fetch", "-q", file, "+HEAD:refs/gears/incoming"], null, token);
        return (await GitAsync(project, ["rev-parse", "refs/gears/incoming"], null, token)).Output.Trim();
    }

    /// <summary>Whether <paramref name="ancestor"/> is in <paramref name="commit"/>'s history.</summary>
    public async Task<bool> IsAncestorAsync(GearsProject project, string ancestor, string commit, CancellationToken token = default)
        => (await ProcessRunner.RunAsync(Options.Git, ["merge-base", "--is-ancestor", ancestor, commit], Root(project), null, Options.CommandTimeout, null, token)).Succeeded;

    /// <summary>Moves <c>main</c> and the working copy forward to <paramref name="commit"/>.</summary>
    public Task FastForwardAsync(GearsProject project, string commit, CancellationToken token = default)
        => GitAsync(project, ["merge", "-q", "--ff-only", commit], null, token);

    /// <summary>The generated model files in the working copy (<c>Models/Generated/**/*.g.cs</c>), with paths relative to it.</summary>
    public IReadOnlyList<CodeSourceFile> GeneratedSources(GearsProject project)
    {
        var folder = Path.Combine(ModelsFolder(project), "Models", "Generated");
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.g.cs", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(f => new CodeSourceFile(Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllText(f)))];
    }

    /// <summary>The recent commits: id, author, date and subject.</summary>
    public Task<IReadOnlyList<(string Commit, string Author, DateTimeOffset Date, string Subject)>> LogAsync(GearsProject project, int count, CancellationToken token = default)
        => LogAsync(project, null, "HEAD", count, token);

    /// <summary>
    /// The commits up to <paramref name="to"/>, newest first: those after <paramref name="from"/>,
    /// or all of them when it's <see langword="null"/>.
    /// </summary>
    public async Task<IReadOnlyList<(string Commit, string Author, DateTimeOffset Date, string Subject)>> LogAsync(
        GearsProject project, string? from, string to, int count, CancellationToken token = default)
    {
        var range = from is null ? to : $"{from}..{to}";
        var output = (await GitAsync(project, ["log", $"-{count}", "--format=%H%x1f%an%x1f%aI%x1f%s", range], null, token)).Output;
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\x1f'))
            .Where(parts => parts.Length == 4)
            .Select(parts => (parts[0], parts[1], DateTimeOffset.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture), parts[3]))];
    }

    private Task<ProcessResult> GitAsync(GearsProject project, string[] args, Action<string>? log, CancellationToken token)
        => GitAsync(Root(project), args, log, token);

    private async Task<ProcessResult> GitAsync(string folder, string[] args, Action<string>? log, CancellationToken token)
    {
        var result = await ProcessRunner.RunAsync(Options.Git, args, folder, null, Options.CommandTimeout, log, token);
        if (!result.Succeeded)
            throw new GearsException(GearsError.Conflict, $"git {args[0]} failed: {result.Output.Trim()}");
        return result;
    }

    // A build, test or pack uses at most BuildCpuCount MSBuild workers, and leaves none running
    // after it: several projects' builds at once (or a test run's) mustn't take the machine.
    private Task<ProcessResult> DotnetAsync(string folder, string[] args, IReadOnlyDictionary<string, string?>? environment, Action<string>? log, CancellationToken token)
    {
        if (args is ["build" or "test" or "pack" or "publish" or "restore", ..])
        {
            List<string> limited = [.. args];
            if (!args.Any(a => a.StartsWith("-nodeReuse", StringComparison.OrdinalIgnoreCase)))
                limited.Add("-nodeReuse:false");
            if (Options.BuildCpuCount > 0 && !args.Any(a => a.StartsWith("-m:", StringComparison.OrdinalIgnoreCase) || a.StartsWith("-maxCpuCount", StringComparison.OrdinalIgnoreCase)))
                limited.Add($"-maxCpuCount:{Options.BuildCpuCount}");
            args = [.. limited];
            environment = new Dictionary<string, string?>(environment ?? new Dictionary<string, string?>()) { ["MSBUILDDISABLENODEREUSE"] = "1" };
        }
        return ProcessRunner.RunAsync(Options.Dotnet, args, folder, environment, Options.CommandTimeout, log, token);
    }

    /// <summary>
    /// Publishes the project in <paramref name="folder"/> (an installed connector's host, Connectors
    /// C5) into <paramref name="output"/> for <paramref name="runtime"/>, framework-dependent, with
    /// the limits a build has.
    /// </summary>
    public Task<ProcessResult> PublishAsync(string folder, string output, string runtime, Action<string>? log, CancellationToken token = default)
        => DotnetAsync(folder, ["publish", "-c", "Release", "-o", output, "-r", runtime, "--self-contained", "false", "-nologo",
            "-p:GenerateDocumentationFile=false"], null, log, token);

    /// <summary>The Ternary.Gears.Core version generated Workers use (the Ternary.Data version).</summary>
    public string CoreVersion() => TernaryDataVersion();

    /// <summary>The feed generated projects take <c>Ternary.*</c> packages from, as their <c>nuget.config</c> has it.</summary>
    public string PackageFeed() => Feed();

    /// <summary>The feed for generated <c>nuget.config</c> files: a folder as an absolute path with forward slashes.</summary>
    private string Feed()
        => Uri.TryCreate(Options.PackageFeed, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? Options.PackageFeed
            : Path.GetFullPath(Options.PackageFeed).Replace('\\', '/');

    /// <summary>The script that builds the project on its own (Project-Build-Plan decision 7), as the template has it.</summary>
    public const string BuildScript = "build/build-script.ps1";

    private (string File, DateTime Written)? _checkedFeed;

    /// <summary>
    /// Checks that the package feed's <c>Ternary.Gears.Core</c> (at the version projects get) has
    /// what the files Gears writes need (<see cref="TemplateContract"/>), before Gears writes them
    /// into a project (Project-Build-Plan step 4b). A feed on a server (http) isn't checked.
    /// </summary>
    /// <exception cref="GearsException">The feed has no Core at that version, or an older one: it says to pack again.</exception>
    public void CheckFeed()
    {
        if (Uri.TryCreate(Options.PackageFeed, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return;
        var folder = Path.GetFullPath(Options.PackageFeed);
        var version = TernaryDataVersion();
        // Projects take every Ternary.* package from this feed (their nuget.config), so Ternary.Data
        // has to be in it too. NuGet names packages it downloads in lower case: either is found.
        if (FeedPackage(folder, "Ternary.Data.Core", version) is null)
            throw new GearsException(GearsError.Conflict,
                $"The package feed ({folder}) has no Ternary.Data.Core {version}, the Ternary.Data version this Gears writes into projects. Run build/pack-local.ps1 (or update the feed), then try again.");
        var file = FeedPackage(folder, "Ternary.Gears.Core", version)
            ?? throw new GearsException(GearsError.Conflict,
                $"The package feed ({folder}) has Ternary.Data {version} but no Ternary.Gears.Core at that version, which the project's Worker needs. Run build/pack-local.ps1 (or update the feed), then try again.");
        var written = File.GetLastWriteTimeUtc(file);
        if (_checkedFeed is { } done && done.File == file && done.Written == written)
            return;
        var contract = TemplateContract.Of(file) ?? 0;
        if (contract < TemplateContract.Current)
            throw new GearsException(GearsError.Conflict,
                $"The package feed's Ternary.Gears.Core {version} is older than this Gears: the files Gears writes into projects need its template contract {TemplateContract.Current}, and the package has {contract}. Run build/pack-local.ps1 (or update the feed), then try again.");
        _checkedFeed = (file, written);
    }

    /// <summary>A package's file in a folder feed, whatever the case of its name; null when it isn't there.</summary>
    private static string? FeedPackage(string folder, string id, string version)
    {
        var name = $"{id}.{version}.nupkg";
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.nupkg").FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>
    /// The Ternary.Data version the project pins (its <c>Directory.Packages.props</c>), and the one this
    /// Gears writes into projects, which Update Development brings it to (Project-Dashboard-Plan step 4).
    /// Null when it isn't known: no repository or pin yet, or no package feed set.
    /// </summary>
    public (string? Pinned, string? Shipped) TernaryDataVersions(GearsProject project)
    {
        var file = Path.Combine(Root(project), "Directory.Packages.props");
        var pinned = Exists(project) && File.Exists(file) && CorePackageVersion().Match(File.ReadAllText(file)) is { Success: true } match
            ? match.Groups[1].Value
            : null;
        string? shipped;
        try { shipped = TernaryDataVersion(); }
        catch (GearsException) { shipped = null; }
        return (pinned, shipped);
    }

    /// <summary>
    /// The Ternary.Data version this Gears was built with (<c>TernaryDataVersion</c> in Gears'
    /// <c>Directory.Packages.props</c>), which generated projects get unless
    /// <see cref="WorkspaceOptions.TernaryDataVersion"/> says otherwise.
    /// </summary>
    public static string? BuiltTernaryDataVersion { get; } = typeof(ProjectWorkspace).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "TernaryDataVersion")?.Value is { Length: > 0 } built ? built : null;

    /// <summary>The configured version, else the one this Gears was built with: it changes only with Gears.</summary>
    private string TernaryDataVersion()
        => !string.IsNullOrWhiteSpace(Options.TernaryDataVersion) ? Options.TernaryDataVersion.Trim()
            : BuiltTernaryDataVersion
              ?? throw new GearsException(GearsError.Conflict, "This Gears was built without a Ternary.Data version (TernaryDataVersion in Directory.Packages.props). Set Gears:Workspaces:TernaryDataVersion.");
}
