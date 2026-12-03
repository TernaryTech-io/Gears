using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>
/// A project's model library compiled on the server: its record interfaces (the Project Database's
/// categories and the Database Data Sources'), and how to register the Database Data Sources (the
/// Worker's <c>GearsWorkDatabases</c>, compiled with it).
/// </summary>
public sealed class CompiledModels
{
    internal CompiledModels(Assembly assembly, CSharpCompilation compilation, Action<IServiceCollection, IConfiguration> registerDatabases,
        Action<IServiceCollection, IConfiguration> registerProjectDatabase, Action<IServiceCollection, IConfiguration> registerWorkStore)
    {
        RegisterWorkStore = registerWorkStore;
        Assembly = assembly;
        Compilation = compilation;
        RegisterDatabases = registerDatabases;
        RegisterProjectDatabase = registerProjectDatabase;
        var library = assembly.GetTypes().FirstOrDefault(t => t.Name == "ModelLibrary");
        Categories = Read(library, "Categories");
        Databases = Read(library, "Databases");
    }

    public Assembly Assembly { get; }

    /// <summary>What it was compiled from: the Code nodes are checked against it (<see cref="Pipelines.Standard.CodeNodes.Check"/>).</summary>
    public CSharpCompilation Compilation { get; }

    /// <summary>The Project Database's record interfaces (<c>ModelLibrary.Categories</c>).</summary>
    public IReadOnlyList<Type> Categories { get; }

    /// <summary>The Database Data Sources' record interfaces (<c>ModelLibrary.Databases</c>).</summary>
    public IReadOnlyList<Type> Databases { get; }

    /// <summary>Registers the Database Data Sources whose connection strings <c>TernaryData:DataSources:{Name}</c> gives.</summary>
    public Action<IServiceCollection, IConfiguration> RegisterDatabases { get; }

    /// <summary>
    /// Registers the Project Database's categories on <c>TernaryData:DataSources:Database</c>, as an
    /// existing database: nothing is migrated, created or dropped (Gears applies the migrations
    /// when it builds the environment).
    /// </summary>
    public Action<IServiceCollection, IConfiguration> RegisterProjectDatabase { get; }

    /// <summary>
    /// Registers the work tables' store (<see cref="Pipelines.IWorkStore"/>) on
    /// <c>TernaryData:DataSources:Database</c>, as the Worker does (<c>GearsWork.AddGearsWork</c>).
    /// </summary>
    public Action<IServiceCollection, IConfiguration> RegisterWorkStore { get; }

    private static IReadOnlyList<Type> Read(Type? library, string property)
        => library?.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IReadOnlyList<Type> ?? [];
}

/// <summary>
/// Compiles a project's Models project (Gears' generated classes and the developer's own partial
/// classes) in memory, as the Worker builds it, so the server can run the standard node types
/// with the same classes: Map's types, Validate's rules, the extract nodes' copies. Each project's
/// library is kept, in a collectible context, until its source changes.
/// </summary>
public sealed class ModelLibraries(ProjectWorkspace workspace, ILogger<ModelLibraries> log)
{
    private sealed record Entry(string Hash, CompiledModels Models, AssemblyLoadContext Context);

    private readonly ConcurrentDictionary<string, Entry> _libraries = new();
    private readonly SemaphoreSlim _compiling = new(1, 1);

    /// <summary>The Models project's folder in a working copy.</summary>
    public static string Folder(string root, string rootNamespace) => Path.Combine(root, "src", $"{rootNamespace}.Models");

    /// <summary>
    /// The project's models as Development's working copy has them, compiled (or as they were
    /// last compiled, when the source hasn't changed).
    /// </summary>
    /// <exception cref="GearsException">The project has no Models project, or it doesn't compile here.</exception>
    public async Task<CompiledModels> GetAsync(GearsProject project, CancellationToken token = default)
    {
        var root = workspace.Root(project);
        var folder = Folder(root, project.RootNamespace);
        if (!Directory.Exists(folder))
            throw new GearsException(GearsError.Conflict, "The project has no models yet. Save its model first.");
        var sources = Sources(folder, root, project.RootNamespace, project.Provider);
        sources.AddRange(WorkSources(project));
        return await CompiledAsync(project, project.Slug, Hash(sources), () => Task.FromResult(sources), token);
    }

    /// <summary>
    /// Compiles Development's models in the background when the project has workflows, so the
    /// first web hook after a model change (or a workflow's save) doesn't wait for the compiler.
    /// Nothing happens when they're compiled already; a failure is only logged (the run reports it).
    /// </summary>
    public void Warm(GearsProject project)
    {
        var folder = Path.Combine(workspace.Root(project), WorkflowService.WorkflowsFolder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.json").Any())
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await GetAsync(project);
            }
            catch (Exception e)
            {
                log.LogDebug(e, "{Project}'s models weren't compiled ahead of its workflows.", project.Slug);
            }
        });
    }

    /// <summary>
    /// Compiles the models at <paramref name="commit"/> for <paramref name="environment"/> in the
    /// background when that commit has workflows: what a promotion does, so the environment's first
    /// web hook doesn't spend its 30 seconds waiting for the compiler. A failure is only logged.
    /// </summary>
    public void WarmAt(GearsProject project, EnvironmentSlug environment, string commit)
        => _ = Task.Run(async () =>
        {
            try
            {
                if ((await workspace.ReadFilesAtAsync(project, commit, WorkflowService.WorkflowsFolder)).Any(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
                    await GetAtAsync(project, environment, commit);
            }
            catch (Exception e)
            {
                log.LogDebug(e, "{Project}'s models at {Commit} weren't compiled ahead of its workflows.", project.Slug, commit);
            }
        });

    /// <summary>
    /// The project's models as they were at <paramref name="commit"/> (another environment's), for
    /// that environment: compiled once per commit.
    /// </summary>
    /// <exception cref="GearsException">The commit has no Models project, or it doesn't compile here.</exception>
    public Task<CompiledModels> GetAtAsync(GearsProject project, EnvironmentSlug environment, string commit, CancellationToken token = default)
        => CompiledAsync(project, $"{project.Slug}@{environment.Value}", commit, async () =>
        {
            var models = (await workspace.ReadFilesAtAsync(project, commit, $"src/{project.RootNamespace}.Models", token))
                .Where(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    && !f.Path.Split('/').Any(part => part is "bin" or "obj"))
                .OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
            if (models.Count == 0)
                throw new GearsException(GearsError.Conflict, $"The project has no models at {commit[..Math.Min(7, commit.Length)]}.");
            var gears = await workspace.ReadFilesAtAsync(project, commit, ".gears", token);
            var definitions = Pipelines.Data.GearsDefinitions.From(name => gears.FirstOrDefault(f => f.Path == $".gears/{name}").Text);
            return [.. models, .. WorkSources(project), ("GearsWorkDatabases.cs", DatabaseCode.WorkerRegistration(project.RootNamespace, definitions.DataSources)),
                ("GearsServerDatabases.cs", ProjectRegistration(project.RootNamespace, project.Provider))];
        }, token);

    private async Task<CompiledModels> CompiledAsync(GearsProject project, string key, string hash, Func<Task<List<(string Path, string Text)>>> sources,
        CancellationToken token)
    {
        if (_libraries.TryGetValue(key, out var known) && known.Hash == hash)
            return known.Models;
        await _compiling.WaitAsync(token);
        try
        {
            if (_libraries.TryGetValue(key, out known) && known.Hash == hash)
                return known.Models;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var (models, context) = Compile($"{project.RootNamespace}.Models", await sources(), project.RootNamespace);
            log.LogInformation("Compiled {Library}'s models for the server in {Elapsed} ms.", key,
                (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (_libraries.TryGetValue(key, out var old))
                old.Context.Unload();
            _libraries[key] = new Entry(hash, models, context);
            return models;
        }
        finally
        {
            _compiling.Release();
        }
    }

    /// <summary>Forgets a project's library (it was deleted).</summary>
    public void Forget(GearsProject project)
    {
        foreach (var key in _libraries.Keys.Where(k => k == project.Slug || k.StartsWith(project.Slug + "@", StringComparison.Ordinal)).ToList())
            if (_libraries.TryRemove(key, out var old))
                old.Context.Unload();
    }

    /// <summary>
    /// The Models project's C# files (not its build output), and the Worker's database registrations
    /// as Gears writes them from <c>.gears/datasources.json</c>.
    /// </summary>
    private static List<(string Path, string Text)> Sources(string folder, string root, string rootNamespace, Ternary.Data.DataSourceProvider provider)
    {
        var files = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal)
            .Select(f => (Path.GetRelativePath(root, f), File.ReadAllText(f)))
            .ToList();
        var definitions = Pipelines.Data.GearsDefinitions.Load(Path.Combine(root, ".gears"));
        files.Add(("GearsWorkDatabases.cs", DatabaseCode.WorkerRegistration(rootNamespace, definitions.DataSources)));
        files.Add(("GearsServerDatabases.cs", ProjectRegistration(rootNamespace, provider)));
        return files;
    }

    private static readonly ConcurrentDictionary<(string, Ternary.Data.DataSourceProvider), (string Path, string Text)[]> Work = new();

    /// <summary>
    /// The Worker's work tables (the template's <c>GearsWork.cs</c> and its data source), so the
    /// server can read and change an environment's runs (decision 34).
    /// </summary>
    private (string Path, string Text)[] WorkSources(GearsProject project)
        => Work.GetOrAdd((project.RootNamespace, project.Provider), key => [
            ("GearsWork.cs", Workspaces.TemplateEngine.Render(Path.Combine(workspace.TemplatesPath, "gears-solution"), "src/GearsApp.Worker/GearsWork.cs",
                key.Item1, new Dictionary<string, string> { ["provider"] = key.Item2.ToString() })),
            (WorkerProject.DataFile, WorkerProject.DataClasses(key.Item1, key.Item2))]);

    /// <summary>The Project Database's registration for the server: its categories on an existing database.</summary>
    private static string ProjectRegistration(string rootNamespace, Ternary.Data.DataSourceProvider provider) => $$"""
        using Ternary.Data;
        using Ternary.Data.{{provider}};
        using {{rootNamespace}}.Models;

        namespace {{rootNamespace}}.Worker;

        internal static class GearsServerDatabases
        {
            public static void Register(IServiceCollection services, IConfiguration configuration)
            {
                foreach (var category in ModelLibrary.Categories)
                {
                    var settings = ModelLibrary.Settings(configuration, category);
                    settings.Mode = DataSourceMode.ExistingDatabase;
                    settings.Protection.NeverDeleteDatabase = true;
                    settings.Migrations.Enabled = false;
                    services.Use{{provider}}DataSource(category, settings);
                }
            }
        }
        """;


    private static string Hash(List<(string Path, string Text)> sources)
    {
        using var sha = SHA256.Create();
        foreach (var (path, text) in sources)
        {
            var bytes = Encoding.UTF8.GetBytes($"{path}\n{text}\n");
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    // What the Models and Worker projects' SDKs give every file (ImplicitUsings).
    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;
        """;

    private static (CompiledModels Models, AssemblyLoadContext Context) Compile(string name, List<(string Path, string Text)> sources, string rootNamespace)
    {
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s.Text, options, s.Path))
            .Append(CSharpSyntaxTree.ParseText(GlobalUsings, options, "GlobalUsings.g.cs"));
        var compilation = CSharpCompilation.Create(name, trees, References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                // Generated model properties are set by Ternary.Data, not constructors (as the template's props say).
                specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic> { ["CS8618"] = ReportDiagnostic.Suppress }));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        if (!emitted.Success)
        {
            var errors = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)
                .Select(d => $"{d.Location.GetLineSpan().Path}({d.Location.GetLineSpan().StartLinePosition.Line + 1}): {d.GetMessage()}");
            throw new GearsException(GearsError.Validation, $"The models don't compile on the server: {string.Join(" ", errors)}");
        }
        image.Position = 0;
        var context = new AssemblyLoadContext($"gears-models:{name}", isCollectible: true);
        var assembly = context.LoadFromStream(image);
        var register = assembly.GetType($"{rootNamespace}.Worker.GearsWorkDatabases")?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static);
        var project = assembly.GetType($"{rootNamespace}.Worker.GearsServerDatabases")?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static);
        var work = assembly.GetType($"{rootNamespace}.Worker.GearsWork")?.GetMethod("AddGearsWork", BindingFlags.Public | BindingFlags.Static);
        return (new CompiledModels(assembly, compilation, (services, configuration) => Invoke(register, services, configuration),
            (services, configuration) => Invoke(project, services, configuration), (services, configuration) => Invoke(work, services, configuration)), context);
    }

    private static void Invoke(MethodInfo? register, IServiceCollection services, IConfiguration configuration)
    {
        try
        {
            register?.Invoke(null, [services, configuration]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
        }
    }

    // What the server runs with: the framework and the packages (Ternary.Data and its providers),
    // which are what the Models project references.
    private static readonly Lazy<IReadOnlyList<MetadataReference>> Shared = new(() =>
        [.. ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => a.Location))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(File.Exists)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))]);

    private static IReadOnlyList<MetadataReference> References() => Shared.Value;
}
