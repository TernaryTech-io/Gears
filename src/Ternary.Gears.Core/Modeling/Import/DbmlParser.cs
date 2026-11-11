using System.Text;

namespace Ternary.Gears.Modeling.Import;

/// <summary>A DBML column: its name, type as written, and settings.</summary>
public sealed record DbmlColumn(string Name, string Type, int Line)
{
    public bool PrimaryKey { get; set; }
    public bool NotNull { get; set; }
    public bool Unique { get; set; }
    public bool Increment { get; set; }
    /// <summary>A literal default (text, a number, true or false); expressions (<c>`now()`</c>) aren't kept.</summary>
    public string? Default { get; set; }
    public bool DefaultIsExpression { get; set; }
    public string? Note { get; set; }
}

/// <summary>A DBML table: its name (without a schema), alias, note, columns and single-column unique or key indexes.</summary>
public sealed record DbmlTable(string Name, string? Alias, int Line)
{
    public List<DbmlColumn> Columns { get; } = [];
    public string? Note { get; set; }
    /// <summary>Composite indexes and keys, as written, which models don't keep.</summary>
    public List<string> Composite { get; } = [];
}

/// <summary>A relationship: each side's table and column, and the kind (<c>&gt;</c> many-to-one, <c>&lt;</c> one-to-many, <c>-</c> one-to-one, <c>&lt;&gt;</c> many-to-many).</summary>
public sealed record DbmlRef(string FromTable, string FromColumn, string Kind, string ToTable, string ToColumn, int Line);

/// <summary>A DBML enum: its name and values, each with an optional note.</summary>
public sealed record DbmlEnum(string Name, List<(string Value, string? Note)> Values, int Line);

/// <summary>A DBML schema as <see cref="DbmlParser"/> reads it.</summary>
public sealed record DbmlSchema(List<DbmlTable> Tables, List<DbmlRef> Refs, List<DbmlEnum> Enums, List<string> Skipped);

/// <summary>A DBML file that can't be read: where, and why.</summary>
public sealed class DbmlException(int line, string message) : Exception($"Line {line}: {message}")
{
    public int Line { get; } = line;
}

/// <summary>
/// Reads DBML (dbdiagram.io's language): <c>Table</c> (columns, types, settings, notes, indexes),
/// <c>Ref</c> (named or not, short or long form) and <c>Enum</c>. <c>Project</c>, <c>TableGroup</c>,
/// <c>Note</c> and <c>TablePartial</c> blocks are read and skipped. Schemas are dropped from names.
/// </summary>
public sealed class DbmlParser
{
    private enum Kind { Word, Text, Expression, Symbol, End }
    private readonly record struct Token(Kind Kind, string Value, int Line);

    private readonly List<Token> tokens;
    private int at;

    private DbmlParser(List<Token> tokens) => this.tokens = tokens;

    /// <summary>Reads <paramref name="text"/>.</summary>
    /// <exception cref="DbmlException">It isn't DBML this reads.</exception>
    public static DbmlSchema Parse(string text) => ParseWithInlineRefs(text);

    // ---- Tokens ----

    private static List<Token> Tokenize(string text)
    {
        List<Token> list = [];
        var line = 1;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) throw new DbmlException(line, "A /* comment isn't closed.");
                line += text.AsSpan(i, end - i).Count('\n');
                i = end + 2;
                continue;
            }
            if (c == '\'' && text.AsSpan(i).StartsWith("'''"))
            {
                var end = text.IndexOf("'''", i + 3, StringComparison.Ordinal);
                if (end < 0) throw new DbmlException(line, "A ''' text isn't closed.");
                list.Add(new(Kind.Text, text[(i + 3)..end].Trim(), line));
                line += text.AsSpan(i, end - i).Count('\n');
                i = end + 3;
                continue;
            }
            if (c is '\'' or '"' or '`')
            {
                var start = line;
                var value = new StringBuilder();
                var j = i + 1;
                for (; j < text.Length && text[j] != c; j++)
                {
                    if (text[j] == '\\' && j + 1 < text.Length) { value.Append(text[++j]); continue; }
                    if (text[j] == '\n') line++;
                    value.Append(text[j]);
                }
                if (j >= text.Length) throw new DbmlException(start, $"A {c} text isn't closed.");
                // A double-quoted name is a name; single quotes are text; backticks an expression.
                list.Add(new(c == '"' ? Kind.Word : c == '`' ? Kind.Expression : Kind.Text, value.ToString(), start));
                i = j + 1;
                continue;
            }
            if (char.IsLetterOrDigit(c) || c is '_' or '#' || (c is '-' or '+' && i + 1 < text.Length && char.IsDigit(text[i + 1]) && PrecededBySetting(list)))
            {
                var j = i + 1;
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] is '_' or '#' || (text[j] == '.' && j + 1 < text.Length && char.IsDigit(text[j + 1]) && char.IsDigit(text[j - 1]))))
                    j++;
                list.Add(new(Kind.Word, text[i..j], line));
                i = j;
                continue;
            }
            if (c == '<' && i + 1 < text.Length && text[i + 1] == '>')
            {
                list.Add(new(Kind.Symbol, "<>", line));
                i += 2;
                continue;
            }
            list.Add(new(Kind.Symbol, c.ToString(), line));
            i++;
        }
        list.Add(new(Kind.End, "", line));
        return list;
    }

    /// <summary>A sign starts a number only after a setting's colon (<c>default: -1</c>).</summary>
    private static bool PrecededBySetting(List<Token> list) => list.Count > 0 && list[^1] is { Kind: Kind.Symbol, Value: ":" };

    // ---- Reading ----

    private Token Peek(int ahead = 0) => tokens[Math.Min(at + ahead, tokens.Count - 1)];
    private Token Next() => tokens[Math.Min(at++, tokens.Count - 1)];
    private bool IsSymbol(string symbol, int ahead = 0) => Peek(ahead) is { Kind: Kind.Symbol } t && t.Value == symbol;
    private bool IsWord(string word, int ahead = 0) => Peek(ahead) is { Kind: Kind.Word } t && t.Value.Equals(word, StringComparison.OrdinalIgnoreCase);

    private Token Expect(string symbol)
    {
        var t = Next();
        if (t.Kind != Kind.Symbol || t.Value != symbol)
            throw new DbmlException(t.Line, $"Expected {symbol}, not {Shown(t)}.");
        return t;
    }

    private static string Shown(Token t) => t.Kind == Kind.End ? "the end of the file" : $"'{t.Value}'";

    private string Name()
    {
        var t = Next();
        if (t.Kind != Kind.Word)
            throw new DbmlException(t.Line, $"Expected a name, not {Shown(t)}.");
        return t.Value;
    }

    /// <summary>A name, maybe with a schema in front (<c>core.users</c>): the last part.</summary>
    private string QualifiedName()
    {
        var name = Name();
        while (IsSymbol(".") && Peek(1).Kind == Kind.Word)
        {
            Next();
            name = Name();
        }
        return name;
    }

    private DbmlSchema Schema()
    {
        var schema = new DbmlSchema([], [], [], []);
        while (Peek().Kind != Kind.End)
        {
            var t = Peek();
            if (IsWord("table") && !IsSymbol(".", 1))
                schema.Tables.Add(Table());
            else if (IsWord("ref"))
                Ref(schema.Refs);
            else if (IsWord("enum"))
                schema.Enums.Add(Enum());
            else if (IsWord("project") || IsWord("tablegroup") || IsWord("note") || IsWord("tablepartial") || IsWord("records"))
            {
                Next();
                schema.Skipped.Add($"{char.ToUpperInvariant(t.Value[0])}{t.Value[1..]} (line {t.Line})");
                SkipToBlock();
            }
            else
                throw new DbmlException(t.Line, $"Expected Table, Ref or Enum, not {Shown(t)}.");
        }
        return schema;
    }

    /// <summary>Skips to the next <c>{</c> and past its block.</summary>
    private void SkipToBlock()
    {
        while (!IsSymbol("{") && Peek().Kind != Kind.End)
            Next();
        SkipBlock();
    }

    private void SkipBlock()
    {
        var open = Expect("{");
        for (var depth = 1; depth > 0;)
        {
            var t = Next();
            if (t.Kind == Kind.End)
                throw new DbmlException(open.Line, "A { isn't closed.");
            if (t.Kind == Kind.Symbol && t.Value == "{") depth++;
            if (t.Kind == Kind.Symbol && t.Value == "}") depth--;
        }
    }

    private DbmlTable Table()
    {
        var keyword = Next();
        var name = QualifiedName();
        string? alias = null;
        if (IsWord("as"))
        {
            Next();
            alias = Name();
        }
        if (IsSymbol("["))
            Settings();
        var table = new DbmlTable(name, alias, keyword.Line);
        Expect("{");
        while (!IsSymbol("}"))
        {
            var t = Peek();
            if (t.Kind == Kind.End)
                throw new DbmlException(keyword.Line, $"Table {name}'s {{ isn't closed.");
            if (IsWord("note") && (IsSymbol(":", 1) || IsSymbol("{", 1)))
            {
                Next();
                table.Note = NoteText();
                continue;
            }
            if (IsWord("indexes") && IsSymbol("{", 1))
            {
                Next();
                Indexes(table);
                continue;
            }
            table.Columns.Add(Column(table));
        }
        Expect("}");
        return table;
    }

    /// <summary>A note after <c>Note</c>: <c>: 'text'</c> or <c>{ 'text' }</c>.</summary>
    private string? NoteText()
    {
        if (IsSymbol(":"))
        {
            Next();
            return Next().Value;
        }
        Expect("{");
        var text = Peek().Kind == Kind.Text ? Next().Value : null;
        while (!IsSymbol("}") && Peek().Kind != Kind.End)
            Next();
        Expect("}");
        return text;
    }

    private DbmlColumn Column(DbmlTable table)
    {
        var nameToken = Next();
        if (nameToken.Kind != Kind.Word)
            throw new DbmlException(nameToken.Line, $"Expected a column of {table.Name}, not {Shown(nameToken)}.");
        // The type: what's on the column's line up to its settings (varchar(255), decimal(10, 2), int[]).
        var type = new StringBuilder();
        while (Peek().Line == nameToken.Line && !(IsSymbol("[") && !IsSymbol("]", 1)) && !IsSymbol("}") && Peek().Kind != Kind.End)
        {
            if (IsSymbol("[") && IsSymbol("]", 1))
            {
                // An array type: int[].
                Next();
                Next();
                type.Append("[]");
                continue;
            }
            var t = Next();
            if (type.Length > 0 && t.Kind == Kind.Word && type[^1] is not ('(' or '.' or ','))
                type.Append(' ');
            type.Append(t.Value);
            if (t.Kind == Kind.Symbol && t.Value == ",")
                type.Append(' ');
        }
        if (type.Length == 0)
            throw new DbmlException(nameToken.Line, $"{table.Name}.{nameToken.Value} has no type.");
        var column = new DbmlColumn(nameToken.Value, type.ToString().Trim(), nameToken.Line);
        if (IsSymbol("[") && Peek().Line == nameToken.Line)
        {
            foreach (var setting in Settings())
            {
                var key = setting.Key.ToLowerInvariant();
                switch (key)
                {
                    case "pk" or "primary key": column.PrimaryKey = true; break;
                    case "not null": column.NotNull = true; break;
                    case "unique": column.Unique = true; break;
                    case "increment": column.Increment = true; break;
                    case "note": column.Note = setting.Value?.Value; break;
                    case "default" when setting.Value is { } value:
                        column.Default = value.Value;
                        column.DefaultIsExpression = value.Kind == Kind.Expression;
                        break;
                    case "ref" when setting.Value is { } target:
                        InlineRefs.Add((table, column.Name, setting.Raw, target.Line));
                        break;
                }
            }
        }
        return column;
    }

    /// <summary>Column settings' refs (<c>[ref: &gt; users.id]</c>), turned into refs once the tables are read.</summary>
    private List<(DbmlTable Table, string Column, List<Token> Raw, int Line)> InlineRefs { get; } = [];

    /// <summary>A setting: its key (two words for <c>primary key</c>, <c>not null</c>), its value, and its tokens after the colon.</summary>
    private sealed record Setting(string Key, Token? Value, List<Token> Raw);

    private List<Setting> Settings()
    {
        var open = Expect("[");
        List<Setting> settings = [];
        while (!IsSymbol("]"))
        {
            // Settings are on their column's line (or end with ]): a } or the end means the [ wasn't closed.
            if (Peek().Kind == Kind.End || IsSymbol("}"))
                throw new DbmlException(open.Line, "A [ isn't closed.");
            List<Token> key = [];
            while (!IsSymbol(":") && !IsSymbol(",") && !IsSymbol("]") && Peek().Kind != Kind.End)
                key.Add(Next());
            List<Token> raw = [];
            if (IsSymbol(":"))
            {
                Next();
                while (!IsSymbol(",") && !IsSymbol("]") && Peek().Kind != Kind.End)
                    raw.Add(Next());
            }
            settings.Add(new(string.Join(' ', key.Select(k => k.Value)), raw.Count > 0 ? raw[^1] : null, raw));
            if (IsSymbol(","))
                Next();
        }
        Expect("]");
        return settings;
    }

    private void Indexes(DbmlTable table)
    {
        Expect("{");
        while (!IsSymbol("}"))
        {
            var first = Peek();
            if (first.Kind == Kind.End)
                throw new DbmlException(first.Line, $"Table {table.Name}'s indexes {{ isn't closed.");
            List<string> columns = [];
            if (IsSymbol("("))
            {
                Next();
                while (!IsSymbol(")") && Peek().Kind != Kind.End)
                {
                    var t = Next();
                    if (t.Kind is Kind.Word or Kind.Expression)
                        columns.Add(t.Value);
                }
                Expect(")");
            }
            else
                columns.Add(Next().Value);
            var settings = IsSymbol("[") && Peek().Line == first.Line ? Settings() : [];
            var unique = settings.Any(s => s.Key.Equals("unique", StringComparison.OrdinalIgnoreCase));
            var key = settings.Any(s => s.Key.ToLowerInvariant() is "pk" or "primary key");
            if (columns.Count == 1 && (unique || key) && table.Columns.FirstOrDefault(c => c.Name == columns[0]) is { } column)
            {
                column.Unique |= unique;
                column.PrimaryKey |= key;
            }
            else if (columns.Count > 1 && (unique || key))
                table.Composite.Add($"{(key ? "primary key" : "unique index")} ({string.Join(", ", columns)})");
        }
        Expect("}");
    }

    private void Ref(List<DbmlRef> refs)
    {
        var keyword = Next();
        // A named Ref: Ref name: … or Ref name { … }.
        if (Peek().Kind == Kind.Word && (IsSymbol(":", 1) || IsSymbol("{", 1)))
            Next();
        if (IsSymbol("{"))
        {
            Next();
            while (!IsSymbol("}"))
            {
                if (Peek().Kind == Kind.End)
                    throw new DbmlException(keyword.Line, "A Ref's { isn't closed.");
                refs.Add(RefBody());
            }
            Expect("}");
            return;
        }
        Expect(":");
        refs.Add(RefBody());
    }

    private DbmlRef RefBody()
    {
        var line = Peek().Line;
        var (fromTable, fromColumn) = Endpoint();
        var kind = Next();
        if (kind.Kind != Kind.Symbol || kind.Value is not (">" or "<" or "-" or "<>"))
            throw new DbmlException(kind.Line, $"Expected >, <, - or <> between a Ref's sides, not {Shown(kind)}.");
        var (toTable, toColumn) = Endpoint();
        if (IsSymbol("[") && Peek().Line == line)
            Settings();
        return new DbmlRef(fromTable, fromColumn, kind.Value, toTable, toColumn, line);
    }

    /// <summary>A Ref's side: <c>table.column</c> (or <c>schema.table.column</c>); a composite <c>table.(a, b)</c> keeps its columns joined by commas.</summary>
    private (string Table, string Column) Endpoint()
    {
        List<string> parts = [Name()];
        while (IsSymbol("."))
        {
            Next();
            if (IsSymbol("("))
            {
                Next();
                List<string> columns = [];
                while (!IsSymbol(")") && Peek().Kind != Kind.End)
                {
                    var t = Next();
                    if (t.Kind == Kind.Word)
                        columns.Add(t.Value);
                }
                Expect(")");
                parts.Add(string.Join(",", columns));
                break;
            }
            parts.Add(Name());
        }
        if (parts.Count < 2)
            throw new DbmlException(Peek().Line, $"A Ref's side is table.column, not {parts[0]}.");
        return (parts[^2], parts[^1]);
    }

    private DbmlEnum Enum()
    {
        var keyword = Next();
        var name = QualifiedName();
        Expect("{");
        List<(string, string?)> values = [];
        while (!IsSymbol("}"))
        {
            var t = Next();
            if (t.Kind == Kind.End)
                throw new DbmlException(keyword.Line, $"Enum {name}'s {{ isn't closed.");
            if (t.Kind is not (Kind.Word or Kind.Text))
                throw new DbmlException(t.Line, $"Expected a value of Enum {name}, not {Shown(t)}.");
            string? note = null;
            if (IsSymbol("[") && Peek().Line == t.Line)
                note = Settings().FirstOrDefault(s => s.Key.Equals("note", StringComparison.OrdinalIgnoreCase))?.Value?.Value;
            values.Add((t.Value, note));
        }
        Expect("}");
        return new DbmlEnum(name, values, keyword.Line);
    }

    /// <summary>The schema, with each column's inline ref (<c>[ref: &gt; users.id]</c>) as a Ref.</summary>
    private static DbmlSchema ParseWithInlineRefs(string text)
    {
        var parser = new DbmlParser(Tokenize(text));
        var schema = parser.Schema();
        foreach (var (table, column, raw, line) in parser.InlineRefs)
        {
            // raw: >, users, ., id (or <, -, <>).
            var sub = new DbmlParser([.. raw, new Token(Kind.End, "", line)]);
            var kind = sub.Next();
            if (kind.Kind != Kind.Symbol || kind.Value is not (">" or "<" or "-" or "<>"))
                throw new DbmlException(line, $"A column's ref starts with >, <, - or <>, not {Shown(kind)}.");
            var (toTable, toColumn) = sub.Endpoint();
            schema.Refs.Add(new DbmlRef(table.Name, column, kind.Value, toTable, toColumn, line));
        }
        return schema;
    }
}
