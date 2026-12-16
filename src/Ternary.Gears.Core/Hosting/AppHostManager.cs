using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Hosting;

/// <summary>Where an environment's app stands.</summary>
public enum AppStatus
{
    /// <summary>Not running.</summary>
    Stopped,
    /// <summary>Building and starting.</summary>
    Starting,
    /// <summary>Answering requests through the proxy.</summary>
    Running,
    /// <summary>The start failed, or the app stopped on its own.</summary>
    Failed
}

/// <summary>The processes Gears runs for an environment.</summary>
/// <summary>
/// A part wanted running that a build would restart: what it runs now (its commit), and whether
/// it's running. A Worker's <paramref name="WorkerId"/> says which (Project-Build-Plan step 5).
/// </summary>
public sealed record OutOfDatePart(HostedPart Part, string? Commit, bool Running, string WorkerId = "");

public enum HostedPart
{
    /// <summary>The API host, behind Gears' proxy.</summary>
    Api,
    /// <summary>The Worker, which runs the project's pipelines (when the project has one).</summary>
    Worker
}

/// <summary>A line the app wrote. <paramref name="Id"/>s increase, so a viewer asks for those after the last it has.</summary>
public sealed record AppLogLine(long Id, DateTime Time, bool Error, string Text);

/// <summary>An environment's app, as the Studio shows it.</summary>
/// <param name="Kind">The environment.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Commit">The commit it runs (or was starting).</param>
/// <param name="Started">When it started answering.</param>
/// <param name="Message">Why it failed, if it did.</param>
public sealed record AppInfo(EnvironmentSlug Kind, AppStatus Status, string? Commit, DateTime? Started, string? Message);

/// <summary>Where the proxy sends a running app's requests, and the key the app wants on them.</summary>
public sealed record AppTarget(Uri Address, string Key);

/// <summary>
/// Runs each environment's app (the generated API host) as a child process on a local port
/// (D5). A start is a build run: it checks the environment's commit out (Development runs the
/// working copy), builds it, copies the API host's output under <see cref="WorkspaceOptions.HostsPath"/>
/// and runs the copy, so later builds aren't blocked by the running app. The app only answers
/// requests that carry its host key (<c>GearsHost.cs</c>), which only the proxy adds.
/// </summary>
/// <remarks>
/// Apps that were started stay wanted: when their environment gets a new commit they restart on
/// it, and when Gears restarts they're started again (<see cref="ResumeAsync"/>).
/// </remarks>
public sealed class AppHostManager : IDisposable
{
    /// <summary>The header the app checks (<c>GearsHost.KeyHeader</c> in the template).</summary>
    public const string KeyHeader = "X-Gears-Host-Key";

    private const int LogCapacity = 2000;
    private readonly Files.FileGrantService _grants;
    private static readonly HttpClient Probe = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

    // By part and id: the app's is empty; each of an environment's Workers has its own (step 5).
    private readonly ConcurrentDictionary<(Key Project, EnvironmentSlug Kind, HostedPart Part, string Id), AppHost> _hosts = new();
    private readonly ProjectWorkers _workers;
    private readonly NodeCatalogs _catalogs;
    private readonly ProjectWorkspace _workspace;
    private readonly EnvironmentService _environments;
    private readonly BuildQueue _queue;
    private readonly IDataSourceProvider<IGearsRecord, Key> _db;
    private readonly Vault.ProjectVault _vault;
    private readonly Files.ProjectFiles _files;
    private readonly WorkspaceOptions _options;
    private readonly ILogger<AppHostManager> _logger;
    // For the database resolver, which itself runs Worker commands here: asked for when it's needed, not made with this.
    private readonly IServiceProvider? _services;

    /// <summary>Creates the manager; it restarts wanted apps when their environment is updated.</summary>
    public AppHostManager(ProjectWorkspace workspace, EnvironmentService environments, BuildQueue queue,
        IDataSourceProvider<IGearsRecord, Key> db, Vault.ProjectVault vault, ProjectWorkers workers, NodeCatalogs catalogs, IOptions<WorkspaceOptions> options,
        ILogger<AppHostManager> logger, Files.ProjectFiles files, Files.FileGrantService grants, IServiceProvider? services = null)
    {
        _services = services;
        _files = files;
        _grants = grants;
        _workers = workers;
        _catalogs = catalogs;
        _workspace = workspace;
        _environments = environments;
        _queue = queue;
        _db = db;
        _vault = vault;
        _options = options.Value;
        _logger = logger;
        _environments.Applied += OnApplied;
    }

    /// <summary>The app's (or a Worker's, the main one by default) status.</summary>
    public AppInfo Info(GearsProject project, EnvironmentSlug kind, HostedPart part = HostedPart.Api, string? workerId = null)
        => Find(project, kind, part, workerId)?.Info(kind) ?? new AppInfo(kind, AppStatus.Stopped, null, null, null);

    /// <summary>The app's (or a Worker's) output after line <paramref name="after"/> (the last <c>2000</c> lines are kept).</summary>
    public IReadOnlyList<AppLogLine> Logs(GearsProject project, EnvironmentSlug kind, long after = 0, HostedPart part = HostedPart.Api, string? workerId = null)
        => Find(project, kind, part, workerId)?.Lines(after) ?? [];

    /// <summary>Where to send the app's requests, or <see langword="null"/> when it isn't running.</summary>
    public AppTarget? Target(GearsProject project, EnvironmentSlug kind)
        => Find(project, kind) is { Status: AppStatus.Running, Address: { } address } host ? new AppTarget(address, host.Key) : null;

    /// <summary>Whether the app (or the Worker) is wanted: started and not stopped since.</summary>
    public bool IsWanted(GearsProject project, EnvironmentSlug kind, HostedPart part = HostedPart.Api, string? workerId = null)
        => Wanted(project, kind, part, IdOf(part, workerId)) is not null;

    /// <summary>
    /// Starts (or restarts) the environment's app on its commit, as a build run.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who starts it.</param>
    /// <param name="kind">The environment.</param>
    /// <param name="wait">How long to wait for a running build; by default, refuse when one is running.</param>
    /// <exception cref="GearsException">Nothing is deployed, the database isn't configured, or a build is running.</exception>
    /// <param name="part">The app (by default) or a Worker.</param>
    /// <param name="workerId">Which Worker (the main one by default): one Gears runs (Project-Build-Plan step 5).</param>
    public async Task<BuildRun> StartAsync(GearsProject project, GearsUser user, EnvironmentSlug kind, TimeSpan? wait = null, HostedPart part = HostedPart.Api,
        string? workerId = null)
    {
        var id = IdOf(part, workerId);
        if (part == HostedPart.Worker && !_workers.HasWorker(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var info = _environments.Info(project, kind);
        if (info.AppliedCommit is null)
            throw new GearsException(GearsError.Conflict, kind == EnvironmentSlug.Development
                ? "Save the model first: Development runs once its database has been updated."
                : $"{Name(project, kind)} has nothing deployed yet. Promote to it first.");
        _ = _environments.ConnectionString(project, kind)
            ?? throw new GearsException(GearsError.Validation, $"The {Name(project, kind)} database isn't configured. An owner can set its connection on the environment's Overview.");
        var projectLock = await _queue.LockAsync(project, wait);
        try
        {
            return _queue.Start(project, user, $"Start the {Name(project, kind)} {What(part, id)}", projectLock,
                context => RunAsync(project, user, kind, info.AppliedCommit, context, part, id));
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>Stops the app; it stays stopped (also across Gears restarts) until it's started again.</summary>
    /// <exception cref="GearsException">A build is running for the project.</exception>
    public async Task StopAsync(GearsProject project, EnvironmentSlug kind, HostedPart part = HostedPart.Api, string? workerId = null)
    {
        using var _ = await _queue.LockAsync(project);
        var id = IdOf(part, workerId);
        Forget(project, kind, part, id);
        Find(project, kind, part, id)?.Kill("Stopped.");
    }

    /// <summary>
    /// Stops the app for a moment, from inside a run that holds the project's lock: it stays
    /// wanted, so the next applied commit starts it again.
    /// </summary>
    public void Pause(GearsProject project, EnvironmentSlug kind, string reason)
    {
        // The Workers write to the database too.
        foreach (var (part, id) in Instances(project, kind))
            Find(project, kind, part, id)?.Kill(reason);
    }

    /// <summary>Stops a deleted project's apps and removes their files.</summary>
    public void Remove(GearsProject project)
    {
        foreach (var key in _hosts.Keys.Where(k => k.Item1 == project.Id).ToList())
            if (_hosts.TryRemove(key, out var host))
                host.Kill("The project was deleted.");
        TryDelete(Path.GetFullPath(Path.Combine(_options.HostsPath, project.Slug)));
    }

    /// <summary>
    /// Ends the apps a Gears that didn't stop cleanly left running (<see cref="AppProcessRecord"/>).
    /// Run it once, as Gears starts, before <see cref="ResumeAsync"/>.
    /// </summary>
    /// <returns>How many it ended.</returns>
    public int EndLeftovers()
    {
        var ended = AppProcessRecord.EndLeftovers(Path.GetFullPath(_options.HostsPath));
        foreach (var app in ended)
            _logger.LogWarning("Ended an app left running by an earlier Gears: {App}", app);
        return ended.Count;
    }

    /// <summary>Starts the apps that were running when Gears last stopped.</summary>
    public async Task ResumeAsync(CancellationToken token = default)
    {
        var projects = _db.Find<GearsProject>(q => q.ToList()).ToList();
        var users = _db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => u.Id.ToString());
        foreach (var project in projects)
            foreach (var kind in _environments.List(project).Select(e => e.Slug))
                foreach (var (part, id) in Instances(project, kind))
                {
                    if (token.IsCancellationRequested || Wanted(project, kind, part, id) is not { } userId || !users.TryGetValue(userId, out var user))
                        continue;
                    try
                    {
                        await StartAsync(project, user, kind, TimeSpan.FromMinutes(10), part, id);
                    }
                    catch (GearsException ex)
                    {
                        _logger.LogWarning("The {Environment} {Part} of {Project} wasn't started again: {Reason}", kind, What(part, id), project.Slug, ex.Message);
                    }
                }
    }

    /// <summary>Stops every app (Gears is shutting down); wanted apps start again with Gears.</summary>
    public void Dispose()
    {
        _environments.Applied -= OnApplied;
        foreach (var host in _hosts.Values)
            host.Kill("Gears stopped.");
    }

    /// <summary>
    /// Stops the environment's running parts for a build, from inside a run that holds the
    /// project's lock (Project-Build-Plan step 3). They stay wanted: the build's release starts
    /// them on the new commit, and <see cref="RestoreAsync"/> starts their previous version again
    /// when there's none. Returns the parts it stopped.
    /// </summary>
    public IReadOnlyList<(HostedPart Part, string Id)> StopForBuild(GearsProject project, EnvironmentSlug kind, Action<string> log)
    {
        List<(HostedPart, string)> stopped = [];
        foreach (var (part, id) in Instances(project, kind))
        {
            if (Find(project, kind, part, id) is not { Status: AppStatus.Running } host || Wanted(project, kind, part, id) is null)
                continue;
            host.Held = true;
            host.Kill("Stopped for a build.");
            log($"Stopped the {Name(project, kind)} {What(part, id)} ({Short(host.Commit)}) for the build.");
            stopped.Add((part, id));
        }
        return stopped;
    }

    /// <summary>
    /// Starts the previous version of the parts <see cref="StopForBuild"/> stopped, when the build
    /// didn't bring a new one (it failed, or the database wasn't updated): the copy each ran, as it
    /// was, without building. From inside the run that holds the project's lock.
    /// </summary>
    public async Task RestoreAsync(GearsProject project, EnvironmentSlug kind, IReadOnlyList<(HostedPart Part, string Id)> parts, BuildContext context, string why)
    {
        foreach (var (part, id) in parts)
        {
            if (Find(project, kind, part, id) is not { Held: true } host || host.Status is AppStatus.Running or AppStatus.Starting)
                continue;
            host.Held = false;
            await StartPreviousAsync(project, kind, part, id, host, host.LastGood, context, why);
        }
    }

    // The copy that ran last, started again as it was; false when there's none to start.
    private async Task<bool> StartPreviousAsync(GearsProject project, EnvironmentSlug kind, HostedPart part, string id, AppHost host, (string Dll, string Commit)? previous,
        BuildContext context, string why)
    {
        if (previous is not { } last || !File.Exists(last.Dll))
        {
            context.Log($"The {Name(project, kind)} {What(part, id)} stays stopped: there's no previous version to start again.");
            return false;
        }
        context.Log($"Starting the previous version of the {Name(project, kind)} {What(part, id)} ({Short(last.Commit)}) again.");
        host.Begin(last.Commit);
        host.Commit = last.Commit;
        try
        {
            if (await LaunchAsync(project, kind, part, id, host, last.Dll, last.Commit, context, user: null) is { } problem)
            {
                host.Fail(context, $"The previous version didn't start either: {problem}");
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Fail(context, $"The previous version didn't start either: {ex.Message}");
            return false;
        }
        host.Note($"Running the previous version ({Short(last.Commit)}): {why}");
        context.Log($"  The {Name(project, kind)} {What(part, id)} runs its previous version.");
        return true;
    }

    private async Task<BuildOutcome> RunAsync(GearsProject project, GearsUser user, EnvironmentSlug kind, string applied, BuildContext context,
        HostedPart part, string id)
    {
        var host = _hosts.GetOrAdd((project.Id, kind, part, id), _ => new AppHost());
        // What ran, to start again if this one doesn't (Project-Build-Plan step 3): only when it was
        // running, or stopped for a build.
        var previous = host.Status == AppStatus.Running || host.Held ? host.LastGood : null;
        host.Held = false;
        host.Kill(null);
        host.Begin(applied);
        var outcome = await BuildAndLaunchAsync(project, user, kind, applied, context, part, id, host);
        if (outcome.Status == BuildStatus.Failed && previous is not null && !context.Token.IsCancellationRequested)
            await StartPreviousAsync(project, kind, part, id, host, previous, context, $"{Short(applied)} didn't start.");
        return outcome;
    }

    private async Task<BuildOutcome> BuildAndLaunchAsync(GearsProject project, GearsUser user, EnvironmentSlug kind, string applied, BuildContext context,
        HostedPart part, string id, AppHost host)
    {
        try
        {
            string folder;
            string commit;
            // Built with the newest Ternary.Data in the package feed, so a fix there reaches the app
            // when it starts: committed on Development (as Update database does), in the checkout
            // only elsewhere, so their commit stays as promoted.
            if (kind == EnvironmentSlug.Development)
            {
                folder = _workspace.Root(project);
                // The Gears files are written against the packages, so they move together: a newer
                // Ternary.Gears.Core in the feed with an older GearsWork.cs doesn't compile.
                var refreshed = _workspace.RefreshInfrastructure(project, log: context.Log);
                if (refreshed)
                    context.Log("Updated the Gears files (GearsDb.cs, GearsHost.cs, the Worker's, the vault) to the current template.");
                if (_workspace.UpdatePackages(project) is { } packages)
                {
                    context.Log(packages);
                    refreshed = true;
                }
                if (refreshed)
                    await _workspace.CommitAsync(project, user, "Update the Gears files and Ternary.Data to the current versions", context.Log, context.Token);
                commit = await _workspace.HeadAsync(project, context.Token);
            }
            else
            {
                context.Log($"Checking out {Short(applied)} for {Name(project, kind)}.");
                folder = await _workspace.CheckoutAsync(project, kind, applied, context.Log, context.Token);
                // Its Gears files, as they go with the packages (uncommitted, in the checkout only).
                if (_workspace.RefreshInfrastructure(project, folder))
                    context.Log("Updated the checkout's Gears files to the current template.");
                if (_workspace.UpdatePackages(project, folder) is { } packages)
                    context.Log(packages);
                commit = applied;
            }
            host.Commit = commit;

            // The app builds in the checkout; the Worker is the one Gears generates for it (decision 30).
            var api = Path.Combine(folder, "src", $"{project.RootNamespace}.{part}");
            if (part == HostedPart.Api && !File.Exists(Path.Combine(api, "GearsHost.cs")))
                return host.Fail(context, kind == EnvironmentSlug.Development
                    ? "This project is older than app hosting. Run Update database on Development (it adds GearsHost.cs), then start the app."
                    : $"This commit is older than app hosting. Run Update database on Development (it adds GearsHost.cs), then promote it to {Name(project, kind)}.");

            string? workerFolder = null;
            if (part == HostedPart.Worker)
            {
                context.Log("Building the Worker.");
                var (build, generated, packages) = await _workspace.BuildWorkerAsync(project, kind, folder, context.Log, context.Token);
                foreach (var unusable in packages.Problems)
                    context.Log($"  {unusable}");
                if (!build.Succeeded)
                    return host.Fail(context, "The Worker didn't build.");
                workerFolder = generated;
                api = Path.GetDirectoryName(GeneratedWorker.ProjectFile(generated, project.RootNamespace))!;
            }
            else
            {
                context.Log("Building.");
                if (!(await _workspace.BuildApiAsync(project, folder, context.Log, context.Token)).Succeeded)
                    return host.Fail(context, "The build failed.");
            }
            var dll = $"{project.RootNamespace}.{part}.dll";
            var output = new DirectoryInfo(Path.Combine(api, "bin")).EnumerateFiles(dll, SearchOption.AllDirectories)
                .Where(f => f.Directory?.Name is not ("ref" or "refint"))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (output is null)
                return host.Fail(context, $"The build didn't produce {dll}.");

            if (workerFolder is not null)
            {
                // What it was built with, for the Studio and for runs; a pipeline with errors doesn't run.
                var catalog = await _catalogs.DescribeGeneratedAsync(project, workerFolder, commit, context.Token);
                context.Log($"  Node types: {(catalog.NodeTypes.Count == 0 ? "none yet" : string.Join(", ", catalog.NodeTypes.Select(t => t.Key)))}.");
                if (NodeCatalogs.Report(catalog, context.Log))
                    context.Log("  The pipelines above have errors, so the Worker doesn't run them.");
            }

            var hosts = HostsFolder(project, kind, part, id);
            var copy = Path.Combine(hosts, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            CopyFolder(output.Directory!.FullName, copy);

            if (await LaunchAsync(project, kind, part, id, host, Path.Combine(copy, dll), commit, context, user) is { } problem)
                return host.Fail(context, problem);
            foreach (var old in Directory.EnumerateDirectories(hosts).Where(d => !string.Equals(d, copy, StringComparison.OrdinalIgnoreCase)))
                TryDelete(old);
            return new BuildOutcome(BuildStatus.Succeeded, commit);
        }
        catch (OperationCanceledException)
        {
            host.Kill("Gears stopped.");
            throw;
        }
        catch (Exception ex)
        {
            if (ex is not GearsException)
                _logger.LogError(ex, "The {Environment} {Part} of {Project} couldn't start.", kind, What(part, id), project.Slug);
            return host.Fail(context, ex is GearsException ? ex.Message : $"The {What(part, id)} couldn't start: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs a built copy (<paramref name="dll"/>, under the hosts folder) and waits until it's ready.
    /// Returns why it isn't running, or <see langword="null"/>. A <paramref name="user"/> is
    /// remembered as wanting it; a previous version started again is wanted already.
    /// </summary>
    private async Task<string?> LaunchAsync(GearsProject project, EnvironmentSlug kind, HostedPart part, string id, AppHost host, string dll, string commit,
        BuildContext context, GearsUser? user)
    {
        var connection = _environments.ConnectionString(project, kind)
            ?? throw new GearsException(GearsError.Validation, $"The {Name(project, kind)} database isn't configured.");
        // The vault's table, so the app can read it (GearsVault.cs) even before anything is set.
        if (_vault.Prepare(project, kind) is { } vaultProblem)
            context.Log($"The vault isn't ready, so the app can't read its secrets: {vaultProblem}");
        // The file store's tables, current, so the app's files routes (its catalog) can use them.
        if (_files.Prepare(project, kind) is { } filesProblem)
            context.Log($"The file store isn't ready, so the app's files may not work: {filesProblem}");
        // The File Categories at its commit, beside the grants, for the app's catalog (S6b step 4b).
        if (await _grants.WriteCategoriesAsync(project, kind, commit, context.Token) is { } categoriesProblem)
            context.Log($"The File Categories couldn't be written for the app, so its files follow roles alone: {categoriesProblem}");

        var folder = Path.GetDirectoryName(dll)!;
        var port = FreePort();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        context.Log($"Starting the {Name(project, kind)} {What(part, id)} on {Short(commit)}.");
        // Each Database Data Source's connection string, from the environment's Vault or its connector (GearsDatabases.cs).
        // A project's own connector resolves in the Worker being started, or (for the app) the running one.
        WorkerCommand? resolveIn = part == HostedPart.Worker ? (args, token) => RunWorkerCommandAsync(project, kind, dll, args, new Dictionary<string, string>(), token) : null;
        var databases = await DatabaseConnectionsAsync(project, kind, await _workspace.ReadDataSourcesAtAsync(project, commit, context.Token), context.Log,
            resolveIn, context.Token);
        var start = StartInfo(project, kind, dll, folder, port, key, connection, databases);
        if (part == HostedPart.Worker)
        {
            // It has no address. It reads what it runs by its id, in the environment's database
            // (Project-Build-Plan step 5), so that's there before it starts.
            foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.Ordinal) || k == "Gears__HostKey").ToList())
                start.Environment.Remove(name);
            start.Environment["DOTNET_ENVIRONMENT"] = kind.IsDevelopment ? "Development" : Name(project, kind).Replace(" ", "");
            start.ArgumentList.Add("--worker-id");
            start.ArgumentList.Add(id);
            var worker = await _workers.EnsureAsync(project, kind, id, context.Token);
            if (worker.RunBy != Pipelines.WorkerRunBy.Gears)
                return $"The Worker {id} runs elsewhere, so Gears doesn't start it. Start it where it runs, with --worker-id {id}.";
            var pools = (await _workers.GetAsync(project, kind, context.Token)).Workers.Select(p => p.Name).ToList();
            var runs = worker.Resolve(pools);
            context.Log(!worker.Enabled ? "  It's off, so it runs nothing."
                : pools.Count == 0 ? "  Its pipelines name no pools yet, so it has nothing to run."
                : runs.Count == 0 ? $"  It runs none of the pools the pipelines name ({string.Join(", ", pools)})."
                : $"  Pools: {string.Join(", ", runs.Select(w => $"{w.Name} ({w.Concurrency} at once)"))}.");
        }
        host.Copy = dll;
        if (host.Launch(start, part == HostedPart.Api ? new Uri($"http://127.0.0.1:{port}/") : null, key, context.Log, HostsFolder(project, kind, part, id)) is { } jobProblem)
            _logger.LogWarning("The {Environment} {Part} of {Project} isn't in Gears' job object, so it outlives Gears if Gears is killed: {Reason}", kind, What(part, id), project.Slug, jobProblem);

        if (await (part == HostedPart.Api ? WaitUntilReadyAsync(host, context) : WaitUntilStartedAsync(host, context)) is { } problem)
            return problem;
        host.Ready();
        host.LastGood = (dll, commit);
        if (user is not null)
            Remember(project, kind, user, part, id);
        context.Log($"  The {Name(project, kind)} {What(part, id)} is running.");
        return null;
    }

    private ProcessStartInfo StartInfo(GearsProject project, EnvironmentSlug kind, string dll, string folder, int port, string key, string connection,
        IReadOnlyDictionary<string, string> databases)
    {
        var start = new ProcessStartInfo(_options.Dotnet)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(dll);
        // Gears' own settings must not leak into the app.
        foreach (var name in start.Environment.Keys.Where(k =>
            k.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("Gears__", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("TernaryData__", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        // ASP.NET's environment name (appsettings.{Name}.json): Development, or the environment's name.
        start.Environment["ASPNETCORE_ENVIRONMENT"] = kind.IsDevelopment ? "Development" : Name(project, kind).Replace(" ", "");
        start.Environment["TernaryData__DataSources__Database__Provider"] = project.Provider.ToString();
        start.Environment["TernaryData__DataSources__Database__ConnectionString"] = connection;
        foreach (var (name, value) in databases)
            start.Environment[$"TernaryData__DataSources__{name}__ConnectionString"] = value;
        start.Environment["Gears__HostKey"] = key;
        // The environment's vault key, so the app decrypts its secrets (GearsVault.cs).
        start.Environment["Gears__VaultKey"] = _vault.AppKey(project, kind);
        return start;
    }

    /// <summary>
    /// The Database Data Sources' connection strings for the app or a Worker, by the name its
    /// configuration gives them (<c>CrmDatabase</c>): the environment's Vault value of each one's
    /// secret, or the connection its connector resolves (Connectors C4). One that can't be
    /// connected is logged and left out, so the app starts without it.
    /// </summary>
    /// <remarks>
    /// A resolved connection that expires (an IAM or Entra token) is what the process opens new
    /// connections with until it's started again: the server resolves its own again as they expire.
    /// </remarks>
    private async Task<Dictionary<string, string>> DatabaseConnectionsAsync(GearsProject project, EnvironmentSlug kind, IReadOnlyList<Modeling.DataSourceOptions> sources,
        Action<string> log, WorkerCommand? worker, CancellationToken token)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        var resolver = _services?.GetService(typeof(DatabaseResolver)) as DatabaseResolver;
        foreach (var source in Modeling.DatabaseCode.Databases(sources))
        {
            if (resolver is null)
            {
                if (source.Database!.Connector is null && _vault.Reveal(project, kind, source.Database.Secret) is { Length: > 0 } plain)
                    result[Modeling.DatabaseCode.ConfigurationName(source)] = plain;
                else
                    log($"  {source.Name} can't be connected in {Name(project, kind)}, so the app can't reach it.");
                continue;
            }
            try
            {
                var resolved = await resolver.ResolveAsync(project, kind, source.Name, source.Database!, worker, token);
                result[Modeling.DatabaseCode.ConfigurationName(source)] = resolved.ConnectionString;
                if (resolved.ExpiresAt is { } expires)
                    log($"  {source.Name}'s connection expires at {expires:u}: new connections fail after that until it's started again.");
            }
            catch (GearsException e)
            {
                log($"  {source.Name} can't be connected in {Name(project, kind)}, so the app can't reach it: {e.Message}");
            }
        }
        return result;
    }

    /// <summary>
    /// Waits until the app answers. A request without the key must be refused (403), which also
    /// proves the app checks it. Returns why it isn't ready, or <see langword="null"/>.
    /// </summary>
    private async Task<string?> WaitUntilReadyAsync(AppHost host, BuildContext context)
    {
        var deadline = DateTime.UtcNow + _options.AppStartTimeout;
        while (true)
        {
            if (host.ExitCode is { } code)
                return $"The app stopped while starting (exit code {code}). Its output is above.";
            try
            {
                using var response = await Probe.GetAsync(host.Address, context.Token);
                return response.StatusCode == HttpStatusCode.Forbidden
                    ? null
                    : $"The app answered without its Gears host key ({(int)response.StatusCode}), so it isn't protected. Check that GearsHost.cs is in the API project.";
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }
            catch (TaskCanceledException) when (!context.Token.IsCancellationRequested)
            {
                // The probe timed out.
            }
            if (DateTime.UtcNow > deadline)
                return $"The app didn't answer within {_options.AppStartTimeout.TotalSeconds:0} seconds.";
            await Task.Delay(250, context.Token);
        }
    }

    /// <summary>
    /// Whether the app (or the Worker) doesn't read a file, so needn't restart for it: the App
    /// Builder's (the runtime reads them), the workflows (the Gears server runs them), and for the
    /// app, the pipelines (the Worker runs them).
    /// </summary>
    internal static bool Unread(HostedPart part, string path)
        => Views.AppBuilderRules.IsRuntimeOnly(path)
            || path == Automation.AutomationGroups.Path
            || path.StartsWith(Automation.WorkflowService.WorkflowsFolder + "/", StringComparison.Ordinal)
            || (part == HostedPart.Api && (path.StartsWith(WorkerProject.PipelinesFolder + "/", StringComparison.Ordinal)
                // The Worker's project and the node projects it references (Project-Build-Plan step 4a).
                || path.StartsWith(WorkerProject.NodesFolder + "/", StringComparison.Ordinal)
                || InProject(path, ".Worker")))
            || (part == HostedPart.Worker && InProject(path, ".Api"));

    // A file in src/{Project}{suffix}/.
    private static bool InProject(string path, string suffix)
        => path.StartsWith("src/", StringComparison.Ordinal) && path.IndexOf('/', 4) is var end and > 4
            && path[4..end].EndsWith(suffix, StringComparison.Ordinal);

    /// <summary>
    /// A new commit reached the environment: a wanted app (or Worker) restarts on it, once the
    /// current run ends. On Development a save that needed no release (a page, a pipeline,
    /// Converters) restarts nothing: Build does (Project-Build-Plan step 2).
    /// </summary>
    private void OnApplied(GearsProject project, EnvironmentSlug kind, bool released)
    {
        if (kind.IsDevelopment && !released)
            return;
        foreach (var (part, id) in Instances(project, kind))
        {
            if (Wanted(project, kind, part, id) is not { } userId)
                continue;
            _ = Task.Run(async () =>
            {
                try
                {
                    // Files the running one doesn't read: it keeps going past them.
                    if (Find(project, kind, part, id) is { Status: AppStatus.Running, Commit: { } running } host
                        && _environments.Info(project, kind).AppliedCommit is { } applied
                        && (await _workspace.ChangedFilesAsync(project, running, applied)).All(path => Unread(part, path)))
                    {
                        host.Commit = applied;
                        return;
                    }
                    var user = _db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => u.Id.ToString() == userId);
                    if (user is not null)
                        await StartAsync(project, user, kind, TimeSpan.FromMinutes(10), part, id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "The {Environment} {Part} of {Project} didn't restart on the new commit.", kind, What(part, id), project.Slug);
                }
            });
        }
    }

    /// <summary>
    /// The parts wanted running in an environment that a build would restart: running (or meant to
    /// be) on a commit other than the head (Development's) or the applied one, with files changed
    /// since that they read. What Build shows as needing it (Project-Build-Plan step 2).
    /// </summary>
    public async Task<IReadOnlyList<OutOfDatePart>> OutOfDateAsync(GearsProject project, EnvironmentSlug kind, CancellationToken token = default)
    {
        List<OutOfDatePart> parts = [];
        if (!_workspace.Exists(project))
            return parts;
        var target = kind.IsDevelopment ? await _workspace.HeadAsync(project, token) : _environments.Info(project, kind).AppliedCommit;
        if (target is null)
            return parts;
        foreach (var (part, id) in Instances(project, kind))
        {
            if (Wanted(project, kind, part, id) is null)
                continue;
            var host = Find(project, kind, part, id);
            // Starting on the commit already: nothing to do.
            if (host is { Status: AppStatus.Starting } && host.Commit == target)
                continue;
            if (host is not { Status: AppStatus.Running or AppStatus.Starting, Commit: { } running })
            {
                parts.Add(new OutOfDatePart(part, host?.Commit, Running: false, id));
                continue;
            }
            if (running != target && !(await _workspace.ChangedFilesAsync(project, running, target)).All(path => Unread(part, path)))
                parts.Add(new OutOfDatePart(part, running, Running: true, id));
        }
        return parts;
    }

    /// <summary>
    /// Runs a <c>gears-work</c> command (<c>start</c>, <c>status</c>) with the environment's running
    /// Worker: its build and its configuration (database, vault, Database Data Sources, workers).
    /// Returns the JSON it printed.
    /// </summary>
    /// <exception cref="GearsException">The Worker isn't running, or the command failed (its error is the message).</exception>
    public async Task<JsonElement> WorkerCommandAsync(GearsProject project, EnvironmentSlug kind, IReadOnlyList<string> args, CancellationToken token = default)
    {
        // Any of the environment's running Workers (the main one first): the command works on the database, not its pools.
        if (Instances(project, kind).Where(i => i.Part == HostedPart.Worker).OrderBy(i => i.Id == WorkerConfiguration.MainId ? 0 : 1)
                .Select(i => Find(project, kind, i.Part, i.Id)).FirstOrDefault(h => h is { Status: AppStatus.Running, Copy: not null, Commit: not null })
            is not { Copy: { } dll, Commit: { } commit })
            throw new GearsException(GearsError.Conflict, $"The {Name(project, kind)} Worker isn't running. Start it on the Environment page first.");
        // Its databases, but none a project's own connector resolves: that would run another command here.
        var databases = args.FirstOrDefault() == ConnectorCommands.ResolveDatabase ? new Dictionary<string, string>()
            : await DatabaseConnectionsAsync(project, kind, await _workspace.ReadDataSourcesAtAsync(project, commit, token), _ => { }, DatabaseResolver.NoWorker, token);
        return await RunWorkerCommandAsync(project, kind, dll, args, databases, token);
    }

    /// <summary>Runs one of a Worker's commands (<c>gears-work …</c>) with a built copy of it, and returns its JSON.</summary>
    private async Task<JsonElement> RunWorkerCommandAsync(GearsProject project, EnvironmentSlug kind, string dll, IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string> databases, CancellationToken token)
    {
        var connection = _environments.ConnectionString(project, kind)
            ?? throw new GearsException(GearsError.Validation, $"The {Name(project, kind)} database isn't configured.");
        var start = StartInfo(project, kind, dll, Path.GetDirectoryName(dll)!, 0, string.Empty, connection, databases);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.Ordinal) || k == "Gears__HostKey").ToList())
            start.Environment.Remove(name);
        start.ArgumentList.Add("gears-work");
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        var text = await output;
        var line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        JsonElement? result = null;
        if (line is not null)
            try { result = JsonDocument.Parse(line).RootElement.Clone(); } catch (JsonException) { }
        if (result is { } ok && process.ExitCode == 0)
            return ok;
        var error = result is { } failed && failed.TryGetProperty("error", out var message) ? message.GetString() : (await errors).Trim();
        throw new GearsException(GearsError.Validation, error is { Length: > 0 } ? error : $"The Worker's {args.FirstOrDefault()} failed (exit code {process.ExitCode}).");
    }

    /// <summary>
    /// Waits until the Worker's host says it started (the hosting lifetime's "Application started"),
    /// or it stops. Returns why it isn't running, or <see langword="null"/>.
    /// </summary>
    private async Task<string?> WaitUntilStartedAsync(AppHost host, BuildContext context)
    {
        var deadline = DateTime.UtcNow + _options.AppStartTimeout;
        while (true)
        {
            if (host.ExitCode is { } code)
                return $"The Worker stopped while starting (exit code {code}). Its output is above.";
            if (host.HasLine("Application started"))
                return null;
            if (DateTime.UtcNow > deadline)
                return $"The Worker didn't start within {_options.AppStartTimeout.TotalSeconds:0} seconds.";
            await Task.Delay(250, context.Token);
        }
    }

    private static string What(HostedPart part, string id = "")
        => part == HostedPart.Api ? "app" : id is "" or WorkerConfiguration.MainId ? "Worker" : $"Worker {id}";

    // The id a part is kept by: none for the app, a Worker's (the main one by default).
    private static string IdOf(HostedPart part, string? workerId) => part == HostedPart.Api ? "" : workerId ?? WorkerConfiguration.MainId;

    // The app's copies are under its environment's folder; each Worker's beside it.
    private string HostsFolder(GearsProject project, EnvironmentSlug kind, HostedPart part, string id)
        => Path.GetFullPath(Path.Combine(_options.HostsPath, project.Slug,
            part == HostedPart.Api ? kind.Value : id == WorkerConfiguration.MainId ? $"{kind.Value}-worker" : $"{kind.Value}-worker-{id}"));

    private AppHost? Find(GearsProject project, EnvironmentSlug kind, HostedPart part = HostedPart.Api, string? workerId = null)
        => _hosts.GetValueOrDefault((project.Id, kind, part, IdOf(part, workerId)));

    /// <summary>
    /// What Gears runs or ran in an environment: the app, and each Worker that's wanted (started
    /// and not stopped) or that it has a process for (Project-Build-Plan step 5).
    /// </summary>
    private IEnumerable<(HostedPart Part, string Id)> Instances(GearsProject project, EnvironmentSlug kind)
    {
        yield return (HostedPart.Api, "");
        HashSet<string> ids = new(StringComparer.Ordinal);
        var folder = Path.GetFullPath(Path.Combine(_options.HostsPath, project.Slug, kind.Value));
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "worker*.json").Select(Path.GetFileNameWithoutExtension))
                ids.Add(file == "worker" ? WorkerConfiguration.MainId : file!["worker-".Length..]);
        foreach (var key in _hosts.Keys.Where(k => k.Project == project.Id && k.Kind == kind && k.Part == HostedPart.Worker))
            ids.Add(key.Id);
        foreach (var id in ids.Order(StringComparer.Ordinal))
            yield return (HostedPart.Worker, id);
    }

    /// <summary>The ids of the environment's Workers Gears runs now or wants running.</summary>
    public IReadOnlyList<string> WorkerIds(GearsProject project, EnvironmentSlug kind)
        => [.. Instances(project, kind).Where(i => i.Part == HostedPart.Worker).Select(i => i.Id)];

    // Whether an app is wanted is kept next to its copies (app.json), so it survives restarts
    // without a Gears database change.
    // An environment's name, for messages and logs.
    private string Name(GearsProject project, EnvironmentSlug kind) => _environments.Info(project, kind).Name;

    // The main Worker keeps worker.json (as the only one did); another, worker-{id}.json.
    private string WantedFile(GearsProject project, EnvironmentSlug kind, HostedPart part, string id)
        => Path.GetFullPath(Path.Combine(_options.HostsPath, project.Slug, kind.Value,
            part == HostedPart.Api ? "app.json" : id == WorkerConfiguration.MainId ? "worker.json" : $"worker-{id}.json"));

    private string? Wanted(GearsProject project, EnvironmentSlug kind, HostedPart part = HostedPart.Api, string id = "")
    {
        try
        {
            var file = WantedFile(project, kind, part, IdOf(part, id is "" ? null : id));
            return File.Exists(file) ? JsonSerializer.Deserialize<WantedApp>(File.ReadAllText(file))?.UserId : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    private void Remember(GearsProject project, EnvironmentSlug kind, GearsUser user, HostedPart part, string id)
    {
        var file = WantedFile(project, kind, part, id);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(new WantedApp(user.Id.ToString())));
    }

    private void Forget(GearsProject project, EnvironmentSlug kind, HostedPart part, string id)
    {
        var file = WantedFile(project, kind, part, id);
        if (File.Exists(file))
            File.Delete(file);
    }

    private sealed record WantedApp(string UserId);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still in use (an app that hasn't exited yet); the next start cleans it up.
        }
    }

    private static string Short(string? commit) => commit is null ? "nothing" : commit[..Math.Min(7, commit.Length)];

    /// <summary>One environment's app process and its recent output.</summary>
    private sealed class AppHost
    {
        private readonly Lock _sync = new();
        private readonly Queue<AppLogLine> _lines = new();
        private long _next = 1;
        private Process? _process;
        private Action<string>? _echo;
        private string? _recordFolder;

        public AppStatus Status { get; private set; }
        public string? Commit { get; set; }
        public DateTime? Started { get; private set; }
        public string? Message { get; private set; }
        public Uri? Address { get; private set; }
        public string Key { get; private set; } = string.Empty;
        public int? ExitCode { get; private set; }

        /// <summary>The running copy's DLL: the Worker's commands run with it.</summary>
        public string? Copy { get; set; }

        /// <summary>The last copy that started (its DLL) and its commit: what starts again when a new one doesn't.</summary>
        public (string Dll, string Commit)? LastGood { get; set; }

        /// <summary>Stopped for a build, to start again after it (the new version, or <see cref="LastGood"/>).</summary>
        public bool Held { get; set; }

        /// <summary>A note on how it runs (the previous version, and why).</summary>
        public void Note(string message) => Message = message;

        public AppInfo Info(EnvironmentSlug kind) => new(kind, Status, Commit, Started, Message);

        public IReadOnlyList<AppLogLine> Lines(long after)
        {
            lock (_sync)
                return [.. _lines.Where(l => l.Id > after)];
        }

        /// <summary>Whether a line since the last start contains <paramref name="text"/>.</summary>
        public bool HasLine(string text)
        {
            lock (_sync)
                return _lines.Reverse().TakeWhile(l => !l.Text.StartsWith("--- Starting on", StringComparison.Ordinal))
                    .Any(l => l.Text.Contains(text, StringComparison.Ordinal));
        }

        public void Begin(string commit)
        {
            Status = AppStatus.Starting;
            Commit = commit;
            Started = null;
            Message = null;
            ExitCode = null;
            Append($"--- Starting on {Short(commit)} ---", false);
        }

        /// <summary>
        /// Starts the process, in Gears' job object (<see cref="ChildProcessJob"/>), and notes it in
        /// <paramref name="recordFolder"/> (<see cref="AppProcessRecord"/>). Returns why it isn't in the
        /// job on Windows, or <see langword="null"/>.
        /// </summary>
        public string? Launch(ProcessStartInfo start, Uri? address, string key, Action<string> echo, string recordFolder)
        {
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) Append(e.Data, false); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Append(e.Data, true); };
            process.Exited += (_, _) => Exited(process);
            lock (_sync)
            {
                _process = process;
                _echo = echo;
                _recordFolder = recordFolder;
                Address = address;
                Key = key;
            }
            process.Start();
            // As soon as it's started: it's ended with Gears from here on.
            var problem = OperatingSystem.IsWindows() ? ChildProcessJob.Shared.Add(process) : null;
            AppProcessRecord.Write(recordFolder, process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return problem;
        }

        private void Forget(Process process)
        {
            string? folder;
            lock (_sync)
                folder = _recordFolder;
            if (folder is null)
                return;
            try
            {
                AppProcessRecord.Clear(folder, process.Id);
            }
            catch (InvalidOperationException)
            {
                // Never started.
            }
        }

        public void Ready()
        {
            lock (_sync)
            {
                _echo = null;
                Status = AppStatus.Running;
                Started = DateTime.UtcNow;
            }
        }

        public BuildOutcome Fail(BuildContext context, string message)
        {
            Kill(null);
            Status = AppStatus.Failed;
            Message = message;
            Append(message, true);
            context.Log(message);
            return new BuildOutcome(BuildStatus.Failed);
        }

        /// <summary>Ends the process, if any; <paramref name="reason"/> goes to the log.</summary>
        public void Kill(string? reason)
        {
            Process? process;
            lock (_sync)
            {
                process = _process;
                _process = null;
                _echo = null;
                Address = null;
                Status = AppStatus.Stopped;
                Started = null;
            }
            if (process is null)
                return;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(10_000);
                }
            }
            catch (InvalidOperationException)
            {
                // It had already exited.
            }
            finally
            {
                Forget(process);
                process.Dispose();
            }
            if (reason is not null)
                Append($"--- {reason} ---", false);
        }

        private void Exited(Process process)
        {
            int code;
            try
            {
                code = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                return;
            }
            lock (_sync)
            {
                // A process that was stopped on purpose (or replaced) isn't news.
                if (!ReferenceEquals(process, _process))
                    return;
                ExitCode = code;
                _process = null;
                Address = null;
                if (Status == AppStatus.Running)
                {
                    Status = AppStatus.Failed;
                    Message = $"The app stopped on its own (exit code {code}).";
                }
            }
            Forget(process);
            if (Message is not null && Status == AppStatus.Failed)
                Append($"--- {Message} ---", true);
        }

        private void Append(string text, bool error)
        {
            Action<string>? echo;
            lock (_sync)
            {
                _lines.Enqueue(new AppLogLine(_next++, DateTime.UtcNow, error, text));
                while (_lines.Count > LogCapacity)
                    _lines.Dequeue();
                echo = _echo;
            }
            echo?.Invoke(text);
        }
    }
}
