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

/// <summary>
/// File types (File-Storage-Plan S5 step 2): models marked <c>[DbFileType]</c>, whose records
/// describe files, each keyed by its file's catalog id. Setting a file's type writes its record in
/// that model's table (and removes the one in its old type's), and names the type in the catalog
/// (<see cref="FileRecord.FileType"/>). A file with no type is Unclassified, which has no fields.
/// </summary>
public sealed class FileTypes(EnvironmentCatalogs catalogs, NodeHost host, LicenseService licenses, ILogger<FileTypes> log)
{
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
