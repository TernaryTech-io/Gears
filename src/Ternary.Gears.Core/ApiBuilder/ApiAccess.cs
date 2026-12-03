using System.Collections.Concurrent;
using System.Text.Json;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.ApiBuilder;

/// <summary>A page of an External Data Source model's rows, as the app's API answers a query: each row by property name.</summary>
public sealed record ApiRecordPage(IReadOnlyList<Dictionary<string, object?>> Items, long Total);

/// <summary>
/// The environment's app API as the API Builder shapes it: the settings (<c>.gears/api.json</c>)
/// and the models at the environment's commit, the one its app runs (Development's too: saving the
/// settings marks it applied), read once per commit.
/// <list type="bullet">
/// <item>Service and user keys reach only the models and operations the settings offer.</item>
/// <item>A file's models aren't in the app: Gears answers them itself, read only, from the
/// environment's shared load (<see cref="DataSourceLoads.QueryForPagesAsync"/>), for keys when
/// they're included and for the app's own pages always.</item>
/// <item>A Database Data Source's models are in the app's generated code (Database Data Sources,
/// step 6): the app answers them, reads and, on a read-write connection, writes. A commit from
/// before that code has them read live by Gears instead (<see cref="DatabaseReads"/>), read only.</item>
/// </list>
/// </summary>
public sealed class ApiAccess(ProjectWorkspace workspace, EnvironmentService environments, DataSourceLoads loads, DatabaseReads databases)
{
    /// <summary>The largest page an external model answers, as the app's API allows.</summary>
    public const int MaxPageSize = 1000;

    private static readonly JsonNamingPolicy Names = JsonNamingPolicy.CamelCase;

    private readonly ConcurrentDictionary<(Key Project, EnvironmentSlug Environment), Table> _tables = new();

    /// <summary>
    /// Checks <paramref name="call"/> to <paramref name="category"/> and says who answers it.
    /// For a key, it's refused unless the settings allow it: a model that isn't in the API (or
    /// doesn't exist) answers as not found, so a key can't tell which models there are; one that's
    /// in it without the operation is forbidden. The app's own pages reach every model.
    /// </summary>
    /// <returns>The External Data Source model Gears answers itself; <see langword="null"/> when the app does.</returns>
    /// <exception cref="GearsException">Not found, or forbidden; for a key, nothing deployed yet (unavailable).</exception>
    public async Task<ApiEndpoint?> CheckAsync(GearsProject project, EnvironmentSlug environment, string category, ApiCall call, bool byKey,
        CancellationToken token = default)
    {
        if (call.Operation == ApiOperation.None)
            return null;
        var table = await TableAsync(project, environment, byKey, token);
        if (table is null)
            return null;
        var model = table.Find(call.Model);
        // An external model is reached under its data source's category, as its interface names it.
        if (model is { Kind: ApiModelKind.External or ApiModelKind.Database } && !table.IsCategoryOf(model, category))
            model = null;
        // The app answers a database's models once its commit has their code.
        var app = model is { Kind: ApiModelKind.Database } && table.HasDatabaseCode;
        if (!byKey)
        {
            if (model is not { Kind: ApiModelKind.External or ApiModelKind.Database })
                return null;
            if (call.Operation != ApiOperation.Read && !(app && table.Writable(model)))
                throw new GearsException(GearsError.Forbidden, $"{model.Model} reads {table.What(model)}: it can only be read.");
            return app ? null : model;
        }

        if (model is not { Include: true })
            throw NotFound(call.Model);
        var missing = Enum.GetValues<ApiOperation>().Where(o => o != ApiOperation.None && call.Operation.HasFlag(o) && !Allows(model, o)).ToList();
        if (missing.Count > 0)
            throw new GearsException(GearsError.Forbidden, model.Kind == ApiModelKind.External || model.Kind == ApiModelKind.Database && !(app && table.Writable(model))
                ? $"{model.Model} reads {table.What(model)}: the API only reads it."
                : $"The API doesn't allow {string.Join(" or ", missing)} on {model.Model}.");
        if (call.Relation is not null)
        {
            // The relation's records are read too: their model must be in the API and readable.
            var target = table.TargetOf(model.Model, call.Relation) ?? throw NotFound($"{call.Model}/{call.Relation}");
            if (table.Find(target) is not { Include: true } related)
                throw NotFound($"{call.Model}/{call.Relation}");
            if (!related.Read)
                throw new GearsException(GearsError.Forbidden, $"The API doesn't allow Read on {related.Model}.");
        }
        return model.Kind == ApiModelKind.External || model.Kind == ApiModelKind.Database && !app ? model : null;
    }

    /// <summary>
    /// A page of an External Data Source model's rows, filtered and sorted like the app's
    /// <c>POST …/query</c> (by property name, in any case): a file's from the environment's shared
    /// load of it, a database's from the database, live.
    /// </summary>
    /// <exception cref="GearsException">There's no file or connection string, it can't be read, or the query doesn't fit the model.</exception>
    public async Task<ApiRecordPage> QueryExternalAsync(GearsProject project, EnvironmentSlug environment, ApiEndpoint model,
        FilterGroup? filter, IReadOnlyList<QuerySort>? sort, int skip, int take, CancellationToken token = default)
    {
        if (skip < 0 || take < 1 || take > MaxPageSize)
            throw new GearsException(GearsError.Validation, $"'skip' must be at least 0 and 'take' between 1 and {MaxPageSize}.");
        var table = await TableAsync(project, environment, true, token)
            ?? throw new GearsException(GearsError.Unavailable, $"The {environment} app has nothing deployed yet.");
        var source = table.Sources.FirstOrDefault(s => s.Name == model.Source)
            ?? throw NotFound(model.Model);
        var query = new QueryModel { Source = model.Model, Filter = filter, Sort = [.. sort ?? []], Skip = skip, Take = take };
        var result = source.Kind == DataSourceKind.Database
            ? (await databases.RunAsync(project, environment, source, query, token)).Result
            : await loads.QueryForPagesAsync(project, environment, source, query, table.Converters, token);
        var keys = result.Columns.Select(c => Names.ConvertName(c.Name)).ToList();
        return new ApiRecordPage([.. result.Rows.Select(row =>
        {
            Dictionary<string, object?> item = new(StringComparer.Ordinal);
            for (var i = 0; i < keys.Count; i++)
                item[keys[i]] = row[i];
            return item;
        })], result.Total ?? result.Rows.Count);
    }

    /// <summary>
    /// The models a call reaches, by their names: the route's, and for a relation's records its
    /// target too (read). Before anything is deployed, the route's name as it's given.
    /// </summary>
    public async Task<IReadOnlyList<(string Model, ApiOperation Operation)>> ModelsOfAsync(GearsProject project, EnvironmentSlug environment, ApiCall call,
        CancellationToken token = default)
    {
        var table = await TableAsync(project, environment, false, token);
        var model = table?.Find(call.Model)?.Model ?? call.Model;
        if (call.Relation is null || table?.TargetOf(model, call.Relation) is not { } target)
            return [(model, call.Operation)];
        return [(model, call.Operation), (target, ApiOperation.Read)];
    }

    private static GearsException NotFound(string name) => new(GearsError.NotFound, $"The API has no {name}.");

    private static bool Allows(ApiEndpoint endpoint, ApiOperation operation) => operation switch
    {
        ApiOperation.Create => endpoint.Create,
        ApiOperation.Read => endpoint.Read,
        ApiOperation.Update => endpoint.Update,
        ApiOperation.Delete => endpoint.Delete,
        _ => true
    };

    /// <summary>The models at the environment's commit; for the app's pages, <see langword="null"/> before anything is deployed (the app answers).</summary>
    private async Task<Table?> TableAsync(GearsProject project, EnvironmentSlug environment, bool required, CancellationToken token)
    {
        if (environments.Info(project, environment).AppliedCommit is not { } commit)
            return required ? throw new GearsException(GearsError.Unavailable, $"The {environment} app has nothing deployed yet.") : null;
        // On Development the API Builder's settings are the latest saved (the working copy), so a
        // call turned off is refused as soon as it's saved; the models are the built commit's.
        (ApiSettingsFile Settings, string Stamp)? saved = environment.IsDevelopment && workspace.Exists(project) ? ApiSettings.ReadSaved(workspace.Root(project)) : null;
        var stamp = saved?.Stamp ?? commit;
        if (_tables.TryGetValue((project.Id, environment), out var cached) && cached.Commit == commit && cached.SettingsStamp == stamp)
            return cached;
        var sources = await workspace.ReadDataSourcesAtAsync(project, commit, token);
        var document = ExternalDataSources.Split(
            Datasets.Split(ModelMapper.Read(await workspace.ReadSpecAtAsync(project, commit, token), commit), await workspace.ReadDatasetsAtAsync(project, commit, token)),
            sources);
        ApiSettingsFile settings;
        if (saved is { } latest)
            settings = latest.Settings;
        else
        {
            var bytes = await workspace.ReadBytesAtAsync(project, commit, ApiSettings.Path, token);
            settings = ApiSettings.Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes));
        }
        var converters = Converters.ConverterSettings.Parse(await workspace.ReadBytesAtAsync(project, commit, Converters.ConverterSettings.Path, token));
        var code = await workspace.ReadBytesAtAsync(project, commit, $"src/{project.RootNamespace}.Api/{DatabaseCode.RegistrationFile}", token) is not null;
        var table = new Table(commit, document, sources, ApiSettings.Endpoints(document, settings), converters, code) { SettingsStamp = stamp };
        _tables[(project.Id, environment)] = table;
        return table;
    }

    /// <summary>The models at a commit, by the names routes use.</summary>
    private sealed class Table(string commit, ModelDocument document, IReadOnlyList<DataSourceOptions> sources, IReadOnlyList<ApiEndpoint> endpoints,
        Converters.ConvertersFile converters, bool databaseCode)
    {
        /// <summary>What the API Builder's settings were read from: the commit, or on Development the saved file's stamp.</summary>
        public string SettingsStamp { get; init; } = commit;

        /// <summary>Whether the commit has the Database Data Sources' code, so the app answers their models.</summary>
        public bool HasDatabaseCode { get; } = databaseCode;

        /// <summary>Whether a database's model is on a read-write connection.</summary>
        public bool Writable(ApiEndpoint model) => ApiSettings.Writable(document, model.Source);

        /// <summary>The Converters at the commit, with the properties' uses: external models' values go through them.</summary>
        public Converters.ConvertersFile Converters { get; } = converters;

        private readonly Dictionary<string, ApiEndpoint> _models = endpoints.GroupBy(e => Normal(e.Model)).ToDictionary(g => g.Key, g => g.First());

        public string Commit { get; } = commit;

        public IReadOnlyList<DataSourceOptions> Sources { get; } = sources;

        /// <summary>What an external model reads, in words: a file or a database.</summary>
        public string What(ApiEndpoint model)
            => Sources.FirstOrDefault(s => s.Name == model.Source) is { Kind: DataSourceKind.Database } source
                ? source.Database?.ReadOnly == false && HasDatabaseCode
                    ? $"{model.Source}, an External Data Source's database"
                    : $"{model.Source}, an External Data Source's database on a read-only connection"
                : "an External Data Source's file";

        /// <summary>The model a route names, as Ternary.Data.Api matches it: case and '-' or '_' aside.</summary>
        public ApiEndpoint? Find(string name) => _models.GetValueOrDefault(Normal(name));

        /// <summary>The model a model's relation points to.</summary>
        public string? TargetOf(string model, string relation)
            => document.Models.FirstOrDefault(m => m.Name == model)?.Relations.FirstOrDefault(r => Normal(r.Name) == Normal(relation))?.Target;

        /// <summary>Whether a route's category names an external model's data source (<c>customer-list</c> for <c>ICustomerList</c>).</summary>
        public bool IsCategoryOf(ApiEndpoint model, string category)
            => model.Source is { } source && Normal("I" + category) == Normal(ExternalDataSources.InterfaceName(source));

        private static string Normal(string name)
        {
            var dot = name.LastIndexOf('.');
            return (dot >= 0 ? name[(dot + 1)..] : name).Replace("-", "").Replace("_", "").ToLowerInvariant();
        }
    }
}
