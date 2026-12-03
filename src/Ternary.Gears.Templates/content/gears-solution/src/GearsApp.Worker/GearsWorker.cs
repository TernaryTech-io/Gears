using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
// Only ModelLibrary from the models: importing their namespace would let a model's name (Task, say) clash with a framework type.
using ModelLibrary = GearsApp.Models.ModelLibrary;
using Ternary.Data;
using Ternary.Data.GearsProvider;
using Ternary.Gears.Integrations;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace GearsApp.Worker;

/// <summary>
/// The worker host: the project's models, the work queue and the pipelines it was built with
/// (<c>pipelines/*.json</c> beside it, from <c>.gears/pipelines</c>), run by workers. Without a
/// command it runs as a service. The commands Gears runs, each printing one JSON object:
/// <list type="bullet">
/// <item><c>gears-work describe</c>: the node types and each pipeline's checks. Needs no database.</item>
/// <item><c>gears-work start &lt;pipeline&gt; [--node id] [--values json] [--source Type:Id] [--rows-file path [--rows-model Model]]</c>: starts a run with one item, or one per row of the file's JSON array (a page action's rows, each over the values; with a model, each row's Id is its source record).</item>
/// <item><c>gears-work add &lt;pipeline&gt; [--node id] [--values json] [--source Type:Id]</c>: adds an item to the pipeline's queue.</item>
/// <item><c>gears-work status &lt;run&gt;</c>: a run's status and its counts by node and field.</item>
/// <item><c>gears-work drain</c>: runs every worker until there's nothing to do.</item>
/// <item><c>gears-work test-credential &lt;shape&gt; &lt;name&gt;</c>: tests a Vault credential with its integration's test.</item>
/// <item><c>gears-work options &lt;source&gt; [--settings json] [--filter text] [--cursor c]</c>: a page of an integration's options, for a picker.</item>
/// </list>
/// </summary>
/// <remarks>
/// Which pools it runs: started with <c>--worker-id {id}</c> (Project-Build-Plan step 5), the
/// ones that Worker lists in the environment's database, with its settings for each. Otherwise
/// <c>Gears:Workers</c> names them (comma separated; every pool the pipelines use, by default),
/// and <c>Gears:WorkerSettings:{name}</c> sets one's <see cref="WorkerSettings"/>. Gears owns
/// this file: it's brought up to the current template when the project's files are refreshed.
/// </remarks>
public static class GearsWorker
{
    public const string Command = "gears-work";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static async Task<int> RunAsync(string[] args, Action<IServiceCollection>? configure = null)
    {
        var command = args.Length > 1 && args[0] == Command ? args[1] : null;
        var pipelines = LoadPipelines(out var unreadable);
        var types = NodeTypeRegistry.FromAssemblies([.. NodeAssemblies()]);
        if (command == "describe")
            return Write(Describe(types, pipelines, unreadable));

        // The command's own arguments aren't configuration.
        var builder = Host.CreateApplicationBuilder(command is null ? args : []);
        // The workers poll the work tables: EF's commands would fill the log.
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        foreach (var category in ModelLibrary.Categories)
            builder.Services.UseGearsProviderDataSource(category, ModelLibrary.Settings(builder.Configuration, category));
        // The Database Data Sources, on their own connections (GearsWorkDatabases.cs, written by Gears).
        GearsWorkDatabases.Register(builder.Services, builder.Configuration);
        builder.Services.AddGearsWork(builder.Configuration);
        // The environment's vault: secrets and credentials for node types (GearsVault.cs).
        builder.Services.AddGearsVault(builder.Configuration);
        // What the built-in node types read: the definitions beside the build, and the models by name.
        var definitions = GearsDefinitions.LoadBesideApp();
        builder.Services.AddSingleton(definitions);
        builder.Services.AddSingleton(sp => GearsModels.Of(sp, [.. ModelLibrary.Categories, .. ModelLibrary.Databases], definitions));
        // The environment's File Storage: the Project Database's file store, beside the models' category.
        if (ModelLibrary.Categories.FirstOrDefault() is { } filesCategory)
        {
            var filesProvider = ModelLibrary.Settings(builder.Configuration, filesCategory).Provider;
            builder.Services.AddSingleton(sp => new FileStoreFiles(sp, filesCategory, filesProvider));
            builder.Services.AddSingleton<IGearsFiles>(sp => sp.GetRequiredService<FileStoreFiles>());
            // Its storages (.gears/storage.json, built with the Worker), each where the vault says, for the Storage nodes.
            builder.Services.AddSingleton<IGearsStorages>(sp => DefinedStorages.FromBuild(sp, sp.GetRequiredService<FileStoreFiles>().OpenStore,
                IntegrationRegistry.FromAssemblies([.. NodeAssemblies()])));
        }
        // The node packages' own services (IGearsNodeServices), then the developer's.
        foreach (var setup in NodeServices(types))
            setup.Register(builder.Services, builder.Configuration);
        configure?.Invoke(builder.Services);
        var usable = pipelines.Where(p => !PipelineChecks.Check(p, types).Any(i => i.Severity == IssueSeverity.Error)).ToList();
        builder.Services.AddSingleton(sp => new PipelineRuntime(sp.GetRequiredService<IWorkStore>(), types, usable, sp, sp.GetRequiredService<ILoggerFactory>()));
        // The Code nodes' classes, which Gears generates into CodeNodes from the pipelines.
        builder.Services.AddSingleton(CodeBodies.FromAssemblies([.. NodeAssemblies()]));
        // The Add to pipeline node adds to this host's own pipelines.
        builder.Services.AddSingleton<IGearsPipelines>(sp => new RuntimePipelines(sp.GetRequiredService<PipelineRuntime>()));
        var workers = Workers(builder.Configuration, usable);
        // Started with --worker-id (Project-Build-Plan step 5): the pools and settings are that
        // Worker's, read from the environment's database once the host is up.
        var workerId = builder.Configuration["worker-id"] ?? builder.Configuration["Gears:WorkerId"];
        if (command is null)
            builder.Services.AddSingleton<IHostedService>(sp => new WorkerGroup(sp.GetRequiredService<PipelineRuntime>(), workerId, workers,
                [.. usable.SelectMany(p => p.Nodes).Select(n => n.Worker)], sp.GetRequiredService<ILogger<PipelineRuntime>>()));

        using var host = builder.Build();
        host.Services.GetRequiredService<WorkTables>().EnsureCreated();
        var runtime = host.Services.GetRequiredService<PipelineRuntime>();
        switch (command)
        {
            case null:
                foreach (var pipeline in pipelines.Except(usable))
                    host.Services.GetRequiredService<ILogger<PipelineRuntime>>().LogError("The pipeline {Pipeline} has errors, so it doesn't run; gears-work describe lists them.", pipeline.Name);
                await host.RunAsync();
                return 0;
            case "start":
                return Write(await StartAsync(runtime, args));
            case "add":
                return Write(await AddAsync(runtime, args));
            case "status":
                return Write(await StatusAsync(runtime.Store, args));
            case "drain":
                return Write(await DrainAsync(runtime, workers));
            // A project's own integrations, for the Studio: a credential's Test, a picker's options, a storage's Test and Create.
            case string integration when IntegrationCommands.Handles(integration):
                var result = await IntegrationCommands.RunAsync(integration, args, IntegrationRegistry.FromAssemblies([.. NodeAssemblies()]), host.Services);
                return Write(result, result.ContainsKey("error") ? 1 : 0);
            default:
                return Write(new JsonObject { ["error"] = $"There's no gears-work command {command}: use describe, start, add, status, drain, test-credential, options, test-storage or create-storage." }, 2);
        }
    }

    /// <summary>The pipelines beside the host, and any it couldn't read.</summary>
    private static List<PipelineDefinition> LoadPipelines(out List<(string File, string Error)> unreadable)
    {
        unreadable = [];
        var folder = Path.Combine(AppContext.BaseDirectory, "pipelines");
        var pipelines = new List<PipelineDefinition>();
        if (!Directory.Exists(folder))
            return pipelines;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order())
        {
            try { pipelines.Add(PipelineDefinition.Parse(File.ReadAllText(file))); }
            catch (JsonException ex) { unreadable.Add((Path.GetFileName(file), ex.Message)); }
        }
        return pipelines;
    }

    /// <summary>This project, the engine (Ternary.Gears.Core) and the packages beside it that use it: where node types are.</summary>
    private static IEnumerable<Assembly> NodeAssemblies()
    {
        var self = Assembly.GetEntryAssembly() ?? typeof(GearsWorker).Assembly;
        yield return self;
        // The standard nodes (Data Source, Conversion, Map…) are the engine's own (Ternary.Gears.Core).
        yield return typeof(PipelineRuntime).Assembly;
        var runtime = typeof(PipelineRuntime).Assembly.GetName().Name;
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
        {
            Assembly assembly;
            try
            {
                var name = AssemblyName.GetAssemblyName(file);
                if (name.Name == self.GetName().Name || name.Name == runtime)
                    continue;
                assembly = Assembly.Load(name);
                if (!assembly.GetReferencedAssemblies().Any(r => r.Name == runtime))
                    continue;
            }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException or FileNotFoundException)
            {
                continue;
            }
            yield return assembly;
        }
    }

    /// <summary>Each public <see cref="IGearsNodeServices"/> in the assemblies with node types (not the engine's).</summary>
    private static IEnumerable<IGearsNodeServices> NodeServices(NodeTypeRegistry types)
        => types.Types.Select(t => t.Type.Assembly).Distinct().Where(a => a != typeof(PipelineRuntime).Assembly)
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IGearsNodeServices).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (IGearsNodeServices)Activator.CreateInstance(t)!);

    /// <summary>The workers this instance runs: <c>Gears:Workers</c>, or every worker the pipelines name.</summary>
    private static List<WorkerSettings> Workers(IConfiguration configuration, IReadOnlyList<PipelineDefinition> pipelines)
    {
        var names = configuration["Gears:Workers"] is { Length: > 0 } list
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : pipelines.SelectMany(p => p.Nodes).Select(n => n.Worker).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return [.. names.Select(name =>
        {
            var settings = new WorkerSettings { Name = name };
            configuration.GetSection($"Gears:WorkerSettings:{name}").Bind(settings);
            settings.Name = name;
            return settings;
        })];
    }

    private static JsonObject Describe(NodeTypeRegistry types, List<PipelineDefinition> pipelines, List<(string File, string Error)> unreadable)
    {
        var result = new JsonObject
        {
            ["nodeTypes"] = new JsonArray([.. types.Types.OrderBy(t => t.Key).Select(t => (JsonNode)new JsonObject
            {
                ["key"] = t.Key,
                ["name"] = t.Name,
                ["category"] = t.Category,
                ["description"] = t.Description,
                ["gather"] = t.Gather.ToString(),
                ["changesShape"] = t.ChangesShape,
                ["outputs"] = new JsonArray([.. t.Outputs.Select(o => (JsonNode)o)]),
                ["settings"] = JsonSerializer.SerializeToNode(t.Settings, Json),
                ["assembly"] = t.Type.Assembly.GetName().Name,
                ["outputsFrom"] = t.OutputsFrom,
                ["kind"] = t.Kind.ToString(),
                ["integration"] = t.Integration
            })]),
            // The integrations among the node projects and packages: their credentials, storages and options.
            ["integrations"] = JsonSerializer.SerializeToNode(IntegrationCatalog.Describe(IntegrationRegistry.FromAssemblies([.. NodeAssemblies()])), Json),
            ["pipelines"] = new JsonArray([.. pipelines.Select(p => (JsonNode)new JsonObject
            {
                ["name"] = p.Name,
                ["issues"] = JsonSerializer.SerializeToNode(PipelineChecks.Check(p, types), Json)
            })]),
            ["unreadable"] = new JsonArray([.. unreadable.Select(u => (JsonNode)new JsonObject { ["file"] = u.File, ["error"] = u.Error })])
        };
        return result;
    }

    private static async Task<JsonObject> StartAsync(PipelineRuntime runtime, string[] args)
    {
        if (args.Length < 3)
            return new JsonObject { ["error"] = "Name the pipeline: gears-work start <pipeline>." };
        var values = Option(args, "--values") is { } json ? JsonNode.Parse(json) as JsonObject ?? [] : [];
        SourceRef? source = Option(args, "--source") is { } text && text.Split(':', 2) is [var type, var id] ? new SourceRef(type, id) : null;
        List<WorkSeed> seeds = [new WorkSeed(WorkState.Of(values), source, Option(args, "--node"))];
        if (Option(args, "--rows-file") is { } file)
        {
            if (JsonNode.Parse(await File.ReadAllTextAsync(file)) is not JsonArray rows || rows.Count == 0)
                return new JsonObject { ["error"] = "There are no rows to start the run with." };
            var model = Option(args, "--rows-model");
            seeds = [.. rows.OfType<JsonObject>().Select(row =>
            {
                var state = (JsonObject)values.DeepClone();
                foreach (var (name, value) in row)
                    state[name] = value?.DeepClone();
                var id = row.FirstOrDefault(p => string.Equals(p.Key, "id", StringComparison.OrdinalIgnoreCase)).Value?.ToString();
                return new WorkSeed(WorkState.Of(state), model is not null && id is not null ? new SourceRef(model, id) : source, Option(args, "--node"));
            })];
        }
        try
        {
            var run = await runtime.StartAsync(args[2], seeds, Option(args, "--by") ?? "gears-work");
            return new JsonObject { ["runId"] = run.Id.ToString(), ["pipeline"] = run.Pipeline };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
        {
            // No such pipeline (or one with errors, which doesn't run), or no such entry node.
            return new JsonObject { ["error"] = ex.Message };
        }
    }

    /// <summary><c>add &lt;pipeline&gt;</c>: an item added to the pipeline's queue (its run of added items).</summary>
    private static async Task<JsonObject> AddAsync(PipelineRuntime runtime, string[] args)
    {
        if (args.Length < 3)
            return new JsonObject { ["error"] = "Name the pipeline: gears-work add <pipeline>." };
        var values = Option(args, "--values") is { } json ? JsonNode.Parse(json) as JsonObject ?? [] : [];
        SourceRef? source = Option(args, "--source") is { } text && text.Split(':', 2) is [var type, var id] ? new SourceRef(type, id) : null;
        try
        {
            var run = await runtime.AddAsync(args[2], [new WorkSeed(WorkState.Of(values), source, Option(args, "--node"))]);
            return new JsonObject { ["runId"] = run.Id.ToString(), ["pipeline"] = run.Pipeline };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
        {
            return new JsonObject { ["error"] = ex.Message };
        }
    }

    private static async Task<JsonObject> StatusAsync(IWorkStore store, string[] args)
    {
        if (args.Length < 3 || !Guid.TryParse(args[2], out var runId))
            return new JsonObject { ["error"] = "Give the run's id: gears-work status <run>." };
        var run = await store.GetRunAsync(runId);
        if (run is null)
            return new JsonObject { ["error"] = $"There's no run {runId}." };
        return new JsonObject
        {
            ["runId"] = run.Id.ToString(),
            ["pipeline"] = run.Pipeline,
            ["status"] = run.Status.ToString(),
            ["started"] = run.Started,
            ["nodes"] = JsonSerializer.SerializeToNode(await store.GetNodeCountsAsync(runId), Json),
            ["fields"] = JsonSerializer.SerializeToNode(await store.GetFieldCountsAsync(runId), Json)
        };
    }

    private static async Task<JsonObject> DrainAsync(PipelineRuntime runtime, List<WorkerSettings> workers)
    {
        var instances = workers.Select(w => runtime.Worker(w)).ToList();
        var items = 0;
        while (true)
        {
            var done = 0;
            foreach (var worker in instances)
                done += await worker.RunOnceAsync();
            if (done == 0)
                break;
            items += done;
        }
        return new JsonObject { ["items"] = items };
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static int Write(JsonObject result, int exitCode = 0)
    {
        Console.Out.WriteLine(result.ToJsonString());
        return result.ContainsKey("error") ? Math.Max(exitCode, 1) : exitCode;
    }

    /// <summary>
    /// The host's workers, as one service: with a Worker id, the pools that Worker runs, with its
    /// settings, from the environment's database (it stops the host when there's no such Worker);
    /// otherwise the ones the configuration names.
    /// </summary>
    private sealed class WorkerGroup(PipelineRuntime runtime, string? workerId, IReadOnlyList<WorkerSettings> configured, IReadOnlyList<string> pools,
        ILogger logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var workers = configured;
            if (workerId is not null)
            {
                var worker = (await runtime.Store.GetWorkersAsync(stoppingToken)).FirstOrDefault(w => w.Id == workerId)
                    ?? throw new InvalidOperationException($"There's no Worker '{workerId}' in this environment's database. Add it on the Environment page's Workers, then start this one again.");
                workers = worker.Resolve(pools);
                logger.LogInformation("Worker {Worker} runs {Pools}.", workerId,
                    workers.Count == 0 ? "nothing (it's off, or runs no pool the pipelines name)" : string.Join(", ", workers.Select(w => $"{w.Name} ({w.Concurrency} at once)")));
            }
            await Task.WhenAll(workers.Select(settings => runtime.Worker(settings).RunAsync(stoppingToken)));
        }
    }
}
