using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Expressions;

/// <summary>An expression that doesn't read, or a call it can't make.</summary>
public sealed class ExpressionException(string message) : Exception(message);

/// <summary>
/// One record of a model by its key, for <c>record('Client', id)</c> (Related-Records-Plan step 4):
/// the record by field, or null when there's none. <paramref name="source"/> names an External
/// Data Source; null for the Project Database.
/// </summary>
public delegate object? RecordReader(string model, string key, string? source);

/// <summary>
/// The pages' expressions (<c>{{ }}</c>), worked out on the server: in pipelines' nodes (Map,
/// Rule) and, later, workflows. The same small language the Studio reads
/// (<c>web/studio/src/components/pages/expressions.ts</c>), with the same results for the same
/// cases (<c>tests/…/ExpressionCases.json</c>, run against both): names and their values
/// (<c>.name</c>, <c>[ ]</c>), text, numbers, <c>true</c>, <c>false</c>, <c>null</c>, lists,
/// arithmetic, comparisons, <c>&amp;&amp;</c>, <c>||</c>, <c>??</c>, <c>!</c>, <c>? :</c> and a
/// few functions. It reads only the names it's given, so nothing in it reaches anything else.
/// </summary>
/// <remarks>
/// Values are JSON's: null, text, numbers (doubles, as JavaScript's), true and false, lists and
/// objects. <c>format</c> and <c>date</c> show values in the invariant culture on the server
/// (the browser uses the user's).
/// </remarks>
public static class Expressions
{
    /// <summary>The longest text with expressions.</summary>
    public const int MaxLength = 2000;
    private const int MaxNesting = 40;

    /// <summary>Whether text holds an expression: <c>{{</c>.</summary>
    public static bool Has(string? text) => text is not null && text.Contains("{{", StringComparison.Ordinal);

    /// <summary>
    /// Works out text with expressions: one expression alone gives its value as it is (a number, a
    /// list); otherwise the text with each expression's value in it.
    /// </summary>
    /// <exception cref="ExpressionException">It doesn't read, or calls what it can't.</exception>
    public static object? Evaluate(string text, Func<string, object?> names) => Evaluate(text, names, null);

    /// <summary>
    /// Works out text with expressions, <c>record('Client', id)</c> reading through
    /// <paramref name="records"/> (Related-Records-Plan step 4); without one, it gives null.
    /// </summary>
    /// <exception cref="ExpressionException">It doesn't read, or calls what it can't.</exception>
    public static object? Evaluate(string text, Func<string, object?> names, RecordReader? records)
    {
        var outer = _records;
        _records = records;
        try
        {
            return EvaluateRead(text, names);
        }
        finally
        {
            _records = outer;
        }
    }

    /// <summary>What <c>record()</c> reads through, while <see cref="Evaluate(string, Func{string, object?}, RecordReader?)"/> works one out (it's synchronous).</summary>
    [ThreadStatic]
    private static RecordReader? _records;

    private static object? EvaluateRead(string text, Func<string, object?> names)
    {
        var template = Read(text);
        if (template.Whole)
            return Run(template.Parts.First(p => p.Node is not null).Node!, names);
        var result = new StringBuilder();
        foreach (var part in template.Parts)
            result.Append(part.Node is null ? part.Text : Display(Run(part.Node, names)));
        return result.ToString();
    }

    /// <summary>The longest message: an email's body, a notification.</summary>
    public const int MaxMessageLength = 100_000;

    /// <summary>
    /// A message: text, up to <see cref="MaxMessageLength"/> characters, with each expression's
    /// value in it as text, passed through <paramref name="encode"/> (HTML-encoding, for an HTML
    /// email) so values from an item can't add markup.
    /// </summary>
    /// <exception cref="ExpressionException">An expression doesn't read, or calls what it can't.</exception>
    public static string Render(string? text, Func<string, object?> names, Func<string, string>? encode = null)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var result = new StringBuilder();
        foreach (var part in Read(text, MaxMessageLength).Parts)
            result.Append(part.Node is null ? part.Text : encode is null ? Display(Run(part.Node, names)) : encode(Display(Run(part.Node, names))));
        return result.ToString();
    }

    /// <summary>Why the message <paramref name="text"/> doesn't read; null when it does.</summary>
    public static string? CheckMessage(string text)
    {
        try
        {
            Read(text, MaxMessageLength);
            return null;
        }
        catch (ExpressionException e)
        {
            return e.Message;
        }
    }

    /// <summary>The expression <paramref name="text"/> as a yes or no (<see cref="Truthy"/>).</summary>
    /// <exception cref="ExpressionException">It doesn't read.</exception>
    public static bool Test(string text, Func<string, object?> names) => Truthy(Evaluate(text, names));

    /// <summary>Why <paramref name="text"/> doesn't read; null when it does.</summary>
    public static string? Check(string text)
    {
        try
        {
            Read(text);
            return null;
        }
        catch (ExpressionException e)
        {
            return e.Message;
        }
    }

    /// <summary>The names an expression reads, as JSON values: a value of the item, by name (exact, then ignoring case).</summary>
    public static Func<string, object?> NamesOf(JsonObject values, IReadOnlyDictionary<string, object?>? more = null)
    {
        var all = FromJson(values) as Dictionary<string, object?> ?? [];
        return name =>
        {
            if (all.TryGetValue(name, out var value))
                return value;
            var match = all.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return all[match];
            return more is not null && more.TryGetValue(name, out var other) ? other : null;
        };
    }

    // ---- Values ----

    /// <summary>Whether a value counts as set: not null, false, 0, NaN, empty text or an empty list.</summary>
    public static bool Truthy(object? v) => v switch
    {
        null => false,
        bool b => b,
        double d => d != 0 && !double.IsNaN(d),
        string s => s.Length > 0,
        List<object?> list => list.Count > 0,
        _ => true
    };

    /// <summary>A value as text: empty for nothing, JSON for lists and objects.</summary>
    public static string Display(object? v) => v switch
    {
        null => string.Empty,
        string s => s,
        double d => double.IsFinite(d) ? Number(d) : string.Empty,
        bool b => b ? "true" : "false",
        _ => ToJson(v)!.ToJsonString()
    };

    /// <summary>A JSON value as an expression's value.</summary>
    public static object? FromJson(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => o.ToDictionary(p => p.Key, p => FromJson(p.Value)),
        JsonArray a => a.Select(FromJson).ToList(),
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<decimal>(out var m) => (double)m,
        JsonValue v when v.TryGetValue<long>(out var l) => (double)l,
        JsonValue v when v.TryGetValue<int>(out var i) => (double)i,
        JsonValue v => v.ToJsonString().Trim('"')
    };

    /// <summary>An expression's value as JSON (a whole number as a whole number).</summary>
    public static JsonNode? ToJson(object? v) => v switch
    {
        null => null,
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        double d when !double.IsFinite(d) => null,
        double d when d == Math.Floor(d) && Math.Abs(d) < 9007199254740992 => JsonValue.Create((long)d),
        double d => JsonValue.Create(d),
        List<object?> list => new JsonArray([.. list.Select(ToJson)]),
        Dictionary<string, object?> o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, ToJson(p.Value)))),
        _ => JsonValue.Create(v.ToString())
    };

    private static string Number(double d) => d == Math.Floor(d) && Math.Abs(d) < 1e21 ? d.ToString("0", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);

    private static readonly HashSet<string> Blocked = ["__proto__", "prototype", "constructor"];

    /// <summary>A member of a value: a list's item or length, text's length, an object's own value.</summary>
    private static object? Member(object? target, object? key)
    {
        if (target is List<object?> list)
        {
            if (key is "length")
                return (double)list.Count;
            double? i = key is double d ? d : key is string s && s.Length > 0 && s.All(char.IsAsciiDigit) ? double.Parse(s, CultureInfo.InvariantCulture) : null;
            return i is { } n && n == Math.Floor(n) && n >= 0 && n < list.Count ? list[(int)n] : null;
        }
        if (target is string text)
            return key is "length" ? (double)text.Length : null;
        if (target is not Dictionary<string, object?> o)
            return null;
        var name = key is double k ? Number(k) : key as string;
        return name is null || Blocked.Contains(name) || !o.TryGetValue(name, out var value) ? null : value;
    }

    private static double ToNumber(object? v) => v switch
    {
        null => 0,
        bool b => b ? 1 : 0,
        double d => d,
        string s when s.Trim().Length == 0 => 0,
        string s => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN,
        List<object?> { Count: 0 } => 0,
        List<object?> { Count: 1 } one => ToNumber(one[0] is string or double ? one[0] : double.NaN),
        _ => double.NaN
    };

    private static object? NumberOrNull(double d) => double.IsFinite(d) ? d : null;

    private static bool Equal(object? a, object? b)
    {
        if (a is null && b is null)
            return true;
        if (a is double x && b is double y)
            return x == y;
        if (a is string s && b is string t)
            return s == t;
        if (a is bool p && b is bool q)
            return p == q;
        if (a is double n && b is string u && u.Length > 0)
            return n == ToNumber(u);
        if (b is double m && a is string w && w.Length > 0)
            return m == ToNumber(w);
        if (a is List<object?> or Dictionary<string, object?> && b is List<object?> or Dictionary<string, object?>)
            return ToJson(a)!.ToJsonString() == ToJson(b)!.ToJsonString();
        return false;
    }

    private static bool Compare(string op, object? a, object? b)
    {
        if (a is null || b is null)
            return false;
        var c = a is string s && b is string t ? string.CompareOrdinal(s, t) : CompareNumbers(ToNumber(a), ToNumber(b));
        if (c is null)
            return false;
        return op switch { "<" => c < 0, "<=" => c <= 0, ">" => c > 0, _ => c >= 0 };
    }

    private static int? CompareNumbers(double x, double y) => double.IsNaN(x) || double.IsNaN(y) ? null : x.CompareTo(y);

    private static object? Field(object? row, object? name) => name is string { Length: > 0 } ? Member(row, name) : row;
    private static List<object?> AsList(object? v) => v is List<object?> list ? list : v is null ? [] : [v];

    private static DateTime? AsDate(object? v)
    {
        if (v is null or "")
            return null;
        if (v is string time && System.Text.RegularExpressions.Regex.Match(time, @"^(\d{1,2}):(\d{2})(?::(\d{2}))?$") is { Success: true } m)
            return DateTime.Today.AddHours(int.Parse(m.Groups[1].Value)).AddMinutes(int.Parse(m.Groups[2].Value))
                .AddSeconds(m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        if (v is double ms)
            return DateTime.UnixEpoch.AddMilliseconds(ms);
        return v is string text && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
    }

    private static int Decimals(object? v, int otherwise) => v is double d ? (int)Math.Max(0, Math.Min(10, Math.Round(d, MidpointRounding.AwayFromZero))) : otherwise;

    private sealed record Function(string Name, int Least, int Most, string Signature, Func<object?[], object?> Run);

    private static readonly Dictionary<string, Function> Functions = new Function[]
    {
        new("format", 1, 2, "format(number, decimals?)", a =>
        {
            if (a[0] is null or "")
                return string.Empty;
            var n = ToNumber(a[0]);
            if (!double.IsFinite(n))
                return Display(a[0]);
            return a.Length > 1 && a[1] is double ? n.ToString("N" + Decimals(a[1], 0), CultureInfo.InvariantCulture) : n.ToString("#,##0.###", CultureInfo.InvariantCulture);
        }),
        new("date", 1, 2, "date(value, style?)", a =>
        {
            if (AsDate(a[0]) is not { } d)
                return string.Empty;
            var style = a.Length > 1 ? a[1] as string : null;
            return style == "time" ? d.ToString("h:mm tt", CultureInfo.InvariantCulture)
                : style == "datetime" ? d.ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture)
                : d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        }),
        new("count", 1, 1, "count(list)", a => a[0] switch
        {
            List<object?> list => (double)list.Count,
            string s => (double)s.Length,
            Dictionary<string, object?> o => (double)o.Count,
            _ => 0d
        }),
        new("sum", 1, 2, "sum(list, field?)", a => NumberOrNull(AsList(a[0]).Sum(row => ToNumber(Field(row, a.Length > 1 ? a[1] : null)) is var n && double.IsFinite(n) ? n : 0))),
        new("join", 1, 3, "join(list, separator?, field?)", a =>
            string.Join(a.Length > 1 && a[1] is string sep ? sep : ", ", AsList(a[0]).Select(row => Display(Field(row, a.Length > 2 ? a[2] : null))))),
        new("includes", 2, 2, "includes(list, value)", a => AsList(a[0]).Any(item => item is string s && a[1] is string v
            ? string.Equals(s, v, StringComparison.OrdinalIgnoreCase) : Equals(item, a[1]))),
        new("lower", 1, 1, "lower(text)", a => Display(a[0]).ToLowerInvariant()),
        new("upper", 1, 1, "upper(text)", a => Display(a[0]).ToUpperInvariant()),
        // Worked out by Run, through the RecordReader it's given.
        new("record", 2, 3, "record('Model', key, 'Data source'?)", _ => null),
        new("round", 1, 2, "round(number, decimals?)", a =>
            a[0] is null or "" ? null : NumberOrNull(Math.Round(ToNumber(a[0]), Decimals(a.Length > 1 ? a[1] : null, 0), MidpointRounding.AwayFromZero))),
        // Dates (ExpressionDates, as the Studio's dates.ts).
        new("addDays", 2, 2, "addDays(date, days)", a => ExpressionDates.Add(a[0], a[1], months: false)),
        new("addMonths", 2, 2, "addMonths(date, months)", a => ExpressionDates.Add(a[0], a[1], months: true)),
        new("addYears", 2, 2, "addYears(date, years)", a => a[1] is double y && double.IsFinite(y) ? ExpressionDates.Add(a[0], Math.Truncate(y) * 12, months: true)
            : a[1] is string t && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? ExpressionDates.Add(a[0], Math.Truncate(n) * 12, months: true) : null),
        new("startOf", 2, 2, "startOf(date, unit)", a => ExpressionDates.Bound(a[0], a[1], end: false)),
        new("endOf", 2, 2, "endOf(date, unit)", a => ExpressionDates.Bound(a[0], a[1], end: true)),
        new("daysBetween", 2, 2, "daysBetween(from, to)", a => ExpressionDates.DaysBetween(a[0], a[1])),
        new("formatDate", 2, 2, "formatDate(date, pattern)", a => ExpressionDates.Format(a[0], a[1]))
    }.ToDictionary(f => f.Name, StringComparer.Ordinal);

    // ---- Reading ----

    private enum Kind { Number, Text, Name, Op, End }
    private sealed record Token(Kind Kind, string Value, int At);

    private abstract record Node;
    private sealed record Literal(object? Value) : Node;
    private sealed record Name(string Value) : Node;
    private sealed record MemberNode(Node Target, string? Key, Node? Index) : Node;
    private sealed record Call(string Function, List<Node> Arguments) : Node;
    private sealed record Unary(string Op, Node Operand) : Node;
    private sealed record Binary(string Op, Node Left, Node Right) : Node;
    private sealed record Conditional(Node Test, Node Then, Node Else) : Node;
    private sealed record ListNode(List<Node> Items) : Node;

    private sealed record Part(string? Text, Node? Node);
    private sealed record Template(List<Part> Parts, bool Whole);

    private static readonly string[] Operators = ["===", "!==", "&&", "||", "??", "==", "!=", "<=", ">=", "<", ">", "+", "-", "*", "/", "%", "!", "?", ":", ".", ",", "(", ")", "[", "]"];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Cache = new();

    private static Template Read(string text, int max = MaxLength)
    {
        // Messages (longer than expressions) aren't kept: they're read once a run.
        var keep = text.Length <= MaxLength;
        if (keep && Cache.TryGetValue(text, out var known))
            return known is ExpressionException e ? throw new ExpressionException(e.Message) : (Template)known;
        try
        {
            if (text.Length > max)
                throw new ExpressionException($"it can be at most {max:N0} characters.");
            List<Part> parts = [];
            var at = 0;
            while (at < text.Length)
            {
                var open = text.IndexOf("{{", at, StringComparison.Ordinal);
                if (open < 0)
                {
                    parts.Add(new Part(text[at..], null));
                    break;
                }
                if (open > at)
                    parts.Add(new Part(text[at..open], null));
                var (tokens, end) = Tokenize(text, open + 2);
                parts.Add(new Part(null, new Parser(tokens).Parse()));
                at = end;
            }
            var expressions = parts.Count(p => p.Node is not null);
            var template = new Template(parts, expressions == 1 && parts.All(p => p.Node is not null || string.IsNullOrWhiteSpace(p.Text)));
            if (!keep)
                return template;
            if (Cache.Count > 2000)
                Cache.Clear();
            Cache[text] = template;
            return template;
        }
        catch (ExpressionException e)
        {
            if (keep)
                Cache[text] = e;
            throw;
        }
    }

    private static (List<Token> Tokens, int End) Tokenize(string text, int start)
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
                tokens.Add(new Token(Kind.End, "}}", at));
                return (tokens, at + 2);
            }
            if (char.IsAsciiDigit(c))
            {
                var from = at;
                while (at < text.Length && char.IsAsciiDigit(text[at]))
                    at++;
                if (at + 1 < text.Length && text[at] == '.' && char.IsAsciiDigit(text[at + 1]))
                {
                    at++;
                    while (at < text.Length && char.IsAsciiDigit(text[at]))
                        at++;
                }
                tokens.Add(new Token(Kind.Number, text[from..at], from));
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
                tokens.Add(new Token(Kind.Text, value.ToString(), from));
                continue;
            }
            if (char.IsLetter(c) || c is '_' or '$')
            {
                var from = at;
                while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '$'))
                    at++;
                tokens.Add(new Token(Kind.Name, text[from..at], from));
                continue;
            }
            var op = Operators.FirstOrDefault(o => string.CompareOrdinal(text, at, o, 0, o.Length) == 0);
            if (op is not null)
            {
                tokens.Add(new Token(Kind.Op, op, at));
                at += op.Length;
                continue;
            }
            throw new ExpressionException("{}=;`".Contains(c) ? $"an expression can't have {c} there (it isn't JavaScript)." : $"an expression can't have {c}.");
        }
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int _at;
        private int _depth;

        private Token Peek => tokens[_at];
        private bool Is(string op) => Peek.Kind == Kind.Op && Peek.Value == op;
        private bool Take(string op)
        {
            if (!Is(op))
                return false;
            _at++;
            return true;
        }
        private void Expect(string op)
        {
            if (!Take(op))
                throw new ExpressionException(Peek.Kind == Kind.End ? $"an expression ends where {op} was expected." : $"{op} was expected before {Peek.Value}.");
        }
        private void Deeper()
        {
            if (++_depth > MaxNesting)
                throw new ExpressionException($"an expression nests at most {MaxNesting} deep.");
        }

        public Node Parse()
        {
            if (Peek.Kind == Kind.End)
                throw new ExpressionException("{{ }} is empty: put a name or a value in it.");
            var node = ConditionalNode();
            if (Peek.Kind != Kind.End)
                throw new ExpressionException($"an expression can't go on with {Peek.Value} there.");
            return node;
        }

        private Node ConditionalNode()
        {
            Deeper();
            var test = Or();
            if (Take("?"))
            {
                var then = ConditionalNode();
                Expect(":");
                test = new Conditional(test, then, ConditionalNode());
            }
            _depth--;
            return test;
        }

        private Node Left(Func<Node> next, params string[] ops)
        {
            var node = next();
            while (Peek.Kind == Kind.Op && ops.Contains(Peek.Value))
            {
                var op = tokens[_at++].Value;
                node = new Binary(op, node, next());
            }
            return node;
        }

        private Node Multiplicative() => Left(Prefix, "*", "/", "%");
        private Node Additive() => Left(Multiplicative, "+", "-");
        private Node Comparison() => Left(Additive, "<", "<=", ">", ">=");
        private Node Equality() => Left(Comparison, "==", "!=", "===", "!==");
        private Node And() => Left(Equality, "&&");
        private Node Or() => Left(And, "||", "??");

        private Node Prefix()
        {
            if (Is("!") || Is("-"))
            {
                var op = tokens[_at++].Value;
                Deeper();
                var operand = Prefix();
                _depth--;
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
                    node = new MemberNode(node, tokens[_at++].Value, null);
                }
                else if (Take("["))
                {
                    var index = ConditionalNode();
                    Expect("]");
                    node = new MemberNode(node, null, index);
                }
                else if (Is("("))
                {
                    if (node is not Name name)
                        throw new ExpressionException("only Gears' functions can be called, by name: count(list).");
                    _at++;
                    List<Node> arguments = [];
                    if (!Take(")"))
                    {
                        do arguments.Add(ConditionalNode());
                        while (Take(","));
                        Expect(")");
                    }
                    // Known when it's read: a check (a pipeline's, the Studio's) finds it before anything runs.
                    if (!Functions.TryGetValue(name.Value, out var f))
                        throw new ExpressionException($"there's no function {name.Value}.");
                    if (arguments.Count < f.Least || arguments.Count > f.Most)
                        throw new ExpressionException($"{f.Name} takes {(f.Least == f.Most ? $"{f.Least}" : $"{f.Least} to {f.Most}")} values: {f.Signature}.");
                    if (f.Name == "record")
                        RecordArguments(arguments);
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
                    _at++;
                    return new Literal(double.Parse(token.Value, CultureInfo.InvariantCulture));
                case Kind.Text:
                    _at++;
                    return new Literal(token.Value);
                case Kind.Name:
                    _at++;
                    return token.Value switch
                    {
                        "true" => new Literal(true),
                        "false" => new Literal(false),
                        "null" => new Literal(null),
                        _ => new Name(token.Value)
                    };
                case Kind.End:
                    throw new ExpressionException("an expression ends where a value was expected.");
            }
            if (Take("("))
            {
                var inner = ConditionalNode();
                Expect(")");
                return inner;
            }
            if (Take("["))
            {
                List<Node> items = [];
                if (!Take("]"))
                {
                    do items.Add(ConditionalNode());
                    while (Take(","));
                    Expect("]");
                }
                return new ListNode(items);
            }
            throw new ExpressionException($"an expression can't have {token.Value} there.");
        }
    }

    /// <summary>record's model, and its data source when it has one, are written as text, so what's read is known before it runs.</summary>
    private static void RecordArguments(List<Node> arguments)
    {
        static bool IsText(Node? node) => node is Literal { Value: string text } && text.Trim().Length > 0;
        if (!IsText(arguments[0]))
            throw new ExpressionException("record's model is written as text: record('Client', id).");
        if (arguments.Count > 2 && !IsText(arguments[2]))
            throw new ExpressionException("record's data source is written as text: record('Contact', id, 'CRM').");
    }

    /// <summary>A key as record reads it: text or a number, as text; null for none.</summary>
    private static string? KeyOf(object? v) => v switch
    {
        double d when double.IsFinite(d) => Display(d),
        string s when s.Trim().Length > 0 => s.Trim(),
        _ => null
    };

    /// <summary>
    /// The calls to <c>record()</c> in text with expressions (Related-Records-Plan step 6): each
    /// call's model, data source (null for the Project Database) and key, worked out with
    /// <paramref name="names"/> (and <paramref name="records"/>, for a key read from another record);
    /// a key that can't be worked out yet is left out.
    /// </summary>
    /// <exception cref="ExpressionException">It doesn't read.</exception>
    public static IReadOnlyList<(string Model, string? Source, string Key)> RecordCalls(string text, Func<string, object?> names, RecordReader? records = null)
    {
        List<(string, string?, string)> found = [];
        void Walk(Node node)
        {
            switch (node)
            {
                case Call call:
                    call.Arguments.ForEach(Walk);
                    if (call.Function == "record" && call.Arguments[0] is Literal { Value: string model })
                    {
                        object? key;
                        var outer = _records;
                        _records = records;
                        try
                        {
                            key = Run(call.Arguments[1], names);
                        }
                        catch (ExpressionException)
                        {
                            key = null;
                        }
                        finally
                        {
                            _records = outer;
                        }
                        if (KeyOf(key) is { } text)
                            found.Add((model, call.Arguments.Count > 2 && call.Arguments[2] is Literal { Value: string source } ? source : null, text));
                    }
                    break;
                case MemberNode m:
                    Walk(m.Target);
                    if (m.Index is not null)
                        Walk(m.Index);
                    break;
                case Unary u:
                    Walk(u.Operand);
                    break;
                case Binary b:
                    Walk(b.Left);
                    Walk(b.Right);
                    break;
                case Conditional c:
                    Walk(c.Test);
                    Walk(c.Then);
                    Walk(c.Else);
                    break;
                case ListNode l:
                    l.Items.ForEach(Walk);
                    break;
            }
        }
        foreach (var part in Read(text, MaxMessageLength).Parts)
            if (part.Node is not null)
                Walk(part.Node);
        return [.. found.Distinct()];
    }

    // ---- Working out ----

    private static object? Run(Node node, Func<string, object?> names)
    {
        switch (node)
        {
            case Literal literal:
                return literal.Value;
            case Name name:
                // today and now are the date's, when nothing the expression reads has the name.
                return names(name.Value) ?? ExpressionDates.Named(name.Value);
            case MemberNode m:
                return Member(Run(m.Target, names), m.Key ?? Run(m.Index!, names));
            case ListNode list:
                return list.Items.Select(i => Run(i, names)).ToList();
            case Call call:
            {
                if (!Functions.TryGetValue(call.Function, out var f))
                    throw new ExpressionException($"there's no function {call.Function}.");
                if (call.Arguments.Count < f.Least || call.Arguments.Count > f.Most)
                    throw new ExpressionException($"{f.Name} takes {(f.Least == f.Most ? $"{f.Least}" : $"{f.Least} to {f.Most}")} values: {f.Signature}.");
                if (f.Name == "record")
                {
                    var values = call.Arguments.Select(a => Run(a, names)).ToList();
                    return KeyOf(values[1]) is { } key ? _records?.Invoke((string)values[0]!, key, values.Count > 2 ? (string?)values[2] : null) : null;
                }
                return f.Run([.. call.Arguments.Select(a => Run(a, names))]);
            }
            case Unary unary:
            {
                var v = Run(unary.Operand, names);
                return unary.Op == "!" ? !Truthy(v) : v is null ? null : NumberOrNull(-ToNumber(v));
            }
            case Conditional c:
                return Truthy(Run(c.Test, names)) ? Run(c.Then, names) : Run(c.Else, names);
            case Binary b:
            {
                switch (b.Op)
                {
                    case "&&":
                    {
                        var a = Run(b.Left, names);
                        return Truthy(a) ? Run(b.Right, names) : a;
                    }
                    case "||":
                    {
                        var a = Run(b.Left, names);
                        return Truthy(a) ? a : Run(b.Right, names);
                    }
                    case "??":
                    {
                        var a = Run(b.Left, names);
                        return a ?? Run(b.Right, names);
                    }
                }
                var left = Run(b.Left, names);
                var right = Run(b.Right, names);
                return b.Op switch
                {
                    "==" or "===" => Equal(left, right),
                    "!=" or "!==" => !Equal(left, right),
                    "<" or "<=" or ">" or ">=" => Compare(b.Op, left, right),
                    "+" when left is string or List<object?> or Dictionary<string, object?> || right is string or List<object?> or Dictionary<string, object?>
                        => Display(left) + Display(right),
                    "+" => NumberOrNull(ToNumber(left) + ToNumber(right)),
                    "-" => NumberOrNull(ToNumber(left) - ToNumber(right)),
                    "*" => NumberOrNull(ToNumber(left) * ToNumber(right)),
                    "/" => ToNumber(right) == 0 ? null : NumberOrNull(ToNumber(left) / ToNumber(right)),
                    // C#'s % on doubles is JavaScript's: the remainder takes the dividend's sign.
                    "%" => ToNumber(right) == 0 ? null : NumberOrNull(ToNumber(left) % ToNumber(right)),
                    _ => throw new ExpressionException($"there's no operator {b.Op}.")
                };
            }
            default:
                throw new ExpressionException("an expression doesn't read.");
        }
    }

}
