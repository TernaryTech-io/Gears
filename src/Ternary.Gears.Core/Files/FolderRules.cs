using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Data;

namespace Ternary.Gears.Files;

/// <summary>A folder rule: files arriving with no type under <see cref="Path"/> get <see cref="FileType"/>.</summary>
/// <param name="Path">
/// Where, from the storage's top: a folder (<c>/Invoices</c>: everything under it), or a pattern
/// with <c>*</c> (any name, or part of one), <c>**</c> (any folders) and <c>?</c> (one character):
/// <c>/Invoices/**/*.pdf</c>. Case aside.
/// </param>
/// <param name="FileType">The file type model's name.</param>
public sealed record FolderRule(string Path, string FileType);

/// <summary>
/// Folder rules (File-Storage-Plan S6b step 6, decision 12): per storage in
/// <c>.gears/storage.json</c> (its <c>rules</c>), in order, the first match winning. A file that
/// arrives with no type, uploaded or found by a scan, gets the type of the first rule its path
/// matches. They're given to every catalog (the Studio's, the app's, the Worker's) as its
/// <see cref="IFileTypeRules"/>, so the type is then checked like one the caller gave.
/// </summary>
public static partial class FolderRules
{
    /// <summary>The most rules a storage has.</summary>
    public const int MaxRules = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A storage's rules, as its <c>rules</c> keep them; none when there are none or they can't be read.</summary>
    public static IReadOnlyList<FolderRule> Of(StorageDefinition storage)
    {
        if (storage.Rules is not { Count: > 0 } rules)
            return [];
        try
        {
            return [.. (rules.Deserialize<List<FolderRule>>(Json) ?? []).Where(r => !string.IsNullOrWhiteSpace(r.Path) && !string.IsNullOrWhiteSpace(r.FileType))
                .Select(r => new FolderRule(Normal(r.Path), r.FileType.Trim()))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The rules as <c>storage.json</c> keeps them; null for none.</summary>
    public static JsonArray? ToJson(IReadOnlyList<FolderRule> rules)
        => rules.Count == 0 ? null : JsonSerializer.SerializeToNode(rules.Select(r => new FolderRule(Normal(r.Path), r.FileType.Trim())).ToList(), Json) as JsonArray;

    /// <summary>
    /// What's wrong with a storage's rules: each has a path and one of the project's file types
    /// (<paramref name="fileTypes"/>, not a system type), and there are at most <see cref="MaxRules"/>.
    /// </summary>
    public static IEnumerable<string> Problems(StorageDefinition storage, IReadOnlyCollection<string> fileTypes)
    {
        if (storage.Rules is not { Count: > 0 } rules)
            yield break;
        List<FolderRule>? read;
        try
        {
            read = rules.Deserialize<List<FolderRule>>(Json);
        }
        catch (JsonException)
        {
            read = null;
        }
        if (read is null)
        {
            yield return "A storage's folder rules are a list of a path and a file type each.";
            yield break;
        }
        if (read.Count > MaxRules)
            yield return $"A storage has at most {MaxRules} folder rules.";
        foreach (var rule in read)
        {
            if (string.IsNullOrWhiteSpace(rule.Path) || rule.Path.Length > 500)
                yield return "Each folder rule needs a path, such as /Invoices or /Invoices/**/*.pdf (at most 500 characters).";
            else if (string.IsNullOrWhiteSpace(rule.FileType))
                yield return $"The folder rule for {rule.Path} needs a file type.";
            else if (FileCategories.IsSystemType(rule.FileType))
                yield return $"{rule.FileType} is a system file type: Gears gives it.";
            else if (!fileTypes.Contains(rule.FileType.Trim(), StringComparer.Ordinal))
                yield return $"There's no file type {rule.FileType.Trim()} for the folder rule for {rule.Path}: mark a model as a file type in the Model Builder.";
        }
    }

    /// <summary>The rules of every storage in <paramref name="file"/>, for a catalog; null when no storage has any.</summary>
    public static IFileTypeRules? For(StorageFile file)
    {
        var byStorage = file.Storages.Select(s => (s.Name, Rules: Of(s))).Where(s => s.Rules.Count > 0)
            .ToDictionary(s => s.Name, s => s.Rules.Select(r => (Rule: r, Match: Matcher(r.Path))).ToList(), StringComparer.OrdinalIgnoreCase);
        return byStorage.Count == 0 ? null : new Rules(byStorage);
    }

    /// <summary>The type of the first rule <paramref name="path"/> matches, or null.</summary>
    public static string? TypeFor(IReadOnlyList<FolderRule> rules, string path)
        => rules.FirstOrDefault(r => Matcher(r.Path).IsMatch(Normal(path)))?.FileType;

    /// <summary>A path from the top: a leading <c>/</c>, no trailing one, forward slashes.</summary>
    private static string Normal(string path)
    {
        var trimmed = path.Trim().Replace('\\', '/').TrimEnd('/');
        return trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
    }

    /// <summary>A rule's path as a matcher: a folder matches everything under it; a pattern, the whole path.</summary>
    private static Regex Matcher(string path)
    {
        var normal = Normal(path);
        if (normal.IndexOfAny(['*', '?']) < 0)
            return new Regex("^" + Regex.Escape(normal) + "/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var pattern = Regex.Escape(normal).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new Regex("^" + pattern + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private sealed class Rules(Dictionary<string, List<(FolderRule Rule, Regex Match)>> byStorage) : IFileTypeRules
    {
        public string? TypeFor(string storage, string path)
            => byStorage.TryGetValue(storage ?? "", out var rules) ? rules.FirstOrDefault(r => r.Match.IsMatch(Normal(path))).Rule?.FileType : null;
    }
}
