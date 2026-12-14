using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Querying;

/// <summary>
/// Reads Database Data Sources live (Database Data Sources, step 5): the Query Builder, pages and
/// the API's external routes query a database's models on the database itself, with the
/// environment's connection string from its Vault, as they query the Project Database.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A model reads its table under the schema's names: its table and schema, and each
/// property's column (<see cref="QuerySchema.ForDatabase"/>).</item>
/// <item>What Check again marked missing isn't read.</item>
/// <item>Every query is read-only: builder queries are <c>SELECT</c>s, and queries written by hand
/// run in a read-only transaction. Writes come with the generated code, on read-write connections.</item>
/// </list>
/// </remarks>
public sealed partial class DatabaseReads(ProjectWorkspace workspace, EnvironmentService environments, ProjectVault vault, QueryRunner runner)
{
    /// <summary>
    /// The data source named <paramref name="name"/> as <paramref name="environment"/> has it:
    /// Development's saved settings, or those at another environment's applied commit.
    /// </summary>
    /// <exception cref="GearsException">There's no such data source there, or nothing is deployed yet.</exception>
    public async Task<DataSourceOptions> SourceAsync(GearsProject project, EnvironmentSlug environment, string name, CancellationToken token = default)
    {
        IReadOnlyList<DataSourceOptions> sources;
        if (environment.IsDevelopment)
            sources = workspace.ReadDataSources(project);
        else if (environments.Info(project, environment).AppliedCommit is { } commit)
            sources = await workspace.ReadDataSourcesAtAsync(project, commit, token);
        else
            throw new GearsException(GearsError.Validation, $"{environment} has nothing deployed yet.");
        return sources.FirstOrDefault(s => s.Name == name)
            ?? throw new GearsException(GearsError.NotFound, $"There's no External Data Source {name} in {environment}.");
    }

    /// <summary>The queryable models of a Database Data Source: those whose tables Check again hasn't marked missing.</summary>
    public static IReadOnlyList<QuerySource> Schema(DataSourceOptions source)
        => [.. (source.Models ?? []).Where(m => !m.Missing && m.Name.Length > 0 && m.StoredName is not null).Select(QuerySchema.ForDatabase)];

    /// <summary>Translates a builder query on a database's model into the database's language.</summary>
    /// <exception cref="GearsException">It isn't a database, the model doesn't exist or is missing, or the query doesn't fit it.</exception>
    public static TranslatedQuery Translate(DataSourceOptions source, QueryModel query) => Translated(source, query).Query;

    /// <summary><see cref="Translate"/>, and the model it reads.</summary>
    private static (TranslatedQuery Query, RecordModel Model) Translated(DataSourceOptions source, QueryModel query)
    {
        var connection = Database(source);
        var model = (source.Models ?? []).FirstOrDefault(m => string.Equals(m.Name, query.Source, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, string.IsNullOrEmpty(query.Source) ? "Choose a model to query." : $"{source.Name} has no model {query.Source}.");
        if (model.Missing)
            throw new GearsException(GearsError.Validation,
                $"{model.Name}'s table isn't in {source.Name} any more (Check again marked it missing), so nothing reads it. Check again once it's back, or remove the model.");
        if (model.StoredName is null)
            throw new GearsException(GearsError.Validation, $"{model.Name} doesn't name its table. Read it again from {source.Name}'s Tables.");
        query.Take = Math.Min(query.Take ?? QueryRunner.MaxRows, QueryRunner.MaxRows);
        try
        {
            // Joins stay within the database: its models, along its foreign keys.
            var (expanded, sources) = QueryRelations.Expand(query, Schema(source), name => QueryRelations.OfDatabase(source.Models ?? [], name));
            return (Named(QueryTranslator.Translate(expanded, sources, QuerySchema.DialectOf(connection.Provider)), model.StoredName), model);
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
    }

    /// <summary>Runs a builder query on a database's model, on <paramref name="environment"/>'s database.</summary>
    /// <exception cref="GearsException">The query doesn't fit the model, the environment has no connection string, or it failed.</exception>
    public async Task<(TranslatedQuery Query, QueryResult Result)> RunAsync(GearsProject project, EnvironmentSlug environment, DataSourceOptions source,
        QueryModel query, CancellationToken token = default)
    {
        var (translated, model) = Translated(source, query);
        return (translated, await runner.RunAsync(Database(source).Provider, ConnectionString(project, environment, source), translated, token, model.StoredName));
    }

    /// <summary>
    /// Runs a builder query on a source the caller describes (a related model's key and name, to
    /// name the records a page's keys point to), on <paramref name="environment"/>'s database.
    /// </summary>
    public async Task<QueryResult> RunOnAsync(GearsProject project, EnvironmentSlug environment, DataSourceOptions source, QuerySource from,
        QueryModel query, CancellationToken token = default)
    {
        var provider = Database(source).Provider;
        query.Take = Math.Min(query.Take ?? QueryRunner.MaxRows, QueryRunner.MaxRows);
        TranslatedQuery translated;
        try
        {
            translated = QueryTranslator.Translate(query, from, QuerySchema.DialectOf(provider));
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
        return await runner.RunAsync(provider, ConnectionString(project, environment, source), translated, token, from.StoredName);
    }

    /// <summary>Runs a query written in the database's language, read-only, on <paramref name="environment"/>'s database.</summary>
    /// <exception cref="GearsException">It would change data (forbidden), there's no connection string, or it failed.</exception>
    public async Task<QueryResult> RunRawAsync(GearsProject project, EnvironmentSlug environment, DataSourceOptions source, string text, CancellationToken token = default)
    {
        try
        {
            return await runner.RunRawAsync(Database(source).Provider, ConnectionString(project, environment, source), text, allowWrites: false, token);
        }
        catch (GearsException e) when (e.Error == GearsError.Forbidden && e.Message.Contains(OwnersOnly, StringComparison.Ordinal))
        {
            // Not the Project Database's rule: nobody changes another application's database here.
            throw new GearsException(GearsError.Forbidden, e.Message.Replace(OwnersOnly, $"Gears only reads {source.Name}, another application's database."), e);
        }
    }

    /// <summary>
    /// An Azure Cosmos DB query's text naming its container (<c>FROM Orders c</c>, not <c>FROM c</c>),
    /// as a raw query names the container it runs on. Cosmos DB reads the name as the container
    /// queried, so the text runs as written. Other queries are as translated.
    /// </summary>
    private static TranslatedQuery Named(TranslatedQuery query, string container)
        => query.Dialect != QueryDialect.Cosmos || query.Joined is not null || !SimpleName().IsMatch(container)
            ? query
            : new TranslatedQuery
            {
                Dialect = query.Dialect, Text = CosmosFrom().Replace(query.Text, $"FROM {container} c", 1), Columns = query.Columns, Warnings = query.Warnings,
                Command = query.Command, Mongo = query.Mongo, MongoAggregate = query.MongoAggregate, Summary = query.Summary, Joined = query.Joined
            };

    [System.Text.RegularExpressions.GeneratedRegex(@"\bFROM c\b")]
    private static partial System.Text.RegularExpressions.Regex CosmosFrom();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial System.Text.RegularExpressions.Regex SimpleName();

    private const string OwnersOnly = "Only project owners can change data, on Development.";

    /// <summary>The environment's connection string for <paramref name="source"/>, from its Vault.</summary>
    /// <exception cref="GearsException">The Vault has no value for the source's secret in that environment.</exception>
    public string ConnectionString(GearsProject project, EnvironmentSlug environment, DataSourceOptions source)
    {
        var secret = Database(source).Secret;
        return vault.Reveal(project, environment, secret) is { Length: > 0 } value
            ? value
            : throw new GearsException(GearsError.Validation,
                $"{source.Name} has no connection string in {environment}: the Vault secret {secret} has no value there. Set it with Connection on External Data Sources.");
    }

    private static DatabaseConnection Database(DataSourceOptions source)
        => source is { Kind: DataSourceKind.Database, Database: { } database }
            ? database
            : throw new GearsException(GearsError.Validation, $"{source.Name} isn't a database.");
}
