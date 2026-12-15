using System.Text.Json;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Sharing;

/// <summary>Where a node package in <c>.gears/nodes</c> came from: its id, version and feed (none for one pushed with the CLI).</summary>
public sealed record NodePackageSource(string Id, string Version, string? Feed);

/// <summary><c>.gears/nodes/packages.json</c>: each node package's source.</summary>
public sealed class NodePackageSourcesFile
{
    /// <summary>The packages, by id.</summary>
    public List<NodePackageSource> Packages { get; set; } = [];
}

/// <summary>A node package added from a feed: what it is, the feed, and the commit (the head when it was there already).</summary>
public sealed record NodePackageAdded(string Id, string Version, string Feed, string Commit);

/// <summary>
/// The project's record of which feed each node package came from (Project-Export-Plan step 6,
/// one record for the project, decided 2026-11-27), and adding a package from a feed: fetched,
/// checked, kept in <c>.gears/nodes</c> with its record, as one commit.
/// </summary>
public sealed class NodePackageSources(PackageFeeds feeds, ProjectWorkspace workspace, BuildQueue queue, LicenseService licenses,
    Connectors.InstalledConnectors? installed = null)
{
    /// <summary>The record's file, from the repository's root.</summary>
    public const string Path = NodePackageFile.Folder + "/packages.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The record, from its file's bytes (none: empty).</summary>
    public static NodePackageSourcesFile Parse(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return new();
        try
        {
            return JsonSerializer.Deserialize<NodePackageSourcesFile>(bytes, Json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>Keeps a fetched package in a working copy (<paramref name="root"/>): its file, and its record.</summary>
    public static void Write(string root, FetchedPackage fetched)
    {
        var folder = System.IO.Path.Combine(root, NodePackageFile.Folder.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(System.IO.Path.Combine(folder, NodePackageFile.FileName(fetched.Package.Id)), fetched.Bytes);
        var file = System.IO.Path.Combine(root, Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var record = Parse(File.Exists(file) ? File.ReadAllBytes(file) : null);
        record.Packages.RemoveAll(p => string.Equals(p.Id, fetched.Package.Id, StringComparison.OrdinalIgnoreCase));
        record.Packages.Add(new NodePackageSource(fetched.Package.Id, fetched.Package.Version, fetched.Feed));
        record.Packages.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
        File.WriteAllText(file, JsonSerializer.Serialize(record, Json) + "\n");
    }

    /// <summary>
    /// Adds node package <paramref name="id"/> (at <paramref name="version"/>, or the newest stable)
    /// from <paramref name="feed"/> (or the first feed that has it) to the project, as one commit;
    /// a Worker build lists its node types.
    /// </summary>
    /// <exception cref="GearsException">The project has nothing saved yet, no feed has it, it isn't a node package, or the project is busy.</exception>
    public async Task<NodePackageAdded> AddAsync(GearsProject project, GearsUser user, string id, string? version, string? feed, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, $"{project.Name} has nothing saved yet: save its model first.");
        var fetched = await feeds.FetchAsync(id, version, feed, project.RootNamespace, token);
        return await KeepAsync(project, user, fetched, $"Add node package {fetched.Package.Id} {fetched.Package.Version} from {fetched.Feed}", token);
    }

    /// <summary>
    /// Adds a connector installed for the install (Connectors C5): <paramref name="id"/> at
    /// <paramref name="version"/> (the newest installed when none's given), its installed package
    /// kept in <c>.gears/nodes</c> as one commit. The server then runs it for the project, and the
    /// Worker and app reference it as any kept package; the commit pins the version.
    /// </summary>
    /// <exception cref="GearsException">It isn't installed, the project has nothing saved yet, or it's busy.</exception>
    public async Task<NodePackageAdded> AddInstalledAsync(GearsProject project, GearsUser user, string id, string? version, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, $"{project.Name} has nothing saved yet: save its model first.");
        if (installed is null)
            throw new GearsException(GearsError.NotFound, "This Gears has no installed connectors.");
        var versions = installed.List().Where(c => string.Equals(c.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        var connector = (string.IsNullOrWhiteSpace(version)
                ? versions.FirstOrDefault(c => c.Version == PackageFeeds.Newest([.. versions.Select(v => v.Version)]))
                : versions.FirstOrDefault(c => string.Equals(c.Version, version.Trim(), StringComparison.OrdinalIgnoreCase)))
            ?? throw new GearsException(GearsError.NotFound,
                $"{id}{(string.IsNullOrWhiteSpace(version) ? "" : $" {version}")} isn't installed: an administrator installs connectors in Administration › Connectors.");
        var file = installed.PackageFile(connector.Id, connector.Version);
        if (!File.Exists(file))
            throw new GearsException(GearsError.Conflict, $"{connector.Id} {connector.Version}'s package is gone from the server: an administrator installs it again.");
        var bytes = await File.ReadAllBytesAsync(file, token);
        var fetched = new FetchedPackage(bytes, NodePackageFile.Read(bytes, project.RootNamespace), connector.Feed);
        return await KeepAsync(project, user, fetched, $"Add connector {connector.Id} {connector.Version} (installed from {connector.Feed})", token);
    }

    /// <summary>Keeps a fetched package in the project, as one commit.</summary>
    private async Task<NodePackageAdded> KeepAsync(GearsProject project, GearsUser user, FetchedPackage fetched, string message, CancellationToken token)
    {
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            Write(workspace.Root(project), fetched);
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            return new NodePackageAdded(fetched.Package.Id, fetched.Package.Version, fetched.Feed, commit);
        }
    }
}
