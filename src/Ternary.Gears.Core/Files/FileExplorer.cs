using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Files;

/// <summary>A drive of the explorer: App files ("" as its id) or a storage, and whether it can be opened here.</summary>
/// <param name="Id">The storage's name; empty for App files.</param>
/// <param name="Name">What it's called: "App files", or the storage's name.</param>
/// <param name="Kind">Its storage kind (Database for App files).</param>
/// <param name="ReadOnly">Gears only reads it: nothing is added, renamed or moved there.</param>
/// <param name="Unavailable">Why it can't be opened here; null when it can.</param>
public sealed record ExplorerDriveView(string Id, string Name, string Kind, bool ReadOnly, string? Unavailable);

/// <summary>What the caller may do with an item.</summary>
public sealed record ExplorerAllows(bool Rename, bool Move, bool Delete);

/// <summary>A file or folder as the explorer lists it.</summary>
/// <param name="Id">Its catalog id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Folder">Whether it's a folder.</param>
/// <param name="Size">A file's size in bytes.</param>
/// <param name="ModifiedAt">When it last changed in its storage, else when it was uploaded (UTC).</param>
/// <param name="MimeType">A file's MIME type.</param>
/// <param name="FileType">A file's type, as files store it; null for Unclassified and folders.</param>
/// <param name="Can">What the caller may do with it.</param>
public sealed record ExplorerEntry(string Id, string Name, bool Folder, long? Size, DateTime? ModifiedAt, string? MimeType, string? FileType, ExplorerAllows Can);

/// <summary>A page of a folder's contents: folders first, then files; <c>Cursor</c> reads the next.</summary>
public sealed record ExplorerPageView(IReadOnlyList<ExplorerEntry> Items, string? Cursor);

/// <summary>A file's or folder's details, for the explorer's info panel.</summary>
/// <param name="Entry">It, as listed.</param>
/// <param name="Drive">Its drive's id (empty for App files).</param>
/// <param name="Path">Its path in its storage, when the storage has paths.</param>
/// <param name="Status">Its status: Attached, Orphaned, Missing, Deleted.</param>
/// <param name="UploadedAt">When it arrived (UTC).</param>
/// <param name="UploadedBy">Who added it, by name.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Metadata">Its metadata: the storage's (<c>source.*</c>) and people's.</param>
/// <param name="Links">A file's links to records (none for a folder).</param>
public sealed record ExplorerDetails(ExplorerEntry Entry, string Drive, string? Path, StorageStatus Status, DateTime? UploadedAt, string? UploadedBy,
    IReadOnlyList<string> Tags, IReadOnlyDictionary<string, string> Metadata, IReadOnlyList<ExplorerLink> Links);

/// <summary>A file's link to a record: the record's model and id, and what it's linked as (null for a plain link).</summary>
public sealed record ExplorerLink(string Model, string Record, string? Property, DateTime? LinkedAt, string? LinkedBy);

/// <summary>Something that happened to a file or folder, for its history.</summary>
/// <param name="Action">What: Uploaded, Renamed, Moved, Changed, Linked, Deleted…</param>
/// <param name="At">When (UTC).</param>
/// <param name="By">Who, by name (or a pipeline's id).</param>
/// <param name="Detail">What changed, when the catalog says.</param>
public sealed record ExplorerEvent(string Action, DateTime At, string? By, string? Detail);

/// <summary>
/// The Studio's File Explorer on an environment's catalog (File-Storage-Plan S7 step 3): the
/// drives, a folder's contents in pages, new folders, renames, moves within a drive, deleting, and
/// an item's details and history. Every call goes through the caller's rules (S6b: what they may
/// see and change); each item says what the caller may do with it, as the explorer's menus show.
/// </summary>
public sealed class FileExplorer(EnvironmentCatalogs catalogs, ProjectFiles files, LicenseService licenses, FileTypes types)
{
    /// <summary>The most items a page holds.</summary>
    public const int MaxPageSize = 500;

    /// <summary>The drives: App files, then each storage in the environment's <c>storage.json</c>.</summary>
    public async Task<IReadOnlyList<ExplorerDriveView>> DrivesAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, CancellationToken token = default)
    {
        var opened = await catalogs.OpenAsync(project, slug, write: false, token, caller);
        return
        [
            new ExplorerDriveView("", StorageDefinitions.AppFiles, "Database", false, null),
            .. opened.Storages.Values.Select(s => new ExplorerDriveView(s.Name, s.Name, s.Kind, s.ReadOnly, opened.Unavailable.GetValueOrDefault(s.Name)))
        ];
    }

    /// <summary>A folder's contents (null for the drive's top), a page at a time: what the caller may see.</summary>
    /// <exception cref="GearsException">There's no such drive or folder, or the drive can't be opened here.</exception>
    public async Task<ExplorerPageView> ListAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string? drive, string? folder, string? cursor,
        int pageSize, CancellationToken token = default)
    {
        var opened = await catalogs.OpenAsync(project, slug, write: false, token, caller);
        var storage = opened.Usable(drive);
        var folderId = string.IsNullOrWhiteSpace(folder) ? null : EnvironmentCatalogs.TryKey(folder) ?? throw NoFolder();
        var page = await EnvironmentCatalogs.Run(() => opened.Catalog.ListAsync(storage, folderId, false, cursor, Math.Clamp(pageSize, 1, MaxPageSize), token));
        var allow = await AllowsAsync(project, slug, caller, opened, storage, token);
        return new ExplorerPageView([.. page.Items.Select(i => i.Folder is { } f ? Entry(f, allow) : Entry(i.File!, allow))], page.Cursor);
    }

    /// <summary>Makes a folder in a drive (in <paramref name="parent"/>, or at its top).</summary>
    public async Task<ExplorerEntry> CreateFolderAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string? drive, string? parent,
        string name, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await catalogs.OpenAsync(project, slug, write: true, token, caller);
        var storage = opened.Usable(drive);
        var parentId = string.IsNullOrWhiteSpace(parent) ? null : EnvironmentCatalogs.TryKey(parent) ?? throw NoFolder();
        var made = await EnvironmentCatalogs.Run(() => opened.Catalog.CreateFolderAsync(storage, parentId, (name ?? "").Trim(), user.Id, token));
        return Entry(made, await AllowsAsync(project, slug, caller, opened, storage, token));
    }

    /// <summary>Renames a file or folder (in its storage too, where it has names).</summary>
    public async Task<ExplorerEntry> RenameAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, string name,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await catalogs.OpenAsync(project, slug, write: true, token, caller);
        var key = await ItemKeyAsync(opened, id, token);
        var renamed = await EnvironmentCatalogs.Run(() => opened.Catalog.RenameAsync(key, (name ?? "").Trim(), user.Id, token));
        return await EntryAsync(project, slug, caller, opened, renamed, token);
    }

    /// <summary>Moves files and folders into a folder of their drive (null for its top), one at a time: those moved stay moved when one is refused.</summary>
    public async Task MoveAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, IReadOnlyList<string> ids, string? folder,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await catalogs.OpenAsync(project, slug, write: true, token, caller);
        var folderId = string.IsNullOrWhiteSpace(folder) ? null : EnvironmentCatalogs.TryKey(folder) ?? throw NoFolder();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            var key = await ItemKeyAsync(opened, id, token);
            await EnvironmentCatalogs.Run(() => opened.Catalog.MoveAsync(key, folderId, user.Id, token));
        }
    }

    /// <summary>
    /// Copies a file into a folder of any drive (its own too; null for the top), as a new file with
    /// its type, fields, tags and metadata but no links (File-Storage-Plan S8 step 4: Copy to…).
    /// </summary>
    public async Task<ExplorerEntry> CopyAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, string? drive, string? folder,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await catalogs.OpenAsync(project, slug, write: true, token, caller);
        var storage = opened.Usable(drive);
        var folderId = string.IsNullOrWhiteSpace(folder) ? null : EnvironmentCatalogs.TryKey(folder) ?? throw NoFolder();
        var key = await ItemKeyAsync(opened, id, token);
        var copy = await EnvironmentCatalogs.Run(() => opened.Catalog.CopyAsync(key, storage, folderId, null, user.Id, token));
        await types.CopyFieldsAsync(project, slug, copy.FileType, key, copy.Id, token);
        return await EntryAsync(project, slug, caller, opened, copy, token);
    }

    /// <summary>
    /// Moves a file into a folder of another drive (null for its top), keeping its id, links and
    /// details (File-Storage-Plan S8 step 4: Move to…). Into its own drive, it's a move.
    /// </summary>
    public async Task<ExplorerEntry> TransferAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, string? drive, string? folder,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await catalogs.OpenAsync(project, slug, write: true, token, caller);
        var storage = opened.Usable(drive);
        var folderId = string.IsNullOrWhiteSpace(folder) ? null : EnvironmentCatalogs.TryKey(folder) ?? throw NoFolder();
        var key = await ItemKeyAsync(opened, id, token);
        var moved = await EnvironmentCatalogs.Run(() => opened.Catalog.TransferAsync(key, storage, folderId, user.Id, token));
        return await EntryAsync(project, slug, caller, opened, moved, token);
    }

    /// <summary>
    /// The chosen items as an Explorer action passes them (File-Storage-Plan S8 step 5): each a
    /// <c>file</c> (as a File trigger's, with its type and where it is) or a <c>folder</c>, as the
    /// caller may see it. One the caller can't see isn't there.
    /// </summary>
    public async Task<IReadOnlyList<System.Text.Json.Nodes.JsonObject>> DescribeAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller,
        IReadOnlyList<string> ids, CancellationToken token = default)
    {
        var catalog = await catalogs.RecordsAsync(project, slug, caller, token);
        List<System.Text.Json.Nodes.JsonObject> items = [];
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            var key = EnvironmentCatalogs.TryKey(id) ?? throw new GearsException(GearsError.NotFound, "There's no such file or folder.");
            if (await catalog.GetFileAsync(key, token) is { } file)
            {
                items.Add(new() { ["file"] = Pipelines.Standard.FileItems.Write(file, await Pipelines.Standard.FileItems.PathOfAsync(catalog, file.ParentFolderId, token)) });
                continue;
            }
            var folder = await catalog.GetFolderAsync(key, token) ?? throw new GearsException(GearsError.NotFound, "There's no such file or folder.");
            var path = await Pipelines.Standard.FileItems.PathOfAsync(catalog, folder.Id, token);
            items.Add(new()
            {
                ["folder"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = folder.Id.ToString(), ["name"] = folder.Name, ["storage"] = Pipelines.Standard.FileItems.ShownName(folder.Storage), ["path"] = path
                }
            });
        }
        // A file of a file type holds its fields too (Trigger-Models-Plan step 3), as the trigger's test data shows them.
        var files = items.Select(i => i["file"] as System.Text.Json.Nodes.JsonObject).OfType<System.Text.Json.Nodes.JsonObject>().ToList();
        var fields = await types.FieldsAsync(project, slug, [.. files.Select(f => (f["id"]!.GetValue<string>(), (string?)f["fileType"]?.GetValue<string>()))], token);
        foreach (var file in files)
            if (fields.TryGetValue(file["id"]!.GetValue<string>(), out var values))
                file["fields"] = values;
        return items;
    }

    /// <summary>Deletes (hides) files and folders: kept until they're purged.</summary>
    public async Task DeleteAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, IReadOnlyList<string> ids, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await catalogs.OpenAsync(project, slug, write: true, token, caller);
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            var key = await ItemKeyAsync(opened, id, token);
            await EnvironmentCatalogs.Run(() => opened.Catalog.DeleteAsync(key, user.Id, token));
        }
    }

    /// <summary>A file's or folder's details: its path, status, who added it, its tags and metadata.</summary>
    public async Task<ExplorerDetails> DetailsAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string id, CancellationToken token = default)
    {
        var opened = await catalogs.OpenAsync(project, slug, write: false, token, caller);
        var record = await ItemAsync(opened, id, token);
        var users = files.Users();
        string? Name(string? by) => by is not null && users.TryGetValue(by, out var name) ? name : by;
        var links = record is FileRecord ? await EnvironmentCatalogs.Run(() => opened.Catalog.LinksOfFileAsync(record.Id, token)) : [];
        return new ExplorerDetails(await EntryAsync(project, slug, caller, opened, record, token), record.Storage?.Trim() ?? "", record.Path, record.Status,
            ProjectFiles.Utc(record.UploadedAt), Name(record.UploadedBy), [.. record.Tags], record.Metadata.ToDictionary(m => m.Key, m => m.Value),
            [.. links.Select(l => new ExplorerLink(l.RecordType, l.RecordKey, string.IsNullOrEmpty(l.Property) ? null : l.Property, ProjectFiles.Utc(l.LinkedAt), Name(l.LinkedBy)))]);
    }

    /// <summary>What happened to a file or folder, oldest first.</summary>
    public async Task<IReadOnlyList<ExplorerEvent>> HistoryAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string id, CancellationToken token = default)
    {
        var opened = await catalogs.OpenAsync(project, slug, write: false, token, caller);
        var record = await ItemAsync(opened, id, token);
        var users = files.Users();
        var events = await EnvironmentCatalogs.Run(() => opened.Catalog.EventsAsync(record.Id, token));
        return [.. events.Select(e => new ExplorerEvent(e.Action, ProjectFiles.Utc(e.At) ?? e.At,
            e.By is { } by && users.TryGetValue(by, out var name) ? name : e.By, e.Detail))];
    }

    /// <summary>What the caller may do in a storage: per file, by its category's grants and their role; folders by their role.</summary>
    private async Task<Func<string?, bool, ExplorerAllows>> AllowsAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, EnvironmentCatalog opened,
        string? storage, CancellationToken token)
    {
        var readOnly = storage is not null && opened.Storages.TryGetValue(storage, out var definition) && definition.ReadOnly;
        var editor = caller is null || caller.Role >= ProjectRole.Editor;
        var rules = await catalogs.RulesAsync(project, slug, caller, token);
        return (fileType, folder) =>
        {
            if (folder || rules is not CategoryRules limited)
                return new ExplorerAllows(editor && !readOnly, editor && !readOnly, editor);
            var can = limited.In(limited.CategoryOf(fileType));
            return new ExplorerAllows(can.Change && !readOnly, can.Move && !readOnly, can.Delete);
        };
    }

    private async Task<ExplorerEntry> EntryAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, EnvironmentCatalog opened, IStorageRecord record,
        CancellationToken token)
    {
        var allow = await AllowsAsync(project, slug, caller, opened, string.IsNullOrWhiteSpace(record.Storage) ? null : record.Storage.Trim(), token);
        return record is FolderRecord folder ? Entry(folder, allow) : Entry((FileRecord)record, allow);
    }

    private static ExplorerEntry Entry(FolderRecord folder, Func<string?, bool, ExplorerAllows> allow)
        => new(folder.Id.ToString(), folder.Name, true, null, ProjectFiles.Utc(folder.UploadedAt), null, null, allow(null, true));

    private static ExplorerEntry Entry(FileRecord file, Func<string?, bool, ExplorerAllows> allow)
    {
        var type = string.IsNullOrWhiteSpace(file.FileType) ? null : file.FileType.Trim();
        return new(file.Id.ToString(), file.FileName, false, file.Size, ProjectFiles.Utc(file.ExternalModifiedAt ?? file.UploadedAt), file.MimeType, type, allow(type, false));
    }

    /// <summary>The file or folder with the id, if the caller may see it.</summary>
    private static async Task<IStorageRecord> ItemAsync(EnvironmentCatalog opened, string id, CancellationToken token)
    {
        var key = EnvironmentCatalogs.TryKey(id) ?? throw NoItem();
        return (IStorageRecord?)await EnvironmentCatalogs.Run(() => opened.Catalog.GetFileAsync(key, token))
            ?? await EnvironmentCatalogs.Run(() => opened.Catalog.GetFolderAsync(key, token))
            ?? throw NoItem();
    }

    private static async Task<Key> ItemKeyAsync(EnvironmentCatalog opened, string id, CancellationToken token) => (await ItemAsync(opened, id, token)).Id;

    private static GearsException NoItem() => new(GearsError.NotFound, "There's no such file or folder.");

    private static GearsException NoFolder() => new(GearsError.NotFound, "There's no such folder.");
}
