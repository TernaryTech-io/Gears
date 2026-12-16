using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// Instantiates a <c>dotnet new</c> template folder without the template engine. It copies the
/// files (not <c>.template.config</c>), replacing <c>sourceName</c> and each parameter symbol's
/// <c>replaces</c> token in file contents and paths. It also keeps the subset of conditions Gears'
/// templates use:
/// <list type="bullet">
/// <item><c>bool</c> and <c>choice</c> parameters, and <c>computed</c> symbols (their <c>value</c>, an expression);</item>
/// <item><c>sources[].modifiers[]</c> with a <c>condition</c> and an <c>exclude</c> list of globs;</item>
/// <item><c>#if (…)</c>, <c>#elif (…)</c>, <c>#else</c> and <c>#endif</c> lines in files, also written as
/// <c>&lt;!--#if (…) --&gt;</c> in XML and Markdown. An <c>#if</c> without parentheses (<c>#if DEBUG</c>) is the file's own and stays.</item>
/// </list>
/// Expressions have symbols, <c>"text"</c>, <c>true</c>, <c>false</c>, <c>==</c>, <c>!=</c>,
/// <c>!</c>, <c>&amp;&amp;</c>, <c>||</c> and parentheses; a symbol that isn't there is false.
/// That needs no template installation on the server, and the same folders work with <c>dotnet new</c>.
/// </summary>
public static partial class TemplateEngine
{
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".ico", ".jpg", ".gif", ".dll", ".nupkg" };

    /// <summary>
    /// Copies <paramref name="templateFolder"/> into <paramref name="output"/>, with
    /// <paramref name="name"/> for the template's <c>sourceName</c> and <paramref name="parameters"/>
    /// (symbol name → value) for its parameter symbols. Symbols left out use their defaults.
    /// <paramref name="include"/>, when given, picks the files by their path in the template
    /// (with <c>/</c> separators).
    /// </summary>
    /// <returns>The files written, relative to <paramref name="output"/>.</returns>
    /// <exception cref="InvalidOperationException">The template has no <c>.template.config/template.json</c>.</exception>
    /// <exception cref="ArgumentException">A choice parameter's value isn't one of its choices, or a bool's isn't true or false.</exception>
    public static IReadOnlyList<string> Instantiate(string templateFolder, string output, string name, IReadOnlyDictionary<string, string> parameters,
        Func<string, bool>? include = null)
    {
        var configPath = Path.Combine(templateFolder, ".template.config", "template.json");
        if (!File.Exists(configPath))
            throw new InvalidOperationException($"{templateFolder} isn't a template: it has no .template.config/template.json.");
        using var config = JsonDocument.Parse(File.ReadAllText(configPath));
        var root = config.RootElement;
        var values = Symbols(root, parameters);

        // Longest tokens first, so a token that contains another is replaced whole.
        List<(string Token, string Value)> replacements = [];
        if (root.TryGetProperty("sourceName", out var sourceName))
            replacements.Add((sourceName.GetString()!, name));
        if (root.TryGetProperty("symbols", out var symbols))
            foreach (var symbol in symbols.EnumerateObject())
                if (symbol.Value.TryGetProperty("replaces", out var token) && values.TryGetValue(symbol.Name, out var value))
                    replacements.Add((token.GetString()!, Text(value)));
        replacements.Sort((a, b) => b.Token.Length.CompareTo(a.Token.Length));
        var excluded = Excluded(root, values);

        List<string> written = [];
        foreach (var source in Directory.EnumerateFiles(templateFolder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(templateFolder, source);
            var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Skip the template's config, and build output from tools that opened the template's projects.
            if (segments[0].Equals(".template.config", StringComparison.OrdinalIgnoreCase)
                || segments.Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                continue;
            var path = string.Join('/', segments);
            if (excluded.Any(glob => glob.IsMatch(path)) || (include is not null && !include(path)))
                continue;
            var target = Path.Combine(output, Replace(relative, replacements));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (BinaryExtensions.Contains(Path.GetExtension(source)))
                File.Copy(source, target, overwrite: true);
            else
                File.WriteAllText(target, Replace(Conditional(File.ReadAllText(source), values), replacements), new UTF8Encoding(false));
            written.Add(Path.GetRelativePath(output, target));
        }
        return written;
    }

    /// <summary>One file of a template as it's written (<paramref name="path"/> as the template has it, with <c>/</c>), as text.</summary>
    public static string Render(string templateFolder, string path, string name, IReadOnlyDictionary<string, string> parameters)
    {
        var output = Directory.CreateTempSubdirectory("gears-template-").FullName;
        try
        {
            var written = Instantiate(templateFolder, output, name, parameters, p => p == path);
            if (written.Count != 1)
                throw new InvalidOperationException($"{templateFolder} has no {path}.");
            return File.ReadAllText(Path.Combine(output, written[0]));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    /// <summary>
    /// <paramref name="text"/> with its template conditions kept or dropped (<c>#if (…)</c> to
    /// <c>#endif</c>), for <paramref name="values"/> (a symbol's name → a bool or text).
    /// </summary>
    /// <exception cref="FormatException">An <c>#elif</c>, <c>#else</c> or <c>#endif</c> has no <c>#if</c>, or an <c>#if</c> no <c>#endif</c>.</exception>
    public static string Conditional(string text, IReadOnlyDictionary<string, object> values)
    {
        if (!text.Contains('#'))
            return text;
        var result = new StringBuilder(text.Length);
        // Each #if open: whether it's a template condition, whether one of its branches was taken, and whether this one is.
        var open = new Stack<(bool Template, bool Taken, bool Active)>();
        var start = 0;
        while (start < text.Length)
        {
            var end = text.IndexOf('\n', start);
            var line = end < 0 ? text[start..] : text[start..(end + 1)];
            start = end < 0 ? text.Length : end + 1;
            var directive = Directive().Match(line);
            if (directive.Success)
            {
                var keyword = directive.Groups["keyword"].Value;
                var condition = directive.Groups["condition"].Value.Trim();
                var template = condition.StartsWith('(');
                switch (keyword)
                {
                    case "if":
                        if (template)
                        {
                            var active = Evaluate(condition, values);
                            open.Push((true, active, active));
                            continue;
                        }
                        open.Push((false, false, true));
                        break;
                    case "elif" when open.TryPeek(out var top) && top.Template:
                        open.Pop();
                        var now = !top.Taken && Evaluate(condition, values);
                        open.Push((true, top.Taken || now, now));
                        continue;
                    case "else" when open.TryPeek(out var top) && top.Template:
                        open.Pop();
                        open.Push((true, true, !top.Taken));
                        continue;
                    case "endif" when open.TryPeek(out var top) && top.Template:
                        open.Pop();
                        continue;
                    case "endif" when open.Count > 0:
                        open.Pop();
                        break;
                    case "elif" or "else" when open.Count > 0:
                        break;
                    default:
                        throw new FormatException($"A template has #{keyword} with no #if before it.");
                }
            }
            if (open.All(o => o.Active))
                result.Append(line);
        }
        if (open.Any(o => o.Template))
            throw new FormatException("A template has an #if with no #endif.");
        return result.ToString();
    }

    /// <summary>Whether <paramref name="expression"/> holds for <paramref name="values"/>.</summary>
    /// <exception cref="FormatException">It isn't an expression.</exception>
    public static bool Evaluate(string expression, IReadOnlyDictionary<string, object> values)
        => Truth(new ExpressionReader(expression, values).Read());

    // The symbols' values: parameters (bool, choice or text) as given or their defaults, then computed symbols in order.
    private static Dictionary<string, object> Symbols(JsonElement root, IReadOnlyDictionary<string, string> parameters)
    {
        Dictionary<string, object> values = new(StringComparer.Ordinal);
        if (!root.TryGetProperty("symbols", out var symbols))
            return values;
        foreach (var symbol in symbols.EnumerateObject())
        {
            var type = symbol.Value.TryGetProperty("type", out var t) ? t.GetString() : "parameter";
            if (type == "computed")
            {
                if (symbol.Value.TryGetProperty("value", out var expression))
                    values[symbol.Name] = Evaluate(expression.GetString() ?? "false", values);
                continue;
            }
            if (type != "parameter")
                continue;
            var given = parameters.TryGetValue(symbol.Name, out var value) ? value
                : symbol.Value.TryGetProperty("defaultValue", out var fallback) ? fallback.GetString() ?? string.Empty
                : string.Empty;
            var datatype = symbol.Value.TryGetProperty("datatype", out var d) ? d.GetString() : "text";
            switch (datatype)
            {
                case "bool":
                    values[symbol.Name] = given.Length == 0 ? false
                        : bool.TryParse(given, out var flag) ? flag
                        : throw new ArgumentException($"The template's {symbol.Name} is true or false, not {given}.");
                    break;
                case "choice":
                    var choices = symbol.Value.TryGetProperty("choices", out var list)
                        ? [.. list.EnumerateArray().Select(c => c.GetProperty("choice").GetString()!)] : Array.Empty<string>();
                    var choice = choices.FirstOrDefault(c => c.Equals(given, StringComparison.OrdinalIgnoreCase))
                        ?? throw new ArgumentException($"The template's {symbol.Name} is one of {string.Join(", ", choices)}, not {given}.");
                    values[symbol.Name] = choice;
                    break;
                default:
                    values[symbol.Name] = given;
                    break;
            }
        }
        return values;
    }

    // The globs of the files to leave out: the excludes of each source modifier whose condition holds.
    private static List<Regex> Excluded(JsonElement root, IReadOnlyDictionary<string, object> values)
    {
        List<Regex> globs = [];
        if (!root.TryGetProperty("sources", out var sources))
            return globs;
        foreach (var source in sources.EnumerateArray())
        {
            if (!source.TryGetProperty("modifiers", out var modifiers))
                continue;
            foreach (var modifier in modifiers.EnumerateArray())
            {
                if (modifier.TryGetProperty("condition", out var condition) && !Evaluate(condition.GetString() ?? "false", values))
                    continue;
                if (!modifier.TryGetProperty("exclude", out var exclude))
                    continue;
                var patterns = exclude.ValueKind == JsonValueKind.Array ? exclude.EnumerateArray().Select(e => e.GetString()!) : [exclude.GetString()!];
                globs.AddRange(patterns.Select(Glob));
            }
        }
        return globs;
    }

    // A glob (**, *, ?) as a regex over a path with / separators.
    private static Regex Glob(string pattern)
    {
        var glob = pattern.Replace('\\', '/').TrimStart('/');
        var regex = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            if (glob[i] == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                var slash = i + 2 < glob.Length && glob[i + 2] == '/';
                regex.Append(slash ? "(.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (glob[i] == '*')
                regex.Append("[^/]*");
            else if (glob[i] == '?')
                regex.Append("[^/]");
            else
                regex.Append(Regex.Escape(glob[i].ToString()));
        }
        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Text(object value) => value is bool flag ? (flag ? "true" : "false") : value.ToString() ?? string.Empty;

    private static bool Truth(object value) => value switch { bool flag => flag, string text => text.Length > 0 && text != "false", _ => false };

    private static string Replace(string text, List<(string Token, string Value)> replacements)
    {
        foreach (var (token, value) in replacements)
            text = text.Replace(token, value, StringComparison.Ordinal);
        return text;
    }

    // #if (…), #elif (…), #else, #endif, as C# writes them or in an XML comment (<!--#if (…) -->).
    [GeneratedRegex(@"^\s*(?:<!--\s*)?#(?<keyword>if|elif|else|endif)\b(?<condition>.*?)(?:\s*-->)?\s*$")]
    private static partial Regex Directive();

    // A recursive-descent reader: or := and ('||' and)*; and := not ('&&' not)*; not := '!' not | compare;
    // compare := primary (('==' | '!=') primary)?; primary := '(' or ')' | "text" | true | false | symbol.
    private sealed class ExpressionReader(string text, IReadOnlyDictionary<string, object> values)
    {
        private int _at;

        public object Read()
        {
            var value = Or();
            Skip();
            if (_at < text.Length)
                throw new FormatException($"The template condition {text} has more after position {_at}.");
            return value;
        }

        private object Or()
        {
            var value = And();
            while (Take("||"))
                value = Truth(value) | Truth(And());
            return value;
        }

        private object And()
        {
            var value = Not();
            while (Take("&&"))
                value = Truth(value) & Truth(Not());
            return value;
        }

        private object Not()
        {
            Skip();
            if (_at < text.Length && text[_at] == '!' && !(_at + 1 < text.Length && text[_at + 1] == '='))
            {
                _at++;
                return !Truth(Not());
            }
            return Compare();
        }

        private object Compare()
        {
            var left = Primary();
            if (Take("=="))
                return Equals(left, Primary());
            if (Take("!="))
                return !Equals(left, Primary());
            return left;
        }

        private static bool Equals(object left, object right) => string.Equals(Text(left), Text(right), StringComparison.OrdinalIgnoreCase);

        private object Primary()
        {
            Skip();
            if (_at >= text.Length)
                throw new FormatException($"The template condition {text} ends too soon.");
            var c = text[_at];
            if (c == '(')
            {
                _at++;
                var value = Or();
                if (!Take(")"))
                    throw new FormatException($"The template condition {text} has a ( with no ).");
                return value;
            }
            if (c is '"' or '\'')
            {
                var close = text.IndexOf(c, _at + 1);
                if (close < 0)
                    throw new FormatException($"The template condition {text} has text with no closing quote.");
                var literal = text[(_at + 1)..close];
                _at = close + 1;
                return literal;
            }
            var start = _at;
            while (_at < text.Length && (char.IsLetterOrDigit(text[_at]) || text[_at] == '_'))
                _at++;
            if (_at == start)
                throw new FormatException($"The template condition {text} has {c} where a value belongs.");
            var word = text[start.._at];
            return word switch
            {
                "true" => true,
                "false" => false,
                _ => values.TryGetValue(word, out var value) ? value : false
            };
        }

        private bool Take(string token)
        {
            Skip();
            if (string.CompareOrdinal(text, _at, token, 0, token.Length) != 0)
                return false;
            _at += token.Length;
            return true;
        }

        private void Skip()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
                _at++;
        }
    }
}
