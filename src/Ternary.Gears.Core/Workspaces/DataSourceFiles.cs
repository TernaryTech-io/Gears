using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>A file for <c>gears-db files</c> to write: the data source, its file's name, and where Gears keeps the copy.</summary>
public sealed record DataSourceFileEntry(string Source, string FileName, string Path);

/// <summary>An environment's file for a data source, as the Studio lists it.</summary>
/// <param name="Source">The data source.</param>
/// <param name="FileName">The file's name, as uploaded.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="UploadedAt">When it was uploaded.</param>
/// <param name="Written">When it was written into the Project Database; <see langword="null"/> while it waits.</param>
public sealed record DataSourceFileInfo(string Source, string FileName, long Size, DateTime UploadedAt, DateTime? Written);

/// <summary>
/// External data sources' files, per environment. An upload is kept by Gears (under
/// <see cref="WorkspaceOptions.FilesPath"/>) and recorded; it's written into the environment's
/// Project Database file store by its app (<see cref="WriteAsync"/>) once the data source is saved
/// there: after a save (Development), a promotion, a recreate, or a run of its own
/// (<see cref="DatabaseService.UploadFileAsync"/>). A newer upload replaces the older one.
/// </summary>
public sealed class DataSourceFiles(ProjectWorkspace workspace, IOptions<WorkspaceOptions> options, IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>The largest file accepted.</summary>
    public const long MaxBytes = 100L * 1024 * 1024;

    /// <summary>The environment's files, by data source.</summary>
    public IReadOnlyList<DataSourceFileInfo> List(GearsProject project, EnvironmentSlug slug)
        => [.. Records(project, slug).OrderBy(r => r.Source).Select(r => new DataSourceFileInfo(r.Source, r.FileName, r.Size, r.UploadedAt, r.WrittenAt))];

    /// <summary>The environment's file for <paramref name="source"/> and where Gears keeps it, or <see langword="null"/> when there's none.</summary>
    public (DataSourceFileInfo Info, string Path)? Find(GearsProject project, EnvironmentSlug slug, string source)
    {
        if (Records(project, slug).FirstOrDefault(r => r.Source == source) is not { } record)
            return null;
        var path = Path.Combine(Folder(project, slug, source), record.FileName);
        return File.Exists(path)
            ? (new DataSourceFileInfo(record.Source, record.FileName, record.Size, record.UploadedAt, record.WrittenAt), path)
            : null;
    }

    /// <summary>Keeps <paramref name="content"/> as the data source's file in the environment, replacing any other; it waits to be written.</summary>
    /// <exception cref="GearsException">The name or the file isn't acceptable (<see cref="GearsError.Validation"/>).</exception>
    public DataSourceFileInfo Store(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, string fileName, byte[] content)
    {
        source = source.Trim();
        fileName = Path.GetFileName(fileName.Trim());
        if (source.Length == 0 || source.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new GearsException(GearsError.Validation, "Name the data source the file is for.");
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new GearsException(GearsError.Validation, "The file needs a name.");
        if (content.Length == 0)
            throw new GearsException(GearsError.Validation, $"{fileName} is empty.");
        if (content.Length > MaxBytes)
            throw new GearsException(GearsError.Validation, $"{fileName} is larger than {MaxBytes / 1024 / 1024} MB.");

        var folder = Folder(project, slug, source);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, fileName), content);

        var record = Records(project, slug).FirstOrDefault(r => r.Source == source);
        if (record is null)
        {
            record = new GearsDataSourceFile { ProjectId = project.Id, Environment = slug.Value, Source = source };
            Fill(record);
            record = db.Insert(record);
        }
        else
        {
            Fill(record);
            db.Update(record);
        }
        return new DataSourceFileInfo(record.Source, record.FileName, record.Size, record.UploadedAt, record.WrittenAt);

        void Fill(GearsDataSourceFile r)
        {
            r.FileName = fileName;
            r.Size = content.Length;
            r.UploadedBy = user.Id;
            r.UploadedAt = DateTime.UtcNow;
            r.WrittenAt = null;
        }
    }

    /// <summary>
    /// Writes the environment's files into its Project Database, through the app built in
    /// <paramref name="folder"/>: those waiting, or all of them (after the database was recreated),
    /// for the data sources saved there. Returns false when one couldn't be written.
    /// </summary>
    public async Task<bool> WriteAsync(GearsProject project, EnvironmentSlug slug, string folder, string connection, BuildContext context, bool all = false)
    {
        var saved = workspace.ReadDataSourcesIn(folder).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var due = Records(project, slug).Where(r => (all || r.WrittenAt is null) && saved.Contains(r.Source)).ToList();
        List<DataSourceFileEntry> entries = [];
        foreach (var record in due)
        {
            var path = Path.Combine(Folder(project, slug, record.Source), record.FileName);
            if (File.Exists(path))
                entries.Add(new DataSourceFileEntry(record.Source, record.FileName, path));
            else
                context.Log($"  {record.Source}: Gears no longer has {record.FileName}; upload it again.");
        }
        if (entries.Count == 0)
            return true;

        context.Log("Writing the data sources' files.");
        var (result, steps) = await workspace.WriteFilesAsync(project, folder, entries, connection, context.Log, context.Token);
        foreach (var step in steps.Where(s => s.Succeeded))
        {
            context.Log($"  {step.Category}: {step.Message}");
            if (due.FirstOrDefault(r => r.Source == step.Category) is { } record)
            {
                record.WrittenAt = DateTime.UtcNow;
                db.Update(record);
            }
        }
        if (result is { Succeeded: false })
        {
            context.Log("  Not every file could be written; upload it again once the problem above is fixed.");
            return false;
        }
        return true;
    }

    /// <summary>Removes a deleted project's files.</summary>
    public void DeleteAll(GearsProject project)
    {
        var records = db.Find<GearsDataSourceFile>(q => q.ToList()).Where(r => r.ProjectId == project.Id).ToList();
        if (records.Count > 0)
            db.Delete<GearsDataSourceFile>(records);
        var folder = Path.GetFullPath(Path.Combine(options.Value.FilesPath, project.Slug));
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private List<GearsDataSourceFile> Records(GearsProject project, EnvironmentSlug slug)
        => [.. db.Find<GearsDataSourceFile>(q => q.ToList()).Where(r => r.ProjectId == project.Id && r.Environment == slug.Value)];

    private string Folder(GearsProject project, EnvironmentSlug slug, string source)
        => Path.GetFullPath(Path.Combine(options.Value.FilesPath, project.Slug, slug.Value, source));
}
