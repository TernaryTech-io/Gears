using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Files;

/// <summary>A File Category as <c>.gears/file-categories.json</c> keeps it (File-Storage-Plan S6b).</summary>
public sealed class FileCategory
{
    /// <summary>Its name: 1 to 50 letters, digits, spaces, dashes and underscores, unique case aside.</summary>
    public string Name { get; set; } = "";

    /// <summary>What it's for.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }

    /// <summary>
    /// Its file types, by model name. Set by the Model Builder (each file type model's
    /// <see cref="RecordModel.FileCategory"/>), not on the categories page.
    /// </summary>
    public List<string> FileTypes { get; set; } = [];

    /// <summary>The name it was read with, for a rename; not kept in the file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalName { get; set; }
}

/// <summary>The categories file.</summary>
public sealed class FileCategoriesFile
{
    /// <summary>The project's own categories, in the order the Studio lists them. The reserved ones aren't here.</summary>
    public List<FileCategory> Categories { get; set; } = [];
}

/// <summary>A reserved category: built in, holding the system's own file types.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it holds.</param>
/// <param name="FileTypes">Its system file types, by the names files store.</param>
public sealed record ReservedFileCategory(string Name, string Description, IReadOnlyList<string> FileTypes);

/// <summary>
/// File Categories (File-Storage-Plan S6b step 2): each file type is in exactly one. The project's
/// own are in <c>.gears/file-categories.json</c>, committed and promoted like <c>storage.json</c>.
/// Which file types each holds is the Model Builder's: every file type model names its category
/// (<see cref="RecordModel.FileCategory"/>), and a model save writes them into the file, as the
/// Converters' uses are. The reserved categories hold the system's own types: Unclassified (a file
/// with no type) and Data Sources (the external data sources' files).
/// </summary>
public static partial class FileCategories
{
    /// <summary>The file.</summary>
    public const string Path = ".gears/file-categories.json";

    /// <summary>The longest name a category has.</summary>
    public const int MaxName = 50;

    /// <summary>The longest description.</summary>
    public const int MaxDescription = 500;

    /// <summary>The most categories a project has.</summary>
    public const int MaxCategories = 100;

    /// <summary>The reserved category of Unclassified files.</summary>
    public const string Unclassified = "Unclassified";

    /// <summary>The reserved category of the external data sources' files.</summary>
    public const string DataSources = "Data Sources";

    /// <summary>The system file type of an external data source's file, as files store it.</summary>
    public const string DataSourceFile = "DataSourceFile";

    /// <summary>How the Studio names <see cref="DataSourceFile"/>.</summary>
    public const string DataSourceFileLabel = "Data source file";

    /// <summary>The reserved categories, which can't be removed or renamed.</summary>
    public static IReadOnlyList<ReservedFileCategory> Reserved { get; } =
    [
        new(Unclassified, "Files that haven't been classified.", [DbFileTypeAttribute.Unclassified]),
        new(DataSources, "The external data sources' files.", [DataSourceFile])
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Whether a name is a reserved category's, case aside.</summary>
    public static bool IsReserved(string? name)
        => Reserved.Any(r => string.Equals(r.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a name is a system file type's (Unclassified or Data source file), case aside: no model can be a file type by that name.</summary>
    public static bool IsSystemType(string? name)
        => Reserved.SelectMany(r => r.FileTypes).Any(t => string.Equals(t, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="name"/> can be a category's: 1 to 50 letters, digits, spaces, dashes and underscores, starting with a letter or digit.</summary>
    public static bool IsName(string? name) => name is { Length: > 0 and <= MaxName } && NameRule().IsMatch(name);

    /// <summary>The file's categories; none when it's missing or can't be read.</summary>
    public static FileCategoriesFile Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new();
        try
        {
            return Normalize(JsonSerializer.Deserialize<FileCategoriesFile>(json, Json) ?? new());
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>The file in a working copy.</summary>
    public static FileCategoriesFile Read(string root)
    {
        var path = System.IO.Path.Combine(root, Path);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : new();
    }

    /// <summary>Writes the file to a working copy (removed when there are no categories).</summary>
    public static void Write(string root, FileCategoriesFile file)
    {
        var path = System.IO.Path.Combine(root, Path);
        if (file.Categories.Count == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Serialize(file));
    }

    /// <summary>The file as it's written.</summary>
    public static string Serialize(FileCategoriesFile file)
        => JsonSerializer.Serialize(Normalize(file), Json).ReplaceLineEndings("\n") + "\n";

    /// <summary>Whether two files say the same.</summary>
    public static bool Same(FileCategoriesFile a, FileCategoriesFile b) => Serialize(a) == Serialize(b);

    /// <summary>A copy, trimmed, with blank descriptions dropped and each category's file types sorted.</summary>
    public static FileCategoriesFile Normalize(FileCategoriesFile file) => new()
    {
        Categories = [.. file.Categories.Select(c => new FileCategory
        {
            Name = c.Name?.Trim() ?? "",
            Description = string.IsNullOrWhiteSpace(c.Description) ? null : c.Description.Trim(),
            FileTypes = [.. (c.FileTypes ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            OriginalName = c.OriginalName
        })]
    };

    /// <summary>
    /// The category of a file type, by the name files store: Unclassified for none, Data Sources
    /// for a data source's file, else the project's category that holds it (null for none).
    /// </summary>
    public static string? CategoryOf(FileCategoriesFile file, string? fileType)
    {
        if (string.IsNullOrWhiteSpace(fileType) || string.Equals(fileType.Trim(), DbFileTypeAttribute.Unclassified, StringComparison.OrdinalIgnoreCase))
            return Unclassified;
        if (string.Equals(fileType.Trim(), DataSourceFile, StringComparison.Ordinal))
            return DataSources;
        return file.Categories.FirstOrDefault(c => c.FileTypes.Contains(fileType.Trim(), StringComparer.Ordinal))?.Name;
    }

    /// <summary>
    /// What's wrong with the categories as they're to be saved: their names (each a category's,
    /// unique case aside, not a reserved one's), descriptions, and how many there are. Empty when
    /// they're fine.
    /// </summary>
    public static List<ModelIssue> Validate(FileCategoriesFile file)
    {
        List<ModelIssue> issues = [];
        if (file.Categories.Count > MaxCategories)
            issues.Add(new("categories", $"A project has at most {MaxCategories} categories."));
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < file.Categories.Count; i++)
        {
            var category = file.Categories[i];
            var path = $"categories[{i}]";
            if (!IsName(category.Name))
                issues.Add(new($"{path}.name", category.Name.Length == 0 ? "Name the category."
                    : $"{category.Name} isn't a category's name: use 1 to {MaxName} letters, digits, spaces, dashes and underscores."));
            else if (IsReserved(category.Name))
                issues.Add(new($"{path}.name", $"{category.Name} is a reserved category: Gears keeps it."));
            else if (!names.Add(category.Name))
                issues.Add(new($"{path}.name", $"There's already a category named {category.Name}."));
            if (category.Description is { Length: > MaxDescription })
                issues.Add(new($"{path}.description", $"A description has at most {MaxDescription} characters."));
        }
        return issues;
    }

    /// <summary>Puts each file type model's category on it, from the file.</summary>
    public static void Apply(IEnumerable<RecordModel> models, FileCategoriesFile file)
    {
        foreach (var model in models.Where(m => m.FileType))
            model.FileCategory = file.Categories.FirstOrDefault(c => c.FileTypes.Contains(model.Name, StringComparer.Ordinal))?.Name;
    }

    /// <summary>
    /// The file with each category's file types as <paramref name="document"/>'s file type models
    /// say (by their current names, so a rename moves a model and a removal drops it). The
    /// categories themselves stay as <paramref name="current"/> has them.
    /// </summary>
    public static FileCategoriesFile Options(ModelDocument document, FileCategoriesFile current) => Normalize(new()
    {
        Categories = [.. current.Categories.Select(c => new FileCategory
        {
            Name = c.Name,
            Description = c.Description,
            FileTypes = [.. document.Models.Where(m => m.FileType && string.Equals(m.FileCategory?.Trim(), c.Name, StringComparison.OrdinalIgnoreCase)).Select(m => m.Name)]
        })]
    });

    /// <summary>
    /// What's wrong with the file type models' categories: each needs one of the project's (by
    /// name, case aside; not a reserved one), and none is named as a system file type.
    /// </summary>
    public static List<ModelIssue> ValidateDocument(ModelDocument document, FileCategoriesFile file)
    {
        List<ModelIssue> issues = [];
        for (var m = 0; m < document.Models.Count; m++)
        {
            var model = document.Models[m];
            if (!model.FileType)
                continue;
            var path = $"models[{m}].fileCategory";
            if (IsSystemType(model.Name))
                issues.Add(new($"models[{m}].name", $"{model.Name} is a system file type's name: give the model another name, or don't make it a file type."));
            var category = model.FileCategory?.Trim();
            if (string.IsNullOrEmpty(category))
                issues.Add(new(path, file.Categories.Count == 0
                    ? $"{model.Name} needs a File Category: make one under Schema › File Categories, then choose it here."
                    : $"Choose {model.Name}'s File Category."));
            else if (IsReserved(category))
                issues.Add(new(path, $"{category} is reserved for the system's own file types: choose another category."));
            else if (!file.Categories.Any(c => string.Equals(c.Name, category, StringComparison.OrdinalIgnoreCase)))
                issues.Add(new(path, $"There's no File Category named {category}. Make it under Schema › File Categories, or choose another."));
        }
        return issues;
    }

    /// <summary>The file type models whose category a save changes (safe: nothing in the database changes).</summary>
    public static IEnumerable<ModelChange> CompareOptions(FileCategoriesFile before, ModelDocument after)
    {
        foreach (var model in after.Models.Where(m => m.FileType && m.OriginalName is not null))
        {
            var was = before.Categories.FirstOrDefault(c => c.FileTypes.Contains(model.OriginalName!, StringComparer.Ordinal))?.Name;
            var now = string.IsNullOrWhiteSpace(model.FileCategory) ? null
                : before.Categories.FirstOrDefault(k => string.Equals(k.Name, model.FileCategory.Trim(), StringComparison.OrdinalIgnoreCase))?.Name ?? model.FileCategory.Trim();
            if (!string.Equals(was, now, StringComparison.Ordinal))
                yield return new(ChangeRisk.Safe, model.Name, now is null ? "It's no longer in a File Category." : $"Its File Category is now {now}.");
        }
    }

    /// <summary>What a save of the categories changes, one line each.</summary>
    public static List<string> Describe(FileCategoriesFile before, FileCategoriesFile after, IReadOnlyDictionary<string, string> renames)
    {
        List<string> lines = [.. renames.Select(r => $"Renamed {r.Key} to {r.Value}")];
        var renamedFrom = renames.ToDictionary(r => r.Value, r => r.Key, StringComparer.Ordinal);
        foreach (var category in after.Categories)
        {
            var was = before.Categories.FirstOrDefault(c => c.Name == (renamedFrom.TryGetValue(category.Name, out var old) ? old : category.Name));
            if (was is null)
                lines.Add($"Added {category.Name}");
            else if (was.Description != category.Description)
                lines.Add($"Changed {category.Name}'s description");
        }
        foreach (var category in before.Categories.Where(c => !renames.ContainsKey(c.Name) && !after.Categories.Any(a => a.Name == c.Name)))
            lines.Add($"Removed {category.Name}");
        return lines;
    }

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} _-]*$")]
    private static partial Regex NameRule();
}
