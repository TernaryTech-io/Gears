using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;

namespace Ternary.Gears.Pipelines.Data;

/// <summary>A file in the environment's File Storage: its id, name, size, when it came, and the External Data Source it's the file of.</summary>
public sealed record GearsFile(string Id, string FileName, long Size, DateTime? UploadedAt, string? DataSource);

/// <summary>
/// The environment's File Storage, as the Data Source node reads it: an External Data Source's
/// file (each environment uploads its own), or a file by name.
/// </summary>
public interface IGearsFiles
{
    /// <summary>The data source's file in this environment: the newest one marked as its, not deleted. Null when there's none.</summary>
    GearsFile? DataSourceFile(string source);

    /// <summary>The newest file named <paramref name="name"/> (case aside), not deleted. Null when there's none.</summary>
    GearsFile? Named(string name);

    /// <summary>The file's content, from its start. The caller disposes it.</summary>
    Stream Open(GearsFile file);
}

/// <summary>
/// <see cref="IGearsFiles"/> over the Project Database's file store, which Ternary.Data keeps
/// beside the project's category (the Studio's Files and the app read the same store).
/// </summary>
public sealed class FileStoreFiles(IServiceProvider services, Type category, DataSourceProvider provider) : IGearsFiles
{
    /// <summary>The metadata naming the External Data Source a file belongs to (as Gears writes it).</summary>
    public const string DataSourceMetadata = "gears.dataSource";

    private readonly Lazy<DataSourceConfiguration> _config = new(() => ITernaryData.GetDynamicConfiguraton(category, provider));

    public GearsFile? DataSourceFile(string source)
        => List().Where(f => string.Equals(f.DataSource, source, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();

    public GearsFile? Named(string name)
        => List().Where(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.UploadedAt).FirstOrDefault();

    public Stream Open(GearsFile file)
    {
        using var store = Store();
        var downloaded = store.Download(new Key(file.Id));
        var content = new MemoryStream();
        if (downloaded.Stream is { } stream)
        {
            if (stream.CanSeek)
                stream.Position = 0;
            stream.CopyTo(content);
            stream.Dispose();
        }
        content.Position = 0;
        return content;
    }

    private List<GearsFile> List()
    {
        using var store = Store();
        return [.. store.ListFiles(includeDeleted: false).Where(r => !r.IsDeleted)
            .Select(r => new GearsFile(r.Id.ToString(), r.FileName, r.Size, r.UploadedAt,
                r.Metadata.TryGetValue(DataSourceMetadata, out var source) ? source : null))];
    }

    /// <summary>Opens the file store, for the environment's catalog (<see cref="DefinedStorages"/>). The caller disposes it.</summary>
    public IFileStore OpenStore() => Store();

    private IFileStore Store()
    {
        var config = _config.Value;
        if (config.FileStorageType is null)
            throw new InvalidOperationException($"{provider} has no file store.");
        return ((IDataSourceFactory)services.GetRequiredService(config.FactoryType)).OpenFileStore(config.FileStorageType);
    }
}
