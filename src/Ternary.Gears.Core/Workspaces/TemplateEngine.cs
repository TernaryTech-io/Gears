using System.Text;
using System.Text.Json;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// Instantiates a <c>dotnet new</c> template folder without the template engine: it copies the
/// files (not <c>.template.config</c>), replacing <c>sourceName</c> and each parameter symbol's
/// <c>replaces</c> token in file contents and paths. That subset is all Gears templates use, and
/// it needs no template installation on the server. The same folders work with <c>dotnet new</c>.
/// </summary>
public static class TemplateEngine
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
    public static IReadOnlyList<string> Instantiate(string templateFolder, string output, string name, IReadOnlyDictionary<string, string> parameters,
        Func<string, bool>? include = null)
    {
        var configPath = Path.Combine(templateFolder, ".template.config", "template.json");
        if (!File.Exists(configPath))
            throw new InvalidOperationException($"{templateFolder} isn't a template: it has no .template.config/template.json.");
        using var config = JsonDocument.Parse(File.ReadAllText(configPath));
        var root = config.RootElement;

        // Longest tokens first, so a token that contains another is replaced whole.
        List<(string Token, string Value)> replacements = [];
        if (root.TryGetProperty("sourceName", out var sourceName))
            replacements.Add((sourceName.GetString()!, name));
        if (root.TryGetProperty("symbols", out var symbols))
        {
            foreach (var symbol in symbols.EnumerateObject())
            {
                if (!symbol.Value.TryGetProperty("replaces", out var token))
                    continue;
                var value = parameters.TryGetValue(symbol.Name, out var given) ? given
                    : symbol.Value.TryGetProperty("defaultValue", out var fallback) ? fallback.GetString() ?? string.Empty
                    : string.Empty;
                replacements.Add((token.GetString()!, value));
            }
        }
        replacements.Sort((a, b) => b.Token.Length.CompareTo(a.Token.Length));

        List<string> written = [];
        foreach (var source in Directory.EnumerateFiles(templateFolder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(templateFolder, source);
            var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Skip the template's config, and build output from tools that opened the template's projects.
            if (segments[0].Equals(".template.config", StringComparison.OrdinalIgnoreCase)
                || segments.Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (include is not null && !include(string.Join('/', segments)))
                continue;
            var target = Path.Combine(output, Replace(relative, replacements));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (BinaryExtensions.Contains(Path.GetExtension(source)))
                File.Copy(source, target, overwrite: true);
            else
                File.WriteAllText(target, Replace(File.ReadAllText(source), replacements), new UTF8Encoding(false));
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

    private static string Replace(string text, List<(string Token, string Value)> replacements)
    {
        foreach (var (token, value) in replacements)
            text = text.Replace(token, value, StringComparison.Ordinal);
        return text;
    }
}
