using System.Globalization;
using System.Text.RegularExpressions;

namespace Ternary.Gears.Modeling.Import;

// DBML: a schema written for dbdiagram.io. Tables are models, Refs relations, Enums datasets.
public static partial class ModelImport
{
    /// <summary>
    /// Models from DBML (<see cref="DbmlParser"/>):
    /// <list type="bullet">
    /// <item>each Table is a model (singular, PascalCase), its note the description;</item>
    /// <item>its <c>id</c> primary key is the model's own Id; another primary key becomes a unique
    /// property (every model has its own Id);</item>
    /// <item>columns' types map by name (<see cref="DbmlType"/>), with not null, unique, a literal
    /// default and a note; an Enum's type makes a dataset field;</item>
    /// <item>a Ref is a relation on the side holding the key: many-to-one (<c>&gt;</c>, or <c>&lt;</c>
    /// written the other way) and one-to-one (<c>-</c>) are Has one, its key column replaced
    /// (user_id becomes the User relation); many-to-many (<c>&lt;&gt;</c>) is Has many;</item>
    /// <item>each Enum is a dataset of its values.</item>
    /// </list>
    /// Project, TableGroup and Note blocks, composite keys and expressions are left out, with warnings.
    /// </summary>
    public static ModelParseResult FromDbml(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new([], [], "The file is empty.");
        DbmlSchema schema;
        try
        {
            schema = DbmlParser.Parse(text);
        }
        catch (DbmlException e)
        {
            return new([], [], $"That isn't DBML this reads. {e.Message}");
        }
        if (schema.Tables.Count == 0)
            return new([], [], "There are no tables here.");

        List<string> warnings = [.. schema.Skipped.Select(s => $"{s} is left out: only tables, refs and enums make models.")];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        string Unique(string name)
        {
            var unique = name;
            for (var n = 2; !names.Add(unique); n++)
                unique = $"{name}{n}";
            return unique;
        }

        // Enums: datasets of their values.
        Dictionary<string, DatasetModel> datasets = new(StringComparer.OrdinalIgnoreCase);
        foreach (var e in schema.Enums)
        {
            var dataset = new DatasetModel { Name = Unique(IdentifierName(e.Name) ?? "Choice"), Description = $"From the {e.Name} enum." };
            foreach (var (value, _) in e.Values.DistinctBy(v => v.Value, StringComparer.OrdinalIgnoreCase))
                dataset.Values.Add(new DatasetValue { Value = value, Display = Words(value) });
            datasets[e.Name] = dataset;
        }

        // Tables: models, by name and by alias.
        Dictionary<string, (DbmlTable Table, RecordModel Model)> tables = new(StringComparer.OrdinalIgnoreCase);
        foreach (var table in schema.Tables)
        {
            var model = new RecordModel { Name = Unique(ModelName(table.Name, "Table")), Description = table.Note };
            tables[table.Name] = (table, model);
            if (table.Alias is { } alias)
                tables[alias] = (table, model);
            foreach (var composite in table.Composite)
                warnings.Add($"{table.Name}'s {composite} is left out: a model keys by its own Id.");
        }

        // Refs: the column holding the key, and the relation that replaces it.
        Dictionary<(DbmlTable, string), (string Target, RelationKind Kind)> keys = [];
        foreach (var r in schema.Refs)
        {
            if (!tables.TryGetValue(r.FromTable, out var from) || !tables.TryGetValue(r.ToTable, out var to))
            {
                warnings.Add($"Line {r.Line}: the Ref between {r.FromTable} and {r.ToTable} names a table that isn't here; it's left out.");
                continue;
            }
            if (r.FromColumn.Contains(',') || r.ToColumn.Contains(','))
            {
                warnings.Add($"Line {r.Line}: the Ref between {r.FromTable} and {r.ToTable} is on several columns; it's left out.");
                continue;
            }
            switch (r.Kind)
            {
                case ">":
                    keys[(from.Table, r.FromColumn)] = (to.Model.Name, RelationKind.HasOne);
                    break;
                case "<":
                    keys[(to.Table, r.ToColumn)] = (from.Model.Name, RelationKind.HasOne);
                    break;
                case "-":
                    // One-to-one: on the side whose column isn't its primary key.
                    var fromKey = from.Table.Columns.FirstOrDefault(c => c.Name == r.FromColumn)?.PrimaryKey == true;
                    if (fromKey)
                        keys[(to.Table, r.ToColumn)] = (from.Model.Name, RelationKind.HasOne);
                    else
                        keys[(from.Table, r.FromColumn)] = (to.Model.Name, RelationKind.HasOne);
                    break;
                default:
                    from.Model.Relations.Add(new RelationModel { Name = to.Model.Name.EndsWith('s') ? to.Model.Name : to.Model.Name + "s", Kind = RelationKind.HasMany, Target = to.Model.Name });
                    warnings.Add($"Line {r.Line}: {r.FromTable} and {r.ToTable} are many-to-many; {from.Model.Name} has many {to.Model.Name} (one-sided).");
                    break;
            }
            if (r.Kind is ">" or "<" && (r.Kind == ">" ? r.ToColumn : r.FromColumn) is var target && !target.Equals("id", StringComparison.OrdinalIgnoreCase))
                warnings.Add($"Line {r.Line}: the Ref points to {(r.Kind == ">" ? r.ToTable : r.FromTable)}.{target}; a relation links by the record's Id.");
        }

        foreach (var (table, model) in tables.Values.DistinctBy(t => t.Model))
        {
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);
            var position = 0;
            // The relations' keys are kept for them (UserId), so a column of that name takes another.
            foreach (var column in table.Columns)
                if (keys.ContainsKey((table, column.Name)))
                    taken.Add(RelationName(column.Name) + "Id");
            foreach (var column in table.Columns)
            {
                if (column.PrimaryKey && column.Name.Equals("id", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (keys.TryGetValue((table, column.Name), out var key))
                {
                    var name = RelationName(column.Name);
                    name = taken.Add(name) ? name : Unique2(name, taken);
                    model.Relations.Add(new RelationModel { Name = name, Kind = key.Kind, Target = key.Target, Position = position++ });
                    continue;
                }
                if (datasets.TryGetValue(column.Type, out var dataset))
                {
                    var name = PropertyName(column.Name, position, model.Name, taken, warnings);
                    model.Relations.Add(new RelationModel
                    {
                        Name = name, Kind = RelationKind.HasOne, Target = dataset.Name, InverseRelation = InverseKind.SingleSided, Position = position++
                    });
                    continue;
                }
                var property = Column(column, PropertyName(column.Name, position, model.Name, taken, warnings), model.Name, warnings);
                property.Position = position++;
                if (column.PrimaryKey)
                {
                    property.Unique = true;
                    property.Nullable = false;
                    warnings.Add($"{model.Name}: {table.Name}.{column.Name} is its primary key; it's kept unique, and the model has its own Id.");
                }
                model.Properties.Add(property);
            }
        }
        return new([.. schema.Tables.Select(t => tables[t.Name].Model)], warnings, null, [.. datasets.Values]);
    }

    private static string Unique2(string name, HashSet<string> taken)
    {
        var unique = name;
        for (var n = 2; !taken.Add(unique); n++)
            unique = $"{name}{n}";
        return unique;
    }

    /// <summary>A key column's relation name: <c>user_id</c>, <c>userId</c>, <c>UserID</c> → User.</summary>
    private static string RelationName(string column)
    {
        var stem = KeySuffix().Replace(column, "");
        return IdentifierName(stem.Length > 0 ? stem : column) ?? "Related";
    }

    /// <summary>A column as a property: its type, not null, unique, a literal default, and its note.</summary>
    private static PropertyModel Column(DbmlColumn column, string name, string model, List<string> warnings)
    {
        var property = DbmlType(column.Type, name);
        if (property is null)
        {
            warnings.Add($"{model}.{name}: the type {column.Type} isn't one models have; it's text.");
            property = new PropertyModel { Name = name, Type = PropertyType.String, MaxLength = 255 };
        }
        property.Name = name;
        property.Nullable = !column.NotNull && !property.Array;
        property.Unique = column.Unique && !property.Array && property.TextFormat is null;
        property.Description = column.Note;
        if (column.Label(name) is { } label)
            property.Label = label;
        if (column.Default is { } value && !property.Array && !value.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            if (column.DefaultIsExpression)
                warnings.Add($"{model}.{name}: its default `{value}` is an expression; it's left out.");
            else if (ModelMapper.TryConvertDefault(property.Type, value))
                property.Default = value;
            else
                warnings.Add($"{model}.{name}: its default '{value}' isn't a {property.Type}; it's left out.");
        }
        return property;
    }

    /// <summary>
    /// A DBML (SQL) type as a property's type: whole numbers, decimals with precision and scale,
    /// floating point, yes/no, dates and times, UUIDs, text with a length or long text, JSON, and
    /// arrays of those (<c>int[]</c>). Null for a type models don't have.
    /// </summary>
    public static PropertyModel? DbmlType(string type, string name = "Column")
    {
        var text = Regex.Replace(type.Trim().ToLowerInvariant(), @"\s+", " ");
        text = Regex.Replace(text, @"\s*([(),])\s*", "$1");
        if (text.EndsWith("[]", StringComparison.Ordinal))
        {
            var item = DbmlType(text[..^2], name);
            // A list's items are values: text (long or not), numbers, dates, yes/no.
            return item is null || item.TextFormat == TextFormat.Json || item.Type is PropertyType.Guid or PropertyType.Time
                ? null
                : new PropertyModel { Name = name, Type = item.Type, Array = true };
        }
        var match = SqlType().Match(text);
        if (!match.Success)
            return null;
        var baseName = match.Groups["name"].Value;
        var args = match.Groups["args"].Success ? match.Groups["args"].Value.Split(',') : [];
        int? Arg(int i) => i < args.Length && int.TryParse(args[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        var p = new PropertyModel { Name = name };
        switch (baseName)
        {
            case "int" or "integer" or "int4" or "int2" or "smallint" or "tinyint" or "mediumint" or "serial" or "smallserial" or "serial4":
                p.Type = PropertyType.Int; break;
            case "bigint" or "int8" or "bigserial" or "serial8" or "long":
                p.Type = PropertyType.Long; break;
            case "decimal" or "numeric" or "money" or "smallmoney" or "number":
                p.Type = PropertyType.Decimal;
                p.Precision = Math.Clamp(Arg(0) ?? 18, 1, 38);
                p.Scale = Math.Clamp(Arg(1) ?? (Arg(0) is null ? 2 : 0), 0, p.Precision.Value);
                break;
            case "float" or "double" or "real" or "float4" or "float8" or "double precision":
                p.Type = PropertyType.Double; break;
            case "bool" or "boolean" or "bit":
                p.Type = PropertyType.Bool; break;
            case "date":
                p.Type = PropertyType.Date; break;
            case "time" or "timetz" or "time with time zone" or "time without time zone":
                p.Type = PropertyType.Time; break;
            case "timestamp" or "timestamptz" or "datetime" or "datetime2" or "datetimeoffset" or "smalldatetime"
                or "timestamp with time zone" or "timestamp without time zone":
                p.Type = PropertyType.DateTime; break;
            case "uuid" or "uniqueidentifier" or "guid":
                p.Type = PropertyType.Guid; break;
            case "varchar" or "nvarchar" or "char" or "nchar" or "character varying" or "character" or "string" or "varchar2" or "nvarchar2" or "citext":
                p.Type = PropertyType.String;
                if (args is ["max"] || baseName == "citext")
                    p.TextFormat = TextFormat.Plain;
                else
                    p.MaxLength = Math.Clamp(Arg(0) ?? 255, 1, 4000);
                break;
            case "text" or "tinytext" or "mediumtext" or "longtext" or "ntext" or "clob" or "nclob":
                p.Type = PropertyType.String;
                p.TextFormat = TextFormat.Plain;
                break;
            case "json" or "jsonb":
                p.Type = PropertyType.String;
                p.TextFormat = TextFormat.Json;
                break;
            default:
                return null;
        }
        return p;
    }

    [GeneratedRegex(@"^(?<name>[a-z][a-z0-9 ]*?)(\((?<args>[^)]*)\))?$")]
    private static partial Regex SqlType();

    [GeneratedRegex(@"(_id|_Id|_ID|Id|ID)$")]
    private static partial Regex KeySuffix();

    /// <summary>A value shown as words: <c>on_hold</c> → On hold.</summary>
    private static string Words(string value)
    {
        var words = Regex.Replace(value.Replace('_', ' ').Replace('-', ' ').Trim(), @"(?<=[a-z])(?=[A-Z])", " ");
        return words.Length == 0 ? value : char.ToUpperInvariant(words[0]) + words[1..].ToLowerInvariant();
    }

    /// <summary>A column's label: its name when the property's differs (first_name → First name).</summary>
    private static string? Label(this DbmlColumn column, string property)
        => column.Name == property ? null : column.Name.Length <= 200 ? column.Name : column.Name[..200];
}
