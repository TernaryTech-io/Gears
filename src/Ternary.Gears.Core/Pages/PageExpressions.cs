using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Pages;

/// <summary>A function expressions can call, with how many values it takes.</summary>
public sealed record ExpressionFunction(string Name, int Least, int Most, string Signature, string Description);

/// <summary>What an expression can read, where it's used: the page's components, the data items it can read, variables and address values.</summary>
/// <param name="Row">The List view whose row is <c>item</c> (and <c>index</c>) here: in its template, and its own handlers.</param>
public sealed record ExpressionScope(
    IReadOnlyDictionary<string, PageComponent> Components, IReadOnlyList<DataItem> Items, IReadOnlyList<PageVariable> Variables,
    IReadOnlyList<PageParam> Params, IReadOnlyList<(DataItem Item, PageComponent? Owner)> AllItems, PageComponent? Row = null);

/// <summary>
/// The page's expressions, <c>{{ }}</c> in a bindable property or a handler's values:
/// <c>Hello {{ user.name }}</c>, <c>{{ orders.total > 0 }}</c>. Not JavaScript: a small language
/// of names and their values (<c>.name</c>, <c>[ ]</c>), text, numbers, <c>true</c>, <c>false</c>,
/// <c>null</c>, lists (<c>[1, 2]</c>), arithmetic, comparisons, <c>&amp;&amp;</c>, <c>||</c>,
/// <c>??</c>, <c>!</c>, <c>? :</c> and a few functions. It reads only the page's state, so nothing in
/// it can reach the browser. The Studio's reader (<c>pages/expressions.ts</c>) works them out; this
/// one checks them when a page is saved: they read, and every name exists where it's used.
/// </summary>
public static class PageExpressions
{
    /// <summary>The longest text with expressions.</summary>
    public const int MaxLength = 2000;

    /// <summary>How deeply an expression nests.</summary>
    public const int MaxNesting = 40;

    /// <summary>The functions, as the Studio's reader has them.</summary>
    public static readonly IReadOnlyList<ExpressionFunction> Functions =
    [
        new("format", 1, 2, "format(number, decimals?)", "A number shown with the user's separators, with that many decimals."),
        new("date", 1, 2, "date(value, style?)", "A date shown in the user's way: style \"date\" (the default), \"time\" or \"datetime\"."),
        new("count", 1, 1, "count(list)", "How many there are in a list (or characters in text)."),
        new("sum", 1, 2, "sum(list, field?)", "The sum of a list's numbers, or of a field of its rows."),
        new("join", 1, 3, "join(list, separator?, field?)", "A list's values as text, separated by \", \" or the separator."),
        new("includes", 2, 2, "includes(list, value)", "Whether a list holds the value (text matched case aside): includes(user.groups, 'Finance')."),
        new("lower", 1, 1, "lower(text)", "The text in lower case."),
        new("upper", 1, 1, "upper(text)", "The text in upper case."),
        new("record", 2, 3, "record('Model', key, 'Data source'?)",
            "One record of a model by its key: record('Client', page.record.ClientId).Email. A third value names an External Data Source. Null when there's none."),
        new("round", 1, 2, "round(number, decimals?)", "The number rounded, to that many decimals."),
        new("addDays", 2, 2, "addDays(date, days)", "The date that many days later (or earlier, with a negative number): addDays(today, -30)."),
        new("addMonths", 2, 2, "addMonths(date, months)", "The date that many months later or earlier, kept within the month: addMonths(today, -3)."),
        new("addYears", 2, 2, "addYears(date, years)", "The date that many years later or earlier."),
        new("startOf", 2, 2, "startOf(date, unit)", "The first day of its day, week (from Monday), month or year: startOf(today, 'month')."),
        new("endOf", 2, 2, "endOf(date, unit)", "The last day of its day, week, month or year: endOf(today, 'month')."),
        new("daysBetween", 2, 2, "daysBetween(from, to)", "How many days from the first date to the second (negative when it's earlier)."),
        new("formatDate", 2, 2, "formatDate(date, pattern)", "A date in a pattern: yyyy, MM, dd, MMM (Nov), MMMM, HH, hh, mm, ss, tt: formatDate(today, 'yyyy-MM-dd').")
    ];

    /// <summary>The names every expression can read, besides the page's components, data items and variables.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Globals = new Dictionary<string, IReadOnlyList<string>>
    {
        ["page"] = ["params", "record"],
        ["user"] = ["name", "email", "groups"],
        ["app"] = ["environment", "theme"],
        // The day today and this moment (Page-Records-Plan step 1).
        ["today"] = [],
        ["now"] = []
    };

    /// <summary>Whether a value holds an expression: text with <c>{{</c>.</summary>
    public static bool Has(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var text) && text.Contains("{{", StringComparison.Ordinal);

    /// <summary>
    /// What's wrong with text holding expressions; null when it reads and every name exists in
    /// <paramref name="scope"/>. <paramref name="whole"/>: the text must be one expression and
    /// nothing else (a yes/no or a number property, Only when).
    /// </summary>
    public static string? Check(string text, ExpressionScope scope, bool whole)
    {
        if (text.Length > MaxLength)
            return $"it can be at most {MaxLength:N0} characters.";
        List<Node> nodes;
        try
        {
            (nodes, var outside) = Read(text);
            if (whole && (nodes.Count != 1 || outside))
                return "it must be one expression and nothing else, such as {{ ordersTable.selectedRow }}.";
        }
        catch (ExpressionException e)
        {
            return e.Message;
        }
        foreach (var node in nodes)
            if (CheckNode(node, scope) is { } problem)
                return problem;
        return null;
    }

    /// <summary>
    /// The models <c>record()</c> reads in text with expressions (Related-Records-Plan step 5), with
    /// their data source (null for the Project Database). None when it doesn't read.
    /// </summary>
    public static IEnumerable<(string Model, string? Source)> RecordsIn(string text)
    {
        List<Node> nodes;
        try
        {
            nodes = Read(text).Nodes;
        }
        catch (ExpressionException)
        {
            yield break;
        }
        Stack<Node> left = new(nodes);
        while (left.Count > 0)
        {
            switch (left.Pop())
            {
                case Call call:
                    if (call.Function == "record" && call.Arguments is [Literal { Text: { } model }, _, ..])
                        yield return (model.Trim(), call.Arguments.Count > 2 && call.Arguments[2] is Literal { Text: { } source } ? source.Trim() : null);
                    call.Arguments.ForEach(left.Push);
                    break;
                case Member member:
                    left.Push(member.Target);
                    if (member.Index is not null)
                        left.Push(member.Index);
                    break;
                case Unary unary:
                    left.Push(unary.Operand);
                    break;
                case Binary binary:
                    left.Push(binary.Left);
                    left.Push(binary.Right);
                    break;
                case Conditional conditional:
                    left.Push(conditional.Test);
                    left.Push(conditional.Then);
                    left.Push(conditional.Else);
                    break;
                case ListNode list:
                    list.Items.ForEach(left.Push);
                    break;
            }
        }
    }

    /// <summary>The expressions in text, and whether there's text outside them.</summary>
    internal static (List<Node> Nodes, bool Outside) Read(string text)
    {
        List<Node> nodes = [];
        var outside = false;
        var at = 0;
        while (at < text.Length)
        {
            var open = text.IndexOf("{{", at, StringComparison.Ordinal);
            if (open < 0)
            {
                outside |= text[at..].Trim().Length > 0;
                break;
            }
            outside |= text[at..open].Trim().Length > 0;
            var tokens = Tokenize(text, open + 2, out var end);
            var parser = new Parser(tokens);
            nodes.Add(parser.ReadAll());
            at = end;
        }
        return (nodes, outside);
    }

    #region Checking

    private static string? CheckNode(Node node, ExpressionScope scope)
    {
        switch (node)
        {
            case Call call:
                if (Functions.FirstOrDefault(f => f.Name == call.Function) is not { } function)
                    return $"there's no function {call.Function}. Expressions have {string.Join(", ", Functions.Select(f => f.Name))}.";
                if (call.Arguments.Count < function.Least || call.Arguments.Count > function.Most)
                    return $"{function.Name} takes {(function.Least == function.Most ? $"{function.Least}" : $"{function.Least} to {function.Most}")} value{(function.Most == 1 ? "" : "s")}: {function.Signature}.";
                // record's model and data source are written as text, so what a page reads is known when it's saved (Related-Records-Plan step 4).
                if (call.Function == "record")
                {
                    static bool IsText(Node node) => node is Literal { Text: { } text } && text.Trim().Length > 0;
                    if (!IsText(call.Arguments[0]))
                        return "record's model is written as text: record('Client', id).";
                    if (call.Arguments.Count > 2 && !IsText(call.Arguments[2]))
                        return "record's data source is written as text: record('Contact', id, 'CRM').";
                }
                return call.Arguments.Select(a => CheckNode(a, scope)).FirstOrDefault(p => p is not null);
            case Name or Member:
                if (PathOf(node) is { } path)
                    return CheckPath(path.Root, path.Members, scope) ?? path.Indexes.Select(i => CheckNode(i, scope)).FirstOrDefault(p => p is not null);
                return node is Member member ? CheckNode(member.Target, scope) ?? (member.Index is null ? null : CheckNode(member.Index, scope)) : null;
            case Unary unary:
                return CheckNode(unary.Operand, scope);
            case Binary binary:
                return CheckNode(binary.Left, scope) ?? CheckNode(binary.Right, scope);
            case Conditional conditional:
                return CheckNode(conditional.Test, scope) ?? CheckNode(conditional.Then, scope) ?? CheckNode(conditional.Else, scope);
            case ListNode list:
                return list.Items.Select(i => CheckNode(i, scope)).FirstOrDefault(p => p is not null);
            default:
                return null;
        }
    }

    /// <summary>A name and the members read of it, up to the first <c>[ ]</c> (whose value is checked on its own).</summary>
    private static (string Root, List<string> Members, List<Node> Indexes)? PathOf(Node node)
    {
        List<string> members = [];
        List<Node> indexes = [];
        while (node is Member member)
        {
            if (member.Name is { } name)
                members.Insert(0, name);
            else
            {
                indexes.Add(member.Index!);
                members.Clear();
            }
            node = member.Target;
        }
        return node is Name root ? (root.Value, members, indexes) : null;
    }

    private static string? CheckPath(string root, List<string> members, ExpressionScope scope)
    {
        string? Has(string what, IReadOnlyList<string> names)
            => members.Count == 0 || names.Contains(members[0])
                ? null
                : names.Count == 0 ? $"{what} has no values to read." : $"{what} has no value {members[0]}. It has {string.Join(", ", names)}.";
        if (Globals.TryGetValue(root, out var global))
        {
            if (Has(root, global) is { } problem)
                return problem;
            if (root == "page" && members.Count > 1 && members[0] == "params" && scope.Params.All(p => p.Name != members[1]))
                return scope.Params.Count == 0
                    ? $"the page's address takes no values; add {members[1]} in the page's Address values."
                    : $"the page's address has no value {members[1]}. It has {string.Join(", ", scope.Params.Select(p => p.Name))}.";
            return null;
        }
        if (root is "item" or "index")
            return scope.Row is null
                ? $"{root} is a List view's row: it's read in the list's template and its handlers."
                : root == "index" && members.Count > 0 ? "index is a number; it has no values to read." : null;
        if (scope.Variables.Any(v => v.Name == root))
            return null;
        if (scope.Items.Any(i => i.Name == root))
            return Has(root, [.. ComponentCatalog.DataItemType.State.Select(s => s.Name)]);
        // A Module component's members are its module's components, checked where it's shown.
        if (scope.Components.TryGetValue(root, out var placed) && placed.Type == ComponentCatalog.Module)
            return null;
        if (scope.Components.TryGetValue(root, out var component))
            return Has(root, ComponentCatalog.Find(component.Type) is { } type ? [.. type.State.Select(s => s.Name)] : []);
        if (scope.AllItems.FirstOrDefault(i => i.Item.Name == root) is { Owner: { } owner })
            return $"{root} isn't available here: it's in {owner.Name}'s data, which only the components inside {owner.Name} can read.";
        return Functions.Any(f => f.Name == root)
            ? $"{root} is a function: call it, as {Functions.First(f => f.Name == root).Signature}."
            : $"there's no component, data item or variable named {root}.";
    }

    #endregion

    #region Reading

    private enum Kind { Number, Text, Name, Operator, End }

    private sealed record Token(Kind Kind, string Value, int At);

    private sealed class ExpressionException(string message) : Exception(message);

    internal abstract record Node;
    /// <summary>A value written out; <see cref="Text"/> when it's text (record's model and data source are).</summary>
    internal sealed record Literal(string? Text = null) : Node;
    internal sealed record Name(string Value) : Node;
    internal sealed record Member(Node Target, string? Name, Node? Index) : Node;
    internal sealed record Call(string Function, List<Node> Arguments) : Node;
    internal sealed record Unary(string Operator, Node Operand) : Node;
    internal sealed record Binary(string Operator, Node Left, Node Right) : Node;
    internal sealed record Conditional(Node Test, Node Then, Node Else) : Node;
    internal sealed record ListNode(List<Node> Items) : Node;

    private static readonly string[] Operators =
        ["===", "!==", "&&", "||", "??", "==", "!=", "<=", ">=", "<", ">", "+", "-", "*", "/", "%", "!", "?", ":", ".", ",", "(", ")", "[", "]"];

    /// <summary>The tokens of the expression starting at <paramref name="start"/> (after <c>{{</c>), up to its <c>}}</c>.</summary>
    private static List<Token> Tokenize(string text, int start, out int end)
    {
        List<Token> tokens = [];
        var at = start;
        while (true)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
                at++;
            if (at >= text.Length)
                throw new ExpressionException("an expression isn't closed with }}.");
            var c = text[at];
            if (c == '}' && at + 1 < text.Length && text[at + 1] == '}')
            {
                end = at + 2;
                tokens.Add(new(Kind.End, "}}", at));
                return tokens;
            }
            if (char.IsDigit(c))
            {
                var from = at;
                while (at < text.Length && char.IsDigit(text[at]))
                    at++;
                if (at + 1 < text.Length && text[at] == '.' && char.IsDigit(text[at + 1]))
                {
                    at++;
                    while (at < text.Length && char.IsDigit(text[at]))
                        at++;
                }
                tokens.Add(new(Kind.Number, text[from..at], from));
                continue;
            }
            if (c is '"' or '\'')
            {
                var from = at++;
                var value = new StringBuilder();
                while (true)
                {
                    if (at >= text.Length)
                        throw new ExpressionException("a text in an expression isn't closed with its quote.");
                    if (text[at] == c)
                        break;
                    if (text[at] == '\\' && at + 1 < text.Length)
                        at++;
                    value.Append(text[at++]);
                }
                at++;
                tokens.Add(new(Kind.Text, value.ToString(), from));
                continue;
            }
            if (char.IsLetter(c) || c is '_' or '$')
            {
                var from = at;
                while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '$'))
                    at++;
                tokens.Add(new(Kind.Name, text[from..at], from));
                continue;
            }
            if (Operators.FirstOrDefault(o => string.CompareOrdinal(text, at, o, 0, o.Length) == 0) is { } op)
            {
                tokens.Add(new(Kind.Operator, op, at));
                at += op.Length;
                continue;
            }
            throw new ExpressionException(c is '{' or '}' or '=' or ';' or '`'
                ? $"an expression can't have {c} there (it isn't JavaScript)."
                : $"an expression can't have {c}.");
        }
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int at;
        private int depth;

        private Token Peek => tokens[at];

        private bool Is(string op) => Peek.Kind == Kind.Operator && Peek.Value == op;

        private bool Take(string op)
        {
            if (!Is(op))
                return false;
            at++;
            return true;
        }

        private void Expect(string op)
        {
            if (!Take(op))
                throw new ExpressionException(Peek.Kind == Kind.End ? $"an expression ends where {op} was expected." : $"{op} was expected before {Peek.Value}.");
        }

        public Node ReadAll()
        {
            if (Peek.Kind == Kind.End)
                throw new ExpressionException("{{ }} is empty: put a name or a value in it.");
            var node = Conditional();
            if (Peek.Kind != Kind.End)
                throw new ExpressionException($"an expression can't go on with {Peek.Value} there.");
            return node;
        }

        private Node Conditional()
        {
            if (++depth > MaxNesting)
                throw new ExpressionException($"an expression nests at most {MaxNesting} deep.");
            var test = Or();
            if (Take("?"))
            {
                var then = Conditional();
                Expect(":");
                test = new Conditional(test, then, Conditional());
            }
            depth--;
            return test;
        }

        private Node Or() => Left(And, "||", "??");
        private Node And() => Left(Equality, "&&");
        private Node Equality() => Left(Comparison, "==", "!=", "===", "!==");
        private Node Comparison() => Left(Additive, "<", "<=", ">", ">=");
        private Node Additive() => Left(Multiplicative, "+", "-");
        private Node Multiplicative() => Left(Prefix, "*", "/", "%");

        private Node Left(Func<Node> next, params string[] ops)
        {
            var left = next();
            while (Peek.Kind == Kind.Operator && ops.Contains(Peek.Value))
            {
                var op = tokens[at++].Value;
                left = new Binary(op, left, next());
            }
            return left;
        }

        private Node Prefix()
        {
            if (Is("!") || Is("-"))
            {
                var op = tokens[at++].Value;
                if (++depth > MaxNesting)
                    throw new ExpressionException($"an expression nests at most {MaxNesting} deep.");
                var operand = Prefix();
                depth--;
                return new Unary(op, operand);
            }
            return Postfix();
        }

        private Node Postfix()
        {
            var node = Primary();
            while (true)
            {
                if (Take("."))
                {
                    if (Peek.Kind != Kind.Name)
                        throw new ExpressionException("a name must follow a dot.");
                    node = new Member(node, tokens[at++].Value, null);
                }
                else if (Take("["))
                {
                    var index = Conditional();
                    Expect("]");
                    node = new Member(node, null, index);
                }
                else if (Is("("))
                {
                    if (node is not Name name)
                        throw new ExpressionException("only Gears' functions can be called, by name: count(list).");
                    at++;
                    List<Node> arguments = [];
                    if (!Take(")"))
                    {
                        do arguments.Add(Conditional());
                        while (Take(","));
                        Expect(")");
                    }
                    node = new Call(name.Value, arguments);
                }
                else
                    return node;
            }
        }

        private Node Primary()
        {
            var token = Peek;
            switch (token.Kind)
            {
                case Kind.Number:
                    at++;
                    _ = double.Parse(token.Value, CultureInfo.InvariantCulture);
                    return new Literal();
                case Kind.Text:
                    at++;
                    return new Literal(token.Value);
                case Kind.Name:
                    at++;
                    return token.Value is "true" or "false" or "null" ? new Literal() : new Name(token.Value);
                case Kind.End:
                    throw new ExpressionException("an expression ends where a value was expected.");
            }
            if (Take("("))
            {
                var inner = Conditional();
                Expect(")");
                return inner;
            }
            if (Take("["))
            {
                List<Node> items = [];
                if (!Take("]"))
                {
                    do items.Add(Conditional());
                    while (Take(","));
                    Expect("]");
                }
                return new ListNode(items);
            }
            throw new ExpressionException($"an expression can't have {token.Value} there.");
        }
    }

    #endregion
}
