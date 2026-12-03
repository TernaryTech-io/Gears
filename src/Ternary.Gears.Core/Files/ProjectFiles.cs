using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>A file in an environment's file store, as the Studio lists it (without its content).</summary>
/// <param name="Id">The file record's id.</param>
/// <param name="FileName">Its name, with its extension.</param>
/// <param name="MimeType">Its MIME type.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="Status">Attached, orphaned, deleted, or none of these.</param>
/// <param name="UploadedAt">When its content was uploaded (UTC), when known.</param>
/// <param name="UploadedBy">Who uploaded it: a Gears user's name, or the id the uploader gave.</param>
/// <param name="DeletedAt">When it was deleted (UTC).</param>
/// <param name="DeletedBy">Who deleted it.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="DataSource">The external data source it's the file of, when it's one.</param>
/// <param name="System">Gears' own metadata (keys starting <c>gears.</c>), shown read-only.</param>
/// <param name="Storage">The storage its content is in (<c>.gears/storage.json</c>); null for App files, the Project Database's own.</param>
public sealed record StoredFileInfo(string Id, string FileName, string MimeType, long Size, StorageStatus Status,
    DateTime? UploadedAt, string? UploadedBy, DateTime? DeletedAt, string? DeletedBy, IReadOnlyList<string> Tags,
    string? DataSource, IReadOnlyDictionary<string, string> System, string? Storage = null)
{
    /// <summary>What a scan read from the file's storage and content (its <c>source.*</c> metadata, without the prefix): read-only in Gears.</summary>
    public IReadOnlyDictionary<string, string>? Source { get; init; }

    /// <summary>Where it is in its storage (<c>/Invoices/march.pdf</c>); null when its storage keeps no paths.</summary>
    public string? Path { get; init; }

    /// <summary>Its file type (a file type model's name); null when it's Unclassified.</summary>
    public string? FileType { get; init; }
}

/// <summary>Files and bytes for one kind of file, or one month.</summary>
public sealed record FileTotal(string Label, int Files, long Bytes);

/// <summary>How much an environment's file store holds, for the Database Storage page.</summary>
/// <param name="Available">Whether the file store could be read; false before the environment's database exists.</param>
/// <param name="Message">Why it couldn't be read.</param>
/// <param name="Files">Files shown (not deleted).</param>
/// <param name="Bytes">Their size.</param>
/// <param name="DataSourceFiles">Of those, the external data sources' files.</param>
/// <param name="DataSourceBytes">Their size.</param>
/// <param name="OrphanedFiles">Files no longer attached to any record.</param>
/// <param name="OrphanedBytes">Their size.</param>
/// <param name="DeletedFiles">Deleted files, kept until they're purged.</param>
/// <param name="DeletedBytes">Their size.</param>
/// <param name="ByType">Files shown, by MIME type, largest first.</param>
/// <param name="ByMonth">Files shown, by the month they were uploaded, oldest first.</param>
/// <param name="Largest">The largest files shown.</param>
public sealed record FileStorageTotals(bool Available, string? Message, int Files, long Bytes, int DataSourceFiles, long DataSourceBytes,
    int OrphanedFiles, long OrphanedBytes, int DeletedFiles, long DeletedBytes,
    IReadOnlyList<FileTotal> ByType, IReadOnlyList<FileTotal> ByMonth, IReadOnlyList<StoredFileInfo> Largest);

/// <summary>A downloaded file.</summary>
public sealed record FileDownload(StoredFileInfo Info, Stream Content);

/// <summary>
/// An environment's Project Database file store, opened by Gears directly with Ternary.Data's own
/// file store for the project's provider: no app or build is needed, since
/// <see cref="FileRecord"/> is a Ternary.Data type. Lists, uploads, downloads, deletes (hides),
/// restores, purges and tags files.
/// </summary>
/// <remarks>
/// Reads don't create anything: before an environment's database exists, its file store reads as
/// unavailable. The first write creates the file store's tables (and the database, when missing).
/// Each store is brought up to date once per Gears run (<see cref="IDataSourceBuilder.UpdateTables"/>),
/// so stores made before <see cref="FileRecord"/> gained columns get them.
/// </remarks>
public sealed class ProjectFiles(EnvironmentService environments, LicenseService licenses, IDataSourceProvider<IGearsRecord, Key> db, ILoggerFactory loggers) : IDisposable
{
    /// <summary>The metadata key naming the external data source a stored file belongs to.</summary>
    public const string DataSourceMetadata = Pipelines.Data.FileStoreFiles.DataSourceMetadata;

    /// <summary>The prefix of Gears' own metadata keys.</summary>
    public const string SystemPrefix = "gears.";

    /// <summary>The largest file accepted.</summary>
    public const long MaxBytes = 100L * 1024 * 1024;

    private readonly ConcurrentDictionary<(DataSourceProvider, string), Lazy<Store>> _stores = new();

    /// <summary>
    /// Makes the environment's file store tables, or brings them up to date (the catalog's, from
    /// File-Storage-Plan S1, on an older store), before its app starts: the app's files routes use
    /// them, and the app doesn't change tables itself. Returns why it couldn't, or <see langword="null"/>.
    /// </summary>
    public string? Prepare(GearsProject project, EnvironmentSlug slug)
    {
        try
        {
            using (OpenStore(project, slug, write: true)) { }
            TypeDataSourceFiles(project, slug);
            return null;
        }
        catch (GearsException e)
        {
            return e.Message;
        }
    }

    /// <summary>The environment's files, without their content.</summary>
    /// <param name="project">The project.</param>
    /// <param name="slug">The environment.</param>
    /// <param name="deleted">Only deleted files (true), or only the others (false).</param>
    /// <param name="seen">The files the caller may see (File-Storage-Plan S6b step 4); every file for none.</param>
    /// <exception cref="GearsException">The file store couldn't be read.</exception>
    public IReadOnlyList<StoredFileInfo> List(GearsProject project, EnvironmentSlug slug, bool deleted = false, FileVisibility? seen = null)
    {
        var records = Seen(Read(project, slug, out var problem), seen);
        if (problem is not null)
            throw new GearsException(GearsError.Validation, problem);
        var users = Users();
        return [.. records.Where(r => r.IsDeleted == deleted).OrderByDescending(r => r.UploadedAt).Select(r => Describe(r, users))];
    }

    /// <summary>How much the environment's file store holds. Unavailable (not an error) before its database exists.</summary>
    public FileStorageTotals Totals(GearsProject project, EnvironmentSlug slug, FileVisibility? seen = null)
    {
        var records = Seen(Read(project, slug, out var problem), seen);
        if (problem is not null)
            return new(false, problem, 0, 0, 0, 0, 0, 0, 0, 0, [], [], []);
        var users = Users();
        var shown = records.Where(r => !r.IsDeleted).ToList();
        var deleted = records.Where(r => r.IsDeleted).ToList();
        var sources = shown.Where(r => r.Metadata.ContainsKey(DataSourceMetadata)).ToList();
        var orphaned = shown.Where(r => r.Status.HasFlag(StorageStatus.Orphaned)).ToList();
        return new(true, null, shown.Count, shown.Sum(r => r.Size), sources.Count, sources.Sum(r => r.Size),
            orphaned.Count, orphaned.Sum(r => r.Size), deleted.Count, deleted.Sum(r => r.Size),
            [.. shown.GroupBy(r => string.IsNullOrWhiteSpace(r.MimeType) ? "unknown" : r.MimeType)
                .Select(g => new FileTotal(g.Key, g.Count(), g.Sum(r => r.Size))).OrderByDescending(t => t.Bytes)],
            [.. shown.Where(r => r.UploadedAt is not null).GroupBy(r => Utc(r.UploadedAt)!.Value.ToString("yyyy-MM"))
                .Select(g => new FileTotal(g.Key, g.Count(), g.Sum(r => r.Size))).OrderBy(t => t.Label, StringComparer.Ordinal)],
            [.. shown.OrderByDescending(r => r.Size).Take(10).Select(r => Describe(r, users))]);
    }

    /// <summary>Uploads a file to the environment's file store.</summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who uploads it.</param>
    /// <param name="slug">The environment.</param>
    /// <param name="fileName">Its name.</param>
    /// <param name="content">Its content.</param>
    /// <param name="tags">Its tags.</param>
    /// <param name="metadata">Gears' own metadata to give it (keys starting <c>gears.</c>).</param>
    /// <param name="arrives">Whether it starts File arrived (through the catalog's outbox); an older file moved into the file store doesn't.</param>
    /// <exception cref="GearsException">The name or file isn't acceptable, or the file store couldn't be written.</exception>
    public StoredFileInfo Upload(GearsProject project, GearsUser user, EnvironmentSlug slug, string fileName, byte[] content,
        IEnumerable<string>? tags = null, IReadOnlyDictionary<string, string>? metadata = null, bool arrives = true)
    {
        licenses.EnsureWritable();
        fileName = Path.GetFileName((fileName ?? "").Trim());
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new GearsException(GearsError.Validation, "The file needs a name.");
        if (content.Length == 0)
            throw new GearsException(GearsError.Validation, $"{fileName} is empty.");
        if (content.Length > MaxBytes)
            throw new GearsException(GearsError.Validation, $"{fileName} is larger than {MaxBytes / 1024 / 1024} MB.");
        if (arrives)
        {
            // Through the catalog, so its Uploaded event waits in the outbox for File arrived.
            using var upload = new MemoryStream(content, writable: false);
            var catalog = new FileCatalog(() => OpenStore(project, slug, write: true), []);
            var uploaded = catalog.UploadAsync(new FileUpload
            {
                FileName = fileName, Content = upload, Length = content.Length, Tags = tags, Metadata = metadata, By = user.Id,
                FileType = TypeOf(metadata)
            }).GetAwaiter().GetResult();
            return Describe(uploaded, Users());
        }
        return Write(project, slug, store =>
        {
            using var stream = new MemoryStream(content, writable: false);
            var record = FileRecord.FromStream(stream, fileName);
            record.UploadedBy = user.Id;
            record.Tags = new StorageTags(tags ?? []);
            record.FileType = TypeOf(metadata);
            foreach (var (key, value) in metadata ?? new Dictionary<string, string>())
                record.Metadata[key] = value;
            return Describe(store.Upload(record), Users());
        });
    }

    /// <summary>Only the files <paramref name="seen"/> lets the caller see, by their type.</summary>
    private static List<FileRecord> Seen(List<FileRecord> records, FileVisibility? seen)
        => seen is null || seen.IsAll && seen.Unclassified ? records
            : [.. records.Where(r => seen.Sees(string.IsNullOrWhiteSpace(r.FileType) ? null : r.FileType.Trim()))];

    /// <summary>A file's type from Gears' metadata: an external data source's file is a <see cref="FileCategories.DataSourceFile"/>; others are Unclassified.</summary>
    private static string? TypeOf(IReadOnlyDictionary<string, string>? metadata)
        => metadata?.ContainsKey(DataSourceMetadata) == true ? FileCategories.DataSourceFile : null;

    /// <summary>
    /// Gives the external data sources' files uploaded before File Categories (File-Storage-Plan
    /// S6b step 2) their system type, once per environment while the server runs. Nothing happens
    /// before the environment's file store exists; it's tried again then.
    /// </summary>
    public void TypeDataSourceFiles(GearsProject project, EnvironmentSlug slug)
    {
        if (_typed.ContainsKey((project.Id.ToString(), slug)))
            return;
        var records = Read(project, slug, out var problem);
        if (problem is not null)
            return;
        var untyped = records.Where(r => string.IsNullOrWhiteSpace(r.FileType) && r.Metadata.ContainsKey(DataSourceMetadata)).ToList();
        if (untyped.Count > 0)
        {
            var catalog = new FileCatalog(() => OpenStore(project, slug, write: true), []);
            try
            {
                foreach (var record in untyped)
                    catalog.SetFileTypeAsync(record.Id, FileCategories.DataSourceFile, null).GetAwaiter().GetResult();
            }
            catch (TernaryDataException)
            {
                // Tried again next time.
                return;
            }
        }
        _typed[(project.Id.ToString(), slug)] = true;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, EnvironmentSlug), bool> _typed = new();

    /// <summary>Downloads a file (deleted ones too, from the Recycle Bin).</summary>
    /// <exception cref="GearsException">There's no such file.</exception>
    public FileDownload Download(GearsProject project, EnvironmentSlug slug, string id)
    {
        using var store = Open(project, slug, write: false);
        var record = Fetch(store, id);
        var downloaded = store.Download(record.Id);
        return new(Describe(downloaded, Users()), downloaded.Stream ?? new MemoryStream());
    }

    /// <summary>
    /// The newest file named <paramref name="name"/> (case aside), for a page that shows it by
    /// name: not deleted, and not an External Data Source's. <see langword="null"/> when there's none.
    /// </summary>
    /// <exception cref="GearsException">The file store couldn't be read.</exception>
    public FileDownload? DownloadByName(GearsProject project, EnvironmentSlug slug, string name)
    {
        var found = List(project, slug).FirstOrDefault(f => f.DataSource is null && string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase));
        return found is null ? null : Download(project, slug, found.Id);
    }

    /// <summary>Deletes a file: it's hidden, and kept until it's purged.</summary>
    public StoredFileInfo Delete(GearsProject project, GearsUser user, EnvironmentSlug slug, string id)
        => Write(project, slug, store => Describe(store.HideFile(Fetch(store, id).Id, user.Id), Users()));

    /// <summary>Restores a deleted file.</summary>
    public StoredFileInfo Restore(GearsProject project, EnvironmentSlug slug, string id)
        => Write(project, slug, store => Describe(store.RestoreFile(Fetch(store, id).Id), Users()));

    /// <summary>Purges a deleted file: its content and record are removed for good.</summary>
    /// <exception cref="GearsException">The file isn't deleted first (<see cref="GearsError.Conflict"/>).</exception>
    public void Purge(GearsProject project, EnvironmentSlug slug, string id)
        => Write(project, slug, store =>
        {
            var record = Fetch(store, id);
            if (!record.IsDeleted)
                throw new GearsException(GearsError.Conflict, $"Delete {record.FileName} before purging it.");
            store.DeleteFile(record.Id);
            return 0;
        });

    /// <summary>Replaces a file's tags.</summary>
    public StoredFileInfo SetTags(GearsProject project, EnvironmentSlug slug, string id, IEnumerable<string> tags)
        => Write(project, slug, store => Describe(store.SetTags(Fetch(store, id).Id, tags), Users()));

    /// <summary>Every tag used in the environment, for suggestions.</summary>
    public IReadOnlyList<string> Tags(GearsProject project, EnvironmentSlug slug, FileVisibility? seen = null)
        => [.. Seen(Read(project, slug, out _), seen).Where(r => !r.IsDeleted).SelectMany(r => r.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The environment's file records with their content, for keeping them across a recreate of its
    /// database: written to <paramref name="folder"/>, then returned. Empty when the store can't be read.
    /// </summary>
    internal IReadOnlyList<(FileRecord Record, string Path)> Keep(GearsProject project, EnvironmentSlug slug, string folder)
    {
        try
        {
            var records = Read(project, slug, out var problem);
            if (problem is not null || records.Count == 0)
                return [];
            Directory.CreateDirectory(folder);
            List<(FileRecord, string)> kept = [];
            using var store = Open(project, slug, write: false);
            foreach (var record in records)
            {
                // A storage's file keeps its content there: only its record is kept.
                if (!string.IsNullOrEmpty(record.Storage))
                {
                    kept.Add((record, ""));
                    continue;
                }
                var downloaded = store.Download(record.Id);
                var path = Path.Combine(folder, $"{kept.Count}-{record.FileName}");
                using (var file = File.Create(path))
                {
                    downloaded.Stream!.Position = 0;
                    downloaded.Stream.CopyTo(file);
                }
                downloaded.Stream.Dispose();
                downloaded.Stream = null;
                kept.Add((downloaded, path));
            }
            return kept;
        }
        finally
        {
            // Pooled connections keep a SQLite file open, and the recreate deletes it.
            if (project.Provider == DataSourceProvider.SqlLite)
                Data.SqlitePools.Release(environments.ConnectionString(project, slug));
        }
    }

    /// <summary>Writes kept files back after a recreate, with their details; they get new ids. Returns how many were written.</summary>
    internal int PutBack(GearsProject project, EnvironmentSlug slug, IReadOnlyList<(FileRecord Record, string Path)> kept)
    {
        Forget(project, slug);
        return Write(project, slug, store =>
        {
            foreach (var (record, path) in kept)
            {
                // A storage's file: its record as it was, its content where it is. It gets a new id,
                // as the others do (Ternary.Data takes a record with an id as one that exists).
                if (path.Length == 0)
                {
                    record.Id = null!;
                    ((IDataSource<IFileStorage, Key>)store).Insert(record);
                    continue;
                }
                var uploadedAt = record.UploadedAt;
                // New content in the Database: the old content's id goes.
                record.ExternalId = null;
                using var content = File.OpenRead(path);
                record.Id = null!;
                record.Stream = content;
                var saved = store.Upload(record);
                // The upload stamps now; the file keeps when it was first uploaded.
                saved.UploadedAt = uploadedAt;
                saved.Stream = null;
                store.SaveFileRecord(saved);
            }
            return kept.Count;
        });
    }

    /// <summary>The environment's file records (deleted ones too), or a problem when the file store can't be read.</summary>
    internal List<FileRecord> Read(GearsProject project, EnvironmentSlug slug, out string? problem)
    {
        problem = null;
        try
        {
            using var store = Open(project, slug, write: false);
            return store.ListFiles(includeDeleted: true);
        }
        catch (GearsException e)
        {
            problem = e.Message;
        }
        catch (Exception e)
        {
            problem = $"The {environments.Info(project, slug).Name} file store couldn't be read: {e.GetBaseException().Message}";
        }
        return [];
    }

    /// <summary>Runs <paramref name="write"/> on the environment's file store, creating its tables first when missing.</summary>
    internal T Write<T>(GearsProject project, EnvironmentSlug slug, Func<IFileStore, T> write)
    {
        using var store = OpenStore(project, slug, write: true);
        return write(store);
    }

    /// <summary>
    /// Opens the environment's file store, for the catalog (<see cref="EnvironmentCatalogs"/>): a
    /// write creates its tables first when missing; a read before its database exists says so.
    /// </summary>
    /// <exception cref="GearsException">It isn't configured, has no database yet, or couldn't be opened.</exception>
    internal IFileStore OpenStore(GearsProject project, EnvironmentSlug slug, bool write)
    {
        IFileStore store;
        try
        {
            store = Open(project, slug, write);
        }
        catch (GearsException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new GearsException(GearsError.Validation, $"The {environments.Info(project, slug).Name} file store couldn't be opened: {e.GetBaseException().Message}");
        }
        return store;
    }

    /// <summary>Opens the environment's file store. Reads don't create it; they bring an existing one up to date.</summary>
    private IFileStore Open(GearsProject project, EnvironmentSlug slug, bool write)
    {
        var info = environments.Info(project, slug);
        var connection = environments.ConnectionString(project, slug)
            ?? throw new GearsException(GearsError.Validation, $"The {info.Name} database isn't configured. An owner can set its connection on the environment's Database page.");
        var store = _stores.GetOrAdd((project.Provider, connection), key => new Lazy<Store>(() => new Store(key.Item1, key.Item2, loggers))).Value;
        // Reading a database that doesn't exist yet would create it (SQLite, LiteDB) or fail.
        if (!write && info.AppliedCommit is null && !store.Updated)
            throw new GearsException(GearsError.Validation, $"{info.Name} has no database yet. {(slug.IsDevelopment ? "Saving a model creates it." : "Promoting to it creates it.")}");
        store.EnsureUpdated();
        return store.Open();
    }

    /// <summary>Forgets that a store was brought up to date (its database was recreated).</summary>
    internal void Forget(GearsProject project, EnvironmentSlug slug)
    {
        if (environments.ConnectionString(project, slug) is { } connection && _stores.TryGetValue((project.Provider, connection), out var store) && store.IsValueCreated)
            store.Value.Updated = false;
    }

    private static FileRecord Fetch(IFileStore store, string id)
    {
        try
        {
            return store.FetchFileRecord(new Key(id));
        }
        catch (Exception)
        {
            throw new GearsException(GearsError.NotFound, "There's no such file.");
        }
    }

    internal Dictionary<string, string> Users()
        => db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => (string)u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Email : u.Name);

    internal static StoredFileInfo Describe(FileRecord r, IReadOnlyDictionary<string, string> users)
    {
        return new(r.Id, r.FileName, r.MimeType, r.Size, r.Status, Utc(r.UploadedAt), Name(r.UploadedBy), Utc(r.DeletedAt), Name(r.DeletedBy), [.. r.Tags],
            r.Metadata.TryGetValue(DataSourceMetadata, out var source) ? source : null,
            r.Metadata.Where(m => m.Key.StartsWith(SystemPrefix, StringComparison.Ordinal)).ToDictionary(),
            string.IsNullOrEmpty(r.Storage) ? null : r.Storage)
        {
            Source = r.Metadata.Any(m => m.Key.StartsWith(FileCatalog.SourcePrefix, StringComparison.Ordinal))
                ? r.Metadata.Where(m => m.Key.StartsWith(FileCatalog.SourcePrefix, StringComparison.Ordinal))
                    .ToDictionary(m => m.Key[FileCatalog.SourcePrefix.Length..], m => m.Value)
                : null,
            Path = r.Path,
            FileType = string.IsNullOrEmpty(r.FileType) ? null : r.FileType
        };

        string? Name(string? id) => id is null ? null : users.TryGetValue(id, out var name) ? name : id;
    }

    /// <summary>Dates as UTC: relational stores read them back without a kind, LiteDB as local time.</summary>
    internal static DateTime? Utc(DateTime? value)
        => value is not { } v ? null : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc);

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var store in _stores.Values.Where(s => s.IsValueCreated))
            store.Value.Dispose();
    }

    /// <summary>One Project Database's file store: its own small service collection, kept for the Gears run.</summary>
    private sealed class Store : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly DataSourceConfiguration _config;
        private readonly Lock _gate = new();

        public bool Updated { get; set; }

        public Store(DataSourceProvider provider, string connection, ILoggerFactory loggers)
        {
            var settings = new DatabaseSettings { Provider = provider, ConnectionString = connection };
            // Gears never deletes a Project Database through its file store.
            settings.Protection.NeverDeleteDatabase = true;
            var services = new ServiceCollection();
            services.AddSingleton(loggers);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            // Ternary.Data registers a file store beside a record interface's data source; Gears'
            // own interface serves, and its data source is never opened on the Project Database.
            var recordInterface = typeof(IGearsRecord);
            _ = provider switch
            {
                DataSourceProvider.PgSql => services.UsePgSqlDataSource(recordInterface, settings),
                DataSourceProvider.MsSql => services.UseMsSqlDataSource(recordInterface, settings),
                DataSourceProvider.MySql => services.UseMySqlDataSource(recordInterface, settings),
                DataSourceProvider.MongoDb => services.UseMongoDbDataSource(recordInterface, settings),
                DataSourceProvider.LiteDb => services.UseLiteDbDataSource(recordInterface, settings),
                DataSourceProvider.SqlLite => services.UseSqlLiteDataSource(recordInterface, settings),
                _ => throw new GearsException(GearsError.Validation, $"Gears can't open a {provider} file store.")
            };
            _config = ITernaryData.GetDynamicConfiguraton(recordInterface, provider);
            if (_config.FileStorageType is null)
                throw new GearsException(GearsError.Validation, $"{provider} has no file store.");
            _services = services.BuildServiceProvider();
        }

        public IFileStore Open()
            => ((IDataSourceFactory)_services.GetRequiredService(_config.FactoryType)).OpenFileStore(_config.FileStorageType!);

        /// <summary>Creates the file store's missing tables and columns, once.</summary>
        public void EnsureUpdated()
        {
            if (Updated)
                return;
            lock (_gate)
            {
                if (Updated || _config.FileStorageBuilder is not { } builderType)
                    return;
                BuildResult result;
                try
                {
                    result = ((IDataSourceBuilder)_services.GetRequiredService(builderType)).UpdateTables();
                }
                catch (NotSupportedException)
                {
                    // Document databases keep files without tables to create.
                    result = BuildResult.NoChanges("");
                }
                if (!result.IsSuccess && result.Status != BuildResultStatus.NotSupported)
                    throw new GearsException(GearsError.Validation, $"The file store couldn't be prepared: {result.Message}");
                Updated = true;
            }
        }

        public void Dispose() => _services.Dispose();
    }
}
