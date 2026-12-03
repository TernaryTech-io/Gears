using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Pages;

/// <summary>
/// A data component's data (a table's <c>data</c> property, <see cref="PropertyKind.Data"/>): the
/// page's data item it reads (<see cref="DataItem"/>), and how it shows it: rows per page, a filter
/// of its own (ANDed with the item's) and a sort (instead of the item's).
/// </summary>
public sealed class DataBinding
{
    /// <summary>The data item's name.</summary>
    public string? Item { get; set; }

    /// <summary>Rows per page; 0 for no pages (up to the environment's result limit).</summary>
    public int PageSize { get; set; } = 25;

    /// <summary>With a model: one optional filter of its own.</summary>
    public DataFilter? Filter { get; set; }

    /// <summary>With a model: one optional sort, instead of the item's.</summary>
    public DataSort? Sort { get; set; }

    /// <summary>Whether it names a data item.</summary>
    [JsonIgnore]
    public bool IsBound => !string.IsNullOrEmpty(Item);
}

/// <summary>
/// A data component's one filter: a field, a comparison and a value, which is fixed or another
/// component's (<see cref="Component"/>); a component's filter is skipped while its value is empty.
/// </summary>
public sealed class DataFilter
{
    /// <summary>The field.</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>How it's compared.</summary>
    public FilterOperator Operator { get; set; } = FilterOperator.Equals;

    /// <summary>A fixed value, in invariant form.</summary>
    public string? Value { get; set; }

    /// <summary>Fixed values, for Between (two), In and Not in.</summary>
    public List<string>? Values { get; set; }

    /// <summary>The component whose value is the filter's, instead of a fixed one.</summary>
    public string? Component { get; set; }

    /// <summary>
    /// An expression whose value is the filter's (Page-Records-Plan step 3), worked out by the page
    /// where its item is (<c>{{ page.record.Id }}</c>) and sent as <c>$expr{n}</c>, n its place in the item's filters.
    /// </summary>
    public string? Expression { get; set; }

    /// <summary>When a component's or an expression's value is empty: skip the condition (the default), match no row, or match rows whose field is empty.</summary>
    public FilterWhenEmpty? WhenEmpty { get; set; }
}

/// <summary>What a filter does when the value it takes is empty.</summary>
public enum FilterWhenEmpty { Skip, None, Empty }

/// <summary>
/// A chart's fields (its <c>chart</c> property, <see cref="PropertyKind.Chart"/>): which field is
/// the X axis (and a date's bucket), a second field (a heat map's Y, a sankey's targets, a
/// treemap's sub-groups, a scatter's Y), a bubble's size, a field to split into a series per value,
/// and the series, each a field and its total. On a model (or a saved query that doesn't summarize)
/// the chart groups and totals on the server; on a summarizing saved query, the fields name its
/// columns and the totals are its own (<c>None</c>).
/// </summary>
public sealed class ChartMapping
{
    /// <summary>The X axis, the slices or the stages.</summary>
    public ChartAxis? X { get; set; }

    /// <summary>A second field: a heat map's Y, a sankey's targets, a treemap's or sunburst's sub-groups, a scatter's Y.</summary>
    public string? Y { get; set; }

    /// <summary>A bubble's size.</summary>
    public string? Size { get; set; }

    /// <summary>A field whose values each become a series (or a scatter's colors).</summary>
    public string? SplitBy { get; set; }

    /// <summary>The series: each a field and its total.</summary>
    public List<ChartSeriesMapping> Series { get; set; } = [];

    /// <summary>The most groups shown (the first, in <see cref="Order"/>); 0 for up to 1,000.</summary>
    public int Limit { get; set; } = 12;

    /// <summary><c>x</c> orders by the X axis, <c>value</c> by the first series.</summary>
    public string Order { get; set; } = "x";

    /// <summary>Whether <see cref="Order"/> is descending.</summary>
    public bool Descending { get; set; }
}

/// <summary>A chart's X axis: a field, and for dates how they're grouped.</summary>
public sealed record ChartAxis(string Field, DateBucket? Bucket = null);

/// <summary>A chart's series: a field (none for a count of rows), its total, its label, how it's drawn (bar, line, area) and its color.</summary>
public sealed record ChartSeriesMapping(string? Field, string Aggregate = "Count", string? Label = null, string? Type = null, string? Color = null);

/// <summary>A data component's one sort.</summary>
public sealed record DataSort(string Field, bool Descending = false);

/// <summary>A field a data component can show, filter or sort on.</summary>
/// <param name="Operators">The comparisons its type allows.</param>
/// <param name="Relation">For a relation's key: what it points to, so a column can show the record's name.</param>
/// <param name="File">A File property: its value is a File Storage file's id, name, size and type, as JSON.</param>
/// <param name="Form">Its Form tab: how an input for it starts (placeholder, help, mask, format…).</param>
/// <param name="Multiple">A Files property: a list of File property values. It can't be filtered or sorted on.</param>
/// <param name="Generated">For a database's model: a key the database makes (an identity), which forms and tables don't edit.</param>
public sealed record PageDataField(string Name, QueryFieldType Type, bool Nullable, IReadOnlyList<FilterOperator> Operators, PageDataRelation? Relation = null,
    bool File = false, PropertyForm? Form = null, bool Multiple = false, bool Generated = false);

/// <summary>What a relation's key points to: a model or a dataset, and the property that names its records.</summary>
/// <param name="Values">A dataset's values (data value and display value), which its key's filters name (AI-Build-Quality-Plan step 1).</param>
public sealed record PageDataRelation(string Target, string Display, bool Dataset, IReadOnlyList<PageDataChoice>? Values = null);

/// <summary>A model a data component can be bound to, with its fields.</summary>
/// <param name="Includes">The relations a data item reading it can include (Related-Records-Plan); none for a file's.</param>
public sealed record PageDataModel(string Name, IReadOnlyList<PageDataField> Fields, IReadOnlyList<PageDataInclude>? Includes = null);

/// <summary>
/// A relation a data item can include: its records come with each row, as <c>row.Client</c>
/// (Related-Records-Plan step 1).
/// </summary>
/// <param name="Name">The relation (<c>Client</c>), which the row's value is named by.</param>
/// <param name="Target">The model it points to.</param>
/// <param name="Key">The row's field holding the target's key (<c>ClientId</c>).</param>
/// <param name="Many">A has-many's list (step 2); a has-one's record otherwise.</param>
public sealed record PageDataInclude(string Name, string Target, string Key, bool Many = false);

/// <summary>A data source: the Project Database (<paramref name="Name"/> <see langword="null"/>) or an External Data Source, with its models.</summary>
/// <param name="Kind"><c>Database</c>, <c>Csv</c> or <c>Xlsx</c>.</param>
/// <param name="Writable">A Database Data Source on a read-write connection: forms and Editable tables save its records, through the app.</param>
public sealed record PageDataSource(string? Name, string Label, string Kind, IReadOnlyList<PageDataModel> Models, bool Writable = false);

/// <summary>A saved query a data component can be bound to: shared, and made in the Query Builder.</summary>
/// <param name="Source">Its data source; <see langword="null"/> for the Project Database.</param>
/// <param name="Model">The model it reads.</param>
/// <param name="Columns">The fields it shows; empty for all of them.</param>
/// <param name="Summarizes">Whether it groups or totals, so its rows are groups.</param>
/// <param name="Fields">
/// For a query that joins (and doesn't group): the fields its rows have, the joined ones named by
/// their join (<c>Customer.Name</c>), since its model's alone don't name them. Empty when it
/// can't be read any more; <see langword="null"/> for a query that doesn't join.
/// </param>
public sealed record PageDataQuery(string Id, string Name, string? Source, string Model, IReadOnlyList<string> Columns, bool Summarizes,
    IReadOnlyList<PageDataField>? Fields = null);

/// <summary>What the Page Builder's data components can be bound to, at the head of Development.</summary>
public sealed record PageDataSchema(IReadOnlyList<PageDataSource> Sources, IReadOnlyList<PageDataQuery> Queries);

/// <summary>
/// A page of a data component's rows, from a data item: in the app, the saved page's item, by the
/// page's and the item's names (<paramref name="Page"/>, <paramref name="Item"/>); on the builder's
/// canvas, an unsaved page's item itself (<paramref name="Definition"/>, for Builders, in Development).
/// </summary>
/// <param name="Values">The values of the components the item's filters take theirs from, by name.</param>
/// <param name="Component">The component reading it, by name: its item is found where it can read it (its containers' and panels' data, then the page's).</param>
/// <param name="Filter">The component's own conditions (its filter, a search, its headings' filters), ANDed with the item's; a query's own filter applies too.</param>
/// <param name="Sort">The order; empty for the item's sort, the model's natural order, or the query's own.</param>
/// <param name="Take">Rows, at most <see cref="QueryRunner.MaxRows"/>.</param>
/// <param name="Related">Relations' key columns to name: each key's record's name comes back in <see cref="PageDataResult.Related"/>.</param>
/// <param name="GroupBy">A chart's groups: the rows come back one per group (with <paramref name="Aggregates"/>), and <paramref name="Sort"/> names their columns.</param>
/// <param name="Aggregates">A chart's totals, worked out by the database for each group.</param>
/// <param name="TimeZone">The reader's time zone (IANA), for a saved query's date placeholders; UTC when none.</param>
public sealed record PageDataRequest(string? Page, string? Item, DataItem? Definition, Dictionary<string, JsonElement>? Values, FilterGroup? Filter,
    List<QuerySort>? Sort, int Skip, int Take, List<string>? Related = null, List<QueryGroup>? GroupBy = null, List<QueryAggregate>? Aggregates = null,
    string? Component = null, string? Module = null, string? TimeZone = null);

/// <summary>A page of rows, the values in <paramref name="Columns"/>' order, and how many match in all.</summary>
/// <param name="Related">For each key column asked for: its keys on this page, and the names of the records they point to.</param>
/// <param name="Included">
/// For each relation the item includes (Related-Records-Plan): a has-one's records by the key
/// that points to them, each by field (a key without a record isn't there); a has-many's
/// <see cref="PageDataIncludedList"/> by the row's key (a row without any isn't there); each
/// saying which field it's found by. A relation the reader may not read is left out.
/// </param>
public sealed record PageDataResult(IReadOnlyList<QueryColumn> Columns, IReadOnlyList<object?[]> Rows, long? Total,
    IReadOnlyDictionary<string, Dictionary<string, string?>>? Related = null,
    IReadOnlyDictionary<string, PageDataIncluded>? Included = null);

/// <summary>
/// A relation's records, as a data item includes them: which of the row's fields they're found by
/// (<paramref name="Key"/>: <c>ClientId</c> for a has-one, the row's key for a has-many), and by its value.
/// </summary>
/// <param name="Values">A has-one's record (by field), or a has-many's <see cref="PageDataIncludedList"/>, by the key's value.</param>
public sealed record PageDataIncluded(string Key, bool Many, Dictionary<string, object> Values);

/// <summary>A row's has-many records, as a data item includes them: at most <see cref="PageDataService.MaxIncludedPerRow"/>, and whether it has more.</summary>
public sealed record PageDataIncludedList(IReadOnlyList<Dictionary<string, object?>> Records, bool More);

/// <summary>A relation key's choices for an editor: the related model (or dataset) and field asked for.</summary>
public sealed record PageDataChoicesRequest(string Model, string Field);

/// <summary>One record a relation key can point to: its key and its name.</summary>
public sealed record PageDataChoice(string Key, string? Name);

/// <summary>
/// A relation key's choices, by name; <paramref name="More"/> when there were more than
/// <see cref="QueryRunner.MaxRows"/>, of which the first are given.
/// </summary>
public sealed record PageDataChoices(IReadOnlyList<PageDataChoice> Choices, bool More);

/// <summary>
/// The rows behind a page's data components (tables), for the builder's canvas and the app: a
/// model of the Project Database (run by <see cref="QueryService"/> on the environment's database),
/// of an External Data Source (a file's on the environment's shared load of it, <see cref="DataSourceLoads"/>;
/// a database's live, <see cref="DatabaseReads"/>), or a shared saved query. Also what they can be bound to, and the checks on a page's bindings
/// when it's saved.
/// </summary>
public sealed class PageDataService(ModelService models, ProjectWorkspace workspace, EnvironmentService environments, QueryService queries,
    SavedQueryService saved, DataSourceLoads loads, DatabaseReads databases)
{
    /// <summary>The Project Database, as data sources are listed.</summary>
    public const string ProjectDatabase = "Project Database";

    /// <summary>The most relations one data item includes.</summary>
    public const int MaxIncludes = 10;

    /// <summary>The most records of a has-many one row includes.</summary>
    public const int MaxIncludedPerRow = 100;

    /// <summary>How bindings and saved queries are read.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowOutOfOrderMetadataProperties = true };

    /// <summary>The data sources and their models, and the queries pages can use, at the head of Development.</summary>
    /// <param name="draft">A model document to read the models from instead of the head's (an AI turn's draft, AI-Studio-Plan step 2b).</param>
    public async Task<PageDataSchema> SchemaAsync(GearsProject project, CancellationToken token = default, ModelDocument? draft = null)
    {
        var document = draft ?? (await models.ReadAsync(project, token)).Document;
        var joinTables = JoinTables.Parse(await workspace.ReadModelSnapshotAsync(project, null, token));
        List<PageDataSource> sources = [new(null, ProjectDatabase, "Database",
            [.. document.Models.Where(m => m.Source is null && m.Name.Length > 0).Select(m => ModelOf(m, document, joinTables))])];
        // A database's models whose tables Check again marked missing aren't read.
        sources.AddRange(document.DataSources.Select(s => new PageDataSource(s.Name, s.Name, s.Kind.ToString(),
            [.. document.Models.Where(m => m.Source == s.Name && m.Name.Length > 0 && !m.Missing && !m.Embedded).Select(m => ModelOf(m, document, joinTables))],
            s is { Kind: DataSourceKind.Database, Database.ReadOnly: false })));
        List<PageDataQuery> described = [];
        foreach (var query in saved.ForPages(project))
            if (Describe(query) is { } description)
                described.Add(Definition(query) is var (source, model) && model.Joins.Count > 0 && !description.Summarizes
                    ? description with { Fields = await JoinedFieldsAsync(project, source, model, token) }
                    : description);
        return new PageDataSchema(sources, described);
    }

    /// <summary>
    /// A joined query's fields: its result's columns as Development translates it (the joined
    /// ones named by their join). None when it no longer translates (a join's model or relationship gone).
    /// </summary>
    private async Task<IReadOnlyList<PageDataField>> JoinedFieldsAsync(GearsProject project, string? source, QueryModel query, CancellationToken token)
    {
        try
        {
            TranslatedQuery translated;
            if (source is null)
                translated = await queries.TranslateAsync(project, query, EnvironmentSlug.Development, token);
            else if ((await DataSourcesAsync(project, EnvironmentSlug.Development, token)).FirstOrDefault(s => s.Name == source) is { Kind: DataSourceKind.Database } options)
                translated = DatabaseReads.Translate(options, query);
            else
                return [];
            return [.. translated.Columns.Select(c => new PageDataField(c.Name, c.Type, c.Nullable, QueryValues.OperatorsFor(c.Type)))];
        }
        catch (GearsException)
        {
            return [];
        }
    }

    /// <summary>
    /// A page of rows for a data component, from <paramref name="item"/> on <paramref name="environment"/>'s
    /// data: its filters (with the request's values) and the request's conditions, all of which must hold.
    /// </summary>
    /// <param name="mayRead">
    /// Checks the caller may read the models the query reads, by name (its model, or a saved
    /// query's source and joins), before it runs: model access per User Group. It throws to refuse.
    /// </param>
    /// <param name="limit">
    /// Narrows the query to what the caller may see before it runs: the File Category grants on
    /// the files it reads (<see cref="Querying.FileQueryLimits"/>, File-Storage-Plan S6b step 4c).
    /// </param>
    /// <exception cref="GearsException">It isn't bound, what it names doesn't exist, or the query fails.</exception>
    /// <param name="reader">Who reads it: a saved query's placeholders ({{ user.email }}, dates) are worked out for them (Page-Records-Plan step 4).</param>
    public async Task<PageDataResult> QueryAsync(GearsProject project, EnvironmentSlug environment, DataItem item, PageDataRequest request, CancellationToken token = default,
        Func<IReadOnlyList<string>, Task>? mayRead = null, Func<QueryModel, Task>? limit = null, Querying.QueryReader? reader = null)
    {
        string? source;
        QueryModel query;
        if (!string.IsNullOrEmpty(item.Query))
        {
            var found = saved.ForPage(project, item.Query)
                ?? throw new GearsException(GearsError.NotFound, "The saved query is gone, or isn't shared. Choose a shared query made in Queries.");
            (source, query) = Definition(found) ?? throw new GearsException(GearsError.Validation, $"{found.Name} couldn't be read.");
            if (Querying.QueryPlaceholders.Has(query))
                query = Querying.QueryPlaceholders.Resolve(query, reader ?? throw new GearsException(GearsError.Validation, $"{found.Name} reads who's asking: it's read for a signed-in person."));
            if (Summarizes(request))
            {
                // A chart totals a saved query's rows, unless the query totals them itself.
                if (query.GroupBy.Count > 0 || query.Aggregates.Count > 0)
                    throw new GearsException(GearsError.Validation, $"{found.Name} already groups and totals its rows: map its columns instead.");
                query.GroupBy = request.GroupBy ?? [];
                query.Aggregates = request.Aggregates ?? [];
                query.Columns = [];
                // Its own order names its fields, which the groups don't have: the chart's (or none) instead.
                query.Sort = [];
            }
            if (request.Filter is { Children.Count: > 0 } extra)
                query.Filter = query.Filter is { Children.Count: > 0 } own
                    ? new FilterGroup { Logic = FilterLogic.And, Children = [own, extra] }
                    : extra;
        }
        else if (!string.IsNullOrEmpty(item.Model))
        {
            source = string.IsNullOrEmpty(item.Source) ? null : item.Source;
            List<FilterNode> conditions = [.. ConditionsOf(item, request.Values)];
            // One record (Page-Records-Plan step 2): the one its Record id names, which the page works out and sends as $record; none without one.
            if (item.One)
                conditions.Add(RecordCondition(item, request.Values));
            if (request.Filter is { Children.Count: > 0 } extra)
                conditions.Add(extra);
            query = new QueryModel
            {
                Source = item.Model,
                Filter = conditions.Count > 0 ? new FilterGroup { Logic = FilterLogic.And, Children = conditions } : null,
                GroupBy = request.GroupBy ?? [],
                Aggregates = request.Aggregates ?? []
            };
            if (item.Sort is { } own && !Summarizes(request))
                query.Sort = [new QuerySort(own.Field, own.Descending)];
        }
        else
            throw new GearsException(GearsError.Validation, $"{item.Name} reads nothing yet: choose its model or saved query.");

        // An External Data Source's query is checked as it is; the Project Database's once its joins are worked out (a join along a relation names no source until then).
        if (mayRead is not null && source is not null)
            await mayRead([query.Source, .. query.Joins.Select(j => j.Source)]);
        if (request.Sort is { Count: > 0 } sort)
            query.Sort = sort;
        query.Skip = Math.Max(request.Skip, 0);
        query.Take = item.One ? 1 : Math.Clamp(request.Take, 1, QueryRunner.MaxRows);

        QueryResult result;
        if (source is null)
            (_, result) = await queries.RunAsync(project, query, environment, token, async expanded =>
            {
                if (mayRead is not null)
                    await mayRead([expanded.Source, .. expanded.Joins.Select(j => j.Source)]);
                if (limit is not null)
                    await limit(expanded);
            });
        else
        {
            var options = (await DataSourcesAsync(project, environment, token)).FirstOrDefault(s => s.Name == source)
                ?? throw new GearsException(GearsError.NotFound, $"There's no External Data Source {source} in {environment}.");
            result = options.Kind == DataSourceKind.Database
                ? WithKeys(options, query, (await databases.RunAsync(project, environment, options, query, token)).Result)
                : await loads.QueryForPagesAsync(project, environment, options, query, await ConvertersAsync(project, environment, token), token);
        }
        var related = request.Related is { Count: > 0 } asked
            ? source is null
                ? await RelatedAsync(project, environment, query.Source, result, asked, token)
                : await DatabaseRelatedAsync(project, environment, source, query.Source, result, asked, token)
            : null;
        var included = string.IsNullOrEmpty(item.Query) && item.Include is { Count: > 0 } include && !Summarizes(request)
            ? await IncludedAsync(project, environment, source, query.Source, result, include, mayRead, limit, token)
            : null;
        return new PageDataResult(result.Columns, result.Rows, result.Total, related, included);
    }

    /// <summary>
    /// The records a page's rows' relations point to, for each relation the item includes
    /// (Related-Records-Plan steps 1 and 2), each read as the item's own model is: the caller must
    /// be able to read the target (one they can't is left out), and a File model's grants narrow it.
    /// <list type="bullet">
    /// <item>A has-one: one <c>In</c> read of the target by the rows' keys, all of its fields; by key.</item>
    /// <item>A has-many: the item's model joined along the relation for the rows' keys (a key the
    /// targets hold, or a many-to-many's join table), and the matches counted; by the row's key, at
    /// most <see cref="MaxIncludedPerRow"/> each, <see cref="QueryRunner.MaxRows"/> in all, with
    /// whether there are more.</item>
    /// </list>
    /// </summary>
    private async Task<Dictionary<string, PageDataIncluded>> IncludedAsync(GearsProject project, EnvironmentSlug environment,
        string? source, string modelName, QueryResult result, List<string> include, Func<IReadOnlyList<string>, Task>? mayRead, Func<QueryModel, Task>? limit,
        CancellationToken token)
    {
        Dictionary<string, PageDataIncluded> found = [];
        DataSourceOptions? options = null;
        List<IncludeRead> includes;
        if (source is null)
        {
            var document = await DocumentAsync(project, environment, token);
            if (document.Models.FirstOrDefault(m => m.Name == modelName && m.Source is null) is not { } own)
                return found;
            includes = IncludesOf(own, document, await JoinTablesAsync(project, environment, token));
        }
        else
        {
            options = (await DataSourcesAsync(project, environment, token)).FirstOrDefault(s => s.Name == source);
            if (options is not { Kind: DataSourceKind.Database, Models: { } models } || models.FirstOrDefault(m => m.Name == modelName) is not { } own)
                return found;
            includes = DatabaseIncludesOf(own, models);
        }
        var names = result.Columns.Select(c => c.Name).ToList();
        foreach (var name in include.Distinct(StringComparer.Ordinal).Take(MaxIncludes))
        {
            if (includes.FirstOrDefault(i => i.Include.Name == name) is not { } relation || names.IndexOf(relation.Include.Key) is var index && index < 0)
                continue;
            var keys = result.Rows.Select(r => KeyText(r[index])).Where(k => k.Length > 0).Distinct().Take(QueryRunner.MaxRows).ToList();
            if (keys.Count == 0)
            {
                found[name] = new(relation.Include.Key, relation.Include.Many, []);
                continue;
            }
            async Task<QueryResult> Run(QueryModel read) => options is null
                ? (await queries.RunAsync(project, read, environment, token, limit)).Result
                : (await databases.RunAsync(project, environment, options, read, token)).Result;
            FilterGroup Keyed(string field) => new() { Children = [new FilterCondition { Field = field, Operator = FilterOperator.In, Values = keys }] };
            try
            {
                if (mayRead is not null)
                    await mayRead([relation.Include.Target]);
                if (!relation.Include.Many)
                {
                    var records = await Run(new QueryModel { Source = relation.Include.Target, Filter = Keyed(relation.TargetKey), Take = QueryRunner.MaxRows });
                    var columns = records.Columns.Select(c => c.Name).ToList();
                    var at = columns.IndexOf(relation.TargetKey);
                    if (at >= 0)
                        found[name] = new(relation.Include.Key, false, records.Rows.Where(r => KeyText(r[at]).Length > 0).GroupBy(r => KeyText(r[at]))
                            .ToDictionary(g => g.Key, g => (object)Record(columns, g.First(), null)));
                    continue;
                }
                // The many side: counted per row, then read in one go, the rows' keys in order.
                QueryJoin Join() => new() { Name = name, Source = relation.Include.Target, Relation = relation.Relation, Kind = JoinKind.Inner };
                var counts = await Run(new QueryModel
                {
                    Source = modelName, Joins = [Join()], Filter = Keyed(relation.Include.Key),
                    GroupBy = [new QueryGroup(relation.Include.Key)], Aggregates = [new QueryAggregate(AggregateFunction.Count, Name: "n")]
                });
                var rows = await Run(new QueryModel
                {
                    Source = modelName, Joins = [Join()], Filter = Keyed(relation.Include.Key),
                    Sort = [new QuerySort(relation.Include.Key)], Take = QueryRunner.MaxRows
                });
                var lists = counts.Rows.Where(r => KeyText(r[0]).Length > 0)
                    .ToDictionary(r => KeyText(r[0]), r => (Count: Convert.ToInt64(r[1], System.Globalization.CultureInfo.InvariantCulture), Records: new List<Dictionary<string, object?>>()));
                var columnsOf = rows.Columns.Select(c => c.Name).ToList();
                var keyAt = columnsOf.IndexOf(relation.Include.Key);
                foreach (var row in rows.Rows)
                    if (keyAt >= 0 && lists.TryGetValue(KeyText(row[keyAt]), out var list) && list.Records.Count < MaxIncludedPerRow)
                        list.Records.Add(Record(columnsOf, row, name + "."));
                found[name] = new(relation.Include.Key, true,
                    lists.ToDictionary(l => l.Key, l => (object)new PageDataIncludedList(l.Value.Records, l.Value.Count > l.Value.Records.Count)));
            }
            catch (GearsException e) when (e.Error == GearsError.Forbidden)
            {
                // Not the reader's to see: the rows come without it.
            }
        }
        return found;
    }

    /// <summary>A row's values by field: all of them, or a join's (named <c>{prefix}Field</c>), without the prefix.</summary>
    private static Dictionary<string, object?> Record(List<string> columns, object?[] row, string? prefix)
    {
        Dictionary<string, object?> record = [];
        for (var i = 0; i < columns.Count; i++)
            if (prefix is null)
                record[columns[i]] = row[i];
            else if (columns[i].StartsWith(prefix, StringComparison.Ordinal))
                record[columns[i][prefix.Length..]] = row[i];
        return record;
    }

    /// <summary>A relation a data item can include, and how it's read: a has-one by its target's key, a has-many along its join relation.</summary>
    private sealed record IncludeRead(PageDataInclude Include, string TargetKey, string? Relation = null);

    /// <summary>
    /// The relations a Project Database model's data item can include: its has-ones to another of
    /// its models (by <see cref="ModelMapper.ForeignKeyOf"/>), and its has-manys to them as queries
    /// join them (<see cref="QueryRelations.Of"/>: a key the targets hold, or a many-to-many's join
    /// table, which needs <paramref name="joinTables"/>). Not a dataset's (a key's name comes with
    /// <c>Related</c>), not one other models hold, and not a list stored with the record.
    /// </summary>
    private static List<IncludeRead> IncludesOf(RecordModel model, ModelDocument document, IReadOnlyList<JoinTable> joinTables)
    {
        bool IsModel(string name) => document.Models.Any(m => m.Name == name && m.Source is null);
        List<IncludeRead> found = [];
        foreach (var relation in model.Relations.Where(r => r.Kind == RelationKind.HasOne && r.Name.Length > 0 && IsModel(r.Target)))
            if (ModelMapper.ForeignKeyOf(relation) is { } key)
                found.Add(new(new PageDataInclude(relation.Name, relation.Target, key), "Id"));
        foreach (var many in QueryRelations.Of(document, model.Name, joinTables).Where(r => r.Many && !r.Name.Contains('.') && IsModel(r.Target)))
            if (many.Link is not null || many.On is [{ From: "Id" }])
                found.Add(new(new PageDataInclude(many.Name, many.Target, "Id", Many: true), "Id", many.Name));
        return found;
    }

    /// <summary>
    /// The relations a Database Data Source's model's data item can include: its foreign keys to a
    /// model of the same database with one key, and the has-manys that are another's foreign key
    /// back to it (<see cref="QueryRelations.OfDatabase"/>), by one key column.
    /// </summary>
    private static List<IncludeRead> DatabaseIncludesOf(RecordModel model, IReadOnlyList<RecordModel> models)
    {
        List<IncludeRead> found = [];
        foreach (var relation in model.Relations.Where(r => r.Kind == RelationKind.HasOne && r.Name.Length > 0 && !r.Missing))
        {
            if (relation.ForeignKey is not { Length: > 0 } foreign || !model.Properties.Any(p => p.Name == foreign && !p.Missing)
                || models.FirstOrDefault(m => m.Name == relation.Target && !m.Missing) is not { } target)
                continue;
            var keys = target.Properties.Where(p => p.Key is not null && !p.Missing).ToList();
            if (keys.Count == 1)
                found.Add(new(new PageDataInclude(relation.Name, relation.Target, foreign), keys[0].Name));
        }
        // A database's has-manys are mostly the other side of another table's foreign key, which this
        // model doesn't list: named by that model in the plural (CrmContacts), and by the key's
        // relation too when that model has several back to this one (CrmContactsByAccount).
        var many = QueryRelations.OfDatabase(models, model.Name).Where(r => r.Many && r.On.Count == 1).ToList();
        HashSet<string> taken = [.. model.Properties.Select(p => p.Name), .. model.Relations.Select(r => r.Name), .. found.Select(f => f.Include.Name)];
        foreach (var relation in many)
        {
            var dot = relation.Name.IndexOf('.');
            var plural = relation.Target.EndsWith('s') ? relation.Target : relation.Target + "s";
            var name = dot < 0 ? relation.Name
                : many.Count(r => r.Target == relation.Target && r.Name.Contains('.')) > 1 ? $"{plural}By{relation.Name[(dot + 1)..]}" : plural;
            if (dot >= 0 && !taken.Add(name))
                continue;
            found.Add(new(new PageDataInclude(name, relation.Target, relation.On[0].From, Many: true), relation.On[0].To, relation.Name));
        }
        return found;
    }

    /// <summary>The join tables of <paramref name="environment"/>'s database, from the model snapshot at its commit, for many-to-manys.</summary>
    private async Task<IReadOnlyList<JoinTable>> JoinTablesAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
        => JoinTables.Parse(await workspace.ReadModelSnapshotAsync(project, environment.IsDevelopment ? null : environments.Info(project, environment).AppliedCommit, token));

    /// <summary>The most records one read of <see cref="RecordsAsync"/> gives.</summary>
    public const int MaxRecordKeys = 100;

    /// <summary>
    /// The models a page's (or a module's, or the footer's) expressions read with <c>record()</c>,
    /// with their data source (null for the Project Database), from every text it holds: what the
    /// page-data route lets it read by key (Related-Records-Plan step 5).
    /// </summary>
    public static IReadOnlySet<(string Model, string? Source)> RecordsNamed(PageDocument page)
    {
        HashSet<(string, string?)> found = [];
        Stack<JsonNode?> left = new([JsonSerializer.SerializeToNode(page, Json)]);
        while (left.Count > 0)
            switch (left.Pop())
            {
                case JsonObject o:
                    foreach (var (_, v) in o)
                        left.Push(v);
                    break;
                case JsonArray a:
                    foreach (var v in a)
                        left.Push(v);
                    break;
                case JsonValue v when v.TryGetValue<string>(out var text) && text.Contains("record(", StringComparison.Ordinal):
                    found.UnionWith(PageExpressions.RecordsIn(text));
                    break;
            }
        return found;
    }

    /// <summary>Why <c>record()</c> can't read <paramref name="model"/> of <paramref name="source"/>; null when it can.</summary>
    private static string? RecordProblem(PageDataSchema schema, string model, string? source)
    {
        if (schema.Sources.FirstOrDefault(s => s.Name == source) is not { } found)
            return $"record reads {model} from {source}, and there's no External Data Source {source}.";
        if (found.Kind != "Database")
            return $"record reads {model} from {source}, a file: it reads a model of the Project Database or of a database, by key.";
        return found.Models.Any(m => m.Name == model) ? null
            : $"record reads {model}, and {found.Label} has no model {model}.";
    }

    /// <summary>
    /// Records of a model by their keys, for <c>record('Model', key)</c> (Related-Records-Plan step 5):
    /// the Project Database's by Id, a database's by its one key, all of their fields; by key (a key
    /// without a record isn't there). Read as a data item's model is: <paramref name="mayRead"/>
    /// refuses a model the reader can't read, and <paramref name="limit"/> narrows a File model.
    /// </summary>
    /// <exception cref="GearsException">The model isn't there, it's a file's, a database's has no single key, or more than <see cref="MaxRecordKeys"/> are asked for.</exception>
    public async Task<Dictionary<string, Dictionary<string, object?>>> RecordsAsync(GearsProject project, EnvironmentSlug environment, string model, string? source,
        IReadOnlyList<string> keys, CancellationToken token = default, Func<IReadOnlyList<string>, Task>? mayRead = null, Func<QueryModel, Task>? limit = null)
    {
        var asked = keys.Select(k => k?.Trim() ?? "").Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (asked.Count > MaxRecordKeys)
            throw new GearsException(GearsError.Validation, $"record reads at most {MaxRecordKeys} records at once.");
        if (asked.Count == 0)
            return [];
        string key;
        QueryResult result;
        QueryModel Read(string field) => new()
        {
            Source = model,
            Filter = new FilterGroup { Children = [new FilterCondition { Field = field, Operator = FilterOperator.In, Values = asked }] },
            Take = asked.Count
        };
        if (source is null)
        {
            if ((await DocumentAsync(project, environment, token)).Models.All(m => m.Name != model || m.Source is not null))
                throw new GearsException(GearsError.NotFound, $"The Project Database has no model {model} in {environment}.");
            if (mayRead is not null)
                await mayRead([model]);
            key = "Id";
            // A key that can't be a record's id finds none, rather than refusing the others.
            asked = [.. asked.Where(k => Ternary.Data.Key.TryParse(k, out _))];
            if (asked.Count == 0)
                return [];
            (_, result) = await queries.RunAsync(project, Read(key), environment, token, limit);
        }
        else
        {
            var options = (await DataSourcesAsync(project, environment, token)).FirstOrDefault(s => s.Name == source)
                ?? throw new GearsException(GearsError.NotFound, $"There's no External Data Source {source} in {environment}.");
            if (options.Kind != DataSourceKind.Database)
                throw new GearsException(GearsError.Validation, $"{source} is a file: record reads a model of the Project Database or of a database.");
            var found = options.Models?.FirstOrDefault(m => m.Name == model && !m.Missing)
                ?? throw new GearsException(GearsError.NotFound, $"{source} has no model {model} in {environment}.");
            var keyed = found.Properties.Where(p => p.Key is not null && !p.Missing).ToList();
            if (keyed.Count != 1)
                throw new GearsException(GearsError.Validation, $"{model} has {(keyed.Count == 0 ? "no key" : "a key of several columns")}: record reads a model by one key.");
            if (mayRead is not null)
                await mayRead([model]);
            key = keyed[0].Name;
            var query = Read(key);
            result = WithKeys(options, query, (await databases.RunAsync(project, environment, options, query, token)).Result);
        }
        var columns = result.Columns.Select(c => c.Name).ToList();
        var at = columns.IndexOf(key);
        return at < 0 ? [] : result.Rows.Where(r => KeyText(r[at]).Length > 0).GroupBy(r => KeyText(r[at]))
            .ToDictionary(g => g.Key, g => Record(columns, g.First(), null));
    }

    /// <summary>A key's value as text, as rows and their related records are matched by: invariant, empty for none.</summary>
    private static string KeyText(object? value) => value switch
    {
        null => "",
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    /// <summary>
    /// A database model's rows with their <c>Id</c>: the key columns' values as text, a composite's
    /// separated by commas (<c>7,2</c>), as the app's API routes and writes them, so forms and
    /// Editable tables find each row's record there. Rows grouped and totalled, or without every
    /// key column, have none.
    /// </summary>
    private static QueryResult WithKeys(DataSourceOptions options, QueryModel query, QueryResult result)
    {
        if (query.GroupBy.Count > 0 || query.Aggregates.Count > 0
            || options.Models?.FirstOrDefault(m => m.Name == query.Source) is not { } model)
            return result;
        var names = result.Columns.Select(c => c.Name).ToList();
        var keys = model.Properties.Where(p => p.Key is not null && !p.Missing).OrderBy(p => p.Key).Select(p => names.IndexOf(p.Name)).ToList();
        if (keys.Count == 0 || keys.Contains(-1) || names.Contains("Id"))
            return result;
        return result with
        {
            Columns = [new QueryColumn("Id", QueryFieldType.Text), .. result.Columns],
            Rows = [.. result.Rows.Select(row => (object?[])[string.Join(",", keys.Select(i => KeyText(row[i]))), .. row])]
        };
    }

    /// <summary>
    /// The names of the records a page's relation keys point to, for each key column asked for: a
    /// model's by its display property (<see cref="DisplayOf"/>), a dataset's by its display value.
    /// A column that isn't a relation's key, or whose records can't be read, is left out.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, string?>>> RelatedAsync(GearsProject project, EnvironmentSlug environment, string modelName,
        QueryResult result, List<string> columns, CancellationToken token)
    {
        Dictionary<string, Dictionary<string, string?>> found = [];
        var document = await DocumentAsync(project, environment, token);
        if (document.Models.FirstOrDefault(m => m.Name == modelName && m.Source is null) is not { } model)
            return found;
        foreach (var column in columns.Distinct(StringComparer.Ordinal).Take(20))
        {
            var index = result.Columns.Select(c => c.Name).ToList().IndexOf(column);
            var key = ModelMapper.ForeignKeysOf(document, model).FirstOrDefault(k => k.Name == column);
            if (index < 0 || key is null)
                continue;
            var keys = result.Rows.Select(r => r[index]?.ToString()).OfType<string>().Where(k => k.Length > 0).Distinct().Take(QueryRunner.MaxRows).ToList();
            if (keys.Count == 0)
            {
                found[column] = [];
                continue;
            }
            var (target, display) = TargetOf(document, key.Target);
            if (target is null || display == "Id")
                continue;
            try
            {
                var from = QuerySchema.Build(new ModelDocument { Models = [target] }, project.Provider)[0].Source;
                var names = await queries.RunOnAsync(project, from, new QueryModel
                {
                    Source = target.Name,
                    Columns = ["Id", display],
                    Filter = new FilterGroup { Children = [new FilterCondition { Field = "Id", Operator = FilterOperator.In, Values = keys }] },
                    Take = QueryRunner.MaxRows
                }, environment, token);
                found[column] = names.Rows.Where(r => r[0] is not null).GroupBy(r => r[0]!.ToString()!).ToDictionary(g => g.Key, g => g.First()[1]?.ToString());
            }
            catch (GearsException)
            {
                // Shown as keys.
            }
        }
        return found;
    }

    /// <summary>
    /// For a Database Data Source's model: the names of the records its foreign keys point to,
    /// read from the same database, by the target's key and its display property. Files have none.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, string?>>> DatabaseRelatedAsync(GearsProject project, EnvironmentSlug environment, string source,
        string modelName, QueryResult result, List<string> columns, CancellationToken token)
    {
        Dictionary<string, Dictionary<string, string?>> found = [];
        var options = (await DataSourcesAsync(project, environment, token)).FirstOrDefault(s => s.Name == source);
        if (options is not { Kind: DataSourceKind.Database, Models: { } models } || models.FirstOrDefault(m => m.Name == modelName) is not { } model)
            return found;
        foreach (var column in columns.Distinct(StringComparer.Ordinal).Take(20))
        {
            var index = result.Columns.Select(c => c.Name).ToList().IndexOf(column);
            if (index < 0 || DatabaseTargetOf(models, model, column) is not var (target, key, display))
                continue;
            var keys = result.Rows.Select(r => r[index]?.ToString()).OfType<string>().Where(k => k.Length > 0).Distinct().Take(QueryRunner.MaxRows).ToList();
            if (keys.Count == 0)
            {
                found[column] = [];
                continue;
            }
            try
            {
                var names = await databases.RunOnAsync(project, environment, options, QuerySchema.ForDatabase(target), new QueryModel
                {
                    Source = target.Name,
                    Columns = [key, display],
                    Filter = new FilterGroup { Children = [new FilterCondition { Field = key, Operator = FilterOperator.In, Values = keys }] },
                    Take = QueryRunner.MaxRows
                }, token);
                found[column] = names.Rows.Where(r => r[0] is not null).GroupBy(r => r[0]!.ToString()!).ToDictionary(g => g.Key, g => g.First()[1]?.ToString());
            }
            catch (GearsException)
            {
                // Shown as keys.
            }
        }
        return found;
    }

    /// <summary>
    /// What a database model's property points to through a foreign key: the target (of the same
    /// database, not missing), its key (one column) and the text that names its records.
    /// </summary>
    private static (RecordModel Target, string Key, string Display)? DatabaseTargetOf(IEnumerable<RecordModel> models, RecordModel model, string property)
    {
        if (model.Relations.FirstOrDefault(r => r.ForeignKey == property && !r.Missing) is not { } relation
            || models.FirstOrDefault(m => m.Name == relation.Target && !m.Missing) is not { } target)
            return null;
        var keys = target.Properties.Where(p => p.Key is not null && !p.Missing).ToList();
        var display = DisplayOf(target);
        return keys.Count == 1 && display != "Id" && target.Properties.Any(p => p.Name == display && !p.Missing)
            ? (target, keys[0].Name, display)
            : null;
    }

    /// <summary>What a key points to, and the property that names its records: a model of the Project Database, or a dataset.</summary>
    private static (RecordModel? Target, string Display) TargetOf(ModelDocument document, string name)
        => document.Models.FirstOrDefault(m => m.Name == name && m.Source is null) is { } other
            ? (other, DisplayOf(other))
            : document.Datasets.FirstOrDefault(d => d.Name == name) is { } dataset
                ? (Datasets.Record(dataset), Datasets.DisplayProperty)
                : (null, "Id");

    /// <summary>
    /// The records a Project Database model's relation key can point to, for an Editable table's
    /// editor: each one's key and name (by the target's display property), in name order, at most
    /// <see cref="QueryRunner.MaxRows"/>.
    /// </summary>
    /// <exception cref="GearsException">The model or field doesn't exist, or the field isn't a relation's key.</exception>
    /// <param name="mayRead">Checks the caller may read the model and the one its key points to, as <see cref="QueryAsync"/>'s.</param>
    public async Task<PageDataChoices> ChoicesAsync(GearsProject project, EnvironmentSlug environment, PageDataChoicesRequest request, CancellationToken token = default,
        Func<IReadOnlyList<string>, Task>? mayRead = null)
    {
        var document = await DocumentAsync(project, environment, token);
        var model = document.Models.FirstOrDefault(m => m.Name == request.Model && m.Source is null)
            ?? throw new GearsException(GearsError.NotFound, $"The Project Database has no model {request.Model} in {environment}.");
        var key = ModelMapper.ForeignKeysOf(document, model).FirstOrDefault(k => k.Name == request.Field)
            ?? throw new GearsException(GearsError.Validation, $"{model.Name}.{request.Field} isn't a relation's key.");
        var (target, display) = TargetOf(document, key.Target);
        if (target is null)
            throw new GearsException(GearsError.NotFound, $"{key.Target}, which {model.Name}.{request.Field} points to, isn't in {environment}.");
        if (mayRead is not null)
            await mayRead([model.Name, target.Name]);
        var from = QuerySchema.Build(new ModelDocument { Models = [target] }, project.Provider)[0].Source;
        var found = await queries.RunOnAsync(project, from, new QueryModel
        {
            Source = target.Name,
            Columns = display == "Id" ? ["Id"] : ["Id", display],
            Sort = [new QuerySort(display)],
            Take = QueryRunner.MaxRows
        }, environment, token);
        var choices = found.Rows.Where(r => r[0] is not null)
            .Select(r => new PageDataChoice(r[0]!.ToString()!, r.Length > 1 ? r[1]?.ToString() : r[0]!.ToString())).ToList();
        return new PageDataChoices(choices, found.Total is { } total && total > choices.Count);
    }

    /// <summary>
    /// A data item's filters as conditions: fixed ones as they are, and those taking another
    /// component's value (or an expression's, as <c>$expr{n}</c>) with its value from
    /// <paramref name="values"/>; while it's empty, as the filter's When empty says: left out (the
    /// default), no row, or rows whose field is empty.
    /// </summary>
    public static IEnumerable<FilterNode> ConditionsOf(DataItem item, IReadOnlyDictionary<string, JsonElement>? values)
    {
        var index = -1;
        foreach (var filter in item.Filters)
        {
            index++;
            var condition = new FilterCondition { Field = filter.Field, Operator = filter.Operator };
            if (filter.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty)
            {
                yield return condition;
                continue;
            }
            var many = filter.Operator is FilterOperator.Between or FilterOperator.In or FilterOperator.NotIn;
            List<string> given;
            if (!string.IsNullOrEmpty(filter.Component) || !string.IsNullOrEmpty(filter.Expression))
            {
                var key = !string.IsNullOrEmpty(filter.Expression) ? ExpressionValue(index) : filter.Component!;
                given = values is not null && values.TryGetValue(key, out var value)
                    ? value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray().Select(TextOf).OfType<string>()] : TextOf(value) is { } one ? [one] : []
                    : [];
                if (given.Count == 0 || filter.Operator == FilterOperator.Between && given.Count != 2)
                {
                    switch (filter.WhenEmpty ?? FilterWhenEmpty.Skip)
                    {
                        case FilterWhenEmpty.None:
                            yield return Nothing(filter.Field);
                            break;
                        case FilterWhenEmpty.Empty:
                            yield return new FilterCondition { Field = filter.Field, Operator = FilterOperator.IsEmpty };
                            break;
                    }
                    continue;
                }
            }
            else
                given = many ? [.. (filter.Values ?? []).Where(v => v.Length > 0)] : [filter.Value ?? ""];
            if (filter.Operator == FilterOperator.Between && given.Count != 2 || many && given.Count == 0)
                continue;
            if (many)
                condition.Values = given;
            else
                condition.Value = given[0];
            yield return condition;
        }
    }

    /// <summary>The value the page sends a one-record item's Record id as.</summary>
    public const string RecordValue = "$record";

    /// <summary>The value the page sends a filter's expression's value as: <c>$expr{n}</c>, n its place in the item's filters.</summary>
    public static string ExpressionValue(int index) => $"$expr{index}";

    /// <summary>A condition no row meets: the field empty and not.</summary>
    private static FilterGroup Nothing(string field) => new()
    {
        Logic = FilterLogic.And,
        Children = [new FilterCondition { Field = field, Operator = FilterOperator.IsEmpty }, new FilterCondition { Field = field, Operator = FilterOperator.IsNotEmpty }]
    };

    /// <summary>
    /// A one-record item's condition: its record field equals the Record id the page sent; with
    /// none, a condition no record meets (the field empty and not), so it loads none.
    /// </summary>
    public static FilterNode RecordCondition(DataItem item, IReadOnlyDictionary<string, JsonElement>? values)
        => values is not null && values.TryGetValue(RecordValue, out var id) && TextOf(id) is { } text
            ? new FilterCondition { Field = item.KeyField, Operator = FilterOperator.Equals, Value = text }
            : Nothing(item.KeyField);

    /// <summary>A component's value as the query takes it (invariant text); <see langword="null"/> when it's empty.</summary>
    private static string? TextOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is { } text && text.Trim().Length > 0 ? text : null,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    /// <summary>A saved query's columns: those it names, or a summarizing query's groups then totals (named as <c>QueryValues</c> names them: <c>Count</c>, <c>Sum of Total</c>).</summary>
    private static List<string> ColumnsOf(QueryModel model)
        => model.GroupBy.Count > 0 || model.Aggregates.Count > 0
            ? [.. model.GroupBy.Select(g => g.Field), .. model.Aggregates.Select(a => string.IsNullOrWhiteSpace(a.Name)
                ? a.Field is null ? "Count" : $"{a.Function} of {a.Field}"
                : a.Name.Trim())]
            : model.Columns;

    private static bool Summarizes(PageDataRequest request) => request.GroupBy is { Count: > 0 } || request.Aggregates is { Count: > 0 };

    /// <summary>The model document at <paramref name="environment"/>'s commit (Development's head), datasets apart.</summary>
    private async Task<ModelDocument> DocumentAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
    {
        if (environment.IsDevelopment)
            return (await models.ReadAsync(project, token)).Document;
        var commit = environments.Info(project, environment).AppliedCommit
            ?? throw new GearsException(GearsError.Validation, $"{environment} has nothing deployed yet.");
        var document = Datasets.Split(ModelMapper.Read(await workspace.ReadSpecAtAsync(project, commit, token), commit), await workspace.ReadDatasetsAtAsync(project, commit, token));
        if (await workspace.ReadBytesAtAsync(project, commit, ModelFormSettings.Path, token) is { } forms)
            ModelFormSettings.Apply(document.Models, ModelFormSettings.Parse(forms));
        return document;
    }

    /// <summary>The property that names a model's records (in pickers and related columns): Name, Title, Number, Code or Label first, then the first required text, then any text; <c>Id</c> when none is text.</summary>
    public static string DisplayOf(RecordModel model)
    {
        var text = model.Properties.Where(p => p.Type == PropertyType.String).ToList();
        string[] preferred = ["Name", "Title", "Number", "Code", "Label"];
        return text.FirstOrDefault(p => preferred.Any(n => p.Name.EndsWith(n, StringComparison.Ordinal)))?.Name
            ?? text.FirstOrDefault(p => p.Required)?.Name
            ?? text.FirstOrDefault()?.Name
            ?? "Id";
    }

    /// <summary>
    /// What's wrong with <paramref name="page"/>'s data bindings against the head of Development: a
    /// data source, model, field or query that doesn't exist, or a comparison its field's type
    /// doesn't allow. Empty when they fit.
    /// </summary>
    /// <param name="against">What to check against instead of the head (an AI turn's draft, from <see cref="SchemaAsync"/>).</param>
    public async Task<List<PageIssue>> CheckAsync(GearsProject project, PageDocument page, CancellationToken token = default, PageDataSchema? against = null)
    {
        List<PageIssue> issues = [];
        var schema = against;

        // The data items: what they read exists, and their filters and sort fit its fields.
        Dictionary<DataItem, (DataItem Item, IReadOnlyList<PageDataField>? Fields, PageDataQuery? Query, string What)> items = new(ReferenceEqualityComparer.Instance);
        foreach (var (item, owner) in PageRules.Items(page).Where(i => i.Item.IsBound))
        {
            schema ??= await SchemaAsync(project, token);
            void Issue(string message) => issues.Add(new(page.Name, $"{(owner is null ? "" : owner.Name + ".")}data.{item.Name}", message));
            if (!string.IsNullOrEmpty(item.Query))
            {
                if (schema.Queries.FirstOrDefault(q => q.Id == item.Query) is not { } query)
                {
                    Issue("Its saved query is gone, or isn't shared. Choose a shared query made in Queries.");
                    continue;
                }
                if (item.Include is { Count: > 0 })
                    Issue("A saved query includes no relations: its joins add the related fields.");
                var model = schema.Sources.FirstOrDefault(s => s.Name == query.Source)?.Models.FirstOrDefault(m => m.Name == query.Model);
                items[item] = (item, query.Summarizes ? null : query.Fields ?? model?.Fields, query,
                    query.Summarizes ? $"{query.Name}'s columns" : query.Fields is not null ? query.Name : query.Model);
                continue;
            }
            var source = schema.Sources.FirstOrDefault(s => s.Name == (string.IsNullOrEmpty(item.Source) ? null : item.Source));
            if (source is null)
            {
                Issue($"There's no External Data Source {item.Source}.");
                continue;
            }
            if (source.Models.FirstOrDefault(m => m.Name == item.Model) is not { } bound)
            {
                Issue($"{source.Label} has no model {item.Model}.");
                continue;
            }
            foreach (var filter in item.Filters)
            {
                if (bound.Fields.FirstOrDefault(f => f.Name == filter.Field) is not { } field)
                    Issue($"Its filter's field {filter.Field} isn't in {bound.Name}.");
                else if (!field.Operators.Contains(filter.Operator))
                    Issue($"Its filter can't use {filter.Operator} on {field.Name} ({field.Type}).");
            }
            if (item.Sort is { } itemSort && bound.Fields.All(f => f.Name != itemSort.Field))
                Issue($"Its sort's field {itemSort.Field} isn't in {bound.Name}.");
            if (item.Include is { Count: > 0 } include)
            {
                var names = include.Distinct(StringComparer.Ordinal).ToList();
                if (names.Count > MaxIncludes)
                    Issue($"It includes {names.Count} relations; it can include at most {MaxIncludes}.");
                foreach (var name in names.Where(n => bound.Includes?.Any(i => i.Name == n) != true))
                    Issue(bound.Includes is not { Count: > 0 }
                        ? $"It includes {name}, but {bound.Name} has no relations it can include."
                        : $"It includes {name}, which isn't a relation of {bound.Name} it can include ({string.Join(", ", bound.Includes.Select(i => i.Name))}).");
            }
            if (item.One)
            {
                if (bound.Fields.FirstOrDefault(f => f.Name == item.KeyField) is not { } key)
                    Issue($"It finds its record by {item.KeyField}, which isn't in {bound.Name}.");
                else if (!key.Operators.Contains(FilterOperator.Equals))
                    Issue($"It finds its record by {key.Name}, which can't be compared as equal.");
            }
            items[item] = (item, bound.Fields, null, bound.Name);
        }

        // What its record() calls read: a model of the Project Database or of a database (Related-Records-Plan step 5).
        foreach (var (model, source) in RecordsNamed(page))
        {
            schema ??= await SchemaAsync(project, token);
            if (RecordProblem(schema, model, source) is { } problem)
                issues.Add(new(page.Name, "record", problem));
        }

        foreach (var (component, visible, _) in PageRules.Scopes(page))
        {
            if (ComponentCatalog.Find(component.Type) is not { } type)
                continue;
            foreach (var property in type.Properties.Where(p => p.Kind == PropertyKind.Data))
            {
                if (BindingOf(component.Props.GetValueOrDefault(property.Key)) is not { IsBound: true } binding)
                    continue;
                // PageRules says when it names no data item it can read; one that reads nothing yet, or reads what's gone, is the item's issue.
                if (visible.FirstOrDefault(i => i.Name == binding.Item) is not { } seen || !items.TryGetValue(seen, out var read))
                    continue;
                void Add(string message) => issues.Add(new(page.Name, $"{component.Name}.{property.Key}", message));

                IReadOnlyList<PageDataField>? fields = null;
                var mapping = type.Properties.FirstOrDefault(p => p.Kind == PropertyKind.Chart) is { } chartProperty
                    ? MappingOf(component.Props.GetValueOrDefault(chartProperty.Key))
                    : null;
                void CheckChart(IReadOnlyList<PageDataField>? known, IReadOnlyList<string>? columns, string what)
                {
                    if (mapping is null)
                        return;
                    foreach (var name in FieldsOf(mapping))
                        if (known is not null ? known.All(f => f.Name != name) : columns is not null && !columns.Contains(name))
                            issues.Add(new(page.Name, $"{component.Name}.chart", $"{name} isn't in {what}."));
                    if (known is null)
                        return;
                    foreach (var series in mapping.Series.Where(s => s.Aggregate is "Sum" or "Average" && s.Field is not null))
                        if (known.FirstOrDefault(f => f.Name == series.Field) is { } field
                            && field.Type is not (QueryFieldType.Integer or QueryFieldType.Decimal or QueryFieldType.Double))
                            issues.Add(new(page.Name, $"{component.Name}.chart", $"{series.Aggregate} needs a number; {field.Name} is {field.Type}."));
                }
                // A card's total (the Total property naming this data property) is of the model's fields.
                var totalProperty = type.Properties.FirstOrDefault(p => p.Kind == PropertyKind.Total && DataKeyOf(p.Key) == property.Key);
                var cardTotal = totalProperty is null ? null : component.Props.GetValueOrDefault(totalProperty.Key) as JsonObject;
                void CheckTotal(IReadOnlyList<PageDataField> known, string what)
                {
                    if (cardTotal is null)
                        return;
                    var path = $"{component.Name}.{totalProperty!.Key}";
                    var aggregate = cardTotal["aggregate"]?.GetValue<string>();
                    if (cardTotal["field"]?.GetValue<string>() is { Length: > 0 } name)
                    {
                        if (known.FirstOrDefault(f => f.Name == name) is not { } field)
                            issues.Add(new(page.Name, path, $"{name} isn't in {what}."));
                        else if (aggregate is "Sum" or "Average" && field.Type is not (QueryFieldType.Integer or QueryFieldType.Decimal or QueryFieldType.Double))
                            issues.Add(new(page.Name, path, $"{aggregate} needs a number; {field.Name} is {field.Type}."));
                    }
                    if (cardTotal["trend"]?["field"]?.GetValue<string>() is { Length: > 0 } dateName)
                    {
                        if (known.FirstOrDefault(f => f.Name == dateName) is not { } date)
                            issues.Add(new(page.Name, path, $"{dateName} isn't in {what}."));
                        else if (date.Type is not (QueryFieldType.Date or QueryFieldType.DateTime))
                            issues.Add(new(page.Name, path, $"The periods need a date; {date.Name} is {date.Type}."));
                    }
                }
                // An image grid's fields are its data's.
                var gallery = type.Properties.Any(p => p.Kind == PropertyKind.Gallery) ? component.Props.GetValueOrDefault("gallery") as JsonObject : null;
                void CheckGallery(IReadOnlyList<PageDataField>? known, IReadOnlyList<string>? columns, string what)
                {
                    if (gallery is null)
                        return;
                    foreach (var key in new[] { "image", "caption", "alt" })
                        if (gallery[key]?.GetValue<string>() is { Length: > 0 } name
                            && (known is not null ? known.All(f => f.Name != name) : columns is not null && !columns.Contains(name)))
                            issues.Add(new(page.Name, $"{component.Name}.gallery", $"{name} isn't in {what}."));
                }
                var edits = component.Type == ComponentCatalog.EditableTable;
                var form = component.Type == ComponentCatalog.Form;
                // A read-write database's models save through the app; files and saved queries are read-only.
                var database = string.IsNullOrEmpty(read.Item.Query) && !string.IsNullOrEmpty(read.Item.Source)
                    ? schema!.Sources.FirstOrDefault(s => s.Name == read.Item.Source && s.Kind == nameof(DataSourceKind.Database))
                    : null;
                if ((edits || form) && (!string.IsNullOrEmpty(read.Item.Query) || !string.IsNullOrEmpty(read.Item.Source)) && database is not { Writable: true })
                {
                    var what = read.Query is not null ? "a saved query, which is read-only"
                        : database is not null ? $"{database.Name}, a database on a read-only connection"
                        : "an External Data Source's file, which is read-only";
                    Add(edits
                        ? $"An Editable table edits a model of the Project Database or a read-write database, and {read.Item.Name} reads {what}. Use an Advanced table for it."
                        : $"A form saves a record of a model of the Project Database or a read-write database, and {read.Item.Name} reads {what}.");
                    continue;
                }
                if (read.Query is { } query)
                {
                    fields = read.Fields;
                    if (cardTotal is not null && query.Summarizes)
                        Add($"{query.Name} already groups and totals its rows. A card totals rows itself: choose a query that doesn't, or a model.");
                    else if (fields is not null)
                        CheckTotal(fields, query.Model);
                    CheckChart(fields, query.Summarizes ? query.Columns : null, read.What);
                    CheckGallery(fields, query.Summarizes ? query.Columns : null, read.What);
                    // Its columns name the query's fields, when they're known (its model's, or a joined query's own).
                    if (fields is not null)
                        foreach (var columns in type.Properties.Where(p => p.Kind == PropertyKind.Columns))
                            if (component.Props.GetValueOrDefault(columns.Key) is JsonArray list)
                                foreach (var name in list.Select(c => c?["field"]?.GetValue<string>()).OfType<string>().Where(n => fields.All(f => f.Name != n)))
                                    issues.Add(new(page.Name, $"{component.Name}.{columns.Key}", $"{name} is no longer in {read.What}. Remove its column."));
                    continue;
                }
                fields = read.Fields!;
                var modelName = read.What;
                CheckChart(fields, null, modelName);
                CheckTotal(fields, modelName);
                CheckGallery(fields, null, modelName);
                if (binding.Filter is { } filter)
                {
                    if (fields.FirstOrDefault(f => f.Name == filter.Field) is not { } field)
                        Add($"Its filter's field {filter.Field} isn't in {modelName}.");
                    else if (!field.Operators.Contains(filter.Operator))
                        Add($"Its filter can't use {filter.Operator} on {field.Name} ({field.Type}).");
                }
                if (binding.Sort is { } sort && fields.All(f => f.Name != sort.Field))
                    Add($"Its sort's field {sort.Field} isn't in {modelName}.");

                // A form's inputs edit its model's fields (not its Id).
                if (form)
                    foreach (var input in PageRules.FormsOf(page).Where(f => f.Value == component).Select(f => f.Key))
                        if (input.Props.GetValueOrDefault("field")?.GetValue<string>() is { Length: > 0 } name)
                        {
                            if (name == "Id")
                                issues.Add(new(page.Name, $"{input.Name}.field", "Id is the record's key, which a form doesn't edit."));
                            else if (fields.FirstOrDefault(f => f.Name == name) is not { } edited)
                                issues.Add(new(page.Name, $"{input.Name}.field", $"{name} isn't in {modelName}."));
                            else if (edited.Generated)
                                issues.Add(new(page.Name, $"{input.Name}.field", $"{name} is the record's key, which the database makes, so a form doesn't edit it."));
                        }

                // A List or Grid view's filters and sort choices name the model's fields.
                foreach (var chosen in type.Properties.Where(p => p.Kind == PropertyKind.Fields))
                    if (component.Props.GetValueOrDefault(chosen.Key) is JsonArray names)
                        foreach (var name in names.Select(n => n?.GetValue<string>()).OfType<string>().Where(n => fields.All(f => f.Name != n)))
                            issues.Add(new(page.Name, $"{component.Name}.{chosen.Key}", $"{name} isn't in {modelName}. Remove it from {chosen.Label}."));

                // Its columns name the model's fields.
                foreach (var columns in type.Properties.Where(p => p.Kind == PropertyKind.Columns))
                    if (component.Props.GetValueOrDefault(columns.Key) is JsonArray list)
                    {
                        foreach (var name in list.Select(c => c?["field"]?.GetValue<string>()).OfType<string>().Where(n => fields.All(f => f.Name != n)))
                            issues.Add(new(page.Name, $"{component.Name}.{columns.Key}", $"{name} is no longer in {modelName}. Remove its column."));
                        if (edits)
                            foreach (var name in list.Where(c => c?["editable"] is JsonValue e && e.TryGetValue<bool>(out var on) && on)
                                .Select(c => c?["field"]?.GetValue<string>()).OfType<string>())
                                if (fields.FirstOrDefault(f => f.Name == name) is { } field && !CanEdit(field))
                                    issues.Add(new(page.Name, $"{component.Name}.{columns.Key}", $"{name} can't be edited in a table{(field.Name == "Id" ? ": it's the record's key" : field.Generated ? ": it's the record's key, which the database makes" : ": it's a key that isn't a relation's")}."));
                    }
            }
        }
        return issues;
    }

    /// <summary>The data property a card's Total property totals: <c>compareTotal</c> the <c>compareData</c>, any other <c>data</c>.</summary>
    public static string DataKeyOf(string totalKey) => totalKey == "compareTotal" ? "compareData" : "data";

    /// <summary>A chart property's value as a mapping; <see langword="null"/> when it isn't one.</summary>
    public static ChartMapping? MappingOf(JsonNode? value)
    {
        if (value is not JsonObject)
            return null;
        try
        {
            return value.Deserialize<ChartMapping>(Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The fields a chart's mapping names.</summary>
    public static IEnumerable<string> FieldsOf(ChartMapping mapping)
        => new[] { mapping.X?.Field, mapping.Y, mapping.Size, mapping.SplitBy }
            .Concat(mapping.Series.Select(s => s.Field))
            .OfType<string>().Where(f => f.Length > 0).Distinct(StringComparer.Ordinal);

    /// <summary>Whether an Editable table can edit a field: anything but the record's key and keys that aren't a relation's.</summary>
    public static bool CanEdit(PageDataField field)
        => field.Name != "Id" && !field.Generated && (field.Type is not (QueryFieldType.Key) || field.Relation is not null);

    /// <summary>A data property's value as a binding; <see langword="null"/> when it isn't one.</summary>
    public static DataBinding? BindingOf(JsonNode? value)
    {
        if (value is not JsonObject)
            return null;
        try
        {
            return value.Deserialize<DataBinding>(Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The Converters and their uses as the environment has them, like <see cref="DataSourcesAsync"/>.</summary>
    private async Task<Converters.ConvertersFile> ConvertersAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
    {
        if (environment.IsDevelopment)
            return Converters.ConverterSettings.Read(workspace.Root(project));
        return environments.Info(project, environment).AppliedCommit is { } commit
            ? Converters.ConverterSettings.Parse(await workspace.ReadBytesAtAsync(project, commit, Converters.ConverterSettings.Path, token))
            : new Converters.ConvertersFile();
    }

    private async Task<IReadOnlyList<DataSourceOptions>> DataSourcesAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token)
    {
        if (environment.IsDevelopment)
            return workspace.ReadDataSources(project);
        return environments.Info(project, environment).AppliedCommit is { } commit
            ? await workspace.ReadDataSourcesAtAsync(project, commit, token)
            : throw new GearsException(GearsError.Validation, $"{environment} has nothing deployed yet.");
    }

    private static PageDataModel ModelOf(RecordModel model, ModelDocument document, IReadOnlyList<JoinTable> joinTables)
        => model.Source is not null && document.DataSources.FirstOrDefault(s => s.Name == model.Source) is { Kind: DataSourceKind.Database }
            ? DatabaseModelOf(model, document)
            : new(model.Name,
        [
            // The Project Database's models have an Id and the keys they hold (ForeignKeysOf); a file's only its columns.
            .. model.Source is null ? [new PageDataField("Id", QueryFieldType.Key, false, QueryValues.OperatorsFor(QueryFieldType.Key))] : Array.Empty<PageDataField>(),
            // Lists aren't fields, but Files are: a form's File input takes several.
            .. model.Properties.Where(p => p.Name.Length > 0 && (!p.Array || p.File)).Select(p =>
            {
                var type = QuerySchema.FieldType(p.Type);
                return new PageDataField(p.Name, type, p.Array || p.Nullable || !p.Required, p.Array ? [] : QueryValues.OperatorsFor(type), File: p.File,
                    Form: p.Form is { IsEmpty: false } ? p.Form : null, Multiple: p.Array);
            }),
            .. model.Source is null
                ? ModelMapper.ForeignKeysOf(document, model).DistinctBy(k => k.Name).Select(k =>
                    new PageDataField(k.Name, QueryFieldType.Key, true, QueryValues.OperatorsFor(QueryFieldType.Key), RelationOf(k.Target, document)))
                : []
        ], model.Source is null ? [.. IncludesOf(model, document, joinTables).Select(i => i.Include)] : null);

    /// <summary>
    /// A Database Data Source's model: its columns (not those Check again marked missing), each
    /// foreign key's naming the record it points to, and its form settings. With a key, also its
    /// <c>Id</c>: the key as text (<see cref="WithKeys"/>), which can't be filtered or sorted on.
    /// </summary>
    private static PageDataModel DatabaseModelOf(RecordModel model, ModelDocument document)
        => new(model.Name,
        [
            .. model.Properties.Any(p => p.Key is not null && !p.Missing) ? [new PageDataField("Id", QueryFieldType.Text, false, [])] : Array.Empty<PageDataField>(),
            // As its query source has them: a document's lists of values aren't fields, an ObjectId is a key.
            .. model.Properties.Where(p => p.Name.Length > 0 && !p.Missing && !p.Array).Select(p =>
            {
                var type = QuerySchema.IsObjectId(p) ? QueryFieldType.Key : QuerySchema.FieldType(p.Type);
                var target = DatabaseTargetOf(document.Models.Where(m => m.Source == model.Source), model, p.Name);
                return new PageDataField(p.Name, type, p.Nullable || !p.Required, QueryValues.OperatorsFor(type),
                    target is var (to, _, display) ? new PageDataRelation(to.Name, display, false) : null,
                    Form: p.Form is { IsEmpty: false } ? p.Form : null, Generated: DatabaseCode.MadeByDatabase(model, p));
            })
        ], [.. DatabaseIncludesOf(model, [.. document.Models.Where(m => m.Source == model.Source)]).Select(i => i.Include)]);

    private static PageDataRelation? RelationOf(string name, ModelDocument document)
        => document.Models.FirstOrDefault(m => m.Name == name && m.Source is null) is { } target
            ? new PageDataRelation(target.Name, DisplayOf(target), false)
            : document.Datasets.FirstOrDefault(d => d.Name == name) is { } dataset
                ? new PageDataRelation(name, Datasets.DisplayProperty, true,
                    [.. dataset.Values.Select(v => new PageDataChoice(v.Value, string.IsNullOrEmpty(v.Display) ? v.Value : v.Display))])
                : null;

    private static PageDataQuery? Describe(SavedQuery query)
        => Definition(query) is var (source, model)
            ? new PageDataQuery(query.Id.ToString(), query.Name, source, model.Source, ColumnsOf(model), model.GroupBy.Count > 0 || model.Aggregates.Count > 0)
            : null;

    /// <summary>A builder query's definition: its data source (<see langword="null"/> for the Project Database) and the query.</summary>
    private static (string? Source, QueryModel Query)? Definition(SavedQuery query)
    {
        if (query.Mode != SavedQueryMode.Builder)
            return null;
        try
        {
            var json = JsonNode.Parse(query.Definition);
            var model = json?.Deserialize<QueryModel>(Json);
            if (model is null || string.IsNullOrEmpty(model.Source))
                return null;
            var source = json?["dataSource"]?.GetValue<string>();
            // Conditions saved without their value are left out, as the Query Builder runs it.
            model.Filter = Complete(model.Filter);
            // The Query Builder leaves the Project Database out (or, in its own terms, "@project").
            return (string.IsNullOrEmpty(source) || source is ProjectDatabase or "@project" ? null : source, model);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The filter without its unfinished conditions (no value yet; Between without both, In without
    /// one) and without groups left empty by that: the Query Builder marks them and leaves them out.
    /// </summary>
    internal static FilterGroup? Complete(FilterGroup? group)
    {
        if (group is null)
            return null;
        var children = new List<FilterNode>();
        foreach (var child in group.Children)
        {
            switch (child)
            {
                case FilterCondition condition when !NeedsValue(condition):
                    children.Add(condition);
                    break;
                case FilterGroup inner when Complete(inner) is { Children.Count: > 0 } kept:
                    children.Add(kept);
                    break;
            }
        }
        return new FilterGroup { Logic = group.Logic, Children = children };
    }

    private static bool NeedsValue(FilterCondition condition) => condition.Operator switch
    {
        FilterOperator.IsEmpty or FilterOperator.IsNotEmpty => false,
        FilterOperator.Between => (condition.Values ?? []).Count(v => !string.IsNullOrWhiteSpace(v)) < 2,
        FilterOperator.In or FilterOperator.NotIn => !(condition.Values ?? []).Any(v => !string.IsNullOrWhiteSpace(v)),
        _ => string.IsNullOrWhiteSpace(condition.Value)
    };
}
