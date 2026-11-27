using System.ComponentModel.DataAnnotations;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Expressions;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The Gather node's settings.</summary>
public sealed class GatherSettings
{
    [Display(Name = "Into", Description = "The value the items' values are gathered into, as a list; items when it's empty.")]
    public string? Into { get; set; }

    [Display(Name = "Most items", Description = "The most items it gathers: a run with more fails them, rather than hold too much at once.")]
    public int Limit { get; set; } = GatherNode.DefaultLimit;
}

/// <summary>
/// Rules &amp; Routing: waits for every item of the run to reach it (nothing before it still
/// queued or running), then sends one item on, holding the others' values as a list
/// (<c>items</c>) and how many (<c>count</c>), File-Storage-Plan S8 step 3. The items it gathered
/// end here. It holds values only (files go by their ids), and fails a run with more than Most
/// items. Items that arrive later (from a review) are gathered as a set of their own.
/// </summary>
[NodeType("Gather", Key = "Gather", Category = "Flow", Kind = NodeKind.Flow, Gather = NodeGather.Run, ChangesShape = true,
    Description = "Waits for the run's items and sends one on, with all their values as a list.")]
public sealed class GatherNode : SetNode<GatherSettings>
{
    /// <summary>The most items gathered when the setting gives none.</summary>
    public const int DefaultLimit = 10_000;

    /// <summary>Where the values go when the setting names nowhere.</summary>
    public const string DefaultInto = "items";

    public override Task RunAsync(SetContext context)
    {
        var limit = Settings.Limit > 0 ? Settings.Limit : DefaultLimit;
        if (context.Items.Count > limit)
        {
            foreach (var item in context.Items)
                item.Result = NodeResult.Failure($"{context.Items.Count:N0} items reached it, more than Most items ({limit:N0}).");
            return Task.CompletedTask;
        }
        var into = string.IsNullOrWhiteSpace(Settings.Into) ? DefaultInto : Settings.Into.Trim();
        var values = new JsonArray([.. context.Items.Select(i => (JsonNode?)i.State.Values.DeepClone())]);
        context.Emit(WorkState.Of(new JsonObject { [into] = values, ["count"] = context.Items.Count }), [.. context.Items]);
        foreach (var item in context.Items)
            item.Result = NodeResult.Skip($"Gathered with {context.Items.Count - 1:N0} other{(context.Items.Count == 2 ? "" : "s")}.");
        return Task.CompletedTask;
    }
}

/// <summary>What Zip puts in its archive.</summary>
public enum ZipFrom
{
    /// <summary>A storage's folder, and (with Subfolders) the folders in it.</summary>
    Folder,
    /// <summary>The files a Gather gathered: each value's <c>file.id</c>.</summary>
    Items
}

/// <summary>The Zip node's settings.</summary>
public sealed class ZipSettings
{
    [Display(Name = "From", Description = "A folder's files, or the files a Gather gathered (each one's file.id).")]
    public ZipFrom From { get; set; } = ZipFrom.Folder;

    [Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "From a folder: its storage (App files for the Project Database's own).")]
    public string? Storage { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Folder", Description = "From a folder: the folder, from its storage's top (/Reports/2026); the whole storage when it's empty.")]
    public string? Folder { get; set; }

    [Display(Name = "Subfolders", Description = "From a folder: the folders in it too, kept as folders in the archive.")]
    public bool Subfolders { get; set; } = true;

    [Display(Name = "Items", Description = "From gathered items: the value holding them; items (Gather's) when it's empty.")]
    public string? Items { get; set; }

    [Picks(SettingPicks.Storage)]
    [Display(Name = "Save to storage", Description = "Where the archive goes (App files for the Project Database's own); the folder's own storage, or App files, when it's empty.")]
    public string? TargetStorage { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Save to folder", Description = "The folder there, made when it isn't there; the top when it's empty.")]
    public string? TargetFolder { get; set; }

    [Required, Picks(SettingPicks.Template)]
    [Display(Name = "Name", Description = "The archive's name, text or {{ }} (reports-{{ now }}.zip); .zip is added when it's missing.")]
    public string? Name { get; set; }

    [Display(Name = "Largest (MB)", Description = "The most the files may come to, before they're compressed.")]
    public int MaxMb { get; set; } = ZipItems.DefaultMaxMb;
}

/// <summary>What Zip and Unzip share: limits, and the temporary files archives are made and read in (ZIP seeks to write and read its index).</summary>
public static class ZipItems
{
    /// <summary>The most an archive's files may come to, in MB, when the setting gives none.</summary>
    public const int DefaultMaxMb = 2048;

    /// <summary>The most entries Unzip takes from one archive, when the setting gives none.</summary>
    public const int DefaultMaxEntries = 10_000;

    /// <summary>A temporary file, deleted when it's closed.</summary>
    internal static FileStream Temporary()
        => new(Path.Combine(Path.GetTempPath(), $"gears-zip-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    /// <summary>A name in an archive made unique among those taken: report.pdf, report (2).pdf…</summary>
    internal static string Unique(string name, HashSet<string> taken)
    {
        if (taken.Add(name))
            return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var n = 2; ; n++)
            if (taken.Add($"{stem} ({n}){extension}"))
                return $"{stem} ({n}){extension}";
    }
}

/// <summary>
/// Storage: zips files into one <c>.zip</c> in a folder of a storage (File-Storage-Plan S8 step 3):
/// a folder's files (and its subfolders', as folders in the archive), or the files a Gather
/// gathered. The content is streamed into a temporary file, then stored like an upload. Writes
/// <c>zip</c> (the archive, as <c>file</c> is) into the item.
/// </summary>
[NodeType("Zip", Key = "Zip", Category = "Storage", Kind = NodeKind.Core,
    Description = "Zips a folder's files, or the files a Gather gathered, into one .zip in a storage.")]
public sealed class ZipNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<ZipSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (opened, problem) = await StorageItems.OpenAsync(storages, null, context);
        if (opened is null)
            return Failure(problem!);
        var catalog = opened.Catalog;
        string? name, targetFolder, folder;
        try
        {
            name = FileItems.Text(Settings.Name, context);
            targetFolder = FileItems.Text(Settings.TargetFolder, context);
            folder = FileItems.Text(Settings.Folder, context);
        }
        catch (ExpressionException e)
        {
            return Failure($"A setting doesn't read: {e.Message}");
        }
        if (name is null)
            return Failure("Give the archive a name.");
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            name += ".zip";
        var source = FileItems.CatalogName(Settings.Storage);
        var target = string.IsNullOrWhiteSpace(Settings.TargetStorage) ? (Settings.From == ZipFrom.Folder ? source : "") : FileItems.CatalogName(Settings.TargetStorage);

        // What goes in: each file, and its name in the archive.
        List<(FileRecord File, string Entry)> files = [];
        try
        {
            if (Settings.From == ZipFrom.Folder)
            {
                var start = await FileItems.FolderAsync(catalog, source, folder, false, null, context.Cancellation);
                var queue = new Queue<(Key? Id, string Prefix)>([(start?.Id, "")]);
                while (queue.Count > 0)
                {
                    var (id, prefix) = queue.Dequeue();
                    var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    string? cursor = null;
                    do
                    {
                        var page = await catalog.ListAsync(source, id, false, cursor, IStorageProvider.MaxPageSize, context.Cancellation);
                        foreach (var item in page.Items)
                            if (item.Folder is { } sub)
                            {
                                if (Settings.Subfolders)
                                    queue.Enqueue((sub.Id, prefix + sub.Name + "/"));
                            }
                            else if (item.File is { } file)
                                files.Add((file, prefix + ZipItems.Unique(file.FileName, taken)));
                        cursor = page.Cursor;
                    }
                    while (cursor != null);
                }
            }
            else
            {
                var at = string.IsNullOrWhiteSpace(Settings.Items) ? GatherNode.DefaultInto : Settings.Items.Trim();
                if (ValuePaths.Get(context.State.Values, at) is not JsonArray gathered)
                    return Failure($"The item has no list in {at}: put a Gather before Zip, or zip a folder.");
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var value in gathered)
                {
                    var id = (value?["file"]?["id"] ?? value?["id"]) is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
                    if (id is null)
                        continue;
                    var file = await catalog.GetFileAsync(new Key(id), context.Cancellation)
                        ?? throw new GearsException(GearsError.NotFound, $"There's no file {id} in this environment.");
                    files.Add((file, ZipItems.Unique(file.FileName, taken)));
                }
            }
        }
        catch (Exception e) when (e is GearsException or FileStorageException or FormatException or ArgumentException)
        {
            return Failure(e.Message);
        }
        if (files.Count == 0)
            return Failure("There are no files to zip.");
        var bytes = files.Sum(f => f.File.Size);
        var max = (long)(Settings.MaxMb > 0 ? Settings.MaxMb : ZipItems.DefaultMaxMb) * 1024 * 1024;
        if (bytes > max)
            return Failure($"The {files.Count:N0} files come to {bytes / 1024 / 1024:N0} MB, more than Largest ({max / 1024 / 1024:N0} MB).");
        var shown = FileItems.ShownName(target) + (targetFolder is null ? "" : "/" + string.Join('/', FileItems.Parts(targetFolder))) + "/" + name;
        if (options?.DryRun == true)
            return Success(OrganizeItems.NotDone($"zips {files.Count:N0} files into {shown}"));

        var by = StorageItems.By(context);
        try
        {
            await using var archive = ZipItems.Temporary();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (file, entryName) in files)
                {
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    if ((file.ExternalModifiedAt ?? file.UploadedAt) is { } modified && modified.Year >= 1980)
                        entry.LastWriteTime = DateTime.SpecifyKind(modified, DateTimeKind.Utc);
                    var content = await catalog.OpenAsync(file.Id, null, by, context.Cancellation);
                    await using (content.Content)
                    await using (var into = entry.Open())
                        await content.Content.CopyToAsync(into, context.Cancellation);
                }
            archive.Position = 0;
            var saveIn = await FileItems.FolderAsync(catalog, target, targetFolder, true, by, context.Cancellation);
            var saved = await catalog.UploadAsync(new FileUpload
            {
                Storage = target, FolderId = saveIn?.Id, FileName = name, Content = archive, Length = archive.Length, MimeType = "application/zip", By = by
            }, context.Cancellation);
            context.State.Set("zip", FileItems.Write(saved, await FileItems.PathOfAsync(catalog, saved.ParentFolderId, context.Cancellation)));
            return Success($"{files.Count:N0} file{(files.Count == 1 ? "" : "s")} zipped into {shown} ({saved.Size / 1024.0:N0} KB).");
        }
        catch (Exception e) when (e is GearsException or FileStorageException or FileRuleException or InvalidDataException or IOException)
        {
            return Failure(e.Message);
        }
    }
}

/// <summary>The Unzip node's settings.</summary>
public sealed class UnzipSettings
{
    [Display(Name = "File", Description = OrganizeItems.FileHelp)]
    public string? File { get; set; }

    [Picks(SettingPicks.Storage)]
    [Display(Name = "Storage", Description = "Where its files go (App files for the Project Database's own); the archive's own storage when it's empty.")]
    public string? Storage { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Folder", Description = "The folder they go in, made when it isn't there; beside the archive, named after it, when it's empty.")]
    public string? Folder { get; set; }

    [Display(Name = "Most files", Description = "The most files an archive may hold.")]
    public int MaxEntries { get; set; } = ZipItems.DefaultMaxEntries;

    [Display(Name = "Largest (MB)", Description = "The most its files may come to once they're unzipped.")]
    public int MaxMb { get; set; } = ZipItems.DefaultMaxMb;
}

/// <summary>
/// Storage: unzips the item's <c>.zip</c> into a folder (File-Storage-Plan S8 step 3), its own
/// folders made as folders. Every entry's name is checked first: one that would leave the folder
/// (<c>../</c>, a root or a drive) fails the archive, and so does one with more files or more
/// bytes than the limits (against zip bombs, counted as the bytes arrive, not as the archive
/// says). Each new file is sent out of Files as an item of its own, with <c>file</c>.
/// </summary>
[NodeType("Unzip", Key = "Unzip", Category = "Storage", Kind = NodeKind.Core,
    Description = "Unzips the item's .zip into a folder: an item per file, out of Files.")]
[Outputs(FilesOutput)]
public sealed class UnzipNode(IGearsStorages? storages = null, NodeRunOptions? options = null) : Node<UnzipSettings>
{
    /// <summary>The output each new file's item leaves by.</summary>
    public const string FilesOutput = "Files";

    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var (catalog, key, file, problem) = await OrganizeItems.OpenAsync(storages, Settings.File, context);
        if (catalog is null)
            return Failure(problem!);
        await FileItems.RefreshAsync(context, catalog, file!, Settings.File);
        string? folderPath;
        try
        {
            folderPath = FileItems.Text(Settings.Folder, context);
        }
        catch (ExpressionException e)
        {
            return Failure($"The folder doesn't read: {e.Message}");
        }
        var target = string.IsNullOrWhiteSpace(Settings.Storage) ? file!.Storage?.Trim() ?? "" : FileItems.CatalogName(Settings.Storage);
        if (folderPath is null)
        {
            var beside = string.Equals(target, file!.Storage?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)
                ? await FileItems.PathOfAsync(catalog, file.ParentFolderId, context.Cancellation) : null;
            folderPath = (beside ?? "") + "/" + Path.GetFileNameWithoutExtension(file.FileName);
        }
        var maxEntries = Settings.MaxEntries > 0 ? Settings.MaxEntries : ZipItems.DefaultMaxEntries;
        var maxBytes = (long)(Settings.MaxMb > 0 ? Settings.MaxMb : ZipItems.DefaultMaxMb) * 1024 * 1024;
        var by = StorageItems.By(context);

        await using var copy = ZipItems.Temporary();
        try
        {
            var content = await catalog.OpenAsync(key!, null, by, context.Cancellation);
            await using (content.Content)
                await content.Content.CopyToAsync(copy, context.Cancellation);
            copy.Position = 0;
            using var zip = new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: true);

            // Every entry is checked before anything is written.
            var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
            if (entries.Count > maxEntries)
                return Failure($"{file!.FileName} holds {entries.Count:N0} files, more than Most files ({maxEntries:N0}).");
            if (entries.Sum(e => e.Length) > maxBytes)
                return Failure($"{file!.FileName}'s files come to more than Largest ({maxBytes / 1024 / 1024:N0} MB) unzipped.");
            List<(ZipArchiveEntry Entry, string[] Parts)> planned = [];
            foreach (var entry in entries)
            {
                var full = entry.FullName.Replace('\\', '/');
                var parts = full.Split('/');
                if (full.StartsWith('/') || parts.Any(p => p is "" or "." or "..") || full.Contains(':'))
                    return Failure($"{file!.FileName} has an entry that would leave its folder ({entry.FullName}), so nothing was unzipped.");
                planned.Add((entry, parts));
            }
            var shown = FileItems.ShownName(target) + "/" + string.Join('/', FileItems.Parts(folderPath));
            if (options?.DryRun == true)
                return Success(OrganizeItems.NotDone($"unzips {planned.Count:N0} files from {file!.FileName} into {shown}"));

            var root = "/" + string.Join('/', FileItems.Parts(folderPath));
            var folders = new Dictionary<string, FolderRecord?>(StringComparer.OrdinalIgnoreCase);
            var left = maxBytes;
            var made = 0;
            foreach (var (entry, parts) in planned)
            {
                var path = parts.Length == 1 ? root : root + "/" + string.Join('/', parts[..^1]);
                if (!folders.TryGetValue(path, out var into))
                    folders[path] = into = await FileItems.FolderAsync(catalog, target, path, true, by, context.Cancellation);
                await using var read = new CappedStream(entry.Open(), left, file!.FileName, maxBytes);
                var saved = await catalog.UploadAsync(new FileUpload
                {
                    Storage = target, FolderId = into?.Id, FileName = parts[^1], Content = read, Length = entry.Length, By = by
                }, context.Cancellation);
                left -= read.BytesRead;
                made++;
                context.Emit(WorkState.Of(new JsonObject { ["file"] = FileItems.Write(saved, path) }), FilesOutput);
            }
            context.State.Set("unzipped", new JsonObject { ["files"] = made, ["folder"] = root, ["storage"] = FileItems.ShownName(target) });
            return Success($"{made:N0} file{(made == 1 ? "" : "s")} unzipped from {file!.FileName} into {shown}.");
        }
        catch (InvalidDataException e)
        {
            return Failure($"{file!.FileName} isn't a ZIP archive that can be read: {e.Message}");
        }
        catch (Exception e) when (e is GearsException or FileStorageException or FileRuleException or IOException)
        {
            return Failure(e.Message);
        }
    }

    /// <summary>An entry's content, refused once more arrives than the archive has left (its sizes can lie).</summary>
    private sealed class CappedStream(Stream inner, long left, string archive, long max) : Stream
    {
        public long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Count(await inner.ReadAsync(buffer, cancellationToken));

        private int Count(int read)
        {
            BytesRead += read;
            if (BytesRead > left)
                throw new IOException($"{archive}'s files come to more than Largest ({max / 1024 / 1024:N0} MB) unzipped.");
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
