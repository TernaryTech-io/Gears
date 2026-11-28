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
        // Its datasets apart from its models, as Development's are: a dataset's key filters by its values (AI-Build-Quality-Plan step 1), and joins it as a dataset.
        var document = Datasets.Split(ModelMapper.Read(spec, commit), await workspace.ReadDatasetsAtAsync(project, commit, token));
        return (document, project.Provider, JoinTables.Parse(await workspace.ReadModelSnapshotAsync(project, commit, token)));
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
        await DatasetKeysAsync(project, query, environment ?? EnvironmentSlug.Development, token);
        var translated = await TranslateAsync(project, query, environment, token, check);
        return (translated, await runner.RunAsync(project.Provider, Connection(project, environment ?? EnvironmentSlug.Development), translated, token));
    }

    /// <summary>
    /// Filters on a dataset by its value (AI-Build-Quality-Plan step 1): a condition on a relation's key
    /// to a dataset (<c>StatusId</c>) may name the dataset's values (<c>Rejected</c>, or several for In)
    /// rather than its records' ids, which differ in each environment's database. Each is turned into
    /// this environment's record id: by the data value, then the display value (any case); a record's
    /// id stays as it is, and a value the dataset doesn't have stays too, so it matches nothing.
    /// Conditions on the query's own model only (not a join's fields). Changes <paramref name="query"/>.
    /// </summary>
    private async Task DatasetKeysAsync(GearsProject project, QueryModel query, EnvironmentSlug environment, CancellationToken token)
    {
        if (query.Filter is not { Children.Count: > 0 } filter)
            return;
        List<FilterCondition> conditions = [];
        void Collect(FilterNode node)
        {
            if (node is FilterCondition { Operator: FilterOperator.Equals or FilterOperator.NotEquals or FilterOperator.In or FilterOperator.NotIn } condition
                && !condition.Field.Contains('.'))
                conditions.Add(condition);
            else if (node is FilterGroup group)
                foreach (var child in group.Children)
                    Collect(child);
        }
        Collect(filter);
        if (conditions.Count == 0 || await DocumentAsync(project, environment, token) is not var (document, provider, _)
            || document.Models.FirstOrDefault(m => m.Name == query.Source && m.Source is null) is not { } model)
            return;
        var datasetKeys = ModelMapper.ForeignKeysOf(document, model)
            .Where(k => document.Datasets.Any(d => d.Name == k.Target))
            .ToDictionary(k => k.Name, k => k.Target, StringComparer.Ordinal);
        var onDatasets = conditions.Where(c => datasetKeys.ContainsKey(c.Field)).ToList();
        if (onDatasets.Count == 0)
            return;
        var sources = QuerySchema.Datasets(document, provider);
        Dictionary<string, Func<string, string>> lookups = [];
        foreach (var dataset in onDatasets.Select(c => datasetKeys[c.Field]).Distinct())
        {
            if (sources.FirstOrDefault(s => s.Name == dataset) is not { } source)
                continue;
            QueryResult records;
            try
            {
                records = await RunOnAsync(project, source, new QueryModel
                {
                    Source = dataset, Columns = ["Id", Datasets.ValueProperty, Datasets.DisplayProperty], Take = QueryRunner.MaxRows
                }, environment, token);
            }
            catch (GearsException)
            {
                // Not built yet, or unreadable: the values go as they are.
                continue;
            }
            var ids = records.Rows.Select(r => r[0]?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            Dictionary<string, string> byValue = new(StringComparer.OrdinalIgnoreCase), byDisplay = new(StringComparer.OrdinalIgnoreCase);
            foreach (var row in records.Rows)
            {
                if (row[0]?.ToString() is not { } id)
                    continue;
                if (System.Convert.ToString(row[1], System.Globalization.CultureInfo.InvariantCulture) is { Length: > 0 } value)
                    byValue.TryAdd(value, id);
                if (row[2]?.ToString() is { Length: > 0 } display)
                    byDisplay.TryAdd(display, id);
            }
            lookups[dataset] = given => ids.Contains(given) ? given
                : byValue.TryGetValue(given.Trim(), out var id) ? id
                : byDisplay.TryGetValue(given.Trim(), out id) ? id
                : NoRecord;
        }
        foreach (var condition in onDatasets)
        {
            if (!lookups.TryGetValue(datasetKeys[condition.Field], out var lookup))
                continue;
            if (condition.Value is { } one)
                condition.Value = lookup(one);
            // A list keeps the values the dataset has; with none, it lists one no record has.
            if (condition.Values is { } many && many.Select(lookup).Where(k => k != NoRecord).Distinct().ToList() is var found)
                condition.Values = found.Count > 0 ? found : [NoRecord];
        }
    }

    /// <summary>A key no record has: what a dataset value that isn't in the dataset becomes, so it matches nothing.</summary>
    private const string NoRecord = "000000000000000000000000";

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
