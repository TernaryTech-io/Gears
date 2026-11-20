using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Hosting;

/// <summary>A node package kept in the project's <c>.gears/nodes</c>, at the head of Development.</summary>
/// <param name="Id">The package id.</param>
/// <param name="Version">Its version; null when the file can't be read.</param>
/// <param name="Bytes">The file's size.</param>
/// <param name="CoreVersion">The Ternary.Gears.Core version it was built against.</param>
/// <param name="NodeTypes">Its node types' keys, from the catalog last described (empty before that).</param>
/// <param name="Problem">Why the Worker can't use it, when it can't.</param>
public sealed record NodePackageInfo(string Id, string? Version, long Bytes, string? CoreVersion, IReadOnlyList<string> NodeTypes, string? Problem = null);

/// <summary>
/// The node packages a project's pipelines use (decision 29): pushed with <c>gears nodes push</c>,
/// kept in its git under <c>.gears/nodes</c>, and promoted with the commit. A push is kept only
/// once the Worker builds with it and lists its node types.
/// </summary>
public sealed class ProjectNodePackages(ProjectWorkspace workspace, BuildQueue queue, NodeCatalogs catalogs, EnvironmentService environments, LicenseService licenses)
{
    /// <summary>The packages at the head of Development, with the node types the last description gave each.</summary>
    public async Task<IReadOnlyList<NodePackageInfo>> ListAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return [];
        var folder = Path.Combine(workspace.Root(project), NodePackageFile.Folder);
        if (!Directory.Exists(folder))
            return [];
        var catalog = catalogs.Get(project, await workspace.HeadAsync(project, token)) ?? catalogs.Latest(project);
        List<NodePackageInfo> packages = [];
        foreach (var file in Directory.EnumerateFiles(folder, "*.nupkg").Order(StringComparer.OrdinalIgnoreCase))
        {
            var bytes = await File.ReadAllBytesAsync(file, token);
            try
            {
                var package = NodePackageFile.Read(bytes, project.RootNamespace);
                var names = package.AssemblyNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
                packages.Add(new NodePackageInfo(package.Id, package.Version, bytes.Length, package.CoreVersion,
                    [.. (catalog?.NodeTypes ?? []).Where(t => t.Assembly is { } a && names.Contains(a)).Select(t => t.Key)]));
            }
            catch (GearsException ex)
            {
                packages.Add(new NodePackageInfo(Path.GetFileNameWithoutExtension(file), null, bytes.Length, null, [], ex.Message));
            }
        }
        return packages;
    }

    /// <summary>
    /// Starts a run that keeps <paramref name="bytes"/> in <c>.gears/nodes</c> (replacing the
    /// package's earlier version), builds the Worker with it, and commits it to Development once
    /// the Worker lists its node types. When the build or the listing fails, nothing is kept.
    /// </summary>
    /// <exception cref="GearsException">It isn't a node package the Worker can use, the project has no repository, or a build is running.</exception>
    public async Task<(BuildRun Run, NodePackage Package)> PushAsync(GearsProject project, GearsUser user, byte[] bytes)
    {
        licenses.EnsureWritable();
        var package = NodePackageFile.Read(bytes, project.RootNamespace);
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var projectLock = await queue.LockAsync(project);
        try
        {
            var run = queue.Start(project, user, $"Push the node package {package.Id} {package.Version}", projectLock, async context =>
            {
                var folder = Path.Combine(workspace.Root(project), NodePackageFile.Folder);
                Directory.CreateDirectory(folder);
                string? replaced = null;
                foreach (var existing in Directory.EnumerateFiles(folder, "*.nupkg")
                    .Where(f => Path.GetFileNameWithoutExtension(f).Equals(package.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    try { replaced = NodePackageFile.Read(await File.ReadAllBytesAsync(existing, context.Token), project.RootNamespace).Version; }
                    catch (GearsException) { replaced = "an unreadable copy"; }
                    File.Delete(existing);
                }
                await File.WriteAllBytesAsync(Path.Combine(folder, NodePackageFile.FileName(package.Id)), bytes, context.Token);
                context.Log(replaced is null ? $"Adding {package.Id} {package.Version}." : $"Replacing {package.Id} {replaced} with {package.Version}.");

                return await BuildAndCommitAsync(project, user, context, $"Push the node package {package.Id} {package.Version}", catalog =>
                {
                    var names = package.AssemblyNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var types = catalog.NodeTypes.Where(t => t.Assembly is { } a && names.Contains(a)).Select(t => t.Key).ToList();
                    if (types.Count == 0)
                        return $"{package.Id} has no node types: no public class in it has [NodeType] and derives from Node<> or SetNode<>.";
                    context.Log($"  {package.Id}'s node types: {string.Join(", ", types)}.");
                    return null;
                });
            });
            return (run, package);
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts a run that removes a package from <c>.gears/nodes</c>, builds the Worker without
    /// it, and commits that. Pipelines that use its node types show the problem afterwards.
    /// </summary>
    /// <exception cref="GearsException">There's no such package, or a build is running.</exception>
    public async Task<BuildRun> RemoveAsync(GearsProject project, GearsUser user, string id)
    {
        licenses.EnsureWritable();
        var folder = Path.Combine(workspace.Root(project), NodePackageFile.Folder);
        var files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.nupkg").Where(f => Path.GetFileNameWithoutExtension(f).Equals(id, StringComparison.OrdinalIgnoreCase)).ToList()
            : [];
        if (files.Count == 0)
            throw new GearsException(GearsError.NotFound, $"The project has no node package {id}.");
        var projectLock = await queue.LockAsync(project);
        try
        {
            return queue.Start(project, user, $"Remove the node package {id}", projectLock, async context =>
            {
                foreach (var file in files)
                    File.Delete(file);
                context.Log($"Removing {id}.");
                return await BuildAndCommitAsync(project, user, context, $"Remove the node package {id}", _ => null);
            });
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Builds and describes the Worker for the working copy's change, then commits it and keeps its
    /// catalog; or, when the build, the listing or <paramref name="check"/> fails, puts the working
    /// copy back as it was.
    /// </summary>
    private async Task<BuildOutcome> BuildAndCommitAsync(GearsProject project, GearsUser user, BuildContext context, string message, Func<NodeCatalog, string?> check)
    {
        var head = await workspace.HeadAsync(project, context.Token);
        async Task<BuildOutcome> Undo(string why)
        {
            context.Log(why);
            context.Log("Nothing was kept.");
            await workspace.ResetAsync(project, null, context.Token);
            return new BuildOutcome(BuildStatus.Failed);
        }

        NodeCatalog catalog;
        string json;
        try
        {
            context.Log("Building the Worker.");
            var (build, folder, packages) = await workspace.BuildGeneratedWorkerAsync(project, EnvironmentSlug.Development, workspace.Root(project), context.Log, context.Token);
            foreach (var problem in packages.Problems)
                context.Log($"  {problem}");
            if (!build.Succeeded)
                return await Undo("The Worker didn't build.");
            (catalog, json) = await catalogs.TryDescribeGeneratedAsync(project, folder, context.Token);
        }
        catch (GearsException ex)
        {
            return await Undo(ex.Message);
        }
        if (check(catalog) is { } problemWithIt)
            return await Undo(problemWithIt);

        var commit = await workspace.CommitAsync(project, user, message, null, context.Token);
        // Like the Worker's settings, a package needs no database change: Development has it at once.
        if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
            environments.MarkApplied(project, EnvironmentSlug.Development, commit);
        catalog = await catalogs.KeepAsync(project, commit, json, context.Token);
        context.Log($"  Node types: {string.Join(", ", NodeCatalogs.WithStandard(catalog).Where(t => !t.Standard).Select(t => t.Key).DefaultIfEmpty("none of the project's own"))}.");
        return NodeCatalogs.Report(catalog, context.Log) ? new BuildOutcome(BuildStatus.Warning, commit) : new BuildOutcome(BuildStatus.Succeeded, commit);
    }
}
