using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.ApiDocs;

/// <summary>
/// Keeps each environment's API documentation (<see cref="GearsApiSpec"/>, API documentation plan,
/// step 2): the OpenAPI document of what its Api Keys may do at the commit it has, from that
/// commit's model, External Data Sources and <c>.gears/api.json</c>.
/// <list type="bullet">
/// <item>It's built when an environment moves to a commit (<see cref="EnvironmentService.Applied"/>:
/// a model save, Update database, an API or page save on Development, a promotion), in the
/// background, when the commit publishes it or it was built before.</item>
/// <item>When it's read and missing or out of date, it's built then.</item>
/// <item>A build that fails is logged, and the documentation keeps the last document it had.</item>
/// </list>
/// </summary>
public sealed class ApiDocsService
{
    /// <summary>The reason for a build when an environment moved to a commit.</summary>
    public const string AppliedReason = "applied";

    /// <summary>The reason for a build when the documentation was read missing or out of date.</summary>
    public const string RequestedReason = "requested";

    private readonly IDataSourceProvider<IGearsRecord, Key> _db;
    private readonly ProjectWorkspace _workspace;
    private readonly EnvironmentService _environments;
    private readonly ILogger<ApiDocsService> _logger;
    private readonly ConcurrentDictionary<(Key, string), SemaphoreSlim> _gates = new();
    // What a build failed from, per environment: it isn't tried again until that changes.
    private readonly ConcurrentDictionary<(Key, string), string> _failed = new();

    /// <summary>Creates the service; it builds environments' documentation when they move to a commit.</summary>
    public ApiDocsService(IDataSourceProvider<IGearsRecord, Key> db, ProjectWorkspace workspace, EnvironmentService environments, ILogger<ApiDocsService> logger)
    {
        _db = db;
        _workspace = workspace;
        _environments = environments;
        _logger = logger;
        _environments.Applied += OnApplied;
    }

    /// <summary>
    /// The environment's documentation, built first when it's missing or out of date;
    /// <see langword="null"/> while the environment has no commit (or the project no repository).
    /// </summary>
    /// <exception cref="GearsException">The project has no such environment (<see cref="GearsError.NotFound"/>).</exception>
    public Task<GearsApiSpec?> GetAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
        => RefreshAsync(project, environment, RequestedReason, token);

    /// <summary>
    /// The environment's documentation if it's published (<c>.gears/api.json</c> at its commit);
    /// <see langword="null"/> otherwise, as for an environment that doesn't exist.
    /// </summary>
    public async Task<GearsApiSpec?> GetPublishedAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
        => _environments.Exists(project, environment) && await GetAsync(project, environment, token) is { Published: true } spec ? spec : null;

    /// <summary>Builds the documentation for the commit the environment has, unless it's current; returns what's kept.</summary>
    private async Task<GearsApiSpec?> RefreshAsync(GearsProject project, EnvironmentSlug environment, string reason, CancellationToken token)
    {
        var info = _environments.Info(project, environment);
        if (!_workspace.Exists(project) || info.AppliedCommit is not { } commit)
            return null;
        var version = Version(project, environment, commit);
        // On Development the API Builder's settings are the latest saved, as the API's access is (ApiAccess).
        (ApiSettingsFile Settings, string Stamp)? savedSettings = environment.IsDevelopment ? ApiSettings.ReadSaved(_workspace.Root(project)) : null;
        var source = string.Join('\n', commit, version, project.Name, info.Name, OpenApiBuilder.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            savedSettings?.Stamp ?? "");
        var key = (project.Id, environment.Value);
        var saved = Find(project, environment);
        if (saved?.Source == source || _failed.TryGetValue(key, out var failed) && failed == source)
            return saved;

        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            saved = Find(project, environment);
            if (saved?.Source == source)
                return saved;
            var settings = savedSettings?.Settings ?? await SettingsAtAsync(project, commit, token);
            // On a commit, it's built ahead only for documentation that's published or was read before.
            if (reason == AppliedReason && saved is null && !settings.DocumentationEnabled)
                return null;

            string json;
            try
            {
                json = await BuildAsync(project, environment, info.Name, version, commit, settings, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _failed[key] = source;
                _logger.LogWarning(e, "The API documentation of {Project}'s {Environment} environment couldn't be built at {Commit}: it keeps the last one.",
                    project.Name, environment, commit);
                return saved;
            }
            _failed.TryRemove(key, out _);

            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
            var spec = saved ?? new GearsApiSpec { ProjectId = project.Id, Environment = environment.Value };
            // A document that hasn't changed keeps when it was built.
            if (spec.Hash != hash)
            {
                spec.Json = json;
                spec.Hash = hash;
                spec.BuiltAt = DateTime.UtcNow;
                spec.Reason = reason;
            }
            spec.Commit = commit;
            spec.Release = version;
            spec.Published = settings.DocumentationEnabled;
            spec.Source = source;
            return saved is null ? _db.Insert(spec) : _db.Update(spec);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The OpenAPI document, as JSON, for the environment at <paramref name="commit"/>.</summary>
    private async Task<string> BuildAsync(GearsProject project, EnvironmentSlug environment, string environmentName, string version, string commit,
        ApiSettingsFile settings, CancellationToken token)
    {
        var document = ExternalDataSources.Split(
            Datasets.Split(ModelMapper.Read(await _workspace.ReadSpecAtAsync(project, commit, token), commit), await _workspace.ReadDatasetsAtAsync(project, commit, token)),
            await _workspace.ReadDataSourcesAtAsync(project, commit, token));
        document.Interface = ModelService.BaseInterface(project);
        var built = OpenApiBuilder.Build(new ApiDocsSource(project.Name, environment.Value, environmentName, version, document, ApiSettings.Endpoints(document, settings)));
        return OpenApiBuilder.ToJson(built);
    }

    /// <summary><c>.gears/api.json</c> at <paramref name="commit"/>.</summary>
    private async Task<ApiSettingsFile> SettingsAtAsync(GearsProject project, string commit, CancellationToken token)
        => ApiSettings.Parse(await _workspace.ReadBytesAtAsync(project, commit, ApiSettings.Path, token) is { } bytes ? Encoding.UTF8.GetString(bytes) : null);

    /// <summary>The environment's release (<c>v12</c>), as the Environments page shows it; the commit's first characters before its first.</summary>
    private string Version(GearsProject project, EnvironmentSlug environment, string commit)
        => _environments.Releases(project, environment).FirstOrDefault() is { } release ? $"v{release.Number}" : commit[..Math.Min(7, commit.Length)];

    private GearsApiSpec? Find(GearsProject project, EnvironmentSlug environment)
        => _db.Find<GearsApiSpec>(q => q.ToList()).FirstOrDefault(s => s.ProjectId == project.Id && s.Environment == environment.Value);

    /// <summary>An environment moved to a commit: its documentation is built, after the run that moved it.</summary>
    private void OnApplied(GearsProject project, EnvironmentSlug environment, bool released)
        => _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAsync(project, environment, AppliedReason, CancellationToken.None);
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "The API documentation of {Project}'s {Environment} environment wasn't built.", project.Name, environment);
            }
        });
}
