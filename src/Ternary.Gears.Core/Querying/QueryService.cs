using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Querying;

/// <summary>
/// Queries a project's environment databases: from the filter builder (a <see cref="QueryModel"/>,
/// translated for the provider) or written by hand. Any member may read; only Owners may run
/// queries that change data, and only on Development.
/// </summary>
public sealed class QueryService(ModelService models, ProjectWorkspace workspace, EnvironmentService environments, QueryRunner runner, LicenseService licenses)
{
    /// <summary>
    /// The queryable models of <paramref name="environment"/>: Development's last saved model, or the
    /// model at another environment's applied commit.
    /// </summary>
    public async Task<IReadOnlyList<QuerySourceInfo>> SchemaAsync(GearsProject project, EnvironmentSlug? environment = null, CancellationToken token = default)
        => await DocumentAsync(project, environment, token) is var (document, provider, joinTables) ? QuerySchema.Build(document, provider, joinTables) : [];

    /// <summary>The datasets of <paramref name="environment"/>'s model as query sources, which queries join.</summary>
    public async Task<IReadOnlyList<QuerySource>> DatasetsAsync(GearsProject project, EnvironmentSlug? environment = null, CancellationToken token = default)
        => await DocumentAsync(project, environment, token) is var (document, provider, _) ? QuerySchema.Datasets(document, provider) : [];

    /// <summary>
    /// Development's last saved model, or the model at another environment's applied commit, with
    /// the join tables its database has (from the model snapshot: Development's last build, or the
    /// commit's); <see langword="null"/> before its first deploy.
    /// </summary>
    private async Task<(ModelDocument Document, DataSourceProvider Provider, IReadOnlyList<JoinTable> JoinTables)?> DocumentAsync(GearsProject project,
        EnvironmentSlug? environment, CancellationToken token)
    {
        var slug = environment ?? EnvironmentSlug.Development;
        if (slug.IsDevelopment)
        {
            var model = await models.ReadAsync(project, token);
            return (model.Document, model.Provider, JoinTables.Parse(await workspace.ReadModelSnapshotAsync(project, null, token)));
        }
        var commit = environments.Info(project, slug).AppliedCommit;
        if (commit is null)
            return null;
        var spec = await workspace.ReadSpecAtAsync(project, commit, token);
        return (ModelMapper.Read(spec, commit), project.Provider, JoinTables.Parse(await workspace.ReadModelSnapshotAsync(project, commit, token)));
    }

    /// <summary>
    /// Translates a builder query into the provider's language: its relationship joins worked out
    /// (<see cref="QueryRelations.Expand"/>), joining the models and datasets.
    /// </summary>
    /// <param name="check">
    /// Runs on the query once its joins are worked out (every join naming its source), before it's
    /// translated: the caller's model access (it throws to refuse) and the files they may see (it
    /// narrows the query). File-Storage-Plan S6a step 4 and S6b step 4c.
    /// </param>
    /// <exception cref="GearsException">The query doesn't fit the model.</exception>
    public async Task<TranslatedQuery> TranslateAsync(GearsProject project, QueryModel query, EnvironmentSlug? environment = null, CancellationToken token = default,
        Func<QueryModel, Task>? check = null)
    {
        var (document, provider, joinTables) = await DocumentAsync(project, environment, token) ?? (new ModelDocument(), project.Provider, []);
        var schema = QuerySchema.Build(document, provider, joinTables);
        if (!schema.Any(s => string.Equals(s.Source.Name, query.Source, StringComparison.OrdinalIgnoreCase)))
            throw new GearsException(GearsError.Validation, string.IsNullOrEmpty(query.Source) ? "Choose a model to query." : $"There's no model {query.Source}.");
        // Never more rows than the runner returns.
        query.Take = Math.Min(query.Take ?? QueryRunner.MaxRows, QueryRunner.MaxRows);
        QueryModel expanded;
        IReadOnlyCollection<QuerySource> sources;
        try
        {
            (expanded, sources) = QueryRelations.Expand(query, [.. schema.Select(s => s.Source), .. QuerySchema.Datasets(document, provider)],
                // The schema's relations: the models' own, and the catalog's (Files).
                model => schema.FirstOrDefault(s => string.Equals(s.Source.Name, model, StringComparison.Ordinal))?.Relations ?? []);
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
        if (check is not null)
            await check(expanded);
        try
        {
            return QueryTranslator.Translate(expanded, sources, QuerySchema.DialectOf(project.Provider));
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
    }

    /// <summary>Runs a builder query on an environment's database.</summary>
    /// <param name="check">Runs on the query once its joins are worked out (<see cref="TranslateAsync"/>'s).</param>
    public async Task<(TranslatedQuery Query, QueryResult Result)> RunAsync(GearsProject project, QueryModel query, EnvironmentSlug? environment = null, CancellationToken token = default,
        Func<QueryModel, Task>? check = null)
    {
        var translated = await TranslateAsync(project, query, environment, token, check);
        return (translated, await runner.RunAsync(project.Provider, Connection(project, environment ?? EnvironmentSlug.Development), translated, token));
    }

    /// <summary>
    /// Runs a builder query on a source the caller describes rather than one of the schema's models
    /// (a dataset's table, to name a table's related records), on an environment's database.
    /// </summary>
    /// <exception cref="GearsException">The query doesn't fit the source, or it failed.</exception>
    public async Task<QueryResult> RunOnAsync(GearsProject project, QuerySource source, QueryModel query, EnvironmentSlug environment, CancellationToken token = default)
    {
        query.Take = Math.Min(query.Take ?? QueryRunner.MaxRows, QueryRunner.MaxRows);
        TranslatedQuery translated;
        try
        {
            translated = QueryTranslator.Translate(query, source, QuerySchema.DialectOf(project.Provider));
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
        return await runner.RunAsync(project.Provider, Connection(project, environment), translated, token);
    }

    /// <summary>Runs a query written in the provider's language on an environment's database.</summary>
    /// <param name="project">The project.</param>
    /// <param name="role">The caller's role on it.</param>
    /// <param name="text">The query.</param>
    /// <param name="allowWrites">Run it so it may change data. Owners only, on Development only.</param>
    /// <param name="environment">Whose database.</param>
    /// <param name="token">Cancels it.</param>
    /// <exception cref="GearsException">Writes without being an Owner or outside Development, or the query failed.</exception>
    public Task<QueryResult> RunRawAsync(GearsProject project, ProjectRole role, string text, bool allowWrites,
        EnvironmentSlug? environment = null, CancellationToken token = default)
    {
        if (allowWrites)
        {
            if (role != ProjectRole.Owner)
                throw new GearsException(GearsError.Forbidden, "Only project owners can run queries that change data.");
            if (environment is { IsDevelopment: false })
                throw new GearsException(GearsError.Forbidden, $"Queries can only change data on Development; {environment} changes through its app.");
            licenses.EnsureWritable();
        }
        return runner.RunRawAsync(project.Provider, Connection(project, environment ?? EnvironmentSlug.Development), text, allowWrites, token);
    }

    private string Connection(GearsProject project, EnvironmentSlug environment)
        => environments.ConnectionString(project, environment)
            ?? throw new GearsException(GearsError.Validation, $"The {environment} database isn't configured. An owner can set its connection on the environment's Overview.");
}
