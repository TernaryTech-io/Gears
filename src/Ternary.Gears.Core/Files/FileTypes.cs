using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Automation;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Files;

/// <summary>A file's type and its fields: Unclassified (no fields), or a file type model's record for it.</summary>
/// <param name="FileId">The file.</param>
/// <param name="Type">Its file type's name, or <see cref="DbFileTypeAttribute.Unclassified"/>.</param>
/// <param name="Values">Its type record's values; null when it's Unclassified.</param>
public sealed record FileClassification(string FileId, string Type, JsonObject? Values);

/// <summary>A file type someone may give the files they add (File-Storage-Plan S6b step 5): its category, and the fields to fill in.</summary>
/// <param name="Name">The file type model's name.</param>
/// <param name="Category">Its File Category.</param>
/// <param name="Description">The model's description.</param>
/// <param name="Properties">Its fields, as the model has them (lists and files aside).</param>
public sealed record AddableFileType(string Name, string? Category, string? Description, IReadOnlyList<Modeling.PropertyModel> Properties);

/// <summary>
/// File types (File-Storage-Plan S5 step 2): models marked <c>[DbFileType]</c>, whose records
/// describe files, each keyed by its file's catalog id. Setting a file's type writes its record in
/// that model's table (and removes the one in its old type's), and names the type in the catalog
/// (<see cref="FileRecord.FileType"/>). A file with no type is Unclassified, which has no fields.
/// </summary>
public sealed class FileTypes(EnvironmentCatalogs catalogs, NodeHost host, LicenseService licenses, ILogger<FileTypes> log,
    Modeling.ModelService models, Workspaces.ProjectWorkspace workspace, Workspaces.EnvironmentService environments, FileGrantService grants)
{
    /// <summary>
    /// The file types <paramref name="caller"/> may give files they add in the environment
    /// (classifying at upload, S6b step 5): those whose File Category lets them add. Each with its
    /// fields, from the environment's model (Development's last save, another's applied commit).
    /// </summary>
    public async Task<IReadOnlyList<AddableFileType>> AddableAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, CancellationToken token = default)
    {
        Modeling.ModelDocument document;
        if (slug.IsDevelopment)
            document = (await models.ReadAsync(project, token)).Document;
        else if (environments.Info(project, slug).AppliedCommit is { } commit)
            document = Modeling.ModelMapper.Read(await workspace.ReadSpecAtAsync(project, commit, token), commit);
        else
            return [];
        var categories = await grants.CategoriesFileAsync(project, slug, token);
        var rules = await catalogs.RulesAsync(project, slug, caller, token);
        return [.. document.Models.Where(m => m.FileType && m.Name.Length > 0 && !FileCategories.IsSystemType(m.Name))
            .Select(m => (Model: m, Category: FileCategories.CategoryOf(categories, m.Name)))
            .Where(t => rules is not CategoryRules limited || limited.In(t.Category).Add)
            .OrderBy(t => t.Model.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new AddableFileType(t.Model.Name, t.Category, t.Model.Description, [.. t.Model.Properties.Where(p => p.Name.Length > 0 && !p.Array && !p.File)]))];
    }

    /// <summary>
    /// Checks a type and its fields before files are uploaded with them: the type is one of the
    /// project's file types (not a system one), and the values fit its fields. Returns the type's
    /// name as the model has it; null for Unclassified.
    /// </summary>
    /// <exception cref="GearsException">There's no such file type, or a value doesn't fit its field (<see cref="GearsError.Validation"/>).</exception>
    public async Task<string?> CheckAsync(GearsProject project, EnvironmentSlug slug, string? type, JsonObject? values, CancellationToken token = default)
    {
        var wanted = string.IsNullOrWhiteSpace(type) || string.Equals(type.Trim(), DbFileTypeAttribute.Unclassified, StringComparison.OrdinalIgnoreCase) ? null : type.Trim();
        if (wanted is null)
            return null;
        if (FileCategories.IsSystemType(wanted))
            throw new GearsException(GearsError.Validation, $"{wanted} is a system file type: Gears gives it.");
        await using var scope = await host.CreateAsync(project, slug, dryRun: true, log, token);
        if (scope.Models.Find(wanted) is not { } model || !IsFileType(model))
            throw new GearsException(GearsError.Validation, $"There's no file type {wanted}: mark a model as a file type in the Model Builder.");
        try
        {
            GearsModels.Set(model, (IRecord)scope.Models.New(model, []), values ?? []);
        }
        catch (JsonException e)
        {
            throw new GearsException(GearsError.Validation, e.Message);
        }
        return model.Name;
    }

    /// <summary>Fills in a file's fields once it's uploaded with its type (the catalog named the type, checking the caller's grants as it did).</summary>
    public async Task<FileClassification> FillAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, string fileId, string type, JsonObject? values,
        CancellationToken token = default)
    {
        var (key, file) = await FileAsync(project, slug, fileId, null, token);
        await using var scope = await host.CreateAsync(project, slug, dryRun: false, log, token);
        return await ApplyAsync(scope.Models, catalogs.Records(project, slug), key, file, type, values, user.Id.ToString(), token);
    }

    /// <summary>
    /// Gives a copy of a file its original's fields (File-Storage-Plan S8 step 4: the explorer's
    /// Copy to…), in the environment: its type's record keyed by the copy.
    /// </summary>
    public async Task CopyFieldsAsync(GearsProject project, EnvironmentSlug slug, string? fileType, Key original, Key copy, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(fileType) || FileCategories.IsSystemType(fileType.Trim()))
            return;
        await using var scope = await host.CreateAsync(project, slug, dryRun: false, log, token);
        CopyFields(scope.Models, fileType, original, copy);
    }

    /// <summary>Whether a model's class is a file type.</summary>
    public static bool IsFileType(GearsModel model) => model.Type.IsDefined(typeof(DbFileTypeAttribute), inherit: false);

    /// <summary>A file's type and fields.</summary>
    /// <exception cref="GearsException">There's no such file.</exception>
    public async Task<FileClassification> GetAsync(GearsProject project, EnvironmentSlug slug, string fileId, CancellationToken token = default, FileCaller? caller = null)
    {
        var (key, file) = await FileAsync(project, slug, fileId, caller, token);
        if (string.IsNullOrEmpty(file.FileType))
            return new FileClassification(fileId, DbFileTypeAttribute.Unclassified, null);
        await using var scope = await host.CreateAsync(project, slug, dryRun: false, log, token);
        if (scope.Models.Find(file.FileType) is not { } model || !IsFileType(model))
            return new FileClassification(fileId, file.FileType, null);
        var record = scope.Models.Fetch(model, key);
        return new FileClassification(fileId, model.Name, record is null ? [] : Values(model, record));
    }

    /// <summary>
    /// Files' fields, by their ids (Trigger-Models-Plan step 3: an Explorer action's items hold them):
    /// each file of a file type with its record's values; Unclassified files and ones with no record aren't listed.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, JsonObject>> FieldsAsync(GearsProject project, EnvironmentSlug slug, IReadOnlyList<(string Id, string? Type)> files,
        CancellationToken token = default)
    {
        Dictionary<string, JsonObject> fields = new(StringComparer.Ordinal);
        var typed = files.Where(f => !string.IsNullOrWhiteSpace(f.Type) && EnvironmentCatalogs.TryKey(f.Id) is not null).ToList();
        if (typed.Count == 0)
            return fields;
        await using var scope = await host.CreateAsync(project, slug, dryRun: false, log, token);
        foreach (var (id, type) in typed)
            if (scope.Models.Find(type!) is { } model && IsFileType(model) && scope.Models.Fetch(model, EnvironmentCatalogs.TryKey(id)!) is { } record)
                fields[id] = Values(model, record);
        return fields;
    }

    /// <summary>
    /// Sets a file's type and fills in its fields: its record in the type's table is made or
    /// changed (keyed by the file's id), one in its old type's is removed, and the catalog names
    /// the type. Unclassified (or none) takes the file's type off.
    /// </summary>
    /// <exception cref="GearsException">There's no such file or file type, or a value doesn't fit its field.</exception>
    public async Task<FileClassification> SetAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, string fileId, string? type, JsonObject? values,
        CancellationToken token = default, FileCaller? caller = null)
    {
        licenses.EnsureWritable();
        var (key, file) = await FileAsync(project, slug, fileId, caller, token);
        var catalog = await catalogs.RecordsAsync(project, slug, caller, token);
        // The caller's File Category grants, before the type's record is touched (S6b step 4).
        Check(await catalogs.RulesAsync(project, slug, caller, token), file, type, user);
        await using var scope = await host.CreateAsync(project, slug, dryRun: false, log, token);
        return await ApplyAsync(scope.Models, catalog, key, file, type, values, user.Id.ToString(), token);
    }

    /// <summary>
    /// Sets a file's type and fields, given the project's models and the environment's catalog:
    /// the server's (<see cref="SetAsync"/>) and the Worker's (the Set file type node). Unclassified
    /// (or none) takes the type off.
    /// </summary>
    /// <exception cref="GearsException">There's no such file type, or a value doesn't fit its field.</exception>
    public static async Task<FileClassification> ApplyAsync(GearsModels models, IFileCatalog catalog, Key key, FileRecord file, string? type, JsonObject? values,
        string? by, CancellationToken token = default)
    {
        var wanted = string.IsNullOrWhiteSpace(type) || string.Equals(type.Trim(), DbFileTypeAttribute.Unclassified, StringComparison.OrdinalIgnoreCase)
            ? null : type.Trim();
        // A data source's file keeps its system type (File-Storage-Plan S6b step 2), and no other file takes it.
        if (string.Equals(file.FileType, FileCategories.DataSourceFile, StringComparison.Ordinal))
            throw new GearsException(GearsError.Validation, $"{file.FileName} is a data source's file: its type is {FileCategories.DataSourceFileLabel}, and it can't be classified.");
        if (FileCategories.IsSystemType(wanted))
            throw new GearsException(GearsError.Validation, $"{wanted} is a system file type: Gears gives it.");
        GearsModel? model = null;
        if (wanted is not null)
        {
            model = models.Find(wanted);
            if (model is null || !IsFileType(model))
                throw new GearsException(GearsError.Validation, $"There's no file type {wanted}: mark a model as a file type in the Model Builder.");
        }
        // Its old type's record goes when the type changes.
        if (!string.IsNullOrEmpty(file.FileType) && !string.Equals(file.FileType, model?.Name, StringComparison.Ordinal)
            && models.Find(file.FileType) is { } old && IsFileType(old))
            models.Delete(old, key);
        if (model is not null)
        {
            var existing = models.Fetch(model, key);
            var record = existing ?? (IRecord)models.New(model, []);
            try
            {
                GearsModels.Set(model, record, values ?? []);
            }
            catch (JsonException e)
            {
                throw new GearsException(GearsError.Validation, e.Message);
            }
            record.Id = key;
            if (existing is null)
                models.Insert(model, [record]);
            else
                models.Update(model, [record]);
        }
        await catalog.SetFileTypeAsync(key, model?.Name, by, token);
        return new FileClassification(key.ToString(), model?.Name ?? DbFileTypeAttribute.Unclassified, model is null ? null : Values(model, models.Fetch(model, key)!));
    }

    /// <summary>
    /// Gives a copy of a file its original's fields (File-Storage-Plan S8): a record in the type's
    /// table keyed by the copy, with the original's values. The catalog's copy already has the type.
    /// Returns false when there's nothing to copy (no type, not a file type, or no fields filled in).
    /// </summary>
    public static bool CopyFields(GearsModels models, string? fileType, Key original, Key copy)
    {
        if (string.IsNullOrWhiteSpace(fileType) || models.Find(fileType.Trim()) is not { } model || !IsFileType(model) || models.Fetch(model, original) is not { } record)
            return false;
        var fields = (IRecord)models.New(model, []);
        GearsModels.Set(model, fields, Values(model, record));
        fields.Id = copy;
        models.Insert(model, [fields]);
        return true;
    }

    /// <summary>A type record's fields: its values but its key and version.</summary>
    private static JsonObject Values(GearsModel model, IRecord record)
    {
        var values = GearsModels.ToJson(model, record);
        foreach (var name in new[] { nameof(IRecord.Id), nameof(IRecord.Version), nameof(IRecord.TimeStamp) })
            values.Remove(name);
        return values;
    }

    /// <summary>Refuses a classification the caller's grants don't allow, as the catalog would (a <see cref="FileAction.ChangeDetails"/> to the new type).</summary>
    private static void Check(IFileRules rules, FileRecord file, string? type, GearsUser user)
    {
        var wanted = string.IsNullOrWhiteSpace(type) || string.Equals(type.Trim(), DbFileTypeAttribute.Unclassified, StringComparison.OrdinalIgnoreCase) ? null : type.Trim();
        try
        {
            rules.Check(new FileChange(FileAction.ChangeDetails, file.Storage?.Trim() ?? "", file, null, user.Id.ToString(), wanted));
        }
        catch (FileRuleException e)
        {
            throw new GearsException(e.Refusal == FileRuleRefusal.Conflict ? GearsError.Conflict : GearsError.Forbidden, e.Message);
        }
    }

    private async Task<(Key Key, FileRecord File)> FileAsync(GearsProject project, EnvironmentSlug slug, string fileId, FileCaller? caller, CancellationToken token)
    {
        Key key;
        try
        {
            key = new Key(fileId);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            throw new GearsException(GearsError.NotFound, "There's no such file.");
        }
        var file = await (await catalogs.RecordsAsync(project, slug, caller, token)).GetFileAsync(key, token)
            ?? throw new GearsException(GearsError.NotFound, "There's no such file.");
        return (key, file);
    }
}
