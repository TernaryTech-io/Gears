using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Views;

/// <summary>
/// Removes what the retired View builder left in a project: its views and pages in
/// <c>.gears/views/</c>, and their places in the Application's menu (the Page Builder's pages
/// stay). One commit to Development per project that has them, made when Gears starts; Development
/// stays applied if it was. Environments promoted before keep their commit until the next promotion,
/// but nothing reads views any more.
/// </summary>
public sealed class ViewCleanup(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments,
    IDataSourceProvider<IGearsRecord, Key> db, ILogger<ViewCleanup> logger)
{
    /// <summary>The folder the View builder kept its views in.</summary>
    public const string Folder = ".gears/views";

    /// <summary>The author of the cleanup's commits.</summary>
    private static readonly GearsUser Gears = new() { Name = "Gears", Email = "gears@localhost" };

    /// <summary>Cleans up every project; returns the ones that had views.</summary>
    public async Task<IReadOnlyList<string>> RunAsync(CancellationToken token = default)
    {
        List<string> cleaned = [];
        foreach (var project in db.Find<GearsProject>(q => q.ToList()))
        {
            try
            {
                if (await CleanAsync(project, token))
                    cleaned.Add(project.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Removing the View builder's views from {Project} failed.", project.Name);
            }
        }
        return cleaned;
    }

    /// <summary>Removes the views from one project; false when it had none.</summary>
    public async Task<bool> CleanAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project) || !Directory.Exists(Path.Combine(workspace.Root(project), Folder)))
            return false;
        using (await queue.LockAsync(project, TimeSpan.FromMinutes(1)))
        {
            var root = workspace.Root(project);
            var folder = Path.Combine(root, Folder);
            if (!Directory.Exists(folder))
                return false;
            var before = await workspace.HeadAsync(project, token);
            var views = Directory.EnumerateFiles(folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).ToList();
            Directory.Delete(folder, recursive: true);
            // The menu keeps only the Page Builder's pages.
            var pages = Pages.PageService.Names(root).ToHashSet(StringComparer.Ordinal);
            AppBuilderService.UpdateMenu(root, menu =>
            {
                foreach (var name in views.Where(v => !pages.Contains(v)))
                    AppBuilderRules.RemovePage(menu, name);
            });
            var commit = await workspace.CommitAsync(project, Gears, "Remove the View builder's views and pages", null, token);
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            logger.LogInformation("Removed the View builder's {Count} views and pages from {Project}.", views.Count, project.Name);
            return true;
        }
    }
}
