using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>An environment's file for a data source, as the Studio lists it.</summary>
/// <param name="Source">The data source.</param>
/// <param name="FileName">The file's name, as uploaded.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="UploadedAt">When it was uploaded (UTC).</param>
/// <param name="Id">The file's id in the file store.</param>
public sealed record DataSourceFileInfo(string Source, string FileName, long Size, DateTime UploadedAt, string Id);

/// <summary>
/// External data sources' files, per environment, kept in the environment's Project Database file
/// store (<see cref="ProjectFiles"/>) and marked with the data source's name
/// (<see cref="ProjectFiles.DataSourceMetadata"/>). An upload is written straight away, whether or
/// not the data source is saved there yet. A newer upload replaces the older one, which is deleted
/// (hidden, until it's purged).
/// </summary>
/// <remarks>
/// Before 2026-11-04 Gears kept its own copy of each file (under
/// <see cref="WorkspaceOptions.FilesPath"/>, recorded as <see cref="GearsDataSourceFile"/>) and the
/// app wrote it into the file store. A copy left over is moved into the file store the first time
/// the environment's files are read, unless the store already has a file for that data source.
/// </remarks>
public sealed class DataSourceFiles(ProjectFiles files, IOptions<WorkspaceOptions> options, IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>The largest file accepted.</summary>
    public const long MaxBytes = ProjectFiles.MaxBytes;

    /// <summary>The environment's files, by data source. Empty while its file store can't be read.</summary>
    public IReadOnlyList<DataSourceFileInfo> List(GearsProject project, EnvironmentSlug slug)
        => [.. Current(project, slug).OrderBy(f => f.Source, StringComparer.Ordinal)];

    /// <summary>The environment's file for <paramref name="source"/>, or <see langword="null"/> when there's none.</summary>
    public DataSourceFileInfo? Find(GearsProject project, EnvironmentSlug slug, string source)
        => Current(project, slug).FirstOrDefault(f => f.Source == source);

    /// <summary>The file's content.</summary>
    public Stream Open(GearsProject project, EnvironmentSlug slug, DataSourceFileInfo file)
    {
        var content = files.Download(project, slug, file.Id).Content;
        content.Position = 0;
        return content;
    }

    /// <summary>Uploads <paramref name="content"/> as the data source's file in the environment, deleting (hiding) the one it replaces.</summary>
    /// <exception cref="GearsException">The name or the file isn't acceptable, or the file store couldn't be written.</exception>
    public DataSourceFileInfo Store(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, string fileName, byte[] content)
    {
        source = source.Trim();
        if (source.Length == 0)
            throw new GearsException(GearsError.Validation, "Name the data source the file is for.");
        var replaced = Current(project, slug, legacy: false).Where(f => f.Source == source).ToList();
        var stored = files.Upload(project, user, slug, fileName, content, metadata: new Dictionary<string, string> { [ProjectFiles.DataSourceMetadata] = source });
        foreach (var old in replaced)
            files.Delete(project, user, slug, old.Id);
        return new DataSourceFileInfo(source, stored.FileName, stored.Size, stored.UploadedAt ?? DateTime.UtcNow, stored.Id);
    }

    /// <summary>Removes a deleted project's leftover copies (from before files went into the file store).</summary>
    public void DeleteAll(GearsProject project)
    {
        var records = Legacy(project);
        if (records.Count > 0)
            db.Delete<GearsDataSourceFile>(records);
        var folder = Path.GetFullPath(Path.Combine(options.Value.FilesPath, project.Slug));
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    /// <summary>Each data source's newest file that isn't deleted.</summary>
    private List<DataSourceFileInfo> Current(GearsProject project, EnvironmentSlug slug, bool legacy = true)
    {
        if (legacy)
            MoveLegacy(project, slug);
        var records = files.Read(project, slug, out _);
        return [.. records.Where(r => !r.IsDeleted && r.Metadata.ContainsKey(ProjectFiles.DataSourceMetadata))
            .GroupBy(r => r.Metadata[ProjectFiles.DataSourceMetadata])
            .Select(g => g.OrderByDescending(r => r.UploadedAt).First())
            .Select(r => new DataSourceFileInfo(r.Metadata[ProjectFiles.DataSourceMetadata], r.FileName, r.Size,
                ProjectFiles.Utc(r.UploadedAt) ?? DateTime.MinValue, r.Id))];
    }

    /// <summary>Moves the environment's leftover copies into its file store, once it can be written.</summary>
    private void MoveLegacy(GearsProject project, EnvironmentSlug slug)
    {
        var records = Legacy(project).Where(r => r.Environment == slug.Value).ToList();
        if (records.Count == 0)
            return;
        var stored = files.Read(project, slug, out var problem);
        if (problem is not null)
            return;
        foreach (var record in records)
        {
            var folder = Path.GetFullPath(Path.Combine(options.Value.FilesPath, project.Slug, slug.Value, record.Source));
            var path = Path.Combine(folder, record.FileName);
            var present = stored.Any(f => !f.IsDeleted && f.Metadata.TryGetValue(ProjectFiles.DataSourceMetadata, out var s) && s == record.Source);
            if (!present && File.Exists(path))
            {
                var user = db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => u.Id == record.UploadedBy) ?? new GearsUser { Id = record.UploadedBy };
                files.Upload(project, user, slug, record.FileName, File.ReadAllBytes(path),
                    metadata: new Dictionary<string, string> { [ProjectFiles.DataSourceMetadata] = record.Source }, arrives: false);
            }
            db.Delete(record);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private List<GearsDataSourceFile> Legacy(GearsProject project)
        => [.. db.Find<GearsDataSourceFile>(q => q.ToList()).Where(r => r.ProjectId == project.Id)];
}
