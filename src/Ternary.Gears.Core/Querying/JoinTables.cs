using System.Text.RegularExpressions;

namespace Ternary.Gears.Querying;

/// <summary>A many-to-many's join table, as EF Core made it.</summary>
/// <param name="Table">The table.</param>
/// <param name="Schema">Its schema; <see langword="null"/> where the database has none.</param>
/// <param name="Keys">Its foreign keys: the model each points to (the class name, <c>Person</c>) and the column holding its key (<c>PersonId</c>).</param>
public sealed record JoinTable(string Table, string? Schema, IReadOnlyList<(string Model, string Column)> Keys);

/// <summary>
/// Reads the join tables from a project's EF Core model snapshot (<c>…ModelSnapshot.cs</c> in its
/// migrations): EF names them and their columns itself, and its names don't follow from the model
/// alone (a dataset's <c>Order</c> property, say, turns <c>OrderId</c> into <c>Order1Id</c>). The
/// snapshot is the database's layout as the last build made it, so a many-to-many saved but not
/// built yet has no table there, and isn't joined.
/// </summary>
public static partial class JoinTables
{
    /// <summary>The join tables in <paramref name="snapshot"/>: its shared-type entities (named without a namespace) with two foreign keys.</summary>
    public static IReadOnlyList<JoinTable> Parse(string? snapshot)
    {
        if (string.IsNullOrEmpty(snapshot))
            return [];
        var tables = new Dictionary<string, (string? Table, string? Schema, Dictionary<string, string> Columns, List<(string Model, string Property)> Keys)>(StringComparer.Ordinal);
        foreach (Match entity in EntityBlock().Matches(snapshot))
        {
            var name = entity.Groups["name"].Value;
            // A record's entity is named by its class's full name; a join table's has no namespace.
            if (name.Contains('.'))
                continue;
            var body = entity.Groups["body"].Value;
            if (!tables.TryGetValue(name, out var table))
                tables[name] = table = (null, null, new Dictionary<string, string>(StringComparer.Ordinal), []);
            if (ToTable().Match(body) is { Success: true } to)
                table = tables[name] = (to.Groups["table"].Value, to.Groups["schema"].Success ? to.Groups["schema"].Value : null, table.Columns, table.Keys);
            foreach (Match property in Property().Matches(body))
                table.Columns[property.Groups["name"].Value] = ColumnName().Match(property.Groups["rest"].Value) is { Success: true } column
                    ? column.Groups["column"].Value
                    : property.Groups["name"].Value;
            foreach (Match key in ForeignKey().Matches(body))
                table.Keys.Add((ShortName(key.Groups["model"].Value), key.Groups["key"].Value));
        }
        return [.. tables
            .Where(t => t.Value.Keys.Count == 2)
            .Select(t => new JoinTable(t.Value.Table ?? t.Key, t.Value.Schema,
                [.. t.Value.Keys.Select(k => (k.Model, t.Value.Columns.GetValueOrDefault(k.Property, k.Property)))]))];
    }

    private static string ShortName(string type) => type[(type.LastIndexOf('.') + 1)..];

    [GeneratedRegex("""modelBuilder\.Entity\("(?<name>[^"]+)",\s*b\s*=>\s*\{(?<body>.*?)\n\s*\}\);""", RegexOptions.Singleline)]
    private static partial Regex EntityBlock();

    [GeneratedRegex("""b\.ToTable\("(?<table>[^"]+)"(?:,\s*"(?<schema>[^"]+)")?""")]
    private static partial Regex ToTable();

    [GeneratedRegex("""b\.Property<[^>]+>\("(?<name>[^"]+)"\)(?<rest>[^;]*);""", RegexOptions.Singleline)]
    private static partial Regex Property();

    [GeneratedRegex("""\.HasColumnName\("(?<column>[^"]+)"\)""")]
    private static partial Regex ColumnName();

    [GeneratedRegex("""b\.HasOne\("(?<model>[^"]+)",\s*(?:null|"[^"]*")\)[^;]*?\.HasForeignKey\("(?<key>[^"]+)"\)""", RegexOptions.Singleline)]
    private static partial Regex ForeignKey();
}
