using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>An environment, as the Studio shows it: its name, place in the promote order, and database.</summary>
/// <param name="Slug">How addresses name it.</param>
/// <param name="Name">Its name, such as Staging.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Order">Its place in the promote order; Development is 0.</param>
/// <param name="Configured">Whether it has a connection string (set, or the file default).</param>
/// <param name="IsDefault">Whether it uses the file database Gears picks for SQLite and LiteDB.</param>
/// <param name="ConnectionString">The connection string with any password masked.</param>
/// <param name="AppliedCommit">The commit last applied.</param>
/// <param name="AppliedAt">When.</param>
/// <param name="ResultLimit">The most rows a page's component reads at once (a table without pages, a CSV download).</param>
/// <param name="SchedulesOn">Whether its Schedule triggers fire (decision 41: on unless turned off).</param>
public sealed record EnvironmentInfo(EnvironmentSlug Slug, string Name, string? Description, int Order,
    bool Configured, bool IsDefault, string? ConnectionString, string? AppliedCommit, DateTime? AppliedAt,
    int ResultLimit = EnvironmentService.DefaultResultLimit, bool SchedulesOn = true);

/// <summary>Who released a commit to an environment, and what did (<c>Promote to Staging</c>), for its release.</summary>
public sealed record ReleaseNote(GearsUser By, string What);

/// <summary>An environment's release: its number, commit, what released it, who and when.</summary>
public sealed record ReleaseInfo(int Number, string Commit, string What, string By, DateTime At);

/// <summary>
/// A project's environments (up to <see cref="MaxEnvironments"/>), in promote order: Development
/// first, then each one promoted from the one before it. Their databases' connection strings
/// (protected at rest) and what was applied to them.
/// </summary>
public sealed class EnvironmentService(
    IDataSourceProvider<IGearsRecord, Key> db,
    ISecretProtector protector,
    LicenseService licenses,
    IOptions<WorkspaceOptions> options)
{
    /// <summary>How many environments a project can have.</summary>
    public const int MaxEnvironments = 5;

    /// <summary>
    /// Names an environment can't have, since its address would be one of Gears' own:
    /// <c>/docs/…</c> (API documentation), <c>/apps/…</c> (apps) and <c>/api/…</c> (Gears' API).
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(["docs", "apps", "api"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The result limit until an Owner changes it.</summary>
    public const int DefaultResultLimit = 2000;

    /// <summary>The smallest result limit.</summary>
    public const int MinResultLimit = 100;

    /// <summary>The largest result limit, for now; automations and bulk uploads will get their own.</summary>
    public const int MaxResultLimit = 10_000;

    private readonly Lock _gate = new();

    /// <summary>The project's environments in promote order.</summary>
    public IReadOnlyList<EnvironmentInfo> List(GearsProject project)
        => [.. Records(project).Select(r => Describe(project, r))];

    /// <summary>One environment.</summary>
    /// <exception cref="GearsException">The project has no such environment (<see cref="GearsError.NotFound"/>).</exception>
    public EnvironmentInfo Info(GearsProject project, EnvironmentSlug slug) => Describe(project, Get(project, slug));

    /// <summary>Whether the project has the environment.</summary>
    public bool Exists(GearsProject project, EnvironmentSlug slug) => Records(project).Any(r => r.Slug == slug.Value);

    /// <summary>The environment promoted into <paramref name="slug"/>: the one before it; <see langword="null"/> for Development.</summary>
    public EnvironmentSlug? SourceOf(GearsProject project, EnvironmentSlug slug)
    {
        var records = Records(project);
        var index = records.FindIndex(r => r.Slug == slug.Value);
        if (index < 0)
            throw new GearsException(GearsError.NotFound, $"The project has no {slug} environment.");
        return index == 0 ? null : new EnvironmentSlug(records[index - 1].Slug);
    }

    /// <summary>
    /// Makes Development for a new project. Projects from before environments were named get
    /// theirs (Development, Testing and Production) when first read.
    /// </summary>
    public void CreateDevelopment(GearsProject project)
    {
        lock (_gate)
        {
            if (!db.Find<GearsEnvironment>(q => q.ToList()).Any(e => e.ProjectId == project.Id))
                db.Insert(new GearsEnvironment { ProjectId = project.Id, Slug = EnvironmentSlug.Development.Value, Name = "Development", Order = 0 });
        }
    }

    /// <summary>Adds an environment after the last one in the promote order.</summary>
    /// <exception cref="GearsException">The project has <see cref="MaxEnvironments"/> already, the name is empty or taken (<see cref="GearsError.Validation"/>, <see cref="GearsError.Conflict"/>).</exception>
    public EnvironmentInfo Create(GearsProject project, string name, string? description)
    {
        licenses.EnsureWritable();
        name = name.Trim();
        if (name.Length is 0 or > 40)
            throw new GearsException(GearsError.Validation, "Name the environment, in at most 40 characters.");
        if (ReservedNames.Contains(EnvironmentSlug.FromName(name)))
            throw new GearsException(GearsError.Validation, $"An environment can't be named {name}: its address would be one of Gears' own (/docs, /apps, /api).");
        lock (_gate)
        {
            var records = Records(project);
            if (records.Count >= MaxEnvironments)
                throw new GearsException(GearsError.Conflict, $"A project has at most {MaxEnvironments} environments.");
            if (records.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new GearsException(GearsError.Conflict, $"The project already has an environment named {name}.");
            var slug = EnvironmentSlug.FromName(name);
            for (var n = 2; records.Any(r => r.Slug == slug); n++)
                slug = $"{EnvironmentSlug.FromName(name)}-{n}";
            var record = db.Insert(new GearsEnvironment
            {
                ProjectId = project.Id,
                Slug = slug,
                Name = name,
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                Order = records.Max(r => r.Order) + 1
            });
            return Describe(project, record);
        }
    }

    /// <summary>The environment's connection string: the configured one, else a file default for SQLite and LiteDB, else <see langword="null"/>.</summary>
    /// <exception cref="GearsException">The project has no such environment.</exception>
    public string? ConnectionString(GearsProject project, EnvironmentSlug slug)
    {
        var record = Get(project, slug);
        if (record.ProtectedConnectionString is { Length: > 0 } stored)
            return protector.Unprotect(stored);
        return DefaultConnectionString(project, slug);
    }

    /// <summary>Sets (or, with an empty value, clears) the connection string.</summary>
    public EnvironmentInfo SetConnectionString(GearsProject project, EnvironmentSlug slug, string? connectionString)
    {
        licenses.EnsureWritable();
        var record = Get(project, slug);
        record.ProtectedConnectionString = string.IsNullOrWhiteSpace(connectionString) ? null : protector.Protect(connectionString.Trim());
        db.Update(record);
        return Describe(project, record);
    }

    /// <summary>The most rows a page's component reads at once: a table without pages, a CSV download.</summary>
    /// <exception cref="GearsException">The project has no such environment.</exception>
    public int ResultLimit(GearsProject project, EnvironmentSlug slug)
    {
        Get(project, slug);
        return Settings(project, slug)?.ResultLimit ?? DefaultResultLimit;
    }

    /// <summary>Sets the result limit, from <see cref="MinResultLimit"/> to <see cref="MaxResultLimit"/>.</summary>
    /// <exception cref="GearsException">It's out of range, or the project has no such environment.</exception>
    public EnvironmentInfo SetResultLimit(GearsProject project, EnvironmentSlug slug, int limit)
    {
        licenses.EnsureWritable();
        if (limit is < MinResultLimit or > MaxResultLimit)
            throw new GearsException(GearsError.Validation, $"The result limit is {MinResultLimit:N0} to {MaxResultLimit:N0} rows.");
        var record = Get(project, slug);
        lock (_gate)
        {
            if (Settings(project, slug) is { } settings)
            {
                settings.ResultLimit = limit;
                db.Update(settings);
            }
            else
                db.Insert(new GearsEnvironmentSettings { ProjectId = project.Id, Environment = slug.Value, ResultLimit = limit });
        }
        return Describe(project, record);
    }

    /// <summary>Whether the environment's Schedule triggers fire (decision 41): on unless turned off.</summary>
    public bool SchedulesOn(GearsProject project, EnvironmentSlug slug) => Settings(project, slug)?.SchedulesOff != true;

    /// <summary>Turns the environment's Schedule triggers on or off.</summary>
    /// <exception cref="GearsException">The project has no such environment.</exception>
    public EnvironmentInfo SetSchedules(GearsProject project, EnvironmentSlug slug, bool on)
    {
        licenses.EnsureWritable();
        var record = Get(project, slug);
        lock (_gate)
        {
            if (Settings(project, slug) is { } settings)
            {
                settings.SchedulesOff = !on;
                db.Update(settings);
            }
            else
                db.Insert(new GearsEnvironmentSettings { ProjectId = project.Id, Environment = slug.Value, SchedulesOff = !on });
        }
        return Describe(project, record);
    }

    private GearsEnvironmentSettings? Settings(GearsProject project, EnvironmentSlug slug)
        => db.Find<GearsEnvironmentSettings>(q => q.ToList()).FirstOrDefault(s => s.ProjectId == project.Id && s.Environment == slug.Value);

    /// <summary>
    /// Raised when an environment's database was updated to a commit (a save, an update or a
    /// promotion), from inside the run that did it.
    /// </summary>
    /// <remarks>
    /// The flag says whether it was a release (a build, a promotion, a database recreated) or a
    /// change that needed none (a page): on Development, only a release restarts what's running
    /// (Project-Build-Plan step 2: saves wait for Build).
    /// </remarks>
    public event Action<GearsProject, EnvironmentSlug, bool>? Applied;

    /// <summary>
    /// Development was built without a release (no model saves to build): what's running restarts
    /// on the head when the files it reads changed (Project-Build-Plan step 2).
    /// </summary>
    public void NotifyBuilt(GearsProject project) => Applied?.Invoke(project, EnvironmentSlug.Development, true);

    /// <summary>
    /// Records that <paramref name="commit"/> was applied: with <paramref name="release"/>, as the
    /// environment's next release (its database was brought to it), otherwise as a change that
    /// needed none (a page saved on Development).
    /// </summary>
    public void MarkApplied(GearsProject project, EnvironmentSlug slug, string commit, ReleaseNote? release = null)
    {
        // A change that needs no build (a page) doesn't move Development past model saves not built yet:
        // its applied commit is what promotion takes.
        if (release is null && slug.IsDevelopment && PendingBuild(project) is not null)
            return;
        var record = Get(project, slug);
        record.AppliedCommit = commit;
        record.AppliedAt = DateTime.UtcNow;
        db.Update(record);
        if (release is not null)
        {
            var last = ReleaseRecords(project, slug).Select(r => r.Number).DefaultIfEmpty(0).Max();
            db.Insert(new GearsRelease
            {
                ProjectId = project.Id, Environment = slug.Value, Number = last + 1, Commit = commit, What = release.What,
                UserId = release.By.Id, UserName = release.By.Name, At = record.AppliedAt.Value
            });
        }
        Applied?.Invoke(project, slug, release is not null);
    }

    /// <summary>Development's model saves not built yet, if any.</summary>
    public GearsPendingBuild? PendingBuild(GearsProject project)
        => db.Find<GearsPendingBuild>(q => q.ToList()).FirstOrDefault(p => p.ProjectId == project.Id);

    /// <summary>Records a model save on Development that isn't built: the first's commit, and its dataset changes in order.</summary>
    public void AddPendingBuild(GearsProject project, string commit, IReadOnlyList<Modeling.DatasetSync> syncs, IReadOnlyList<Modeling.ModelChange> changes)
    {
        lock (_gate)
        {
            var pending = PendingBuild(project);
            var all = pending is null ? new List<List<Modeling.DatasetSync>>()
                : System.Text.Json.JsonSerializer.Deserialize<List<List<Modeling.DatasetSync>>>(pending.Syncs) ?? [];
            all.Add([.. syncs]);
            var allChanges = (pending is null ? [] : PendingChanges(pending)).Concat(changes).ToList();
            var json = System.Text.Json.JsonSerializer.Serialize(all);
            var changesJson = System.Text.Json.JsonSerializer.Serialize(allChanges);
            if (pending is null)
                db.Insert(new GearsPendingBuild { ProjectId = project.Id, Since = commit, Saves = 1, Syncs = json, Changes = changesJson, At = DateTime.UtcNow });
            else
            {
                pending.Saves++;
                pending.Syncs = json;
                pending.Changes = changesJson;
                db.Update(pending);
            }
        }
    }

    /// <summary>The pending saves' model changes, in order.</summary>
    public static IReadOnlyList<Modeling.ModelChange> PendingChanges(GearsPendingBuild pending)
        => System.Text.Json.JsonSerializer.Deserialize<List<Modeling.ModelChange>>(pending.Changes) ?? [];

    /// <summary>The pending saves' dataset changes, in order.</summary>
    public IReadOnlyList<IReadOnlyList<Modeling.DatasetSync>> PendingSyncs(GearsProject project)
        => PendingBuild(project) is { } pending
            ? System.Text.Json.JsonSerializer.Deserialize<List<List<Modeling.DatasetSync>>>(pending.Syncs) ?? []
            : [];

    /// <summary>Forgets the pending saves: they're built.</summary>
    public void ClearPendingBuild(GearsProject project)
    {
        lock (_gate)
            if (PendingBuild(project) is { } pending)
                db.Delete(pending);
    }

    /// <summary>An environment's releases, newest first: its version is the first.</summary>
    public IReadOnlyList<ReleaseInfo> Releases(GearsProject project, EnvironmentSlug slug)
        => [.. ReleaseRecords(project, slug).OrderByDescending(r => r.Number).Select(r => new ReleaseInfo(r.Number, r.Commit, r.What, r.UserName, r.At))];

    private List<GearsRelease> ReleaseRecords(GearsProject project, EnvironmentSlug slug)
        => [.. db.Find<GearsRelease>(q => q.ToList()).Where(r => r.ProjectId == project.Id && r.Environment == slug.Value)];

    /// <summary>Removes a deleted project's environments, their vault keys, and its OAuth 2 sign-ins.</summary>
    public void DeleteAll(GearsProject project)
    {
        var records = db.Find<GearsEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).ToList();
        if (records.Count > 0)
            db.Delete<GearsEnvironment>(records);
        var legacy = db.Find<ProjectEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).ToList();
        if (legacy.Count > 0)
            db.Delete<ProjectEnvironment>(legacy);
        var settings = db.Find<GearsEnvironmentSettings>(q => q.ToList()).Where(s => s.ProjectId == project.Id).ToList();
        if (settings.Count > 0)
            db.Delete<GearsEnvironmentSettings>(settings);
        var releases = db.Find<GearsRelease>(q => q.ToList()).Where(r => r.ProjectId == project.Id).ToList();
        if (releases.Count > 0)
            db.Delete<GearsRelease>(releases);
        var vaultKeys = db.Find<Vault.GearsVaultKey>(q => q.ToList()).Where(k => k.ProjectId == project.Id).ToList();
        if (vaultKeys.Count > 0)
            db.Delete<Vault.GearsVaultKey>(vaultKeys);
        var signIns = db.Find<Connectors.GearsOAuthConnection>(q => q.ToList()).Where(c => c.ProjectId == project.Id).ToList();
        if (signIns.Count > 0)
            db.Delete<Connectors.GearsOAuthConnection>(signIns);
    }

    private GearsEnvironment Get(GearsProject project, EnvironmentSlug slug)
        => Records(project).FirstOrDefault(r => r.Slug == slug.Value)
            ?? throw new GearsException(GearsError.NotFound, $"The project has no {slug} environment.");

    /// <summary>
    /// The project's environments in order. A project from before environments were named gets
    /// its three (Development, Testing, Production) the first time, with their databases and
    /// applied commits.
    /// </summary>
    private List<GearsEnvironment> Records(GearsProject project)
    {
        var records = db.Find<GearsEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).OrderBy(e => e.Order).ToList();
        if (records.Count > 0)
            return records;
        lock (_gate)
        {
            records = db.Find<GearsEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).OrderBy(e => e.Order).ToList();
            if (records.Count > 0)
                return records;
            var legacy = db.Find<ProjectEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).ToList();
            foreach (var kind in Enum.GetValues<LegacyEnvironmentKind>())
            {
                var old = legacy.FirstOrDefault(e => e.Kind == kind);
                records.Add(db.Insert(new GearsEnvironment
                {
                    ProjectId = project.Id,
                    Slug = kind.ToString().ToLowerInvariant(),
                    Name = kind.ToString(),
                    Order = (int)kind,
                    ProtectedConnectionString = old?.ProtectedConnectionString,
                    AppliedCommit = old?.AppliedCommit,
                    AppliedAt = old?.AppliedAt
                }));
            }
            return records;
        }
    }

    private EnvironmentInfo Describe(GearsProject project, GearsEnvironment record)
    {
        var slug = new EnvironmentSlug(record.Slug);
        var configured = record.ProtectedConnectionString is { Length: > 0 };
        var connection = configured ? protector.Unprotect(record.ProtectedConnectionString!) : DefaultConnectionString(project, slug);
        return new EnvironmentInfo(slug, record.Name, record.Description, record.Order, connection is not null, !configured && connection is not null,
            Mask(connection), record.AppliedCommit, record.AppliedAt, Settings(project, slug)?.ResultLimit ?? DefaultResultLimit,
            Settings(project, slug)?.SchedulesOff != true);
    }

    private string? DefaultConnectionString(GearsProject project, EnvironmentSlug slug)
    {
        if (project.Provider is not (DataSourceProvider.Sqlite or DataSourceProvider.LiteDb))
            return null;
        // The folder must exist: EF's Migrate() won't create it.
        var folder = Directory.CreateDirectory(Path.Combine(options.Value.EnvironmentsPath, project.Slug)).FullName.Replace('\\', '/');
        return project.Provider switch
        {
            DataSourceProvider.Sqlite => $"Data Source={folder}/{slug}.db;Foreign Keys=True",
            DataSourceProvider.LiteDb => $"Filename={folder}/{slug}.litedb",
            _ => null
        };
    }

    /// <summary>Hides <c>Password=…</c> and <c>user:password@</c> in a connection string.</summary>
    public static string? Mask(string? connection)
    {
        if (connection is null)
            return null;
        var masked = System.Text.RegularExpressions.Regex.Replace(connection, @"(?i)(password|pwd)\s*=\s*[^;]*", "$1=****");
        return System.Text.RegularExpressions.Regex.Replace(masked, @"://([^:/@]+):[^@]*@", "://$1:****@");
    }
}
