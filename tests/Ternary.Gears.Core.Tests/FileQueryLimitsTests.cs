using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>File-Storage-Plan S6b step 4c: queries read only the files the caller may see.</summary>
public class FileQueryLimitsTests
{
    private static QueryModel Query() => new()
    {
        Source = "Files",
        Filter = new FilterGroup { Children = [new FilterCondition { Field = "FileName", Operator = FilterOperator.EndsWith, Value = ".pdf" }] },
        Joins =
        [
            new QueryJoin { Name = "Lease", Source = "Lease", On = [new JoinMatch("Id", "Id")] },
            new QueryJoin { Name = "Again", Source = "Files", Kind = JoinKind.Left, On = [new JoinMatch("Id", "Id")] }
        ]
    };

    [Fact]
    public void Every_file_seen_changes_nothing()
    {
        var query = Query();
        FileQueryLimits.Apply(query, FileVisibility.All);
        Assert.Single(query.Filter!.Children);
        Assert.Null(query.Joins[1].Where);
    }

    [Fact]
    public void The_files_source_is_filtered_and_its_joins_get_a_condition()
    {
        var query = Query();
        FileQueryLimits.Apply(query, FileVisibility.Of(["Lease", "Invoice"], unclassified: true));

        // The main source: its own filter and the limit, both.
        Assert.Equal(FilterLogic.And, query.Filter!.Logic);
        var limit = (FilterGroup)query.Filter.Children[1];
        Assert.Equal(FilterLogic.Or, limit.Logic);
        var types = (FilterCondition)limit.Children[0];
        Assert.Equal((FilterOperator.In, "FileType"), (types.Operator, types.Field));
        Assert.Equal(["Invoice", "Lease"], types.Values);
        Assert.Equal(FilterOperator.IsEmpty, ((FilterCondition)limit.Children[1]).Operator);
        // A join to the files gets it as its own condition; another join doesn't.
        Assert.Null(query.Joins[0].Where);
        Assert.NotNull(query.Joins[1].Where);

        // It translates: the join's condition in its ON.
        QuerySource files = QuerySchema.Files(DataSourceProvider.SqlLite) with { Name = "Files" };
        var lease = new QuerySource("Lease", "Lease", [new QueryField("Id", "Id", QueryFieldType.Key, Nullable: false)]);
        var text = QueryTranslator.Translate(query, [files, lease], QueryDialect.Sqlite).Text;
        Assert.True(text.Contains("AS \"Again\" ON \"Files\".\"Id\" = \"Again\".\"Id\" AND (", StringComparison.Ordinal), text);
    }

    [Fact]
    public void Nothing_seen_matches_no_file()
    {
        var seen = FileQueryLimits.Seen(FileVisibility.Of([], unclassified: false));
        Assert.Equal(FilterLogic.And, seen.Logic);
        Assert.Equal([FilterOperator.IsEmpty, FilterOperator.IsNotEmpty], seen.Children.Cast<FilterCondition>().Select(c => c.Operator));
        // Only Unclassified files.
        var loose = FileQueryLimits.Seen(FileVisibility.Of([], unclassified: true));
        Assert.Equal(FilterOperator.IsEmpty, ((FilterCondition)loose.Children.Single()).Operator);
    }
}
