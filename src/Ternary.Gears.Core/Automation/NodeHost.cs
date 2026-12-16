using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Files;
using Ternary.Gears.Mail;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>What a node did with one item: its result, the item's state after it, what it emitted, and where it carries on from.</summary>
public sealed record NodeRun(NodeResult Result, WorkState State, IReadOnlyList<(WorkState State, string Output, SourceRef? Source)> Emitted, SourceRef? Source);

/// <summary>
/// What a node that takes items in sets did with a run's items at it (File-Storage-Plan S8 step 3):
/// each item's result and state, in order, and the items it made from several (a Gather's one).
/// </summary>
public sealed record NodeSetRun(IReadOnlyList<NodeRun> Items, IReadOnlyList<(WorkState State, string Output, SourceRef? Source)> Emitted);

/// <summary>
/// The standard node types' services on the server (as the Worker registers them), for one
/// Execute step or workflow run: the <c>.gears</c> definitions, the project's models (its own
/// classes, compiled by <see cref="ModelLibraries"/>), the environment's File Storage, and its
/// databases: the Project Database (for a run that writes) and the Database Data Sources, with
/// the environment's connection strings.
/// </summary>
public sealed class NodeScope : IAsyncDisposable
{
    internal NodeScope(ServiceProvider services, ILogger log)
    {
        Services = services;
        Log = log;
        Models = services.GetRequiredService<GearsModels>();
    }

    public ServiceProvider Services { get; }
    public GearsModels Models { get; }
    public ILogger Log { get; }

    public ValueTask DisposeAsync() => Services.DisposeAsync();
}

/// <summary>
/// Runs Gears' own node types on the server: sets up their services (<see cref="NodeScope"/>)
/// and runs one node over one item, as the Worker's runtime does.
/// </summary>
public sealed class NodeHost(ModelLibraries libraries, ProjectWorkspace workspace, ProjectVault vault, ProjectFiles files, EnvironmentService environments,
    MailServers mail, ILoggerFactory loggers, IServiceProvider root)
{
    /// <summary>Gears' own node types: the ones the server runs.</summary>
    public static NodeTypeRegistry Standard => StandardTypes.Value;

    // The engine's node types and the shipped connectors' (registered when the server starts).
    private static readonly Lazy<NodeTypeRegistry> StandardTypes = new(() => NodeTypeRegistry.FromAssemblies([.. Connectors.ShippedConnectors.WithEngine]));

    /// <summary>The services for Development (Execute step and runs from the Studio).</summary>
    public Task<NodeScope> CreateAsync(GearsProject project, bool dryRun, ILogger log, CancellationToken token = default)
        => CreateAsync(project, EnvironmentSlug.Development, dryRun, log, token);

    /// <summary>
    /// The services for an environment: Development's working copy, or another's commit (its
    /// definitions and models as they were there). <paramref name="dryRun"/> writes nothing
    /// (Execute step); otherwise the Project Database is registered on the environment's database,
    /// as an existing one (nothing is migrated or created: Gears applied its migrations when it
    /// built the environment).
    /// </summary>
    /// <exception cref="GearsException">The models don't compile, the project has none, or the environment hasn't been built.</exception>
    public async Task<NodeScope> CreateAsync(GearsProject project, EnvironmentSlug environment, bool dryRun, ILogger log, CancellationToken token = default,
        Action<IServiceCollection>? configure = null)
    {
        CompiledModels models;
        GearsDefinitions definitions;
        if (environment.IsDevelopment)
        {
            models = await libraries.GetAsync(project, token);
            definitions = GearsDefinitions.Load(Path.Combine(workspace.Root(project), ".gears"));
        }
        else
        {
            var commit = environments.Info(project, environment).AppliedCommit
                ?? throw new GearsException(GearsError.Conflict, $"{environments.Info(project, environment).Name} hasn't been built yet.");
            models = await libraries.GetAtAsync(project, environment, commit, token);
            var gears = await workspace.ReadFilesAtAsync(project, commit, ".gears", token);
            definitions = GearsDefinitions.From(name => gears.FirstOrDefault(f => f.Path == $".gears/{name}").Text);
        }
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in DatabaseCode.Databases(definitions.DataSources))
        {
            // A connection string from the Vault, or one its connector resolves (Connectors C4).
            try
            {
                var resolved = await root.GetRequiredService<Connectors.DatabaseResolver>().ResolveAsync(project, environment, source.Name, source.Database!, token: token);
                settings[$"TernaryData:DataSources:{DatabaseCode.ConfigurationName(source)}:ConnectionString"] = resolved.ConnectionString;
            }
            catch (GearsException e)
            {
                log.LogWarning("{Source} can't be connected in {Environment}, so it can't be read: {Reason}", source.Name,
                    environments.Info(project, environment).Name, e.Message);
            }
        }
        if (!dryRun)
        {
            settings["TernaryData:DataSources:Database:Provider"] = project.Provider.ToString();
            settings["TernaryData:DataSources:Database:ConnectionString"] = environments.ConnectionString(project, environment)
                ?? throw new GearsException(GearsError.Conflict, $"{environments.Info(project, environment).Name} has no database yet.");
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddSingleton(loggers);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IConfiguration>(configuration);
        models.RegisterDatabases(services, configuration);
        if (!dryRun)
            models.RegisterProjectDatabase(services, configuration);
        services.AddSingleton(definitions);
        // A run's writes start the workflows listening for them (Record changed); a dry run writes nothing.
        var events = dryRun ? null : root.GetService<AutomationEvents>();
        services.AddSingleton(sp =>
        {
            var gearsModels = GearsModels.Of(sp, [.. models.Categories, .. models.Databases], definitions, dryRun);
            if (events is not null)
                gearsModels.Written = (model, inserted, records) => _ = events.RecordChangedAsync(project, environment, model.Name,
                    inserted ? Pipelines.Standard.RecordChange.Created : Pipelines.Standard.RecordChange.Updated,
                    [.. records.Select(r => r.Id.ToString())], [.. records.Select(r => GearsModels.ToJson(model, r))]);
            return gearsModels;
        });
        services.AddSingleton<IGearsFiles>(new EnvironmentFiles(files, project, environment));
        // The environment's catalog and storages, for the Storage nodes (a dry run's opens nothing for writing).
        if (root.GetService<EnvironmentCatalogs>() is { } catalogs)
            services.AddSingleton<IGearsStorages>(new EnvironmentStorages(catalogs, project, environment, !dryRun));
        var secrets = new EnvironmentSecrets(vault, project, environment);
        services.AddSingleton<IGearsSecrets>(secrets);
        // Connectors read their credentials (one Vault secret each, as JSON) through it.
        services.AddSingleton<Connectors.IConnectorCredentials>(new Connectors.VaultCredentials(secrets));
        services.AddSingleton<IGearsMail>(new EnvironmentMail(mail, project, environment));
        services.AddSingleton(new NodeRunOptions { DryRun = dryRun });
        // The environment's pipelines, through its running Worker (Add to pipeline).
        services.AddSingleton<IGearsPipelines>(new EnvironmentPipelines(root, project, environment));
        // The server's HTTP clients (pooled across runs), for the HTTP request node.
        if (root.GetService<IHttpClientFactory>() is { } clients)
            services.AddSingleton(clients);
        configure?.Invoke(services);
        return new NodeScope(services.BuildServiceProvider(), log);
    }

    /// <summary>Whether a node takes items in sets (Gather): a workflow runs it once with every item that reaches it.</summary>
    public static bool TakesSets(NodeDefinition node) => Standard.Find(node.Type) is { } type && typeof(ISetNode).IsAssignableFrom(type.Type);

    /// <summary>
    /// Runs a node that takes items in sets over every item that reached it, at once, in a scope of
    /// its own. In a workflow every node runs after all that feed it, so this is the whole run's set.
    /// An exception fails every item, with its message.
    /// </summary>
    /// <exception cref="GearsException">It isn't one of Gears' own node types, or it doesn't take sets.</exception>
    public static async Task<NodeSetRun> RunSetAsync(NodeScope scope, PipelineDefinition pipeline, NodeDefinition node, Guid runId,
        IReadOnlyList<(WorkState State, SourceRef? Source)> inputs, CancellationToken token)
    {
        var type = Standard.Find(node.Type)
            ?? throw new GearsException(GearsError.Validation, $"{node.Type} isn't one of Gears' own node types: it runs only in the Worker, so it can't run on the server.");
        if (!typeof(ISetNode).IsAssignableFrom(type.Type))
            throw new GearsException(GearsError.Validation, $"{type.Name} takes one item at a time.");
        await using var services = scope.Services.CreateAsyncScope();
        var items = inputs.Select(i => new SetItem(new WorkItem { RunId = runId, Pipeline = pipeline.Name, NodeId = node.Id, SourceType = i.Source?.Type, SourceId = i.Source?.Id },
            i.State.Clone())).ToList();
        var context = new SetContext(runId, pipeline.Name, node.Id, items, services.ServiceProvider, scope.Log, token);
        // record() in its {{ }} fields reads the run's models (Related-Records-Plan step 6).
        using var records = Expressions.Expressions.UseRecords(Pipelines.Data.GearsRecords.ReaderFor(services.ServiceProvider));
        try
        {
            var instance = ActivatorUtilities.CreateInstance(services.ServiceProvider, type.Type);
            if (instance is INodeWithSettings withSettings)
                withSettings.Use(NodeTypeRegistry.ReadSettings(type, node.Settings));
            await ((ISetNode)instance).RunAsync(context);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            foreach (var item in items)
                item.Result = NodeResult.Failure(e.GetBaseException().Message);
        }
        return new NodeSetRun([.. items.Select((item, i) => new NodeRun(item.Result, item.State, [], inputs[i].Source))],
            [.. context.Emitted.Select(e => (e.State, e.Output, e.Source))]);
    }

    /// <summary>Runs <paramref name="node"/> over one item, in a scope of its own; an exception is a Failure with its message.</summary>
    /// <exception cref="GearsException">It isn't one of Gears' own node types, or it takes items in sets.</exception>
    public static async Task<NodeRun> RunAsync(NodeScope scope, PipelineDefinition pipeline, NodeDefinition node, Guid runId, WorkState input, SourceRef? source,
        CancellationToken token)
    {
        var type = Standard.Find(node.Type)
            ?? throw new GearsException(GearsError.Validation, $"{node.Type} isn't one of Gears' own node types: it runs only in the Worker, so it can't run on the server.");
        if (type.WorkerOnly)
            throw new GearsException(GearsError.Validation, $"{type.Name} runs only in the Worker, built with its pipeline, so it can't run on the server.");
        if (typeof(ISetNode).IsAssignableFrom(type.Type))
            throw new GearsException(GearsError.Validation, $"{type.Name} takes items in sets: run it with RunSetAsync.");
        await using var services = scope.Services.CreateAsyncScope();
        var item = new WorkItem { RunId = runId, Pipeline = pipeline.Name, NodeId = node.Id, SourceType = source?.Type, SourceId = source?.Id };
        var state = input.Clone();
        var context = new NodeContext(item, state, new InMemoryWorkStore(), services.ServiceProvider, scope.Log, token);
        NodeResult result;
        // record() in its {{ }} fields reads the run's models (Related-Records-Plan step 6).
        using var records = Expressions.Expressions.UseRecords(Pipelines.Data.GearsRecords.ReaderFor(services.ServiceProvider));
        try
        {
            var instance = ActivatorUtilities.CreateInstance(services.ServiceProvider, type.Type);
            if (instance is INodeWithSettings withSettings)
                withSettings.Use(NodeTypeRegistry.ReadSettings(type, node.Settings));
            result = await ((INode)instance).RunAsync(context);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = NodeResult.Failure(e.GetBaseException().Message);
        }
        return new NodeRun(result, state, [.. context.Emitted.Select(e => (e.State, e.Output, e.Source))], context.HandedOffTo ?? context.Source);
    }

    /// <summary>A state as JSON.</summary>
    public static JsonObject Json(WorkState state) => (JsonObject)JsonNode.Parse(state.ToJson())!;

    /// <summary>
    /// An environment's pipelines, as a workflow's Add to pipeline node adds to them: through the
    /// environment's running Worker (<c>gears-work add</c>). Runs don't start it (decision 32).
    /// </summary>
    private sealed class EnvironmentPipelines(IServiceProvider root, GearsProject project, EnvironmentSlug slug) : IGearsPipelines
    {
        public async Task<PipelineAdded> AddAsync(string pipeline, WorkSeed seed, CancellationToken cancellation = default)
        {
            var hosts = root.GetRequiredService<Hosting.AppHostManager>();
            List<string> args = ["add", pipeline, "--values", seed.State.Values.ToJsonString(), "--by", "workflow"];
            if (seed.Node is { } node) args.AddRange(["--node", node]);
            if (seed.Source is { } source) args.AddRange(["--source", $"{source.Type}:{source.Id}"]);
            System.Text.Json.JsonElement added;
            try
            {
                added = await hosts.WorkerCommandAsync(project, slug, args, cancellation);
            }
            catch (GearsException e)
            {
                throw new InvalidOperationException(e.Message, e);
            }
            return new PipelineAdded(added.GetProperty("pipeline").GetString()!, Guid.Parse(added.GetProperty("runId").GetString()!));
        }
    }

    /// <summary>An environment's catalog, opened from its commit's storages and its Vault (<see cref="EnvironmentCatalogs"/>).</summary>
    private sealed class EnvironmentStorages(EnvironmentCatalogs catalogs, GearsProject project, EnvironmentSlug slug, bool write) : IGearsStorages
    {
        public Task<EnvironmentCatalog> OpenAsync(CancellationToken token = default) => catalogs.OpenAsync(project, slug, write, token);
    }

    /// <summary>An environment's Vault, as the HTTP request node reads it.</summary>
    private sealed class EnvironmentSecrets(ProjectVault vault, GearsProject project, EnvironmentSlug slug) : IGearsSecrets
    {
        public string? Reveal(string name) => vault.Reveal(project, slug, name);
    }

    /// <summary>An environment's mail server, as the Email node sends through it.</summary>
    private sealed class EnvironmentMail(MailServers mail, GearsProject project, EnvironmentSlug slug) : IGearsMail
    {
        public Task<GearsMailSent> SendAsync(GearsMailMessage message, CancellationToken token) => mail.SendAsync(project, slug, message, token);
    }

    /// <summary>An environment's File Storage, as the Data Source node reads it, through <see cref="ProjectFiles"/>.</summary>
    private sealed class EnvironmentFiles(ProjectFiles files, GearsProject project, EnvironmentSlug slug) : IGearsFiles
    {
        public GearsFile? DataSourceFile(string source)
            => List().Where(f => string.Equals(f.DataSource, source, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();

        public GearsFile? Named(string name)
            => List().Where(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();

        public Stream Open(GearsFile file) => files.Download(project, slug, file.Id).Content;

        private IEnumerable<GearsFile> List()
            => files.List(project, slug).Select(f => new GearsFile(f.Id, f.FileName, f.Size, f.UploadedAt, f.DataSource));
    }
}
