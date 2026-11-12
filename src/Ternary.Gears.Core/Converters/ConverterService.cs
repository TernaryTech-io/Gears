using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Converters;

/// <summary>The project's Converters at a commit.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the project has a repository.</param>
/// <param name="Converters">The Converters, in their order.</param>
public sealed record ConvertersState(string? Commit, IReadOnlyList<ConverterDefinition> Converters);

/// <summary>A save: the Converters as they are now, or what's wrong with those given (nothing saved).</summary>
public sealed record ConvertersSave(ConvertersState State, IReadOnlyList<ConverterIssue> Issues);

/// <summary>
/// The Converters' storage (<see cref="ConverterSettings"/>, <c>.gears/converters.json</c>). Like
/// the API Builder's settings, a save commits to Development without a build, and environments
/// get it when promoted.
/// </summary>
public sealed class ConverterService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses)
{
    /// <summary>The Converters at the head of Development; none before the project has a repository.</summary>
    public async Task<ConvertersState> GetAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new ConvertersState(null, []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return new ConvertersState(await workspace.HeadAsync(project, token), ConverterSettings.Read(workspace.Root(project)).Converters);
    }

    /// <summary>Saves <paramref name="converters"/> as the project's Converters, in that order.</summary>
    /// <exception cref="GearsException">The project has no repository yet (<see cref="GearsError.Conflict"/>).</exception>
    public async Task<ConvertersSave> SaveAsync(GearsProject project, GearsUser user, IReadOnlyList<ConverterDefinition> converters, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var next = ConverterSettings.Normalize(new ConvertersFile { Converters = [.. converters] });
        var issues = ConverterSettings.Validate(next);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var head = await workspace.HeadAsync(project, token);
            var current = ConverterSettings.Read(root);
            if (issues.Count > 0)
                return new ConvertersSave(new ConvertersState(head, current.Converters), issues);
            var lines = ConverterSettings.Describe(current, next);
            if (lines.Count == 0)
                return new ConvertersSave(new ConvertersState(head, current.Converters), []);
            ConverterSettings.Write(root, next);
            var title = lines.Count == 1 ? $"Converters: {lines[0]}" : "Save the Converters";
            var message = lines.Count == 1 ? title : $"{title}\n\n{string.Join("\n", lines.Select(l => $"- {l}"))}";
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Like the App Builder's files, these need no build or database change.
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return new ConvertersSave(new ConvertersState(commit, next.Converters), []);
        }
    }
}
