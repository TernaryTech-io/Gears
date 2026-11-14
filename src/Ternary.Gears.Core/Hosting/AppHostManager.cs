using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ternary.Data;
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
    private static readonly HttpClient Probe = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

    private readonly ConcurrentDictionary<(Key Project, EnvironmentSlug Kind), AppHost> _hosts = new();
    private readonly ProjectWorkspace _workspace;
    private readonly EnvironmentService _environments;
    private readonly BuildQueue _queue;
    private readonly IDataSourceProvider<IGearsRecord, Key> _db;
    private readonly Vault.ProjectVault _vault;
    private readonly WorkspaceOptions _options;
    private readonly ILogger<AppHostManager> _logger;

    /// <summary>Creates the manager; it restarts wanted apps when their environment is updated.</summary>
    public AppHostManager(ProjectWorkspace workspace, EnvironmentService environments, BuildQueue queue,
        IDataSourceProvider<IGearsRecord, Key> db, Vault.ProjectVault vault, IOptions<WorkspaceOptions> options, ILogger<AppHostManager> logger)
    {
        _workspace = workspace;
        _environments = environments;
        _queue = queue;
        _db = db;
        _vault = vault;
        _options = options.Value;
        _logger = logger;
        _environments.Applied += OnApplied;
    }

    /// <summary>The app's status.</summary>
    public AppInfo Info(GearsProject project, EnvironmentSlug kind)
        => Find(project, kind)?.Info(kind) ?? new AppInfo(kind, AppStatus.Stopped, null, null, null);

    /// <summary>The app's output after line <paramref name="after"/> (the last <c>2000</c> lines are kept).</summary>
    public IReadOnlyList<AppLogLine> Logs(GearsProject project, EnvironmentSlug kind, long after = 0)
        => Find(project, kind)?.Lines(after) ?? [];

    /// <summary>Where to send the app's requests, or <see langword="null"/> when it isn't running.</summary>
    public AppTarget? Target(GearsProject project, EnvironmentSlug kind)
        => Find(project, kind) is { Status: AppStatus.Running, Address: { } address } host ? new AppTarget(address, host.Key) : null;

    /// <summary>Whether the app is wanted: started and not stopped since.</summary>
    public bool IsWanted(GearsProject project, EnvironmentSlug kind) => Wanted(project, kind) is not null;

    /// <summary>
    /// Starts (or restarts) the environment's app on its commit, as a build run.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who starts it.</param>
    /// <param name="kind">The environment.</param>
    /// <param name="wait">How long to wait for a running build; by default, refuse when one is running.</param>
    /// <exception cref="GearsException">Nothing is deployed, the database isn't configured, or a build is running.</exception>
    public async Task<BuildRun> StartAsync(GearsProject project, GearsUser user, EnvironmentSlug kind, TimeSpan? wait = null)
    {
        var info = _environments.Info(project, kind);
        if (info.AppliedCommit is null)
            throw new GearsException(GearsError.Conflict, kind == EnvironmentSlug.Development
                ? "Save the model first: Development runs once its database has been updated."
                : $"{Name(project, kind)} has nothing deployed yet. Promote to it first.");
        var connection = _environments.ConnectionString(project, kind)
            ?? throw new GearsException(GearsError.Validation, $"The {Name(project, kind)} database isn't configured. An owner can set its connection on the environment's Overview.");
        var projectLock = await _queue.LockAsync(project, wait);
        try
        {
            return _queue.Start(project, user, $"Start the {Name(project, kind)} app", projectLock,
                context => RunAsync(project, user, kind, info.AppliedCommit, connection, context));
        }
        catch
        {
            projectLock.Dispose();
            throw;
        }
    }

    /// <summary>Stops the app; it stays stopped (also across Gears restarts) until it's started again.</summary>
    /// <exception cref="GearsException">A build is running for the project.</exception>
    public async Task StopAsync(GearsProject project, EnvironmentSlug kind)
    {
        using var _ = await _queue.LockAsync(project);
        Forget(project, kind);
        Find(project, kind)?.Kill("Stopped.");
    }

    /// <summary>
    /// Stops the app for a moment, from inside a run that holds the project's lock: it stays
    /// wanted, so the next applied commit starts it again.
    /// </summary>
    public void Pause(GearsProject project, EnvironmentSlug kind, string reason) => Find(project, kind)?.Kill(reason);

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
            {
                if (token.IsCancellationRequested || Wanted(project, kind) is not { } userId || !users.TryGetValue(userId, out var user))
                    continue;
                try
                {
                    await StartAsync(project, user, kind, TimeSpan.FromMinutes(10));
                }
                catch (GearsException ex)
                {
                    _logger.LogWarning("The {Environment} app of {Project} wasn't started again: {Reason}", kind, project.Slug, ex.Message);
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

    private async Task<BuildOutcome> RunAsync(GearsProject project, GearsUser user, EnvironmentSlug kind, string applied, string connection, BuildContext context)
    {
        var host = _hosts.GetOrAdd((project.Id, kind), _ => new AppHost());
        host.Kill(null);
        host.Begin(applied);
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
                if (_workspace.UpdatePackages(project) is { } packages)
                {
                    context.Log(packages);
                    await _workspace.CommitAsync(project, user, "Update Ternary.Data to the current version", context.Log, context.Token);
                }
                commit = await _workspace.HeadAsync(project, context.Token);
            }
            else
            {
                context.Log($"Checking out {Short(applied)} for {Name(project, kind)}.");
                folder = await _workspace.CheckoutAsync(project, kind, applied, context.Log, context.Token);
                if (_workspace.UpdatePackages(project, folder) is { } packages)
                    context.Log(packages);
                commit = applied;
            }
            host.Commit = commit;

            var api = Path.Combine(folder, "src", $"{project.RootNamespace}.Api");
            if (!File.Exists(Path.Combine(api, "GearsHost.cs")))
                return host.Fail(context, kind == EnvironmentSlug.Development
                    ? "This project is older than app hosting. Run Update database on Development (it adds GearsHost.cs), then start the app."
                    : $"This commit is older than app hosting. Run Update database on Development (it adds GearsHost.cs), then promote it to {Name(project, kind)}.");

            context.Log("Building.");
            if (!(await _workspace.BuildAsync(project, folder, context.Log, context.Token)).Succeeded)
                return host.Fail(context, "The build failed.");
            var dll = $"{project.RootNamespace}.Api.dll";
            var output = new DirectoryInfo(Path.Combine(api, "bin")).EnumerateFiles(dll, SearchOption.AllDirectories)
                .Where(f => f.Directory?.Name is not ("ref" or "refint"))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (output is null)
                return host.Fail(context, $"The build didn't produce {dll}.");

            var hosts = Path.GetFullPath(Path.Combine(_options.HostsPath, project.Slug, kind.Value));
            var copy = Path.Combine(hosts, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            CopyFolder(output.Directory!.FullName, copy);

            // The vault's table, so the app can read it (GearsVault.cs) even before anything is set.
            if (_vault.Prepare(project, kind) is { } vaultProblem)
                context.Log($"The vault isn't ready, so the app can't read its secrets: {vaultProblem}");

            var port = FreePort();
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            context.Log($"Starting the {Name(project, kind)} app on {Short(commit)}.");
            // Each Database Data Source's connection string, from the environment's Vault (GearsDatabases.cs).
            var databases = DatabaseConnections(project, kind, await _workspace.ReadDataSourcesAtAsync(project, commit, context.Token), context.Log);
            if (host.Launch(StartInfo(project, kind, Path.Combine(copy, dll), copy, port, key, connection, databases), new Uri($"http://127.0.0.1:{port}/"), key, context.Log, hosts) is { } jobProblem)
                _logger.LogWarning("The {Environment} app of {Project} isn't in Gears' job object, so it outlives Gears if Gears is killed: {Reason}", kind, project.Slug, jobProblem);

            if (await WaitUntilReadyAsync(host, context) is { } problem)
                return host.Fail(context, problem);
            host.Ready();
            Remember(project, kind, user);
            context.Log($"  The {Name(project, kind)} app is running.");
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
                _logger.LogError(ex, "The {Environment} app of {Project} couldn't start.", kind, project.Slug);
            return host.Fail(context, ex is GearsException ? ex.Message : $"The app couldn't start: {ex.Message}");
        }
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
    /// The Database Data Sources' connection strings for the app, by the name its configuration
    /// gives them (<c>CrmDatabase</c>): the environment's Vault value of each one's secret. One
    /// without a value is logged and left out, so the app starts without it.
    /// </summary>
    private Dictionary<string, string> DatabaseConnections(GearsProject project, EnvironmentSlug kind, IReadOnlyList<Modeling.DataSourceOptions> sources, Action<string> log)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (var source in Modeling.DatabaseCode.Databases(sources))
        {
            if (_vault.Reveal(project, kind, source.Database!.Secret) is { Length: > 0 } value)
                result[Modeling.DatabaseCode.ConfigurationName(source)] = value;
            else
                log($"  {source.Name} has no connection string in {Name(project, kind)} (the Vault secret {source.Database.Secret} has no value), so the app can't reach it.");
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

    /// <summary>A new commit reached the environment: a wanted app restarts on it, once the current run ends.</summary>
    private void OnApplied(GearsProject project, EnvironmentSlug kind)
    {
        if (Wanted(project, kind) is not { } userId)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                // The App Builder's files (pages, menu, theme) are read by the runtime, not the app: a
                // running app keeps going past them.
                if (Find(project, kind) is { Status: AppStatus.Running, Commit: { } running } host
                    && _environments.Info(project, kind).AppliedCommit is { } applied
                    && (await _workspace.ChangedFilesAsync(project, running, applied)).All(Views.AppBuilderRules.IsRuntimeOnly))
                {
                    host.Commit = applied;
                    return;
                }
                var user = _db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => u.Id.ToString() == userId);
                if (user is not null)
                    await StartAsync(project, user, kind, TimeSpan.FromMinutes(10));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The {Environment} app of {Project} didn't restart on the new commit.", kind, project.Slug);
            }
        });
    }

    private AppHost? Find(GearsProject project, EnvironmentSlug kind) => _hosts.GetValueOrDefault((project.Id, kind));

    // Whether an app is wanted is kept next to its copies (app.json), so it survives restarts
    // without a Gears database change.
    // An environment's name, for messages and logs.
    private string Name(GearsProject project, EnvironmentSlug kind) => _environments.Info(project, kind).Name;

    private string WantedFile(GearsProject project, EnvironmentSlug kind)
        => Path.GetFullPath(Path.Combine(_options.HostsPath, project.Slug, kind.Value, "app.json"));

    private string? Wanted(GearsProject project, EnvironmentSlug kind)
    {
        try
        {
            var file = WantedFile(project, kind);
            return File.Exists(file) ? JsonSerializer.Deserialize<WantedApp>(File.ReadAllText(file))?.UserId : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    private void Remember(GearsProject project, EnvironmentSlug kind, GearsUser user)
    {
        var file = WantedFile(project, kind);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(new WantedApp(user.Id.ToString())));
    }

    private void Forget(GearsProject project, EnvironmentSlug kind)
    {
        var file = WantedFile(project, kind);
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

        public AppInfo Info(EnvironmentSlug kind) => new(kind, Status, Commit, Started, Message);

        public IReadOnlyList<AppLogLine> Lines(long after)
        {
            lock (_sync)
                return [.. _lines.Where(l => l.Id > after)];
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
        public string? Launch(ProcessStartInfo start, Uri address, string key, Action<string> echo, string recordFolder)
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
