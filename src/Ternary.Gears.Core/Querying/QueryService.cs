using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Querying;

/// <summary>
/// Queries a project's Development database: from the filter builder (a <see cref="QueryModel"/>,
/// translated for the provider) or written by hand. Any member may read; only Owners may run
/// queries that change data.
/// </summary>
public sealed class QueryService(ModelService models, EnvironmentService environments, QueryRunner runner, LicenseService licenses)
{
    /// <summary>The project's queryable models, from its last saved model.</summary>
    public async Task<IReadOnlyList<QuerySourceInfo>> SchemaAsync(GearsProject project, CancellationToken token = default)
    {
        var model = await models.ReadAsync(project, token);
        return QuerySchema.Build(model.Document, model.Provider);
    }

    /// <summary>Translates a builder query into the provider's language.</summary>
    /// <exception cref="GearsException">The query doesn't fit the model.</exception>
    public async Task<TranslatedQuery> TranslateAsync(GearsProject project, QueryModel query, CancellationToken token = default)
    {
        var source = (await SchemaAsync(project, token)).FirstOrDefault(s => string.Equals(s.Source.Name, query.Source, StringComparison.OrdinalIgnoreCase))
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

    /// <summary>Runs a builder query on the Development database.</summary>
    public async Task<(TranslatedQuery Query, QueryResult Result)> RunAsync(GearsProject project, QueryModel query, CancellationToken token = default)
    {
        var translated = await TranslateAsync(project, query, token);
        return (translated, await runner.RunAsync(project.Provider, Connection(project), translated, token));
    }

    /// <summary>Runs a query written in the provider's language on the Development database.</summary>
    /// <param name="project">The project.</param>
    /// <param name="role">The caller's role on it.</param>
    /// <param name="text">The query.</param>
    /// <param name="allowWrites">Run it so it may change data. Owners only.</param>
    /// <param name="token">Cancels it.</param>
    /// <exception cref="GearsException">Writes without being an Owner, or the query failed.</exception>
    public Task<QueryResult> RunRawAsync(GearsProject project, ProjectRole role, string text, bool allowWrites, CancellationToken token = default)
    {
        if (allowWrites)
        {
            if (role != ProjectRole.Owner)
                throw new GearsException(GearsError.Forbidden, "Only project owners can run queries that change data.");
            licenses.EnsureWritable();
        }
        return runner.RunRawAsync(project.Provider, Connection(project), text, allowWrites, token);
    }

    private string Connection(GearsProject project)
        => environments.ConnectionString(project, EnvironmentKind.Development)
            ?? throw new GearsException(GearsError.Validation, "The Development database isn't configured. An owner can set its connection in the project's settings.");
}
