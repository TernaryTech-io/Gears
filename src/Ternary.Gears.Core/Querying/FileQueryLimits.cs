using Ternary.Data;
using Ternary.Data.Query;

namespace Ternary.Gears.Querying;

/// <summary>
/// The File Category grants in queries (File-Storage-Plan S6b step 4c): a query that reads the
/// catalog's files (<see cref="QuerySchema.FilesSource"/>) reads only those the caller may see. As
/// the main source, its filter gains their file types; as a joined source (a record's
/// <c>Files</c>, a file type's <c>File</c>), the join gains them as its own condition
/// (<see cref="QueryJoin.Where"/>), so a hidden file just isn't joined and its record stays.
/// </summary>
public static class FileQueryLimits
{
    /// <summary>Narrows <paramref name="query"/>'s reads of the files to what <paramref name="seen"/> lets the caller see; nothing changes for every file.</summary>
    public static void Apply(QueryModel query, FileVisibility seen)
    {
        if (seen.IsAll && seen.Unclassified)
            return;
        if (string.Equals(query.Source, QuerySchema.FilesSource, StringComparison.OrdinalIgnoreCase))
            query.Filter = And(query.Filter, Seen(seen));
        foreach (var join in query.Joins.Where(j => string.Equals(j.Source, QuerySchema.FilesSource, StringComparison.OrdinalIgnoreCase)))
            join.Where = And(join.Where, Seen(seen));
    }

    /// <summary>The files seen, by their <c>FileType</c>: one of the types seen, or none (Unclassified) when that's seen.</summary>
    public static FilterGroup Seen(FileVisibility seen)
    {
        const string field = nameof(FileRecord.FileType);
        List<FilterNode> any = [];
        if (seen.IsAll)
            any.Add(new FilterCondition { Field = field, Operator = FilterOperator.IsNotEmpty });
        else if (seen.Types.Count > 0)
            any.Add(new FilterCondition { Field = field, Operator = FilterOperator.In, Values = [.. seen.Types.Order(StringComparer.Ordinal)] });
        if (seen.Unclassified)
            any.Add(new FilterCondition { Field = field, Operator = FilterOperator.IsEmpty });
        // Nothing seen: a condition no file meets.
        if (any.Count == 0)
            return new FilterGroup
            {
                Logic = FilterLogic.And,
                Children = [new FilterCondition { Field = field, Operator = FilterOperator.IsEmpty }, new FilterCondition { Field = field, Operator = FilterOperator.IsNotEmpty }]
            };
        return new FilterGroup { Logic = FilterLogic.Or, Children = any };
    }

    private static FilterGroup And(FilterGroup? own, FilterGroup limit)
        => own is { Children.Count: > 0 } ? new FilterGroup { Logic = FilterLogic.And, Children = [own, limit] } : limit;
}
