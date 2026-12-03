using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>
/// The state a scanned file's item carries through the Storage nodes (File-Storage-Plan S4):
/// <list type="bullet">
/// <item><c>storage</c>: the storage's name;</item>
/// <item><c>change</c>: <c>added</c>, <c>changed</c> or <c>removed</c>;</item>
/// <item><c>file</c>: the entry as the storage gives it (its <c>id</c>, <c>path</c>, <c>name</c>, <c>size</c>, times, <c>etag</c>, <c>hash</c> and the storage's <c>properties</c>); only its <c>id</c> when it's removed;</item>
/// <item><c>source</c>: what Read properties read from the content (and any node after it added), kept as the file's <c>source.*</c> metadata;</item>
/// <item><c>hash</c>: the content's hash Read properties worked out, used where the storage gives none;</item>
/// <item><c>record</c>: the catalog's record, once Record files has recorded it.</item>
/// </list>
/// </summary>
public static class StorageItems
{
    public const string Storage = "storage";
    public const string Change = "change";
    public const string File = "file";
    public const string Source = "source";
    public const string Hash = "hash";
    public const string Record = "record";

    /// <summary>A scanned change's item.</summary>
    public static WorkState Of(string storage, StorageChange change)
    {
        var file = change.Entry is { } entry ? Write(entry) : new JsonObject { ["id"] = change.Id };
        return WorkState.Of(new JsonObject
        {
            [Storage] = storage,
            [Change] = change.Kind.ToString().ToLowerInvariant(),
            [File] = file
        });
    }

    /// <summary>The item's change, read back; null with why when it isn't a scanned file's item.</summary>
    public static (string Storage, StorageChange Change)? Read(JsonObject values, out string? problem)
    {
        problem = null;
        if (values[Storage]?.GetValue<string>() is not { Length: > 0 } storage)
        {
            problem = "The item has no storage: it comes from Scan storage.";
            return null;
        }
        if (!Enum.TryParse<StorageChangeKind>(values[Change]?.GetValue<string>(), ignoreCase: true, out var kind))
        {
            problem = "The item's change isn't added, changed or removed: it comes from Scan storage.";
            return null;
        }
        if (values[File] is not JsonObject file || file["id"]?.GetValue<string>() is not { Length: > 0 } id)
        {
            problem = "The item has no file: it comes from Scan storage.";
            return null;
        }
        return (storage, new StorageChange(kind, id, kind == StorageChangeKind.Removed ? null : Entry(id, file)));
    }

    /// <summary>A storage entry as an item's <c>file</c>.</summary>
    public static JsonObject Write(StorageEntry entry)
    {
        var file = new JsonObject
        {
            ["id"] = entry.Id,
            ["path"] = entry.Path,
            ["name"] = entry.Name,
            ["size"] = entry.Size,
            ["contentType"] = entry.ContentType,
            ["createdAt"] = Time(entry.CreatedAt),
            ["modifiedAt"] = Time(entry.ModifiedAt),
            ["createdBy"] = entry.CreatedBy,
            ["modifiedBy"] = entry.ModifiedBy,
            ["etag"] = entry.ETag,
            ["hash"] = entry.Hash is { } hash ? WriteHash(hash) : null
        };
        if (entry.Properties.Count > 0)
            file["properties"] = new JsonObject(entry.Properties.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
        return file;
    }

    /// <summary>An item's <c>file</c> as the storage entry it was.</summary>
    public static StorageEntry Entry(string id, JsonObject file)
    {
        var path = Text(file, "path") ?? id;
        return new StorageEntry
        {
            Id = id,
            Path = path,
            Name = Text(file, "name") ?? path[(path.LastIndexOf('/') + 1)..],
            Size = file["size"] is JsonValue size && size.TryGetValue<long>(out var bytes) ? bytes : null,
            ContentType = Text(file, "contentType"),
            CreatedAt = ReadTime(file, "createdAt"),
            ModifiedAt = ReadTime(file, "modifiedAt"),
            CreatedBy = Text(file, "createdBy"),
            ModifiedBy = Text(file, "modifiedBy"),
            ETag = Text(file, "etag"),
            Hash = ReadHash(file["hash"]),
            Properties = file["properties"] is JsonObject properties
                ? properties.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.ToString())
                : new Dictionary<string, string>()
        };
    }

    public static JsonObject WriteHash(StorageHash hash) => new() { ["algorithm"] = hash.Algorithm, ["value"] = hash.Value };

    public static StorageHash? ReadHash(JsonNode? node)
        => node is JsonObject hash && hash["algorithm"]?.GetValue<string>() is { Length: > 0 } algorithm && hash["value"]?.GetValue<string>() is { Length: > 0 } value
            ? new StorageHash(algorithm, value) : null;

    private static string? Text(JsonObject file, string name) => file[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? Time(DateTime? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTime? ReadTime(JsonObject file, string name)
        => Text(file, name) is { } text && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)
            ? DateTime.SpecifyKind(when, DateTimeKind.Utc) : null;

    /// <summary>Who a node's catalog changes are by: the pipeline (or workflow) it's in.</summary>
    public static string By(NodeContext context) => $"pipeline:{context.Pipeline}";

    /// <summary>The environment's catalog, or why it can't be had here.</summary>
    internal static async Task<(EnvironmentCatalog? Catalog, string? Problem)> OpenAsync(IGearsStorages? storages, string? storage, NodeContext context)
    {
        if (storages is null)
            return (null, "Storages can't be reached from here.");
        var opened = await storages.OpenAsync(context.Cancellation);
        if (storage is null)
            return (opened, null);
        if (!opened.Storages.ContainsKey(storage))
            return (null, $"There's no storage {storage} in this environment.");
        if (opened.Unavailable.TryGetValue(storage, out var why))
            return (null, why);
        return (opened, null);
    }
}

/// <summary>The Scan storage node's settings.</summary>
public sealed class ScanStorageSettings
{
    [Required, Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "The connected storage to scan.")]
    public string? Storage { get; set; }

    [Display(Name = "Folder", Description = "A folder to scan, from the storage's root (/Projects); the whole storage when empty. The folder must have been scanned before.")]
    public string? Folder { get; set; }

    [Display(Name = "Subfolders", Description = "Scan the folders in it too.")]
    public bool Subfolders { get; set; } = true;

    [Display(Name = "Use the storage's filters", Description = "Leave out what the storage's scan filters do (its folders, name patterns, hidden and temporary files). A file that's gone is marked Missing either way.")]
    public bool UseFilters { get; set; } = true;
}

/// <summary>
/// Storage: walks a storage and compares what's there with the catalog (File-Storage-Plan S4).
/// New and gone folders are recorded at once; each file that's new, changed or gone is sent out
/// of Files as an item of its own (<see cref="StorageItems"/>), for Read properties and Record
/// files. The item it's given leaves by Success with the counts. An Execute step records
/// nothing, and sends on the first changes it would find.
/// </summary>
[NodeType("Scan storage", Key = "ScanStorage", Category = "Storage", Kind = NodeKind.Core,
    Description = "Finds what's new, changed and gone in a storage: an item per file, out of Files.")]
[Outputs(FilesOutput)]
public sealed class ScanStorageNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<ScanStorageSettings>
{
    /// <summary>The output each file's item leaves by.</summary>
    public const string FilesOutput = "Files";

    /// <summary>The most items an Execute step sends on.</summary>
    public const int PreviewItems = 20;

    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var name = Settings.Storage?.Trim();
        if (string.IsNullOrEmpty(name))
            return Failure("Pick the storage to scan.");
        var (opened, problem) = await StorageItems.OpenAsync(storages, name, context);
        if (opened is null)
            return Failure(problem!);
        var definition = opened.Storages[name];
        var preview = options?.DryRun == true;
        StorageScanFilters filters;
        try
        {
            filters = StorageScanFilters.Read(definition.Scan);
        }
        catch (GearsException e)
        {
            return Failure(e.Message);
        }
        var folder = string.IsNullOrWhiteSpace(Settings.Folder) ? null : "/" + Settings.Folder.Trim().Trim('/');
        ScanResult scan;
        try
        {
            scan = await opened.Catalog.ScanAsync(definition.Name, new ScanOptions
            {
                Folder = folder is "/" ? null : folder,
                Recursive = Settings.Subfolders,
                Include = Settings.UseFilters && !filters.TakesEverything ? filters.Filter() : null,
                By = StorageItems.By(context),
                Preview = preview
            }, context.Cancellation);
        }
        catch (StorageNotSupportedException e)
        {
            return Failure(e.Message);
        }
        catch (FileStorageException e)
        {
            return Failure($"{definition.Name} can't be scanned: {e.Message}");
        }

        foreach (var change in preview ? scan.Files.Take(PreviewItems) : scan.Files)
            context.Emit(StorageItems.Of(definition.Name, change), FilesOutput);
        context.State.Set("scan", new JsonObject
        {
            ["storage"] = definition.Name,
            ["seen"] = scan.Seen,
            ["added"] = scan.Added,
            ["changed"] = scan.Changed,
            ["removed"] = scan.Removed,
            ["foldersAdded"] = scan.FoldersAdded,
            ["foldersRemoved"] = scan.FoldersRemoved
        });
        var counts = $"{scan.Seen:N0} seen: {scan.Added:N0} new, {scan.Changed:N0} changed, {scan.Removed:N0} gone";
        if (!preview)
            return Success($"{counts}.");
        return Success(scan.Files.Count > PreviewItems
            ? $"Not recorded: an Execute step records nothing. {counts}; the first {PreviewItems} are sent on."
            : $"Not recorded: an Execute step records nothing. {counts}.");
    }
}

/// <summary>The Read properties node's settings.</summary>
public sealed class ReadPropertiesSettings
{
    [Display(Name = "Hash", Description = "A SHA-256 of the content, when the storage gives none.")]
    public bool Hash { get; set; } = true;

    [Display(Name = "EXIF", Description = "Images: the camera, when it was taken, exposure, size and where.")]
    public bool Exif { get; set; } = true;

    [Display(Name = "PDF", Description = "PDFs: title, author, subject, keywords, pages and dates.")]
    public bool Pdf { get; set; } = true;

    [Display(Name = "Office", Description = "Word, Excel and PowerPoint files: title, author, dates, pages and words.")]
    public bool Office { get; set; } = true;

    [Display(Name = "Largest file (MB)", Description = "Larger files get only their hash: their EXIF, PDF or Office properties aren't read.")]
    public int MaxMb { get; set; } = 200;
}

/// <summary>
/// Storage: reads a scanned file's content for its own properties (File-Storage-Plan S4): a
/// hash, EXIF, PDF document information and Office properties, into the item's <c>source</c>
/// (each under its prefix, such as <c>exif.model</c>) and <c>hash</c>. Record files keeps them as
/// the file's <c>source.*</c> metadata. A gone file, or one with nothing to read, goes on as it
/// is; a file whose properties can't be read goes on with its hash, and the message says why.
/// </summary>
[NodeType("Read properties", Key = "ReadProperties", Category = "Storage", Kind = NodeKind.Core,
    Description = "Reads a scanned file's hash, EXIF, PDF or Office properties into its source metadata.")]
public sealed class ReadPropertiesNode(IGearsStorages? storages = null) : Node<ReadPropertiesSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        if (StorageItems.Read(context.State.Values, out var problem) is not { } item)
            return Failure(problem!);
        var (storage, change) = item;
        if (change.Entry is not { } entry)
            return Success("Gone: there's nothing to read.");
        var read = new FilePropertyOptions
        {
            Hash = Settings.Hash && entry.Hash is null,
            Exif = Settings.Exif,
            Pdf = Settings.Pdf,
            Office = Settings.Office,
            MaxBytes = Math.Max(1, Settings.MaxMb) * 1024L * 1024
        };
        if (!FileProperties.WouldRead(entry.Name, entry.Size, read))
            return Success("Nothing to read.");
        var (opened, why) = await StorageItems.OpenAsync(storages, storage, context);
        if (opened is null)
            return Failure(why!);
        var provider = opened.Catalog.Storages.First(s => string.Equals(s.Name, storage, StringComparison.OrdinalIgnoreCase)).Provider;
        FilePropertiesRead found;
        try
        {
            await using var content = await provider.OpenReadAsync(entry, token: context.Cancellation);
            found = await FileProperties.ReadAsync(content, entry.Name, entry.Size, read, context.Cancellation);
        }
        catch (Exception e) when (e is FileStorageException or IOException or UnauthorizedAccessException)
        {
            return Failure($"{entry.Path} can't be read from {storage}: {e.Message}");
        }
        var source = context.State.Values[StorageItems.Source] as JsonObject ?? [];
        foreach (var (key, value) in found.Properties)
            source[key] = value;
        context.State.Set(StorageItems.Source, source);
        if (found.Hash is { } hash)
            context.State.Set(StorageItems.Hash, StorageItems.WriteHash(hash));
        var message = found.Properties.Count == 0 ? "No properties." : $"{found.Properties.Count} properties.";
        return Success(found.Problems.Count == 0 ? message : $"{message} {string.Join(" ", found.Problems)}");
    }
}

/// <summary>
/// Storage: records a scanned file's change in the catalog (File-Storage-Plan S4): a new file is
/// added, a changed one updated, a gone one marked Missing, and one that's back is no longer
/// Missing. Its <c>source</c> values become the file's <c>source.*</c> metadata (what people
/// entered is kept). Recording an item again changes nothing more, so a retried item is harmless.
/// The item's <c>record</c> says what the catalog has. An Execute step records nothing.
/// </summary>
[NodeType("Record files", Key = "RecordFiles", Category = "Storage", Kind = NodeKind.Core,
    Description = "Records a scanned file in the catalog: new, changed, Missing, or back.")]
public sealed class RecordFilesNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<NoSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        if (StorageItems.Read(context.State.Values, out var problem) is not { } item)
            return Failure(problem!);
        var (storage, change) = item;
        var name = change.Entry?.Path ?? change.Id;
        if (options?.DryRun == true)
            return Success($"Not recorded: an Execute step records nothing. A run records {name} as {change.Kind.ToString().ToLowerInvariant()}.");
        var (opened, why) = await StorageItems.OpenAsync(storages, storage, context);
        if (opened is null)
            return Failure(why!);
        var source = context.State.Values[StorageItems.Source] is JsonObject values
            ? values.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.ToString())
            : null;
        FileRecord? record;
        try
        {
            record = await opened.Catalog.RecordAsync(storage, change, new ScanDetails
            {
                Source = source,
                Hash = StorageItems.ReadHash(context.State.Values[StorageItems.Hash])
            }, StorageItems.By(context), context.Cancellation);
        }
        catch (FileStorageException e)
        {
            return Failure($"{name} can't be recorded: {e.Message}");
        }
        if (record is null)
        {
            context.State.Set(StorageItems.Record, (JsonNode?)null);
            return Success($"{name} isn't in the catalog: there's nothing to mark Missing.");
        }
        var missing = record.Status.HasFlag(StorageStatus.Missing);
        context.State.Set(StorageItems.Record, new JsonObject
        {
            ["id"] = record.Id.ToString(),
            ["fileName"] = record.FileName,
            ["path"] = record.Path,
            ["missing"] = missing
        });
        return Success(missing ? $"{record.Path} is Missing." : $"Recorded {record.Path}.");
    }
}
