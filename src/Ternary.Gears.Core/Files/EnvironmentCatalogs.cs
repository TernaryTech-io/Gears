using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>An upload in parts, as the Studio and the page runtime follow it.</summary>
/// <param name="Id">The session's id: what parts are sent to.</param>
/// <param name="FileName">The file's name.</param>
/// <param name="Length">Its whole length, in bytes.</param>
/// <param name="Received">How many bytes have arrived: where the next part starts.</param>
/// <param name="MinimumPartSize">The smallest part the storage takes, but for the last; 0 for none.</param>
/// <param name="Storage">The storage it goes to; null for App files.</param>
/// <param name="ExpiresAt">When it's given up if no part arrives (UTC).</param>
/// <param name="FileType">The file type it gets once it's finished (classifying at upload); null for Unclassified.</param>
public sealed record UploadView(string Id, string FileName, long Length, long Received, long MinimumPartSize, string? Storage, DateTime ExpiresAt, string? FileType = null);

/// <summary>A file's content, or a range of it, opened for a download.</summary>
/// <param name="Info">The file.</param>
/// <param name="Content">Its content (the range asked for); the caller disposes it.</param>
/// <param name="Range">The range, clamped to the file; null for all of it.</param>
public sealed record OpenedFile(StoredFileInfo Info, Stream Content, ByteRange? Range);

/// <summary>A file linked to a record: by a File property (its name), or without one (a name of its own, or none).</summary>
/// <param name="File">The file.</param>
/// <param name="Property">What it's linked as; null for a plain link.</param>
/// <param name="LinkedAt">When it was linked (UTC).</param>
/// <param name="LinkedBy">Who linked it: a user's name, or a pipeline.</param>
public sealed record LinkedFile(StoredFileInfo File, string? Property, DateTime? LinkedAt, string? LinkedBy);

/// <summary>An environment's file catalog, with its storages: what's open, and why the others aren't.</summary>
/// <param name="Catalog">The catalog: App files, and the storages the server could open.</param>
/// <param name="Storages">Every storage in the environment's <c>.gears/storage.json</c>, by name.</param>
/// <param name="Unavailable">Why a storage couldn't be opened here (its location isn't set, its kind runs only in the app), by name.</param>
public sealed record EnvironmentCatalog(FileCatalog Catalog, IReadOnlyDictionary<string, StorageDefinition> Storages, IReadOnlyDictionary<string, string> Unavailable)
{
    /// <summary>The storage's name as the catalog keeps it (null for App files), once it's known to be usable.</summary>
    /// <exception cref="GearsException">There's no such storage, or it can't be used here.</exception>
    public string? Usable(string? storage)
    {
        if (string.IsNullOrWhiteSpace(storage))
            return null;
        if (!Storages.TryGetValue(storage.Trim(), out var definition))
            throw new GearsException(GearsError.Validation, $"There's no storage named {storage.Trim()}.");
        if (Unavailable.TryGetValue(definition.Name, out var why))
            throw new GearsException(GearsError.Validation, why);
        return definition.Name;
    }
}

/// <summary>
/// Each environment's file catalog (File-Storage-Plan S3 step 3a): App files (the Project
/// Database's own File Storage) and the storages in <c>.gears/storage.json</c> at its commit,
/// opened from its Vault through the server's registry (Gears' own, the shipped and the installed kinds), with
/// read-only storages refusing writes. The Studio's Files page and the pages' File inputs go
/// through it: streamed uploads, uploads in parts, downloads with ranges, deleting, restoring,
/// purging and tags, wherever the file's content is.
/// </summary>
/// <remarks>
/// A project's own storage kind runs in its app, not on the server, so it's listed as
/// unavailable here (S3 decision 4). Catalog errors come back as <see cref="GearsException"/>s:
/// a refused change as Forbidden or Conflict, a missing file as NotFound, the rest as Validation.
/// </remarks>
public sealed class EnvironmentCatalogs(ProjectFiles files, ProjectStorages storages, ProjectConnectors connectors, LicenseService licenses,
    ILoggerFactory loggers, FileGrantService grants)
{
    /// <summary>The largest file an App files upload takes in one request; larger ones go in parts.</summary>
    public const long MaxAppFilesBytes = ProjectFiles.MaxBytes;

    /// <summary>
    /// The environment's catalog. Reads don't create its file store; writes do. With a
    /// <paramref name="caller"/>, its rules are also theirs: the File Category grants (S6b step 4).
    /// </summary>
    /// <exception cref="GearsException">The storage file can't be read.</exception>
    public async Task<EnvironmentCatalog> OpenAsync(GearsProject project, EnvironmentSlug slug, bool write, CancellationToken token = default, FileCaller? caller = null)
    {
        var (_, file) = await storages.FileAsync(project, slug, token);
        var definitions = file.Storages.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> unavailable = new(StringComparer.OrdinalIgnoreCase);
        List<CatalogStorage> opened = [];
        if (definitions.Count > 0)
        {
            await using var services = connectors.Services(project, slug);
            var registry = connectors.ServerRegistry(project, slug);
            foreach (var storage in file.Storages)
            {
                try
                {
                    if (registry.StorageKind(storage.Kind) is null)
                    {
                        unavailable[storage.Name] = $"{storage.Name} is a {storage.Kind} storage, which runs in the app, not on the Gears server: use it through the app's API.";
                        continue;
                    }
                    var location = storages.Location(project, slug, storage);
                    if (location is null)
                    {
                        unavailable[storage.Name] = $"{storage.Name} has no location here yet: a Builder sets it on the Storages page.";
                        continue;
                    }
                    opened.Add(new CatalogStorage(storage.Name, registry.CreateStorage(storage.Kind, location, storage.Credential, services))
                    {
                        ReadOnly = storage.ReadOnly
                    });
                }
                catch (Exception e) when (e is GearsException or TernaryDataException or InvalidOperationException or ArgumentException or IOException
                    or UnauthorizedAccessException)
                {
                    unavailable[storage.Name] = $"{storage.Name} can't be opened: {e.Message}";
                }
            }
        }
        try
        {
            files.TypeDataSourceFiles(project, slug);
        }
        catch (Exception e) when (e is GearsException or TernaryDataException)
        {
            // Tried again on the next open.
        }
        var readOnly = file.Storages.Where(s => s.ReadOnly).Select(s => s.Name).ToList();
        var rules = FileRules.All(readOnly.Count > 0 ? FileRules.ReadOnly(readOnly) : FileRules.None, await grants.RulesAsync(project, slug, caller, token));
        // Files arriving with no type get their storage's folder rules' (S6b step 6).
        var catalog = new FileCatalog(() => files.OpenStore(project, slug, write), opened, rules, loggers.CreateLogger<FileCatalog>()) { TypeRules = FolderRules.For(file) };
        return new EnvironmentCatalog(catalog, definitions, unavailable);
    }

    /// <summary>
    /// The environment's catalog records only, with no storage opened: for the outbox
    /// (<see cref="Automation.FileEventOutbox"/>), which reads events and files but no content.
    /// </summary>
    /// <exception cref="GearsException">Its file store can't be read yet (no database).</exception>
    public FileCatalog Records(GearsProject project, EnvironmentSlug slug)
        => new(() => files.OpenStore(project, slug, write: false), [], FileRules.None, loggers.CreateLogger<FileCatalog>());

    /// <summary>The environment's catalog records only, with <paramref name="caller"/>'s File Category rules (none for no caller).</summary>
    public async Task<FileCatalog> RecordsAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, CancellationToken token = default)
        => new(() => files.OpenStore(project, slug, write: false), [], await grants.RulesAsync(project, slug, caller, token), loggers.CreateLogger<FileCatalog>());

    /// <summary>The File Category rules for <paramref name="caller"/> in the environment (none for no caller, or a Builder and up).</summary>
    public Task<IFileRules> RulesAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, CancellationToken token = default)
        => grants.RulesAsync(project, slug, caller, token);

    /// <summary>What <paramref name="caller"/> may see, by file type (every file for none).</summary>
    public async Task<FileVisibility> VisibleAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, CancellationToken token = default)
        => (await grants.RulesAsync(project, slug, caller, token)).Visible("");

    /// <summary>Uploads a file in one request, streamed: to App files, or to a storage.</summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who uploads it.</param>
    /// <param name="slug">The environment.</param>
    /// <param name="storage">The storage; null for App files.</param>
    /// <param name="fileName">Its name.</param>
    /// <param name="content">Its content, read once.</param>
    /// <param name="length">Its length, when the request says.</param>
    /// <param name="tags">Its tags.</param>
    /// <param name="token">A token to cancel it.</param>
    /// <param name="fileType">Its file type, checked first (<see cref="FileTypes.CheckAsync"/>); null for Unclassified. The caller's grants are checked for its category.</param>
    /// <exception cref="GearsException">The name, size or storage isn't acceptable, or the storage refused it.</exception>
    public async Task<StoredFileInfo> UploadAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string? storage, string fileName, Stream content,
        long? length, IEnumerable<string>? tags, CancellationToken token = default, string? fileType = null, string? folder = null)
    {
        licenses.EnsureWritable();
        var name = CheckName(fileName);
        if (length == 0)
            throw new GearsException(GearsError.Validation, $"{name} is empty.");
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        var target = opened.Usable(storage);
        CheckSize(opened, target, name, length);
        var record = await Run(() => opened.Catalog.UploadAsync(new FileUpload
        {
            Storage = target, FileName = name, Content = content, Length = length, Tags = tags, By = user.Id, FileType = fileType, FolderId = FolderKey(folder)
        }, token));
        return ProjectFiles.Describe(record, files.Users());
    }

    /// <summary>The most bytes one request may carry to <paramref name="storage"/>: its upload limit, App files' 100 MB, or no limit.</summary>
    public async Task<long?> RequestLimitAsync(GearsProject project, EnvironmentSlug slug, string? storage, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(storage))
            return MaxAppFilesBytes;
        var (_, file) = await storages.FileAsync(project, slug, token);
        return StorageDefinitions.Find(file, storage.Trim())?.MaxUploadMb is { } mb ? mb * 1024L * 1024 : null;
    }

    /// <summary>Starts an upload in parts: for large files, and to resume after a dropped connection.</summary>
    /// <exception cref="GearsException">The name, size or storage isn't acceptable.</exception>
    public async Task<UploadView> StartUploadAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string? storage, string fileName, long length,
        string? sha256, IEnumerable<string>? tags, CancellationToken token = default, string? fileType = null, string? folder = null)
    {
        licenses.EnsureWritable();
        var name = CheckName(fileName);
        if (length <= 0)
            throw new GearsException(GearsError.Validation, $"{name} is empty.");
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        var target = opened.Usable(storage);
        CheckSize(opened, target, name, length);
        return View(await Run(() => opened.Catalog.StartUploadAsync(new UploadStart
        {
            Storage = target, FileName = name, Length = length, Sha256 = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim(), Tags = tags, By = user.Id,
            FileType = fileType, FolderId = FolderKey(folder)
        }, token)));
    }

    /// <summary>Sends a part of an upload, at <paramref name="offset"/> (where the last part ended).</summary>
    public async Task<UploadView> SendPartAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string session, long offset, Stream part, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        return View(await Run(() => opened.Catalog.SendPartAsync(SessionKey(session), offset, part, token)));
    }

    /// <summary>Where an upload is: what's arrived, to resume from.</summary>
    /// <exception cref="GearsException">There's no such upload (finished, cancelled or expired).</exception>
    public async Task<UploadView> GetUploadAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string session, CancellationToken token = default)
    {
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        var found = await Run(() => opened.Catalog.GetUploadAsync(SessionKey(session), token))
            ?? throw new GearsException(GearsError.NotFound, "There's no such upload: it was finished, cancelled or given up.");
        return View(found);
    }

    /// <summary>Finishes an upload once every byte has arrived: the file is checked (its hash, when given) and recorded.</summary>
    public async Task<StoredFileInfo> FinishUploadAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string session, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        var record = await Run(() => opened.Catalog.FinishUploadAsync(SessionKey(session), token));
        return ProjectFiles.Describe(record, files.Users());
    }

    /// <summary>Cancels an upload: what arrived is removed.</summary>
    public async Task CancelUploadAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string session, CancellationToken token = default)
    {
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        await Run(async () =>
        {
            await opened.Catalog.CancelUploadAsync(SessionKey(session), token);
            return 0;
        });
    }

    /// <summary>A file's content, or a range of it, from wherever it is (deleted ones too).</summary>
    /// <exception cref="GearsException">There's no such file, or its storage can't be reached here.</exception>
    public async Task<OpenedFile> OpenFileAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string id, ByteRange? range = null, CancellationToken token = default)
    {
        var opened = await OpenAsync(project, slug, write: false, token, caller);
        var key = FileKey(id);
        var record = await Run(() => opened.Catalog.GetFileAsync(key, token)) ?? throw NoFile();
        Reachable(opened, record);
        if (range is { } r && (r.Offset >= record.Size || record.Size == 0))
            throw new GearsException(GearsError.Validation, $"{record.FileName} has {record.Size} bytes: the range starts past its end.");
        var clamped = range is { } asked ? new ByteRange(asked.Offset, Math.Min(asked.Length ?? long.MaxValue, record.Size - asked.Offset)) : (ByteRange?)null;
        var content = await Run(() => opened.Catalog.OpenAsync(key, clamped, token: token));
        return new OpenedFile(ProjectFiles.Describe(content.File, files.Users()), content.Content, clamped);
    }

    /// <summary>The newest file named <paramref name="name"/> in App files, for a page that shows it by name (not deleted, not a data source's).</summary>
    public async Task<OpenedFile?> OpenNamedAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string name, CancellationToken token = default)
    {
        var found = files.List(project, slug, seen: await VisibleAsync(project, slug, caller, token)).FirstOrDefault(f => f.DataSource is null && f.Storage is null && string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase));
        return found is null ? null : await OpenFileAsync(project, slug, caller, found.Id, token: token);
    }

    /// <summary>Deletes a file: it's hidden, and kept until it's purged.</summary>
    public Task<StoredFileInfo> DeleteAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, CancellationToken token = default)
        => ChangeAsync(project, slug, caller, (catalog, key) => catalog.DeleteAsync(key, user.Id, token), token, id);

    /// <summary>Restores a deleted file.</summary>
    public Task<StoredFileInfo> RestoreAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, CancellationToken token = default)
        => ChangeAsync(project, slug, caller, (catalog, key) => catalog.RestoreAsync(key, user.Id, token), token, id);

    /// <summary>Replaces a file's tags.</summary>
    public Task<StoredFileInfo> SetTagsAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, IEnumerable<string> tags, CancellationToken token = default)
        => ChangeAsync(project, slug, caller, (catalog, key) => catalog.SetTagsAsync(key, tags, user.Id, token), token, id);

    /// <summary>
    /// A record's files (File-Storage-Plan S5 step 4): those its File properties name and those
    /// linked to it without one, each with what it's linked as. Deleted files aren't listed.
    /// </summary>
    public async Task<IReadOnlyList<LinkedFile>> RecordFilesAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, string model, string record,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(record))
            throw new GearsException(GearsError.Validation, "Name the record: its model and its id.");
        var catalog = await RecordsAsync(project, slug, caller, token);
        var links = await Run(() => catalog.LinksOfRecordAsync(model.Trim(), record.Trim(), token));
        var users = files.Users();
        List<LinkedFile> linked = [];
        foreach (var link in links)
            if (await catalog.GetFileAsync(link.FileId, token) is { IsDeleted: false } file)
                linked.Add(new LinkedFile(ProjectFiles.Describe(file, users), string.IsNullOrEmpty(link.Property) ? null : link.Property,
                    ProjectFiles.Utc(link.LinkedAt), link.LinkedBy is { } by && users.TryGetValue(by, out var name) ? name : link.LinkedBy));
        return [.. linked.OrderBy(l => l.File.FileName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Links a file to a record, without a File property (or as one, by its name).</summary>
    public async Task<LinkedFile> LinkAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, string model, string record, string? property,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var catalog = await RecordsAsync(project, slug, caller, token);
        var key = FileKey(id);
        var file = await Run(() => catalog.GetFileAsync(key, token)) ?? throw NoFile();
        var link = await Run(() => catalog.LinkAsync(key, model?.Trim() ?? "", record?.Trim() ?? "", string.IsNullOrWhiteSpace(property) ? null : property.Trim(),
            user.Id, token));
        var users = files.Users();
        return new LinkedFile(ProjectFiles.Describe((await catalog.GetFileAsync(key, token))!, users), link.Property, ProjectFiles.Utc(link.LinkedAt),
            users.TryGetValue(user.Id, out var name) ? name : user.Email);
    }

    /// <summary>Takes a file's link to a record off; false when there was none.</summary>
    public async Task<bool> UnlinkAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, string model, string record, string? property,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var catalog = await RecordsAsync(project, slug, caller, token);
        var key = FileKey(id);
        return await Run(() => catalog.UnlinkAsync(key, model?.Trim() ?? "", record?.Trim() ?? "", string.IsNullOrWhiteSpace(property) ? null : property.Trim(),
            user.Id, token));
    }

    /// <summary>Purges a deleted file: its content (in its storage too) and its record are removed for good.</summary>
    /// <exception cref="GearsException">The file isn't deleted first (<see cref="GearsError.Conflict"/>), or its storage refuses (read-only).</exception>
    public async Task PurgeAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller? caller, string id, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        var key = FileKey(id);
        var record = await Run(() => opened.Catalog.GetFileAsync(key, token)) ?? throw NoFile();
        if (!record.IsDeleted)
            throw new GearsException(GearsError.Conflict, $"Delete {record.FileName} before purging it.");
        Reachable(opened, record);
        await Run(async () =>
        {
            await opened.Catalog.PurgeAsync(key, user.Id, token);
            return 0;
        });
    }

    private async Task<StoredFileInfo> ChangeAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, Func<FileCatalog, Key, Task<IStorageRecord>> change,
        CancellationToken token, string id)
    {
        licenses.EnsureWritable();
        var opened = await OpenAsync(project, slug, write: true, token, caller);
        var key = FileKey(id);
        _ = await Run(() => opened.Catalog.GetFileAsync(key, token)) ?? throw NoFile();
        var changed = await Run(() => change(opened.Catalog, key));
        return ProjectFiles.Describe((FileRecord)changed, files.Users());
    }

    /// <summary>A file whose storage the server can't open here can't be read or purged here.</summary>
    private static void Reachable(EnvironmentCatalog opened, FileRecord record)
    {
        if (!string.IsNullOrEmpty(record.Storage) && opened.Unavailable.TryGetValue(record.Storage, out var why))
            throw new GearsException(GearsError.Validation, why);
        if (!string.IsNullOrEmpty(record.Storage) && !opened.Storages.ContainsKey(record.Storage))
            throw new GearsException(GearsError.Validation, $"{record.FileName} is in the storage {record.Storage}, which this environment no longer has.");
    }

    private static void CheckSize(EnvironmentCatalog opened, string? storage, string name, long? length)
    {
        if (length is not { } bytes)
            return;
        if (storage is null && bytes > MaxAppFilesBytes)
            throw new GearsException(GearsError.Validation, $"{name} is larger than App files' {MaxAppFilesBytes / 1024 / 1024} MB a file: keep it in a storage.");
        if (storage is not null && opened.Storages[storage].MaxUploadMb is { } mb && bytes > mb * 1024L * 1024)
            throw new GearsException(GearsError.Validation, $"{name} is larger than {storage}'s {mb:N0} MB.");
    }

    private static string CheckName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "").Trim());
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new GearsException(GearsError.Validation, "The file needs a name.");
        return name;
    }

    private static UploadView View(UploadSession session)
        => new(session.Id.ToString(), session.FileName, session.Length, session.Received, session.MinimumPartSize,
            string.IsNullOrEmpty(session.Storage) ? null : session.Storage, ProjectFiles.Utc(session.ExpiresAt) ?? session.ExpiresAt,
            string.IsNullOrWhiteSpace(session.FileType) ? null : session.FileType);

    private static Key FileKey(string id) => TryKey(id) ?? throw NoFile();

    private static Key SessionKey(string id) => TryKey(id) ?? throw new GearsException(GearsError.NotFound, "There's no such upload: it was finished, cancelled or given up.");

    internal static Key? TryKey(string id)
    {
        try
        {
            return new Key(id);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The folder an upload goes into (null for the storage's top).</summary>
    private static Key? FolderKey(string? folder)
        => string.IsNullOrWhiteSpace(folder) ? null : TryKey(folder) ?? throw new GearsException(GearsError.NotFound, "There's no such folder.");

    internal static GearsException NoFile() => new(GearsError.NotFound, "There's no such file.");

    /// <summary>Runs a catalog call, its errors as Gears errors.</summary>
    internal static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (FileRuleException e)
        {
            throw new GearsException(e.Refusal == FileRuleRefusal.Conflict ? GearsError.Conflict : GearsError.Forbidden, e.Message);
        }
        catch (RecordNotFoundException)
        {
            throw NoFile();
        }
        catch (FileMissingException e)
        {
            throw new GearsException(GearsError.Gone, e.Message);
        }
        catch (FileStorageException e)
        {
            throw new GearsException(GearsError.Validation, e.Message);
        }
    }
}
