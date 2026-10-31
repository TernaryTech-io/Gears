using Ternary.Data;

namespace Ternary.Gears.Records;

/// <summary>
/// The record interface of the Gears database. Records refer to each other by <see cref="Key"/>,
/// never by navigation, so the database works on every provider, including MongoDB and LiteDB.
/// </summary>
public interface IGearsRecord : IRecord
{
}

/// <summary>Where first-run setup stands.</summary>
public enum SetupState
{
    /// <summary>No license yet: only the setup endpoints answer.</summary>
    NotStarted,
    /// <summary>Activated, with a first admin.</summary>
    Complete
}

/// <summary>
/// The single row describing this Gears instance: its identity, its license and setup state.
/// </summary>
[DbTable("gears_instance")]
public class GearsInstance : RecordBase, IGearsRecord
{
    /// <summary>The instance id sent to the platform, generated once at setup.</summary>
    public Guid InstanceId { get; set; }

    /// <summary>The instance's display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Where setup stands.</summary>
    public SetupState Setup { get; set; }

    /// <summary>The current signed license token (JWS).</summary>
    public string? License { get; set; }

    /// <summary>When the instance last checked in successfully.</summary>
    public DateTime? LastCheckIn { get; set; }

    /// <summary>The last check-in error, cleared on success.</summary>
    public string? LastCheckInError { get; set; }
}

/// <summary>
/// A sign-in from an external identity provider linked to a user: the Ternary platform first,
/// SSO later. A record of its own, not an owned list on the user, so updating a user never
/// touches it (owned collections behave differently on every provider; see D9).
/// </summary>
[DbTable("gears_user_logins")]
public class UserLogin : RecordBase, IGearsRecord
{
    /// <summary>The user.</summary>
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>The provider: <see cref="GearsUser.TernaryProvider"/>, or an SSO scheme name.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public string Provider { get; set; } = string.Empty;

    /// <summary>The user's id at that provider.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public string Subject { get; set; } = string.Empty;
}

/// <summary>A person who can sign in to this instance.</summary>
[DbTable("gears_users")]
public class GearsUser : RecordBase, IGearsRecord
{
    /// <summary>The <see cref="UserLogin.Provider"/> for Ternary platform accounts.</summary>
    public const string TernaryProvider = "ternary";

    /// <summary>The sign-in email, stored lower-case.</summary>
    [DbIndex(Unique = true)]
    public string Email { get; set; } = string.Empty;

    /// <summary>The display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The local password hash, or <see langword="null"/> for external-only users.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>The user must set a new password before doing anything else.</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>Manages users, the license and settings. Admins always take a builder seat.</summary>
    public bool IsAdmin { get; set; }

    /// <summary>A disabled user can't sign in and takes no seat.</summary>
    public bool Disabled { get; set; }
}

/// <summary>A role on one project. Ordered from least to most access.</summary>
public enum ProjectRole
{
    /// <summary>Reads data and views. Takes no seat.</summary>
    Viewer,
    /// <summary>Creates, updates and deletes data in the project's apps. An editor seat.</summary>
    Editor,
    /// <summary>Edits models, views and workflows in the Studio, and promotes. A builder seat.</summary>
    Builder,
    /// <summary>A Builder who can also clone and push with the CLI. A builder seat.</summary>
    Developer,
    /// <summary>Everything in the project, including members and environments. A builder seat.</summary>
    Owner
}

/// <summary>A user's role on a project.</summary>
[DbTable("gears_project_members")]
public class ProjectMember : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The user.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>The role.</summary>
    public ProjectRole Role { get; set; }
}

/// <summary>A Gears project: one model library, its repository and environments.</summary>
[DbTable("gears_projects")]
public class GearsProject : RecordBase, IGearsRecord
{
    /// <summary>The display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The URL- and folder-safe name, unique on the instance.</summary>
    [DbIndex(Unique = true)]
    public string Slug { get; set; } = string.Empty;

    /// <summary>What the project is for.</summary>
    public string? Description { get; set; }

    /// <summary>The root namespace of the generated solution.</summary>
    public string RootNamespace { get; set; } = string.Empty;

    /// <summary>The provider every environment's database uses (one per project in v1).</summary>
    public DataSourceProvider Provider { get; set; } = DataSourceProvider.PgSql;
}

/// <summary>A project's environment.</summary>
public enum EnvironmentKind
{
    /// <summary>Where Studio edits and pushes land.</summary>
    Development,
    /// <summary>Promoted from Development (Phase 6).</summary>
    Testing,
    /// <summary>Promoted from Testing (Phase 6).</summary>
    Production
}

/// <summary>One environment of a project: its database and the commit applied to it.</summary>
[DbTable("gears_environments")]
public class ProjectEnvironment : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>Which environment.</summary>
    public EnvironmentKind Kind { get; set; }

    /// <summary>The database connection string, protected (see <c>ISecretProtector</c>). Empty until configured.</summary>
    public string? ProtectedConnectionString { get; set; }

    /// <summary>The commit whose migrations were last applied to this database.</summary>
    public string? AppliedCommit { get; set; }

    /// <summary>When the database was last updated.</summary>
    public DateTime? AppliedAt { get; set; }
}

/// <summary>The spec at one commit: a cache of <c>.gears/model.json</c>, which stays the source of truth.</summary>
[DbTable("gears_project_specs")]
public class ProjectSpec : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The commit.</summary>
    public string Commit { get; set; } = string.Empty;

    /// <summary>The spec JSON (Ternary.Code <c>CodeAssembly</c>).</summary>
    public string Spec { get; set; } = string.Empty;

    /// <summary>Where the change came from.</summary>
    public string Origin { get; set; } = "studio";

    /// <summary>Who made it.</summary>
    public Key AuthorId { get; set; } = Key.NewKey();

    /// <summary>The commit message.</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>How a build run ended.</summary>
public enum BuildStatus
{
    /// <summary>Waiting for the project's previous run.</summary>
    Queued,
    /// <summary>Running.</summary>
    Running,
    /// <summary>Finished; the change was committed (and applied, when the database is configured).</summary>
    Succeeded,
    /// <summary>The change was committed, but the database couldn't be updated (see the log).</summary>
    Warning,
    /// <summary>Failed; the working copy was reset and nothing was committed.</summary>
    Failed
}

/// <summary>One generate, build, migrate and commit run for a project, with its log.</summary>
[DbTable("gears_build_runs")]
public class BuildRun : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>Who started it.</summary>
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>What it does, e.g. "Save model" or "Update Development database".</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Where it stands.</summary>
    public BuildStatus Status { get; set; }

    /// <summary>The commit it produced, if any.</summary>
    public string? Commit { get; set; }

    /// <summary>The log, one step per line.</summary>
    public string Log { get; set; } = string.Empty;

    /// <summary>When it started running.</summary>
    public DateTime? Started { get; set; }

    /// <summary>When it finished.</summary>
    public DateTime? Finished { get; set; }
}

/// <summary>A personal access token for the CLI. Only its hash is stored.</summary>
[DbTable("gears_access_tokens")]
public class AccessToken : RecordBase, IGearsRecord
{
    /// <summary>The owner.</summary>
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>A label, such as the machine it's used on.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The SHA-256 hash of the token, hex.</summary>
    [DbIndex(Unique = true)]
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>The first characters of the token, to recognize it in lists.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>When it stops working, if ever.</summary>
    public DateTime? Expires { get; set; }

    /// <summary>When it was last used.</summary>
    public DateTime? LastUsed { get; set; }
}

/// <summary>Where a saved query came from in the query page.</summary>
public enum SavedQueryMode
{
    /// <summary>The filter builder: <see cref="SavedQuery.Definition"/> is a <c>QueryModel</c> as JSON.</summary>
    Builder,
    /// <summary>The editor: <see cref="SavedQuery.Definition"/> is the query text.</summary>
    Editor
}

/// <summary>A query saved on a project's query page: its author's, or shared with every member.</summary>
[DbTable("gears_saved_queries")]
public class SavedQuery : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>Who saved it.</summary>
    public Key OwnerId { get; set; } = Key.NewKey();

    /// <summary>Its name in the list.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Whether every member of the project sees it, not just its author.</summary>
    public bool Shared { get; set; }

    /// <summary>The builder or the editor.</summary>
    public SavedQueryMode Mode { get; set; }

    /// <summary>The environment it was written against.</summary>
    public EnvironmentKind Environment { get; set; }

    /// <summary>The query: builder JSON or editor text (see <see cref="Mode"/>).</summary>
    public string Definition { get; set; } = string.Empty;

    /// <summary>When it was last saved.</summary>
    public DateTime Updated { get; set; }
}
