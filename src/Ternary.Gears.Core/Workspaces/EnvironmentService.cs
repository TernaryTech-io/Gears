using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>An environment's database, as the Studio shows it.</summary>
/// <param name="Kind">Which environment.</param>
/// <param name="Configured">Whether it has a connection string (set, or the file default).</param>
/// <param name="IsDefault">Whether it uses the file database Gears picks for SQLite and LiteDB.</param>
/// <param name="ConnectionString">The connection string with any password masked.</param>
/// <param name="AppliedCommit">The commit last applied.</param>
/// <param name="AppliedAt">When.</param>
public sealed record EnvironmentInfo(EnvironmentKind Kind, bool Configured, bool IsDefault, string? ConnectionString, string? AppliedCommit, DateTime? AppliedAt);

/// <summary>Project environments' databases: connection strings (protected at rest) and what was applied.</summary>
public sealed class EnvironmentService(
    IDataSourceProvider<IGearsRecord, Key> db,
    ISecretProtector protector,
    LicenseService licenses,
    IOptions<WorkspaceOptions> options)
{
    /// <summary>The environment's connection string: the configured one, else a file default for SQLite and LiteDB, else <see langword="null"/>.</summary>
    public string? ConnectionString(GearsProject project, EnvironmentKind kind)
    {
        var record = Find(project, kind);
        if (record?.ProtectedConnectionString is { Length: > 0 } stored)
            return protector.Unprotect(stored);
        return DefaultConnectionString(project, kind);
    }

    /// <summary>What the Studio shows.</summary>
    public EnvironmentInfo Info(GearsProject project, EnvironmentKind kind)
    {
        var record = Find(project, kind);
        var configured = record?.ProtectedConnectionString is { Length: > 0 };
        var connection = ConnectionString(project, kind);
        return new EnvironmentInfo(kind, connection is not null, !configured && connection is not null, Mask(connection), record?.AppliedCommit, record?.AppliedAt);
    }

    /// <summary>Sets (or, with an empty value, clears) the connection string.</summary>
    public EnvironmentInfo SetConnectionString(GearsProject project, EnvironmentKind kind, string? connectionString)
    {
        licenses.EnsureWritable();
        var record = Find(project, kind) ?? db.Insert(new ProjectEnvironment { ProjectId = project.Id, Kind = kind });
        record.ProtectedConnectionString = string.IsNullOrWhiteSpace(connectionString) ? null : protector.Protect(connectionString.Trim());
        db.Update(record);
        return Info(project, kind);
    }

    /// <summary>
    /// Raised when an environment's database was updated to a commit (a save, an update or a
    /// promotion), from inside the run that did it.
    /// </summary>
    public event Action<GearsProject, EnvironmentKind>? Applied;

    /// <summary>Records that <paramref name="commit"/> was applied.</summary>
    public void MarkApplied(GearsProject project, EnvironmentKind kind, string commit)
    {
        var record = Find(project, kind) ?? db.Insert(new ProjectEnvironment { ProjectId = project.Id, Kind = kind });
        record.AppliedCommit = commit;
        record.AppliedAt = DateTime.UtcNow;
        db.Update(record);
        Applied?.Invoke(project, kind);
    }

    /// <summary>Removes a deleted project's environments.</summary>
    public void DeleteAll(GearsProject project)
    {
        var records = db.Find<ProjectEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).ToList();
        if (records.Count > 0)
            db.Delete<ProjectEnvironment>(records);
    }

    private ProjectEnvironment? Find(GearsProject project, EnvironmentKind kind)
        => db.Find<ProjectEnvironment>(q => q.ToList()).FirstOrDefault(e => e.ProjectId == project.Id && e.Kind == kind);

    private string? DefaultConnectionString(GearsProject project, EnvironmentKind kind)
    {
        if (project.Provider is not (DataSourceProvider.SqlLite or DataSourceProvider.LiteDb))
            return null;
        // The folder must exist: EF's Migrate() won't create it.
        var folder = Directory.CreateDirectory(Path.Combine(options.Value.EnvironmentsPath, project.Slug)).FullName.Replace('\\', '/');
        var file = kind.ToString().ToLowerInvariant();
        return project.Provider switch
        {
            DataSourceProvider.SqlLite => $"Data Source={folder}/{file}.db;Foreign Keys=True",
            DataSourceProvider.LiteDb => $"Filename={folder}/{file}.litedb",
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
