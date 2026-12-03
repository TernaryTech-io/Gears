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
public sealed class NodePackageSources(PackageFeeds feeds, ProjectWorkspace workspace, BuildQueue queue, LicenseService licenses)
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
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            Write(workspace.Root(project), fetched);
            var commit = await workspace.CommitAsync(project, user, $"Add node package {fetched.Package.Id} {fetched.Package.Version} from {fetched.Feed}", null, token);
            return new NodePackageAdded(fetched.Package.Id, fetched.Package.Version, fetched.Feed, commit);
        }
    }
}
