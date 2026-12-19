using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;

namespace Ternary.Gears.Server.Endpoints;

// What the API sends. Ids are the record keys as hex strings.

/// <summary>A user; <paramref name="AdminSource"/> names the identity provider whose group mapping made them admin.</summary>
public sealed record UserDto(string Id, string Email, string Name, bool IsAdmin, bool Disabled, bool MustChangePassword, bool HasPassword, string[] ExternalLogins, SeatKind Seat,
    bool BreakGlass, DateTime? LastSignIn, string? AdminSource = null, string? DisabledBy = null, bool SecondFactor = false,
    bool MustSetUpSecondFactor = false)
{
    public static UserDto From(GearsUser user, Users.UserService users)
        => new(user.Id.ToString(), user.Email, user.Name, user.IsAdmin, user.Disabled, user.MustChangePassword,
            user.PasswordHash is not null, [.. users.LoginsOf(user.Id)], users.SeatOf(user),
            user.BreakGlass, user.LastSignIn is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null,
            user.IsAdmin ? users.ProviderName(user.AdminSource) : null, user.Disabled ? users.ProviderName(user.DisabledBy) : null,
            user.TotpSecret is not null, users.MustSetUpSecondFactor(user));
}

public sealed record ProjectDto(string Id, string Name, string Slug, string? Description, string RootNamespace, DataSourceProvider Provider, ProjectRole Role, DateTime Created)
{
    public static ProjectDto From(ProjectAccess access)
        => new(access.Project.Id.ToString(), access.Project.Name, access.Project.Slug, access.Project.Description,
            access.Project.RootNamespace, access.Project.Provider, access.Role, access.Project.Version.CreatedAt);
}

/// <summary>Someone on a project: their highest role, the one given them by hand, and the groups that give one (AU12).</summary>
public sealed record MemberDto(string UserId, string Email, string Name, ProjectRole Role, ProjectRole? Direct = null, IReadOnlyList<MemberVia>? Via = null);

public sealed record TokenDto(string Id, string Name, string Prefix, DateTime Created, DateTime? Expires, DateTime? LastUsed)
{
    public static TokenDto From(AccessToken token)
        => new(token.Id.ToString(), token.Name, token.Prefix, token.Version.CreatedAt, token.Expires, token.LastUsed);
}

public sealed record LicenseDto(
    LicenseState State, bool ReadOnly, bool GrowthBlocked, Edition? Edition, string? Organization,
    EditionLimits? Limits, LicenseUsage Usage, bool Offline, DateTimeOffset? Expires, DateTime? LastCheckIn,
    string? Error, LicensingMode Mode, string? InstanceName, Guid? InstanceId)
{
    public static LicenseDto From(LicenseStatus status, GearsInstance? instance, LicensingMode mode)
        => new(status.State, status.ReadOnly, status.GrowthBlocked, status.Claims?.Edition, status.Claims?.OrganizationName,
            status.Claims?.Limits, status.Usage, status.Claims?.Offline ?? false, status.Claims?.Expires, instance?.LastCheckIn,
            status.Error, mode, instance?.Name, instance?.InstanceId);
}

public sealed record DeviceDto(string DeviceCode, string UserCode, string VerificationUri, string? VerificationUriComplete, int ExpiresIn, int Interval)
{
    public static DeviceDto From(DeviceAuthorization authorization)
        => new(authorization.DeviceCode, authorization.UserCode, authorization.VerificationUri,
            authorization.VerificationUriComplete, authorization.ExpiresIn, authorization.Interval);
}

public sealed record PollDto(DeviceTokenStatus Status, UserDto? User);

/// <summary>A signed-in session; <paramref name="Current"/> is the one asking; <paramref name="Provider"/> the identity provider's name, for a sign-in through one.</summary>
public sealed record SessionDto(string Id, DateTime Created, DateTime LastSeen, DateTime AbsoluteExpiry, string Method, string? Ip, string? UserAgent, bool Current,
    string? Provider = null)
{
    public static SessionDto From(GearsSession session, Ternary.Data.Key? current, IReadOnlyDictionary<string, string>? providerNames = null)
        => new(session.Id.ToString(), Utc(session.Created), Utc(session.LastSeen), Utc(session.AbsoluteExpiry), session.Method,
            session.Ip, session.UserAgent, session.Id == current,
            session.Provider is { } provider ? providerNames?.GetValueOrDefault(provider) ?? provider : null);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}

// What the API accepts.

public sealed record StartActivationRequest(string SetupCode, string InstanceName, string? Email, string? Name, string? Password);
public sealed record CompleteActivationRequest(string SetupCode, string DeviceCode);
public sealed record OfflineSetupRequest(string SetupCode, string License, string InstanceName, string Email, string Name, string Password);
public sealed record LoginRequest(string Email, string Password);
public sealed record RecoverRequest(string? RecoveryCode, string? Email, string? Password);
public sealed record ChangePasswordRequest(string? CurrentPassword, string NewPassword);

/// <summary>The right password, for an account with a second factor: the challenge to send its code with (AU10).</summary>
public sealed record SecondFactorChallengeDto(bool SecondFactor, string Challenge);

/// <summary>A second factor's code for a sign-in's challenge: the authenticator's, or a recovery code.</summary>
public sealed record SecondFactorLoginRequest(string? Challenge, string? Code);

/// <summary>A code from the authenticator.</summary>
public sealed record SecondFactorCodeRequest(string? Code);

/// <summary>Your password, to turn your second factor off.</summary>
public sealed record SecondFactorDisableRequest(string? Password);

/// <summary>Recovery codes, shown this once.</summary>
public sealed record RecoveryCodesDto(IReadOnlyList<string> RecoveryCodes);
public sealed record UpdateMeRequest(string Name);
public sealed record CreateUserRequest(string Email, string Name, string? Password, bool IsAdmin);
public sealed record UpdateUserRequest(string? Name, bool? IsAdmin, bool? Disabled, bool? BreakGlass);
public sealed record CreateTokenRequest(string Name, int? ExpiresInDays);
/// <param name="ConnectionString">The Development database's; needed unless the provider uses a file (SQLite, LiteDB).</param>
public sealed record CreateProjectRequest(string Name, string? Description, DataSourceProvider? Provider, string? ConnectionString);
public sealed record UpdateProjectRequest(string? Name, string? Description);
public sealed record SetMemberRequest(ProjectRole Role);

/// <summary>A server group to make or save: its name and what it's for.</summary>
public sealed record GroupRequest(string Name, string? Description);

/// <summary>The role a server group gives on a project.</summary>
public sealed record GroupRoleRequest(ProjectRole Role);

/// <summary>An environment's app for a user or a server group (AU11): name one.</summary>
public sealed record AppGrantRequest(string? Environment, string? UserId, string? GroupId);

/// <summary>The apps someone can open (AU11); <paramref name="Studio"/> when the Studio is theirs too (an admin, or on a project).</summary>
public sealed record AppsDto(bool Studio, IReadOnlyList<AppListDto> Apps);

/// <summary>An app someone can open: the project, whether they're on it, and the environments whose apps they open.</summary>
public sealed record AppListDto(string ProjectId, string Name, string? Description, bool Member, IReadOnlyList<RuntimeEnvironment> Environments);

/// <summary>The server groups a group name stands for in an environment: none for nobody.</summary>
public sealed record GroupMapRequest(IReadOnlyList<string> GroupIds);

/// <summary>
/// A group name in an environment (AU12): what it stands for there, and whether the project's
/// pages, models or files use it. A used name with no group holds nobody.
/// </summary>
public sealed record EnvironmentGroupDto(string Name, bool Mapped, IReadOnlyList<GroupRef> Groups, IReadOnlyList<string> Members, bool Used);
public sealed record LicenseFileRequest(string License);
