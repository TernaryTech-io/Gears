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
    {
        var slug = environment ?? EnvironmentSlug.Development;
        if (slug.IsDevelopment)
        {
            var model = await models.ReadAsync(project, token);
            return QuerySchema.Build(model.Document, model.Provider);
        }
        var commit = environments.Info(project, slug).AppliedCommit;
        if (commit is null)
            return [];
        var spec = await workspace.ReadSpecAtAsync(project, commit, token);
        return QuerySchema.Build(ModelMapper.Read(spec, commit), project.Provider);
    }

    /// <summary>Translates a builder query into the provider's language.</summary>
    /// <exception cref="GearsException">The query doesn't fit the model.</exception>
    public async Task<TranslatedQuery> TranslateAsync(GearsProject project, QueryModel query, EnvironmentSlug? environment = null, CancellationToken token = default)
    {
        var source = (await SchemaAsync(project, environment, token)).FirstOrDefault(s => string.Equals(s.Source.Name, query.Source, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, string.IsNullOrEmpty(query.Source) ? "Choose a model to query." : $"There's no model {query.Source}.");
        // Never more rows than the runner returns.
        query.Take = Math.Min(query.Take ?? QueryRunner.MaxRows, QueryRunner.MaxRows);
        try
        {
            return QueryTranslator.Translate(query, source.Source, QuerySchema.DialectOf(project.Provider));
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
    }

    /// <summary>Runs a builder query on an environment's database.</summary>
    public async Task<(TranslatedQuery Query, QueryResult Result)> RunAsync(GearsProject project, QueryModel query, EnvironmentSlug? environment = null, CancellationToken token = default)
    {
        var translated = await TranslateAsync(project, query, environment, token);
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
