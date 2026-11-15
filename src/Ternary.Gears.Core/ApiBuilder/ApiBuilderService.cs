using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.ApiBuilder;

/// <summary>The API Builder's endpoints at a commit.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the project has a repository.</param>
/// <param name="Endpoints">Every model, with what service and user keys may do with it.</param>
/// <param name="Documentation">Whether the API documentation is published (<c>/docs/{environment}/{stub}</c>), once an environment has this commit.</param>
public sealed record ApiBuilderState(string? Commit, IReadOnlyList<ApiEndpoint> Endpoints, bool Documentation = false);

/// <summary>
/// The API Builder's storage (<see cref="ApiSettings"/>, <c>.gears/api.json</c>). Like the App
/// Builder's files, a save commits to Development without a build, and environments get it when
/// promoted. The models listed are the Model Builder's, at the head of Development.
/// </summary>
public sealed class ApiBuilderService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, ModelService models)
{
    /// <summary>The endpoints at the head of Development; every model at its defaults before the first model save.</summary>
    public async Task<ApiBuilderState> GetAsync(GearsProject project, CancellationToken token = default)
    {
        var document = (await models.ReadAsync(project, token)).Document;
        if (!workspace.Exists(project))
            return new ApiBuilderState(null, ApiSettings.Endpoints(document, new()));
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var settings = ApiSettings.Read(workspace.Root(project));
            return new ApiBuilderState(await workspace.HeadAsync(project, token), ApiSettings.Endpoints(document, settings), settings.DocumentationEnabled);
        }
    }

    /// <summary>Saves the settings of the models in <paramref name="changes"/>; the others keep theirs.</summary>
    /// <exception cref="GearsException">A model isn't the project's, or an external model is given writes (<see cref="GearsError.Validation"/>).</exception>
    public async Task<ApiBuilderState> SaveAsync(GearsProject project, GearsUser user, IReadOnlyList<ApiEndpointSetting> changes, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var document = (await models.ReadAsync(project, token)).Document;
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var head = await workspace.HeadAsync(project, token);
            var current = ApiSettings.Read(root);
            var before = ApiSettings.Endpoints(document, current);
            var next = ApiSettings.Apply(document, current, changes);
            var after = ApiSettings.Endpoints(document, next);
            var lines = ApiSettings.Describe(before, after);
            if (lines.Count == 0)
                return new ApiBuilderState(head, after, current.DocumentationEnabled);
            ApiSettings.Write(root, next);
            var title = lines.Count == 1 ? $"API: {lines[0]}" : "Save the API's endpoints";
            var message = lines.Count == 1 ? title : $"{title}\n\n{string.Join("\n", lines.Select(l => $"- {l}"))}";
            var commit = await CommitAsync(project, user, head, message, token);
            return new ApiBuilderState(commit, after, next.DocumentationEnabled);
        }
    }

    /// <summary>
    /// Publishes the API documentation, or stops publishing it: a commit to <c>.gears/api.json</c>,
    /// so each environment's documentation follows its promotion. Members read it either way.
    /// </summary>
    /// <exception cref="GearsException">The project has no repository yet (<see cref="GearsError.Conflict"/>).</exception>
    public async Task<ApiBuilderState> SetDocumentationAsync(GearsProject project, GearsUser user, bool enabled, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var document = (await models.ReadAsync(project, token)).Document;
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var head = await workspace.HeadAsync(project, token);
            var settings = ApiSettings.Read(root);
            var endpoints = ApiSettings.Endpoints(document, settings);
            if (settings.DocumentationEnabled == enabled)
                return new ApiBuilderState(head, endpoints, enabled);
            settings.Documentation = enabled ? new ApiDocumentationSettings { Enabled = true } : null;
            ApiSettings.Write(root, settings);
            var commit = await CommitAsync(project, user, head, enabled ? "API: publish the documentation" : "API: stop publishing the documentation", token);
            return new ApiBuilderState(commit, endpoints, enabled);
        }
    }

    /// <summary>Commits a change to the settings; Development has it at once when it was at the head.</summary>
    private async Task<string> CommitAsync(GearsProject project, GearsUser user, string head, string message, CancellationToken token)
    {
        var commit = await workspace.CommitAsync(project, user, message, null, token);
        // Like the App Builder's files, these need no build or database change.
        if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
            environments.MarkApplied(project, EnvironmentSlug.Development, commit);
        return commit;
    }
}
