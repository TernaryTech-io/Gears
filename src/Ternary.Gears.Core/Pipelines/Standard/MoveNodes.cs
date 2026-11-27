using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Expressions;
using Ternary.Gears.Files;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>
/// What the Move nodes and List files share (File-Storage-Plan S8 step 2): a file as an item's
/// <c>file</c> (as a File trigger's, with the catalog's id), storages by the names settings use
/// (<see cref="StorageDefinitions.AppFiles"/> for the Project Database's own), and folders by
/// their paths (<c>/Invoices/2026</c>), walked from a storage's top.
/// </summary>
public static class FileItems
{
    /// <summary>The catalog's name for a storage a setting names: App files (or none) is the Database's, empty.</summary>
    public static string CatalogName(string? storage)
        => string.IsNullOrWhiteSpace(storage) || string.Equals(storage.Trim(), StorageDefinitions.AppFiles, StringComparison.OrdinalIgnoreCase) ? "" : storage.Trim();

    /// <summary>A storage's name as items and people see it: App files for the Database's.</summary>
    public static string ShownName(string? storage) => string.IsNullOrEmpty(storage) ? StorageDefinitions.AppFiles : storage;

    /// <summary>A file as an item's <c>file</c>: its id, name, where it is, its type, tags, status and times.</summary>
    /// <param name="file">The file.</param>
    /// <param name="folder">Its folder's path in its storage (<c>/Invoices/2026</c>); null for the top.</param>
    public static JsonObject Write(FileRecord file, string? folder)
    {
        var path = (folder ?? "") + "/" + file.FileName;
        return new JsonObject
        {
            ["id"] = file.Id.ToString(),
            ["name"] = file.FileName,
            ["size"] = file.Size,
            ["mimeType"] = file.MimeType,
            ["storage"] = ShownName(file.Storage),
            ["folder"] = folder ?? "/",
            ["path"] = path,
            ["fileType"] = string.IsNullOrWhiteSpace(file.FileType) ? null : file.FileType,
            ["tags"] = new JsonArray([.. file.Tags.Select(t => (JsonNode?)t)]),
            ["status"] = StatusOf(file),
            ["modifiedAt"] = Utc(file.ExternalModifiedAt ?? file.UploadedAt)?.ToString("O"),
            ["uploadedAt"] = Utc(file.UploadedAt)?.ToString("O"),
            ["uploadedBy"] = file.UploadedBy,
            ["hash"] = file.Hash
        };
    }

    /// <summary>
    /// A catalog time as UTC: the catalog keeps UTC, and some stores (SQLite) give it back without
    /// saying so, which ToUniversalTime would read as local time.
    /// </summary>
    public static DateTime? Utc(DateTime? value) => value is not { } time ? null
        : time.Kind switch { DateTimeKind.Utc => time, DateTimeKind.Local => time.ToUniversalTime(), _ => DateTime.SpecifyKind(time, DateTimeKind.Utc) };

    /// <summary>A file's status as one word: Missing, Attached, Orphaned or Unlinked (none of those).</summary>
    public static string StatusOf(FileRecord file)
        => file.Status.HasFlag(StorageStatus.Missing) ? "Missing"
            : file.Status.HasFlag(StorageStatus.Attached) ? "Attached"
            : file.Status.HasFlag(StorageStatus.Orphaned) ? "Orphaned"
            : "Unlinked";

    /// <summary>Puts a file's new place into the item's <c>file</c> (keeping what a trigger put there), or makes one.</summary>
    internal static void Update(NodeContext context, FileRecord file, string? folder)
    {
        var written = Write(file, folder);
        if (context.State.Values["file"] is JsonObject existing)
        {
            foreach (var (key, value) in written)
                existing[key] = value?.DeepClone();
            return;
        }
        context.State.Set("file", written);
    }

    /// <summary>
    /// Fills in the item's <c>file</c> from the catalog (its name, type, where it is…), keeping
    /// what a trigger put there, so a node's {{ file.… }} reads what the file is now. Only when the
    /// node finds its file by <c>file.id</c> (its File setting's default).
    /// </summary>
    internal static async Task RefreshAsync(NodeContext context, IFileCatalog catalog, FileRecord file, string? setting)
    {
        if (!string.IsNullOrWhiteSpace(setting) && setting.Trim() != OrganizeItems.DefaultFile)
            return;
        if (context.State.Values["file"] is not JsonObject)
            return;
        Update(context, file, await PathOfAsync(catalog, file.ParentFolderId, context.Cancellation));
    }

    /// <summary>The files in a folder of a storage (null for its top), by name (case aside), each with its key.</summary>
    internal static async Task<Dictionary<string, Key>> NamesInAsync(IFileCatalog catalog, string storage, Key? folder, CancellationToken token)
    {
        var names = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
        string? cursor = null;
        do
        {
            var page = await catalog.ListAsync(storage, folder, false, cursor, IStorageProvider.MaxPageSize, token);
            foreach (var item in page.Items)
                if (item.File is { } f)
                    names.TryAdd(f.FileName, f.Id);
            cursor = page.Cursor;
        }
        while (cursor != null);
        return names;
    }

    /// <summary>A folder path's parts: <c>/Invoices/2026/</c> is Invoices and 2026; none for the top.</summary>
    public static string[] Parts(string? path)
        => (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A folder by its path in a storage, made (with the folders on the way) when it isn't there and <paramref name="create"/> is set.</summary>
    /// <returns>The folder; null for the top.</returns>
    /// <exception cref="GearsException">It isn't there, and isn't to be made.</exception>
    public static async Task<FolderRecord?> FolderAsync(IFileCatalog catalog, string storage, string? path, bool create, string? by, CancellationToken token)
    {
        FolderRecord? folder = null;
        foreach (var name in Parts(path))
        {
            var found = await FindAsync(catalog, storage, folder?.Id, name, token);
            if (found is null)
            {
                if (!create)
                    throw new GearsException(GearsError.NotFound, $"There's no folder {string.Join('/', Parts(path))} in {ShownName(storage)}.");
                found = await MakeAsync(catalog, storage, folder?.Id, name, by, token);
            }
            folder = found;
        }
        return folder;
    }

    // Items run side by side, and two may need the same new folder: one makes it, the other finds it.
    // (App files would otherwise get two folders of one name; a storage with folders refuses the second.)
    private static readonly SemaphoreSlim Making = new(1, 1);

    private static async Task<FolderRecord> MakeAsync(IFileCatalog catalog, string storage, Key? parent, string name, string? by, CancellationToken token)
    {
        await Making.WaitAsync(token);
        try
        {
            if (await FindAsync(catalog, storage, parent, name, token) is { } made)
                return made;
            try
            {
                return await catalog.CreateFolderAsync(storage, parent, name, by, token);
            }
            catch (FileStorageException)
            {
                // Made by another Worker since: the storage already has it.
                if (await FindAsync(catalog, storage, parent, name, token) is { } there)
                    return there;
                throw;
            }
        }
        finally
        {
            Making.Release();
        }
    }

    /// <summary>A folder's path in its storage, from the catalog's folders: <c>/Invoices/2026</c>; null for the top.</summary>
    public static async Task<string?> PathOfAsync(IFileCatalog catalog, Key? folderId, CancellationToken token)
    {
        List<string> names = [];
        for (var id = folderId; id is not null && names.Count < 64;)
        {
            if (await catalog.GetFolderAsync(id, token) is not { } folder)
                break;
            names.Insert(0, folder.Name);
            id = folder.ParentFolderId;
        }
        return names.Count == 0 ? null : "/" + string.Join('/', names);
    }

    private static async Task<FolderRecord?> FindAsync(IFileCatalog catalog, string storage, Key? parent, string name, CancellationToken token)
    {
        string? cursor = null;
        do
        {
            var page = await catalog.ListAsync(storage, parent, false, cursor, IStorageProvider.MaxPageSize, token);
            if (page.Items.FirstOrDefault(i => i.Folder is { } f && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.Folder is { } folder)
                return folder;
            // Folders come first: a page that ends in files has no more of them.
            if (page.Items.Count > 0 && page.Items[^1].Folder is null)
                return null;
            cursor = page.Cursor;
        }
        while (cursor != null);
        return null;
    }

    /// <summary>A setting's text with its {{ }} read on the item's values; null when it's empty.</summary>
    internal static string? Text(string? template, NodeContext context)
        => string.IsNullOrWhiteSpace(template) ? null : ValuePaths.Text(template, Correction.NamesOf(context.State)).Trim() is { Length: > 0 } text ? text : null;
}

/// <summary>Which files List files takes, by their status.</summary>
public enum ListedStatus { Any, Attached, Orphaned, Unlinked, Missing }

/// <summary>The List files node's settings.</summary>
public sealed class ListFilesSettings
{
    [Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "The storage to list (App files for the Project Database's own); every storage when it's empty.")]
    public string? Storage { get; set; }

    [Display(Name = "Folder", Description = "A folder in it, from its top (/Invoices/2026); the whole storage when it's empty.")]
    public string? Folder { get; set; }

    [Display(Name = "Subfolders", Description = "The folders in it too.")]
    public bool Subfolders { get; set; } = true;

    [Display(Name = "File name", Description = "A name, or a pattern with * and ? (*.pdf); any name when it's empty.")]
    public string? Name { get; set; }

    [Picks(SettingPicks.Model)]
    [Display(Name = "File type", Description = "Only files of this type (Unclassified for files with none); any type when it's empty.")]
    public string? FileType { get; set; }

    [Display(Name = "Status", Description = "Only Attached files (linked to a record), Orphaned ones (no longer linked), Unlinked ones (never linked), or Missing ones.")]
    public ListedStatus Status { get; set; } = ListedStatus.Any;

    [Picks(SettingPicks.Names)]
    [Display(Name = "Tags", Description = "Only files with every one of these tags.")]
    public List<string> Tags { get; set; } = [];

    [Display(Name = "Not changed for (days)", Description = "Only files whose content hasn't changed for this many days (tiering, clean-up); any when it's empty.")]
    public int? UnchangedDays { get; set; }

    [Display(Name = "Changed in the last (days)", Description = "Only files whose content changed in this many days (backups); any when it's empty.")]
    public int? ChangedDays { get; set; }

    [Display(Name = "Most files", Description = "The most files to send on; the rest wait for the next run.")]
    public int Limit { get; set; } = ListFilesNode.DefaultLimit;
}

/// <summary>
/// Storage: lists files from the catalog (File-Storage-Plan S8 step 2): a storage's folder (and
/// its subfolders), or every storage, by name, file type, status, tags and how long since their
/// content changed. Each file is sent out of Files as an item of its own, with <c>file</c> as a
/// File trigger's (<c>file.id</c> is the catalog's id), for the Files and Move nodes. The item it's
/// given leaves by Success with the count. Deleted files aren't listed.
/// </summary>
[NodeType("List files", Key = "ListFiles", Category = "Storage", Kind = NodeKind.Core,
    Description = "Lists the catalog's files by folder, type, status, tags or age: an item per file, out of Files.")]
[Outputs(FilesOutput)]
public sealed class ListFilesNode(IGearsStorages? storages = null) : Node<ListFilesSettings>
{
    /// <summary>The output each file's item leaves by.</summary>
    public const string FilesOutput = "Files";

    /// <summary>The most files sent on when the setting gives none.</summary>
    public const int DefaultLimit = 10_000;

    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var named = string.IsNullOrWhiteSpace(Settings.Storage) ? null : FileItems.CatalogName(Settings.Storage);
        var (opened, problem) = await StorageItems.OpenAsync(storages, named is { Length: > 0 } ? named : null, context);
        if (opened is null)
            return Failure(problem!);
        var catalog = opened.Catalog;
        var limit = Settings.Limit is > 0 ? Settings.Limit : DefaultLimit;
        var pattern = string.IsNullOrWhiteSpace(Settings.Name) ? null
            : new Regex("^" + Regex.Escape(Settings.Name.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var type = Settings.FileType?.Trim() is { Length: > 0 } t ? t : null;
        var now = DateTime.UtcNow;
        bool Takes(FileRecord file)
        {
            if (pattern is not null && !pattern.IsMatch(file.FileName))
                return false;
            if (type is not null && !(string.Equals(type, DbFileTypeAttribute.Unclassified, StringComparison.OrdinalIgnoreCase)
                    ? string.IsNullOrWhiteSpace(file.FileType) : string.Equals(type, file.FileType?.Trim(), StringComparison.OrdinalIgnoreCase)))
                return false;
            if (Settings.Status != ListedStatus.Any && !string.Equals(FileItems.StatusOf(file), Settings.Status.ToString(), StringComparison.Ordinal))
                return false;
            if (Settings.Tags.Any(tag => !file.Tags.Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase)))
                return false;
            var changed = FileItems.Utc(file.ExternalModifiedAt ?? file.UploadedAt) ?? now;
            if (Settings.UnchangedDays is { } unchanged && changed > now.AddDays(-unchanged))
                return false;
            if (Settings.ChangedDays is { } recent && changed < now.AddDays(-recent))
                return false;
            return true;
        }

        var sent = 0;
        var more = false;
        try
        {
            IEnumerable<string> drives = named is not null ? [named] : catalog.Storages.Select(s => s.Name).OrderBy(n => n.Length == 0 ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase);
            foreach (var drive in drives)
            {
                var start = named is not null ? await FileItems.FolderAsync(catalog, drive, Settings.Folder, false, null, context.Cancellation) : null;
                var path = start is null ? null : "/" + string.Join('/', FileItems.Parts(Settings.Folder));
                // Folders to read, each with its path: the start, then (with Subfolders) the ones found in it.
                var queue = new Queue<(Key? Id, string? Path)>([(start?.Id, path)]);
                while (queue.Count > 0 && !more)
                {
                    var (folderId, folderPath) = queue.Dequeue();
                    string? cursor = null;
                    do
                    {
                        var page = await catalog.ListAsync(drive, folderId, false, cursor, IStorageProvider.MaxPageSize, context.Cancellation);
                        foreach (var item in page.Items)
                        {
                            if (item.Folder is { } sub)
                            {
                                if (Settings.Subfolders)
                                    queue.Enqueue((sub.Id, (folderPath ?? "") + "/" + sub.Name));
                                continue;
                            }
                            if (item.File is not { } file || !Takes(file))
                                continue;
                            if (sent == limit)
                            {
                                more = true;
                                break;
                            }
                            context.Emit(WorkState.Of(new JsonObject { ["file"] = FileItems.Write(file, folderPath) }), FilesOutput);
                            sent++;
                        }
                        cursor = more ? null : page.Cursor;
                    }
                    while (cursor != null);
                }
                if (more)
                    break;
            }
        }
        catch (GearsException e)
        {
            return Failure(e.Message);
        }
        catch (FileStorageException e)
        {
            return Failure(e.Message);
        }
        context.State.Set("listed", new JsonObject { ["files"] = sent, ["more"] = more });
        return Success(more ? $"{sent:N0} files sent on; there are more (Most files is {limit:N0})." : $"{sent:N0} file{(sent == 1 ? "" : "s")} found.");
    }
}

/// <summary>What Copy file does when the folder already has a file of the copy's name.</summary>
public enum CopyExisting
{
    /// <summary>Fails the item (the default): nothing is replaced by surprise.</summary>
    Fail,
    /// <summary>Replaces it: the file there is purged, then the copy made (a backup's).</summary>
    Replace,
    /// <summary>Keeps both: the copy is named name (2).ext, or the next that's free.</summary>
    KeepBoth
}

/// <summary>The Copy file node's settings.</summary>
public sealed class CopyFileSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "The storage to copy it to (App files for the Project Database's own); its own when it's empty.")]
    public string? Storage { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Folder", Description = "The folder there, from its top (/Backups/{{ file.fileType }}); made when it isn't there. The top when it's empty.")]
    public string? Folder { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Name", Description = "The copy's name, text or {{ }}; the file's own when it's empty.")]
    public string? Name { get; set; }

    [Display(Name = "If it's there", Description = "When the folder has a file of that name already: fail, replace it (a backup), or keep both (name (2).ext).")]
    public CopyExisting Existing { get; set; } = CopyExisting.Fail;
}

/// <summary>
/// Storage: copies the item's file into a folder of a storage, its own or another, as a new file
/// (File-Storage-Plan S8 step 2). The copy keeps the file type and its fields, the tags and the
/// metadata, but not the links; its content's SHA-256 is checked on the way. Writes <c>copy</c>
/// (the new file, as <c>file</c> is) into the item.
/// </summary>
[NodeType("Copy file", Key = "CopyFile", Category = "Storage", Kind = NodeKind.Core,
    Description = "Copies the item's file into a folder of any storage, with its type, fields and tags.")]
public sealed class CopyFileNode(IGearsStorages? storages = null, GearsModels? models = null, NodeRunOptions? options = null) : Node<CopyFileSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        await FileItems.RefreshAsync(context, catalog, file!, Settings.File);
        string target;
        string? folderPath, name;
        try
        {
            target = string.IsNullOrWhiteSpace(Settings.Storage) ? file!.Storage?.Trim() ?? "" : FileItems.CatalogName(Settings.Storage);
            folderPath = FileItems.Text(Settings.Folder, context);
            name = FileItems.Text(Settings.Name, context);
        }
        catch (ExpressionException e)
        {
            return Failure($"The folder or name doesn't read: {e.Message}");
        }
        var shown = $"{FileItems.ShownName(target)}{(folderPath is null ? "" : "/" + string.Join('/', FileItems.Parts(folderPath)))}";
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"copies {file!.FileName} to {shown}"));
        var by = StorageItems.By(context);
        try
        {
            var folder = await FileItems.FolderAsync(catalog, target, folderPath, true, by, context.Cancellation);
            if (Settings.Existing != CopyExisting.Fail)
            {
                var wanted = name ?? file!.FileName;
                var taken = await FileItems.NamesInAsync(catalog, target, folder?.Id, context.Cancellation);
                if (taken.TryGetValue(wanted, out var there))
                {
                    if (Settings.Existing == CopyExisting.Replace && there != key!)
                        await catalog.PurgeAsync(there, by, context.Cancellation);
                    else
                        name = ZipItems.Unique(wanted, new HashSet<string>(taken.Keys, StringComparer.OrdinalIgnoreCase));
                }
            }
            var copy = await catalog.CopyAsync(key!, target, folder?.Id, name, by, context.Cancellation);
            if (models is not null)
                FileTypes.CopyFields(models, copy.FileType, key!, copy.Id);
            context.State.Set("copy", FileItems.Write(copy, folderPath is null ? null : "/" + string.Join('/', FileItems.Parts(folderPath))));
            return Success($"{file!.FileName} copied to {shown} as {copy.FileName}.");
        }
        catch (Exception e) when (e is FileStorageException or FileRuleException or GearsException or ArgumentException)
        {
            return Failure(e.Message);
        }
    }
}

/// <summary>The Move file node's settings.</summary>
public sealed class MoveFileSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "The storage to move it to (App files for the Project Database's own); its own when it's empty.")]
    public string? Storage { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Folder", Description = "The folder there, from its top (/Archive/{{ file.fileType }}); made when it isn't there. The top when it's empty.")]
    public string? Folder { get; set; }
}

/// <summary>
/// Storage: moves the item's file into a folder of its storage or another (File-Storage-Plan S8
/// step 2), keeping its id, links, type and fields. Into another storage its content is written
/// there and checked by its SHA-256, then the original is deleted (retried later when that fails).
/// Updates the item's <c>file</c> with where it is now.
/// </summary>
[NodeType("Move file", Key = "MoveFile", Category = "Storage", Kind = NodeKind.Core,
    Description = "Moves the item's file into a folder of any storage, keeping its id, links and details.")]
public sealed class MoveFileNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<MoveFileSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        await FileItems.RefreshAsync(context, catalog, file!, Settings.File);
        string target;
        string? folderPath;
        try
        {
            target = string.IsNullOrWhiteSpace(Settings.Storage) ? file!.Storage?.Trim() ?? "" : FileItems.CatalogName(Settings.Storage);
            folderPath = FileItems.Text(Settings.Folder, context);
        }
        catch (ExpressionException e)
        {
            return Failure($"The folder doesn't read: {e.Message}");
        }
        var path = folderPath is null ? null : "/" + string.Join('/', FileItems.Parts(folderPath));
        var shown = FileItems.ShownName(target) + (path ?? "");
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"moves {file!.FileName} to {shown}"));
        var by = StorageItems.By(context);
        try
        {
            var folder = await FileItems.FolderAsync(catalog, target, folderPath, true, by, context.Cancellation);
            var moved = await catalog.TransferAsync(key!, target, folder?.Id, by, context.Cancellation);
            FileItems.Update(context, moved, path);
            return Success($"{file!.FileName} moved to {shown}.");
        }
        catch (Exception e) when (e is FileStorageException or FileRuleException or GearsException or ArgumentException)
        {
            return Failure(e.Message);
        }
    }
}

/// <summary>The Rename file node's settings.</summary>
public sealed class RenameFileSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Required, Picks(SettingPicks.Template)]
    [Display(Name = "Name", Description = "Its new name, text or {{ }} ({{ file.fileType }}-{{ file.name }}).")]
    public string? Name { get; set; }
}

/// <summary>Storage: renames the item's file, in its storage too where it has names, keeping its id. Updates the item's <c>file</c>.</summary>
[NodeType("Rename file", Key = "RenameFile", Category = "Storage", Kind = NodeKind.Core,
    Description = "Renames the item's file, keeping its id, links and details.")]
public sealed class RenameFileNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<RenameFileSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        await FileItems.RefreshAsync(context, catalog, file!, Settings.File);
        string? name;
        try
        {
            name = FileItems.Text(Settings.Name, context);
        }
        catch (ExpressionException e)
        {
            return Failure($"The name doesn't read: {e.Message}");
        }
        if (name is null)
            return Failure("Give the file's new name.");
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"renames {file!.FileName} to {name}"));
        try
        {
            var renamed = (FileRecord)await catalog.RenameAsync(key!, name, StorageItems.By(context), context.Cancellation);
            FileItems.Update(context, renamed, await FileItems.PathOfAsync(catalog, renamed.ParentFolderId, context.Cancellation));
            return Success($"{file!.FileName} is now {renamed.FileName}.");
        }
        catch (Exception e) when (e is FileStorageException or FileRuleException or GearsException or ArgumentException)
        {
            return Failure(e.Message);
        }
    }
}

/// <summary>The Delete file node's settings.</summary>
public sealed class DeleteFileSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Display(Name = "Purge", Description = "Remove it and its content for good, rather than delete it (it can be restored until it's purged).")]
    public bool Purge { get; set; }
}

/// <summary>Storage: deletes the item's file (it can be restored until it's purged), or purges it: its content and links are gone for good.</summary>
[NodeType("Delete file", Key = "DeleteFile", Category = "Storage", Kind = NodeKind.Core,
    Description = "Deletes the item's file, or purges it for good.")]
public sealed class DeleteFileNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<DeleteFileSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"{(Settings.Purge ? "purges" : "deletes")} {file!.FileName}"));
        var by = StorageItems.By(context);
        var refused = await OrganizeItems.TryAsync(async () =>
        {
            if (Settings.Purge)
                await catalog.PurgeAsync(key!, by, context.Cancellation);
            else
                await catalog.DeleteAsync(key!, by, context.Cancellation);
        });
        return refused is null ? Success($"{file!.FileName} {(Settings.Purge ? "purged" : "deleted")}.") : Failure(refused);
    }
}

/// <summary>The Verify file node's settings.</summary>
public sealed class VerifyFileSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }
}

/// <summary>
/// Storage: reads the item's file whole and checks its SHA-256 against the catalog's (a file that
/// had none gets this one). A match goes on by Success; a mismatch fails, with what was found.
/// Writes <c>verified</c> (matches, expected, actual, length) into the item.
/// </summary>
[NodeType("Verify file", Key = "VerifyFile", Category = "Storage", Kind = NodeKind.Core,
    Description = "Reads the item's file and checks its content is what the catalog has.")]
public sealed class VerifyFileNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<VerifyFileSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"reads {file!.FileName} to check it"));
        FileVerification verified;
        try
        {
            verified = await catalog.VerifyAsync(key!, StorageItems.By(context), context.Cancellation);
        }
        catch (Exception e) when (e is FileStorageException or FileRuleException)
        {
            return Failure(e.Message);
        }
        context.State.Set("verified", new JsonObject
        {
            ["matches"] = verified.Matches, ["expected"] = verified.Expected, ["actual"] = verified.Actual, ["length"] = verified.Length
        });
        return verified.Matches
            ? Success($"{file!.FileName} is as it was ({verified.Length:N0} bytes).")
            : Failure($"{file!.FileName} isn't as it was: its SHA-256 is {verified.Actual}, not {verified.Expected}.");
    }
}
