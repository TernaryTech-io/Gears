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

    /// <summary>
    /// Only break-glass admins sign in with a password; everyone else uses an identity provider
    /// (Authentication plan, AU3). Off by default.
    /// </summary>
    public bool PasswordsForBreakGlassOnly { get; set; }

    /// <summary>
    /// How long access tokens last, in days, for people who sign in through an identity provider
    /// (Authentication plan, AU8), so someone removed there loses CLI access in time. 0 means
    /// <see cref="Users.AccessTokenService.DefaultSsoTokenDays"/>.
    /// </summary>
    public int SsoTokenDays { get; set; }

    /// <summary>
    /// Break-glass admins need a second factor (an authenticator code) to sign in with their
    /// password (AU10, decision 9). Off by default; one without it sets it up at the next sign-in.
    /// </summary>
    public bool RequireSecondFactorForBreakGlass { get; set; }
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

    /// <summary>
    /// The <see cref="IdentityProvider"/>'s id (not its slug, which can change), or
    /// <see cref="GearsUser.TernaryProvider"/> from earlier versions.
    /// </summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public string Provider { get; set; } = string.Empty;

    /// <summary>The user's id at that provider (OpenID Connect's <c>sub</c>), which never changes, unlike an email.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public string Subject { get; set; } = string.Empty;

    /// <summary>
    /// The issuer that vouched for <see cref="Subject"/>. A subject is unique only within its
    /// issuer, so a provider whose issuer is changed doesn't match its old links.
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// The user's <c>userName</c> at the provider, when the provider provisions over SCIM (AU9):
    /// what it looks users up by. <see langword="null"/> for a link made only at sign-in.
    /// </summary>
    public string? ScimUserName { get; set; }
}

/// <summary>A person who can sign in to this instance.</summary>
[DbTable("gears_users")]
public class GearsUser : RecordBase, IGearsRecord
{
    /// <summary>
    /// The <see cref="UserLogin.Provider"/> earlier versions gave Ternary platform accounts. Ternary
    /// accounts no longer sign in, and their links are ignored.
    /// </summary>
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

    /// <summary>
    /// A break-glass admin: always signs in with a password, whatever other sign-in is set up, and
    /// is never linked to an identity provider. Gears keeps at least one enabled.
    /// </summary>
    public bool BreakGlass { get; set; }

    /// <summary>When the user last signed in, or <see langword="null"/> if never.</summary>
    public DateTime? LastSignIn { get; set; }

    /// <summary>
    /// The <see cref="IdentityProvider"/> whose group mapping made the user an admin (AU4), which
    /// takes it away when the group goes; <see langword="null"/> when it was given by hand.
    /// </summary>
    public string? AdminSource { get; set; }

    /// <summary>
    /// The <see cref="IdentityProvider"/> whose sign-in created the user (just-in-time), or
    /// <see langword="null"/> for a user made by hand or at setup.
    /// </summary>
    public string? CreatedBy { get; set; }

    /// <summary>
    /// The <see cref="IdentityProvider"/> that turned the user off over SCIM (AU9), which can turn
    /// them on again; <see langword="null"/> when disabled by hand, which only an admin undoes.
    /// </summary>
    public string? DisabledBy { get; set; }

    /// <summary>
    /// The authenticator's TOTP secret, protected (AU10): a password sign-in needs a code from it
    /// too. <see langword="null"/> without a second factor.
    /// </summary>
    public string? TotpSecret { get; set; }

    /// <summary>A secret being set up, protected, until a code from it confirms it.</summary>
    public string? TotpPendingSecret { get; set; }

    /// <summary>The last time step whose code was used, so each code works once.</summary>
    public long TotpLastStep { get; set; }

    /// <summary>The unused recovery codes' SHA-256 hashes, separated by spaces.</summary>
    public string? TotpRecoveryCodes { get; set; }

    /// <summary>When the second factor was set up, in UTC.</summary>
    public DateTime? TotpEnabledAt { get; set; }
}

/// <summary>
/// A signed-in Studio session (Authentication plan, AU2). The cookie carries only its id; the
/// authentication ticket is kept here, so a session can be ended from the server.
/// </summary>
[DbTable("gears_sessions")]
public class GearsSession : RecordBase, IGearsRecord
{
    /// <summary>The user.</summary>
    [DbIndex]
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>How they signed in: <c>password</c>, <c>setup</c>, <c>recovery</c> or <c>sso</c>.</summary>
    public string Method { get; set; } = string.Empty;

    /// <summary>The <see cref="IdentityProvider"/>'s id, for a sign-in through one.</summary>
    public string? Provider { get; set; }

    /// <summary>The user's subject at the identity provider, for its logout (AU5).</summary>
    public string? ProviderSubject { get; set; }

    /// <summary>The identity provider's session id (<c>sid</c>), when it sent one, for its logout (AU5).</summary>
    public string? ProviderSessionId { get; set; }

    /// <summary>
    /// The ID token of the sign-in, protected with Data Protection: the <c>id_token_hint</c> when
    /// signing out at the provider too (AU5). Nothing else uses it.
    /// </summary>
    public string? ProviderIdToken { get; set; }

    /// <summary>When they signed in, in UTC.</summary>
    public DateTime Created { get; set; }

    /// <summary>When the session was last used, in UTC (updated at most once a minute).</summary>
    public DateTime LastSeen { get; set; }

    /// <summary>When it ends however active, in UTC.</summary>
    public DateTime AbsoluteExpiry { get; set; }

    /// <summary>The client's address when last seen.</summary>
    public string? Ip { get; set; }

    /// <summary>The browser's user agent, shortened.</summary>
    public string? UserAgent { get; set; }

    /// <summary>The authentication ticket, serialized and protected with Data Protection.</summary>
    public string Ticket { get; set; } = string.Empty;
}

/// <summary>The kinds of identity provider.</summary>
public enum IdentityProviderKind
{
    /// <summary>OpenID Connect (AU3).</summary>
    Oidc,
    /// <summary>SAML 2.0 (AU6): Department and Enterprise.</summary>
    Saml,
    /// <summary>GitHub's OAuth 2 sign-in, with github.com or GitHub Enterprise Server (AU7).</summary>
    GitHub
}

/// <summary>Whose OpenID Connect provider it is, for that provider's own rules (AU7).</summary>
public enum IdentityProviderVendor
{
    /// <summary>Any provider (Pocket ID, FusionAuth, Keycloak…).</summary>
    Generic,
    /// <summary>Google: the Workspace domain (<c>hd</c>) checks the allowed domains and is the group mappings match.</summary>
    Google,
    /// <summary>Microsoft Entra ID: the user is the tenant's object id (<c>oid</c>), tenants are checked, and groups past Entra's limit are read from Graph.</summary>
    Entra
}

/// <summary>
/// An identity provider people sign in to the Studio with (Authentication plan, AU3). Set up per
/// instance in Settings › Sign-in. Each enabled one is an authentication scheme, with its callback
/// at <c>/api/auth/sso/{Slug}/callback</c>.
/// </summary>
[DbTable("gears_identity_providers")]
public class IdentityProvider : RecordBase, IGearsRecord
{
    /// <summary>The name on the sign-in button.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The provider's part of its addresses: lower-case letters, digits and hyphens.</summary>
    [DbIndex(Unique = true)]
    public string Slug { get; set; } = string.Empty;

    /// <summary>What it speaks.</summary>
    public IdentityProviderKind Kind { get; set; }

    /// <summary>Whose OpenID Connect provider it is (AU7); found from the issuer unless set.</summary>
    public IdentityProviderVendor Vendor { get; set; }

    /// <summary>
    /// Entra (AU7): the tenant ids that may sign in, separated by spaces; needed with a multi-tenant
    /// issuer (<c>organizations</c> or <c>common</c>).
    /// </summary>
    public string? AllowedTenants { get; set; }

    /// <summary>Whether people can sign in with it.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The issuer, whose <c>/.well-known/openid-configuration</c> describes the provider; for SAML,
    /// the provider's entity id.
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>The client id Gears is registered under; for SAML, Gears' own entity id at the provider.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>The client secret, protected (see <c>ISecretProtector</c>).</summary>
    public string? ClientSecret { get; set; }

    /// <summary>The scopes asked for, separated by spaces.</summary>
    public string Scopes { get; set; } = "openid profile email";

    /// <summary>The claim holding the email; for SAML, the attribute's name.</summary>
    public string EmailClaim { get; set; } = "email";

    /// <summary>The claim holding the display name; for SAML, the attribute's name.</summary>
    public string NameClaim { get; set; } = "name";

    /// <summary>The claim holding the user's groups (for AU4's mappings); for SAML, the attribute's name.</summary>
    public string GroupsClaim { get; set; } = "groups";

    /// <summary>SAML (AU6): where the provider's metadata was read from, to read it again.</summary>
    public string? SamlMetadataUrl { get; set; }

    /// <summary>SAML: the provider's single sign-on address (HTTP-Redirect binding).</summary>
    public string? SamlSsoUrl { get; set; }

    /// <summary>SAML: the provider's single logout address (HTTP-Redirect binding), if it has one.</summary>
    public string? SamlSloUrl { get; set; }

    /// <summary>SAML: the provider's signing certificates, base64 DER, one a line. Only these are trusted.</summary>
    public string? SamlCertificates { get; set; }

    /// <summary>
    /// SAML: Gears' own certificate for this provider (PKCS #12, base64, protected): it signs Gears'
    /// requests and decrypts encrypted assertions. Made when the provider is added.
    /// </summary>
    public string? SamlSpCertificate { get; set; }

    /// <summary>SAML: the attribute that holds the user's immutable id, or empty for the persistent NameID.</summary>
    public string? SubjectAttribute { get; set; }

    /// <summary>
    /// SAML: the provider vouches for its users' emails, so they count as verified (SAML has no
    /// <c>email_verified</c>). Off by default.
    /// </summary>
    public bool TrustEmails { get; set; }

    /// <summary>Creates a Gears user at first sign-in (just-in-time), within the license's viewer cap.</summary>
    public bool JustInTime { get; set; }

    /// <summary>
    /// Links an existing Gears user with the same email at first sign-in, when the email is
    /// verified and its domain is allowed. Off by default.
    /// </summary>
    public bool LinkByVerifiedEmail { get; set; }

    /// <summary>
    /// The email domains, separated by spaces or commas, that just-in-time users and linking by
    /// email accept. Empty for any.
    /// </summary>
    public string? AllowedDomains { get; set; }

    /// <summary>
    /// <c>amr</c> values, separated by spaces or commas, of which a token must carry one (a
    /// second factor, say). Empty for no requirement.
    /// </summary>
    public string? RequiredAmr { get; set; }

    /// <summary>The <c>acr_values</c> to ask for, or empty.</summary>
    public string? AcrValues { get; set; }

    /// <summary>
    /// Lets in people the provider created (just in time) whose groups match none of its mappings.
    /// Off by default: once a provider has mappings, they decide who gets in (AU4).
    /// </summary>
    public bool AllowUnmapped { get; set; }

    /// <summary>
    /// Signing out of Gears goes on to the provider's sign-out page (its <c>end_session_endpoint</c>),
    /// so its session ends too (AU5).
    /// </summary>
    public bool SignOutAtProvider { get; set; }

    /// <summary>When the settings last changed, in UTC.</summary>
    public DateTime Updated { get; set; }

    /// <summary>
    /// The SHA-256 of the bearer token the provider provisions with over SCIM (AU9), or
    /// <see langword="null"/> when it doesn't. The token itself is shown once, when made.
    /// Not indexed: an instance has a handful of providers, and an index on a column added to a
    /// table older Gears made stops the server starting (creating the database makes indexes
    /// before <c>UpdateTables</c> adds the column).
    /// </summary>
    public string? ScimTokenHash { get; set; }

    /// <summary>When the SCIM token was made, in UTC.</summary>
    public DateTime? ScimTokenCreated { get; set; }

    /// <summary>When the provider last sent a SCIM request, in UTC (updated at most every few minutes).</summary>
    public DateTime? ScimLastUsed { get; set; }
}

/// <summary>
/// A group an identity provider sent over SCIM (AU9). It gives nothing by itself: the provider's
/// group mappings match its name or id, as they match a groups claim at sign-in.
/// </summary>
[DbTable("gears_scim_groups")]
public class ScimGroup : RecordBase, IGearsRecord
{
    /// <summary>The <see cref="IdentityProvider"/>'s id.</summary>
    [DbIndex]
    public string Provider { get; set; } = string.Empty;

    /// <summary>The group's name at the provider (<c>displayName</c>).</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The provider's own id for the group (<c>externalId</c>), if it sent one.</summary>
    public string? ExternalId { get; set; }
}

/// <summary>A user in a <see cref="ScimGroup"/>.</summary>
[DbTable("gears_scim_group_members")]
public class ScimGroupMember : RecordBase, IGearsRecord
{
    /// <summary>The <see cref="ScimGroup"/>.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key ScimGroupId { get; set; } = Key.NewKey();

    /// <summary>The user.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key UserId { get; set; } = Key.NewKey();
}

/// <summary>What happened in a <see cref="SignInEvent"/>.</summary>
public enum SignInOutcome
{
    /// <summary>Signed in.</summary>
    Success,
    /// <summary>The password was wrong.</summary>
    WrongPassword,
    /// <summary>No user has the email.</summary>
    UnknownEmail,
    /// <summary>The user is disabled.</summary>
    Disabled,
    /// <summary>The user has no password.</summary>
    NoPassword,
    /// <summary>Refused, after too many failures, without checking the password.</summary>
    LockedOut,
    /// <summary>Signed out.</summary>
    SignedOut,
    /// <summary>The password was set from the server (<c>reset-admin</c>) or by the recovery link.</summary>
    PasswordReset,
    /// <summary>Sessions were ended: by the user, an admin, a password change, or disabling the user.</summary>
    SessionsEnded,
    /// <summary>The identity provider's answer failed a check (signature, issuer, audience, expiry, nonce, state); the event's detail says which.</summary>
    SsoFailed,
    /// <summary>No Gears user is linked to the identity provider's account, and none could be created or matched.</summary>
    NotLinked,
    /// <summary>The identity provider's email belongs to another Gears user.</summary>
    EmailTaken,
    /// <summary>The identity provider sent no email.</summary>
    NoEmail,
    /// <summary>The email isn't verified, and linking by email or the allowed domains need it to be.</summary>
    EmailNotVerified,
    /// <summary>The email's domain isn't one the identity provider allows.</summary>
    DomainNotAllowed,
    /// <summary>The license has no room for a new user.</summary>
    NoRoom,
    /// <summary>The identity provider didn't say the user used a second factor the provider requires (<c>amr</c>).</summary>
    MfaRequired,
    /// <summary>Only break-glass admins may sign in with a password.</summary>
    PasswordNotAllowed,
    /// <summary>The account is linked to a different Gears user.</summary>
    AlreadyLinked,
    /// <summary>An identity provider's account was linked to the user.</summary>
    Linked,
    /// <summary>An identity provider's account was unlinked from the user.</summary>
    Unlinked,
    /// <summary>The user's groups match none of the provider's mappings, and the provider lets in only people who match one.</summary>
    NoMapping,
    /// <summary>The identity provider ended the session: its back- or front-channel logout (AU5).</summary>
    SignedOutByProvider,
    /// <summary><c>gears login</c> got an access token, approved in the browser or with a device code (AU8).</summary>
    CliSignedIn,
    /// <summary>An identity provider created, changed or turned on a user over SCIM (AU9).</summary>
    Provisioned,
    /// <summary>An identity provider turned a user off, or removed them, over SCIM (AU9).</summary>
    Deprovisioned,
    /// <summary>The password was right, but the second factor's code wasn't (AU10).</summary>
    WrongCode,
    /// <summary>A second factor was set up, turned off, reset by an admin, or given new recovery codes (AU10).</summary>
    SecondFactorChanged
}

/// <summary>A sign-in, a failed one, or a sign-out, kept for <c>SignInLog.Retention</c>.</summary>
[DbTable("gears_sign_in_events")]
public class SignInEvent : RecordBase, IGearsRecord
{
    /// <summary>When, in UTC.</summary>
    [DbIndex]
    public DateTime At { get; set; }

    /// <summary>The user's id, or empty when no user matched.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>The email given (or the user's), lower-case.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>How: <c>password</c>, <c>setup</c>, <c>recovery</c>, <c>server</c> or <c>sso</c>.</summary>
    public string Method { get; set; } = string.Empty;

    /// <summary>The <see cref="IdentityProvider"/>'s id, for a sign-in through one.</summary>
    public string? Provider { get; set; }

    /// <summary>What happened.</summary>
    public SignInOutcome Outcome { get; set; }

    /// <summary>More about a failure, such as which check an identity provider's token failed.</summary>
    public string? Detail { get; set; }

    /// <summary>The client's IP address, as Gears saw it (through trusted proxies).</summary>
    public string? Ip { get; set; }

    /// <summary>The browser's user agent, shortened.</summary>
    public string? UserAgent { get; set; }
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

    /// <summary>
    /// Before AU12, the <see cref="IdentityProvider"/> whose mapping made the membership (AU4).
    /// Providers now give roles through server groups, so <c>GroupMigration</c> moves these into
    /// groups; a membership in memory with <c>group:{id}</c> here is one a group gives.
    /// </summary>
    public string? Source { get; set; }
}

/// <summary>
/// A User Group of one environment of one project, as File-Storage-Plan S6a had them. Since
/// Authentication plan AU12 groups are the server's (<see cref="ServerGroup"/>); these are only
/// read by <c>GroupMigration</c>, which converts them at start and then removes them.
/// </summary>
[DbTable("gears_groups")]
public class GearsGroup : RecordBase, IGearsRecord
{
    /// <summary>The longest name.</summary>
    public const int NameLength = 50;

    /// <summary>The project.</summary>
    [DbIndex(GroupId = 1)]
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    [DbIndex(GroupId = 1)]
    public string Environment { get; set; } = string.Empty;

    /// <summary>Its name, unique in the environment (case aside): Finance.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }
}

/// <summary>A member of a <see cref="GearsGroup"/>: only read by <c>GroupMigration</c> (AU12).</summary>
[DbTable("gears_group_members")]
public class GearsGroupMember : RecordBase, IGearsRecord
{
    /// <summary>The group.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key GroupId { get; set; } = Key.NewKey();

    /// <summary>The user.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>The <see cref="IdentityProvider"/> whose group mapping made it (AU4), or <see langword="null"/> when made by hand.</summary>
    public string? Source { get; set; }
}

/// <summary>
/// A group of users on the server (Authentication plan, AU12): managed by admins, filled by hand
/// or by identity providers' mappings. Projects give groups roles (<see cref="ProjectGroupRole"/>),
/// and each environment maps the group names its pages, models and files use to groups
/// (<see cref="EnvironmentGroupMap"/>); a name with no map is the group of that name.
/// </summary>
[DbTable("gears_server_groups")]
public class ServerGroup : RecordBase, IGearsRecord
{
    /// <summary>Its name, unique on the server (case aside): Finance.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }
}

/// <summary>A user in a <see cref="ServerGroup"/>.</summary>
[DbTable("gears_server_group_members")]
public class ServerGroupMember : RecordBase, IGearsRecord
{
    /// <summary>The group.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key GroupId { get; set; } = Key.NewKey();

    /// <summary>The user.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>
    /// The <see cref="IdentityProvider"/> whose mapping put them there, which keeps it in step at
    /// each sign-in; <see langword="null"/> when added by hand, which no provider touches.
    /// </summary>
    public string? Source { get; set; }
}

/// <summary>A role a <see cref="ServerGroup"/>'s members have on a project (AU12).</summary>
[DbTable("gears_project_groups")]
public class ProjectGroupRole : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The group.</summary>
    [DbIndex(GroupId = 1, Unique = true)]
    public Key GroupId { get; set; } = Key.NewKey();

    /// <summary>The role.</summary>
    public ProjectRole Role { get; set; }
}

/// <summary>
/// One environment's app, given to someone who isn't on the project (AU11): a user, or a server
/// group's members. They open the app as Viewers, and nothing of the project in the Studio.
/// </summary>
[DbTable("gears_app_grants")]
public class AppGrant : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    [DbIndex]
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The user given it (their key as text), or <see langword="null"/> for a group.</summary>
    public string? UserId { get; set; }

    /// <summary>The server group whose members are given it (its key as text), or <see langword="null"/> for a user.</summary>
    public string? GroupId { get; set; }
}

/// <summary>
/// A group name an environment's pages, models and files use, mapped to a <see cref="ServerGroup"/>
/// (AU12). A name can map to several groups; one with no map is the group of the same name.
/// </summary>
[DbTable("gears_environment_groups")]
public class EnvironmentGroupMap : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    [DbIndex(GroupId = 1)]
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    [DbIndex(GroupId = 1)]
    public string Environment { get; set; } = string.Empty;

    /// <summary>The name the project uses: Finance.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The server group it stands for here.</summary>
    public Key GroupId { get; set; } = Key.NewKey();
}

/// <summary>What a <see cref="GroupMapping"/> gives.</summary>
public enum GroupMappingTarget
{
    /// <summary>Instance admin.</summary>
    Admin,
    /// <summary>A role on a project: before AU12, converted by <c>GroupMigration</c> into a server group with that role.</summary>
    ProjectRole,
    /// <summary>A User Group of one environment: before AU12, converted by <c>GroupMigration</c>.</summary>
    UserGroup,
    /// <summary>Membership of a <see cref="ServerGroup"/> (AU12).</summary>
    Group
}

/// <summary>
/// A row of an identity provider's mapping table (Authentication plan, AU4): people whose groups
/// claim holds <see cref="Group"/> get the target, kept in step at each sign-in.
/// </summary>
[DbTable("gears_group_mappings")]
public class GroupMapping : RecordBase, IGearsRecord
{
    /// <summary>The <see cref="IdentityProvider"/>'s id.</summary>
    [DbIndex]
    public string Provider { get; set; } = string.Empty;

    /// <summary>The group's value in the claim, matched exactly (case too): an id where the provider has ids.</summary>
    public string Group { get; set; } = string.Empty;

    /// <summary>What it gives.</summary>
    public GroupMappingTarget Target { get; set; }

    /// <summary>The project, for a role or a User Group.</summary>
    public string? ProjectId { get; set; }

    /// <summary>The role, for <see cref="GroupMappingTarget.ProjectRole"/>; otherwise unused.</summary>
    public ProjectRole Role { get; set; }

    /// <summary>The <see cref="GearsGroup"/>, for <see cref="GroupMappingTarget.UserGroup"/>.</summary>
    public string? UserGroupId { get; set; }

    /// <summary>The <see cref="ServerGroup"/>, for <see cref="GroupMappingTarget.Group"/>.</summary>
    public string? GroupId { get; set; }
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

/// <summary>
/// The three fixed environments projects had before environments were named (2026-11-01). Only
/// <see cref="ProjectEnvironment"/> and <see cref="SavedQuery"/> rows written before then use it.
/// </summary>
public enum LegacyEnvironmentKind
{
    /// <summary>Where Studio edits and pushes land.</summary>
    Development,
    /// <summary>Promoted from Development.</summary>
    Testing,
    /// <summary>Promoted from Testing.</summary>
    Production
}

/// <summary>
/// One of the three fixed environments of a project, from before environments were named: its
/// database and the commit applied to it. Read once, to make a project's <see cref="GearsEnvironment"/>
/// rows (the Gears database can add tables but not yet columns); not written since.
/// </summary>
[DbTable("gears_environments")]
public class ProjectEnvironment : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>Which environment.</summary>
    public LegacyEnvironmentKind Kind { get; set; }

    /// <summary>The database connection string, protected (see <c>ISecretProtector</c>). Empty until configured.</summary>
    public string? ProtectedConnectionString { get; set; }

    /// <summary>The commit whose migrations were last applied to this database.</summary>
    public string? AppliedCommit { get; set; }

    /// <summary>When the database was last updated.</summary>
    public DateTime? AppliedAt { get; set; }
}

/// <summary>
/// One of a project's environments (up to five): its name, its place in the promote order, its
/// database and the commit applied to it. Development comes first (order 0), and Studio saves
/// and pushes land there; each other environment is promoted from the one before it.
/// </summary>
[DbTable("gears_project_environments")]
public class GearsEnvironment : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>How addresses and folders name it: <c>development</c>, <c>staging</c>. Fixed once made.</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>Its name, such as Staging.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }

    /// <summary>Its place in the promote order; Development is 0.</summary>
    public int Order { get; set; }

    /// <summary>The database connection string, protected (see <c>ISecretProtector</c>). Empty until configured.</summary>
    public string? ProtectedConnectionString { get; set; }

    /// <summary>The commit whose migrations were last applied to this database.</summary>
    public string? AppliedCommit { get; set; }

    /// <summary>When the database was last updated.</summary>
    public DateTime? AppliedAt { get; set; }
}

/// <summary>
/// A release of an environment: each time its database is brought to a commit (a promotion; on
/// Development, a model save or Update database; recreating it), numbered from 1 per environment.
/// The Environments page shows the latest as the environment's version, and lists them.
/// </summary>
[DbTable("gears_releases")]
public class GearsRelease : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>Its number in the environment: 1, 2, …</summary>
    public int Number { get; set; }

    /// <summary>The commit released.</summary>
    public string Commit { get; set; } = string.Empty;

    /// <summary>What released it, such as "Promote to Staging" or "Save model".</summary>
    public string What { get; set; } = string.Empty;

    /// <summary>Who released it.</summary>
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>Their name then, for the list.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>When.</summary>
    public DateTime At { get; set; }
}

/// <summary>
/// A NuGet feed node packages are fetched from (Project-Export-Plan step 6), the install's: an
/// address (a v3 service index, or a folder of <c>.nupkg</c> files), and for a private one a user
/// name and password or token, protected (see <c>ISecretProtector</c>). Tried in <see cref="Order"/>.
/// </summary>
[DbTable("gears_package_feeds")]
public class GearsPackageFeed : RecordBase, IGearsRecord
{
    /// <summary>Its name, unique: what a package's record says it came from.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>A v3 service index's address (<c>https://api.nuget.org/v3/index.json</c>), or a folder.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>For a private feed: the user name; none for a public one.</summary>
    public string? UserName { get; set; }

    /// <summary>For a private feed: the password or token, protected; none for a public one.</summary>
    public string? Password { get; set; }

    /// <summary>Its place among the feeds: the first that has a package gives it.</summary>
    public int Order { get; set; }
}

/// <summary>
/// A project's settings that came after <see cref="GearsProject"/> (the Gears database can add
/// tables but not yet columns): one row per project that has changed one.
/// </summary>
[DbTable("gears_project_settings")]
public class GearsProjectSettings : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>
    /// The app's name in its address (<c>/apps/{environment}/{stub}/</c>); <see langword="null"/>
    /// for the default, the project's name in kebab case.
    /// </summary>
    public string? AppStub { get; set; }
}

/// <summary>
/// An environment's settings that came after <see cref="GearsEnvironment"/> (the Gears database
/// can add tables but not yet columns): one row per environment that has changed one.
/// </summary>
[DbTable("gears_environment_settings")]
public class GearsEnvironmentSettings : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>
    /// The most rows a page's component reads at once (a table without pages, a CSV download);
    /// <see langword="null"/> for the default.
    /// </summary>
    public int? ResultLimit { get; set; }

    /// <summary>Whether its Schedule triggers are stopped (decision 41: they fire everywhere unless this is set).</summary>
    public bool SchedulesOff { get; set; }
}

/// <summary>
/// Which environment of a project: its slug (<c>development</c>, <c>staging</c>). Written as the
/// slug in JSON, addresses and folder names.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(EnvironmentSlugConverter))]
public readonly record struct EnvironmentSlug
{
    /// <summary>Every project's first environment, where Studio saves and pushes land.</summary>
    public static readonly EnvironmentSlug Development = new("development");

    /// <summary>A slug: lower-case letters, digits and dashes.</summary>
    /// <exception cref="ArgumentException">It isn't one.</exception>
    public EnvironmentSlug(string value)
    {
        if (!IsValid(value))
            throw new ArgumentException($"'{value}' isn't an environment slug.", nameof(value));
        Value = value;
    }

    /// <summary>The slug.</summary>
    public string Value { get; }

    /// <summary>Whether this is Development.</summary>
    public bool IsDevelopment => Value == Development.Value;

    /// <summary>Lower-case letters, digits and dashes, starting with a letter, at most 40 long.</summary>
    public static bool IsValid(string? value)
        => value is { Length: > 0 and <= 40 } && char.IsAsciiLetterLower(value[0]) && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>The slug for a name, such as Staging → staging, "User Acceptance" → user-acceptance.</summary>
    public static string FromName(string name)
    {
        var slug = System.Text.RegularExpressions.Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40)
            slug = slug[..40].TrimEnd('-');
        return slug.Length > 0 && char.IsAsciiLetterLower(slug[0]) ? slug : $"env-{slug}".TrimEnd('-');
    }

    /// <summary>Reads a slug from an address or query string, in any case (Testing → testing).</summary>
    public static bool TryParse(string? value, out EnvironmentSlug slug)
    {
        var lower = value?.Trim().ToLowerInvariant();
        slug = IsValid(lower) ? new EnvironmentSlug(lower!) : default;
        return IsValid(lower);
    }

    public override string ToString() => Value;
}

/// <summary>Writes an <see cref="EnvironmentSlug"/> as its slug, and reads one case-insensitively.</summary>
public sealed class EnvironmentSlugConverter : System.Text.Json.Serialization.JsonConverter<EnvironmentSlug>
{
    public override EnvironmentSlug Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        => new((reader.GetString() ?? string.Empty).ToLowerInvariant());

    public override void Write(System.Text.Json.Utf8JsonWriter writer, EnvironmentSlug value, System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Value);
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

/// <summary>Who an Api Key acts for (see Gears-Plan.md, "API Builder").</summary>
public enum ApiKeyKind
{
    /// <summary>A service, such as an automation: made by a Builder, limited to the Api Endpoints.</summary>
    Service,
    /// <summary>The user who made it: limited to the Api Endpoints and their role on the project.</summary>
    User
}

/// <summary>
/// A key that calls an environment's app API from outside the Studio, through Gears' proxy. Only
/// its hash is stored. It reaches only <c>/apps/…</c>, never the rest of Gears' API.
/// </summary>
[DbTable("gears_api_keys")]
public class ApiKey : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug: the key only reaches that environment's app.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>Who it acts for.</summary>
    public ApiKeyKind Kind { get; set; }

    /// <summary>A label, such as the service it's for.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Who made it; for a user key, also who it acts as.</summary>
    public Key CreatedBy { get; set; } = Key.NewKey();

    /// <summary>The SHA-256 hash of the key, hex.</summary>
    [DbIndex(Unique = true)]
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>The first characters of the key, to recognize it in lists.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>When it was last used (to within a few minutes).</summary>
    public DateTime? LastUsed { get; set; }
}

/// <summary>
/// An environment's API documentation: the OpenAPI document Gears built for what its Api Keys may
/// do at its commit (see Api-Documentation-Plan.md). One per environment, rebuilt when the
/// environment moves to another commit; one whose JSON hasn't changed isn't written again.
/// </summary>
[DbTable("gears_api_specs")]
public class GearsApiSpec : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The commit it describes.</summary>
    public string Commit { get; set; } = string.Empty;

    /// <summary>The environment's release then (<c>v12</c>), the document's version.</summary>
    public string Release { get; set; } = string.Empty;

    /// <summary>Whether <c>.gears/api.json</c> at <see cref="Commit"/> publishes it: anyone with its address reads it.</summary>
    public bool Published { get; set; }

    /// <summary>The OpenAPI 3.1 document, as JSON.</summary>
    public string Json { get; set; } = string.Empty;

    /// <summary>The SHA-256 hash of <see cref="Json"/>, hex: its ETag.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>
    /// What it was built from (the commit, the release, the names it shows and the builder's
    /// revision), to know when it's out of date without building it again.
    /// </summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>When it was built.</summary>
    public DateTime BuiltAt { get; set; }

    /// <summary>Why: <c>applied</c> (a save, an update or a promotion) or <c>requested</c> (missing or out of date when read).</summary>
    public string Reason { get; set; } = string.Empty;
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

    /// <summary>
    /// Not used: saved queries open in the environment selected in the Studio. Kept so rows
    /// written before environments were named still read.
    /// </summary>
    public LegacyEnvironmentKind Environment { get; set; }

    /// <summary>The query: builder JSON or editor text (see <see cref="Mode"/>).</summary>
    public string Definition { get; set; } = string.Empty;

    /// <summary>When it was last saved.</summary>
    public DateTime Updated { get; set; }
}

/// <summary>
/// An external data source's file in one environment: uploaded to Gears, which keeps a copy, and
/// written into the environment's Project Database file store by its app (<c>gears-db files</c>).
/// Until then (the data source isn't saved there yet, or the database isn't configured), it waits.
/// </summary>
[DbTable("gears_data_source_files")]
public class GearsDataSourceFile : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The data source's name.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>The file's name, as uploaded.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Its size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Who uploaded it.</summary>
    public Key UploadedBy { get; set; } = Key.NewKey();

    /// <summary>When it was uploaded.</summary>
    public DateTime UploadedAt { get; set; }

    /// <summary>When it was written into the Project Database; <see langword="null"/> while it waits.</summary>
    public DateTime? WrittenAt { get; set; }
}

/// <summary>
/// How an environment runs one of its project's workers (a pool its pipelines' nodes name):
/// whether it runs there, and how much it takes on at once. A worker with no record runs with the
/// defaults. Kept by Gears, not in git: Production may run more than Development.
/// </summary>
[DbTable("gears_worker_settings")]
public class GearsWorkerSetting : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The worker's name, as the pipelines' nodes give it.</summary>
    public string Worker { get; set; } = string.Empty;

    /// <summary>Whether it runs in this environment.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Items it runs at once.</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>Items it claims at once.</summary>
    public int BatchSize { get; set; } = 2000;
}

/// <summary>
/// What a project's Worker was built with at a commit: its node types and its pipelines' checks,
/// as its <c>gears-work describe</c> printed them. Kept for each commit it was described at (a
/// Worker start, a promotion, a refresh), so the canvas and promotion know what the code has.
/// </summary>
[DbTable("gears_node_catalogs")]
public class GearsNodeCatalog : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The commit it was built from.</summary>
    public string Commit { get; set; } = string.Empty;

    /// <summary>The describe output (JSON).</summary>
    public string Json { get; set; } = "{}";

    /// <summary>When it was described (UTC).</summary>
    public DateTime Described { get; set; }
}

/// <summary>
/// A node package's node types, as a Worker built with it listed them, by the package file's git
/// blob id: the palette shows them at any commit that has that file, with no build.
/// </summary>
[DbTable("gears_node_packages")]
public class GearsNodePackage : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The package file's git blob id.</summary>
    public string Blob { get; set; } = string.Empty;

    /// <summary>The package id.</summary>
    public string PackageId { get; set; } = string.Empty;

    /// <summary>Its version (the record's own <c>Version</c> is the row's).</summary>
    public string PackageVersion { get; set; } = string.Empty;

    /// <summary>Its node types (JSON, as the catalog has them).</summary>
    public string Json { get; set; } = "[]";

    /// <summary>When they were listed (UTC).</summary>
    public DateTime Described { get; set; }
}

/// <summary>
/// A workflow's run on the Gears server: what started it, how it went, and its trace (each
/// step's input and output, as JSON). The newest runs of each workflow are kept.
/// </summary>
[DbTable("gears_workflow_runs")]
public class GearsWorkflowRun : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment it ran in (its slug).</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The workflow's name.</summary>
    public string Workflow { get; set; } = string.Empty;

    /// <summary>What started it: Manual, Web hook, Record changed, File arrived.</summary>
    public string Trigger { get; set; } = string.Empty;

    /// <summary>Running, Completed or Failed.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Who started it, for a manual run.</summary>
    public string? StartedBy { get; set; }

    /// <summary>When it started and finished (UTC).</summary>
    public DateTime Started { get; set; }
    public DateTime? Finished { get; set; }

    /// <summary>Why it failed.</summary>
    public string? Error { get; set; }

    /// <summary>Its trace: each step's input and output (JSON).</summary>
    public string Trace { get; set; } = "[]";
}

/// <summary>
/// What a person did to a pipeline run, and when (A5's audit): started or cancelled it, or
/// approved, rejected or corrected items held at a node. Every one goes through the Gears server,
/// so it's kept here rather than in the environment's work tables.
/// </summary>
[DbTable("gears_run_events")]
public class GearsRunEvent : RecordBase, IGearsRecord
{
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    public Guid RunId { get; set; }
    public string Pipeline { get; set; } = string.Empty;

    /// <summary>The node, for a decision on held items.</summary>
    public string? NodeId { get; set; }

    /// <summary>Started, Cancelled, Approved, Rejected or Corrected.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>How many items it was about.</summary>
    public int Count { get; set; }

    /// <summary>The values corrected, by name, and the reason given.</summary>
    public string? Details { get; set; }

    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>The person's name then.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>When (UTC).</summary>
    public DateTime At { get; set; }
}

/// <summary>
/// A Schedule trigger's last firing in an environment (decision 36): when it was last due, and
/// what happened, so the server fires each time once, and the Studio shows it.
/// </summary>
[DbTable("gears_schedules")]
public class GearsScheduleState : RecordBase, IGearsRecord
{
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>pipeline or workflow.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The pipeline's or workflow's name.</summary>
    public string Automation { get; set; } = string.Empty;

    /// <summary>The Schedule trigger node's id.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>When it was last due, fired or not (UTC); the next time is after it.</summary>
    public DateTime LastDue { get; set; }

    /// <summary>When it last started a run (UTC).</summary>
    public DateTime? LastFired { get; set; }

    /// <summary>What happened last: the run it started, or why it missed.</summary>
    public string? LastResult { get; set; }

    /// <summary>Whether it missed its last time.</summary>
    public bool Missed { get; set; }
}

/// <summary>
/// A project's model saves on Development that aren't built yet (Project-Build-Plan step 1): the
/// commit of the first, how many, and each save's changes to the datasets' values (renames and
/// removals are known only then), applied in order by the build. While there is one, Development's
/// applied commit stays at the last build, so promotion takes only built commits.
/// </summary>
[DbTable("gears_pending_builds")]
public class GearsPendingBuild : RecordBase, IGearsRecord
{
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The first unbuilt save's commit.</summary>
    public string Since { get; set; } = string.Empty;

    /// <summary>How many saves wait for the build.</summary>
    public int Saves { get; set; }

    /// <summary>Each save's dataset changes, in order: a JSON array of arrays of <c>DatasetSync</c>.</summary>
    public string Syncs { get; set; } = "[]";

    /// <summary>The saves' model changes, in order (a JSON array of <c>ModelChange</c>): risky ones are confirmed at the build.</summary>
    public string Changes { get; set; } = "[]";

    /// <summary>When the first was saved (UTC).</summary>
    public DateTime At { get; set; }
}

/// <summary>
/// The install's AI provider (AI-Studio-Plan step 1), one row: how Gears reaches the model (an
/// address, a protocol, the key, protected (see <c>ISecretProtector</c>), and the model), whether
/// it's on, who may use it, and a monthly token limit.
/// </summary>
[DbTable("gears_ai_settings")]
public class GearsAiSettings : RecordBase, IGearsRecord
{
    /// <summary>Whether the Studio offers AI.</summary>
    public bool Enabled { get; set; }

    /// <summary>The API it speaks: <c>Messages</c> (Anthropic) or <c>ChatCompletions</c> (OpenAI and compatible).</summary>
    public string Protocol { get; set; } = "Messages";

    /// <summary>The API's base address; empty for the protocol's own (api.anthropic.com, api.openai.com/v1).</summary>
    public string? BaseAddress { get; set; }

    /// <summary>The API key, protected; none for a local endpoint that takes none.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The model's id, as the provider names it.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>The most a reply may be, in tokens; none for Gears' default.</summary>
    public int? MaxOutputTokens { get; set; }

    /// <summary>Who may use it: <c>Builders</c> (anyone who can build a project) or <c>Administrators</c>.</summary>
    public string Access { get; set; } = "Builders";

    /// <summary>The most tokens (in and out) the install uses in a month; none for no limit.</summary>
    public long? MonthlyTokenLimit { get; set; }

    /// <summary>When it was last changed.</summary>
    public DateTime Updated { get; set; }
}

/// <summary>What one AI request used (AI-Studio-Plan step 1): who, for which project and where, and its tokens.</summary>
[DbTable("gears_ai_usage")]
public class GearsAiUsage : RecordBase, IGearsRecord
{
    /// <summary>When.</summary>
    public DateTime At { get; set; }

    /// <summary>Who asked.</summary>
    public Key UserId { get; set; } = Key.NewKey();

    /// <summary>Their name then, for the list.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>The project's id, or none (the connection test, a new project's plan).</summary>
    public string? ProjectId { get; set; }

    /// <summary>Where it was asked: <c>test</c>, <c>model-builder</c>, <c>app-builder</c>, <c>automations</c>, <c>scaffold</c>.</summary>
    public string Where { get; set; } = string.Empty;

    /// <summary>The model that answered.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Tokens read.</summary>
    public long InputTokens { get; set; }

    /// <summary>Tokens written.</summary>
    public long OutputTokens { get; set; }
}

/// <summary>A sample record loaded into an environment's database (AI-Studio-Plan step 5), kept so the next load replaces it.</summary>
[DbTable("gears_ai_samples")]
public class GearsAiSample : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>Its model.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Its ref in the samples, if it had one.</summary>
    public string? Ref { get; set; }

    /// <summary>The record's key, as text.</summary>
    public string RecordId { get; set; } = string.Empty;
}

/// <summary>When a project's samples were last loaded into an environment, and which (by their hash).</summary>
[DbTable("gears_ai_sample_loads")]
public class GearsAiSampleLoad : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The samples' hash: a load of the same ones again is skipped.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>The commit they were read at.</summary>
    public string Commit { get; set; } = string.Empty;

    /// <summary>When.</summary>
    public DateTime At { get; set; }

    /// <summary>How many records it added.</summary>
    public int Records { get; set; }
}

/// <summary>
/// A note the AI keeps between chats (AI-Studio-Plan step 7): about a builder (<see cref="OwnerId"/>),
/// or about a project (<see cref="ProjectId"/>), written by the AI or by a builder.
/// </summary>
[DbTable("gears_ai_notes")]
public class GearsAiNote : RecordBase, IGearsRecord
{
    /// <summary>The builder it's about (their id); none for a project's.</summary>
    public string? OwnerId { get; set; }

    /// <summary>The project it's about (its id); none for a builder's own.</summary>
    public string? ProjectId { get; set; }

    /// <summary>What it says.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>When it was written.</summary>
    public DateTime Written { get; set; }

    /// <summary>When it was last changed.</summary>
    public DateTime Updated { get; set; }

    /// <summary>Whether the AI wrote it (last), rather than a builder.</summary>
    public bool ByAi { get; set; }

    /// <summary>Who wrote it (last), or whose chat it was.</summary>
    public string WrittenBy { get; set; } = string.Empty;
}

/// <summary>
/// A staged build of a new project (AI-Build-Quality-Plan step 6, <see cref="Ai.AiBuilds"/>): the
/// approved plan, its steps (as JSON) and where it is.
/// </summary>
[DbTable("gears_ai_builds")]
public class GearsAiBuild : RecordBase, IGearsRecord
{
    public string ProjectId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>The plan, as JSON.</summary>
    public string Plan { get; set; } = "{}";
    /// <summary>Its steps, as a JSON list of <see cref="Ai.AiBuildStep"/>.</summary>
    public string Steps { get; set; } = "[]";
    /// <summary>Running, Paused, Building or Done.</summary>
    public string State { get; set; } = "Running";
    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }
    /// <summary>Gears' build of the project once every step is through.</summary>
    public string? BuildRun { get; set; }
}

/// <summary>
/// An AI turn in the turn log (AI-Build-Quality-Plan step 4, <see cref="Ai.AiTurnLog"/>): who, where,
/// the model, the prompt, its steps (as JSON), the reply, how it ended and the tokens.
/// </summary>
[DbTable("gears_ai_turns")]
public class GearsAiTurn : RecordBase, IGearsRecord
{
    public DateTime At { get; set; }
    public DateTime? Ended { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string? ProjectName { get; set; }

    /// <summary>Where: a chat's place (model-builder, app-builder, automations, scaffold), or plan.</summary>
    public string Where { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string Prompt { get; set; } = string.Empty;

    /// <summary>Its steps, as a JSON list of <see cref="Ai.AiTurnStep"/>.</summary>
    public string Steps { get; set; } = "[]";
    public string? Reply { get; set; }

    /// <summary>Running, Done, Unsaved, Failed or Stopped.</summary>
    public string Outcome { get; set; } = "Running";
    public string? Error { get; set; }
    public string? Commit { get; set; }
    public int ToolCalls { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
}

/// <summary>
/// A link to one file of an environment (File-Viewer-Plan step 3): public, or for people signed in.
/// Only its token's hash is kept (<see cref="Files.FileShareService"/>).
/// </summary>
[DbTable("gears_file_shares")]
public class GearsFileShare : RecordBase, IGearsRecord
{
    /// <summary>The project (its id).</summary>
    public string ProjectId { get; set; } = string.Empty;

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The file's id in the environment's catalog.</summary>
    public string FileId { get; set; } = string.Empty;

    /// <summary>The file's name when it was shared, for listing links.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Whether it opens with no sign-in.</summary>
    public bool Public { get; set; }

    /// <summary>The SHA-256 of its token (hex).</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>When it was made.</summary>
    public DateTime Created { get; set; }

    /// <summary>Who made it (their id), and their name then.</summary>
    public string CreatedById { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;

    /// <summary>When it stops opening; none for never.</summary>
    public DateTime? Expires { get; set; }

    /// <summary>How many times its page was opened, and when last.</summary>
    public int Opens { get; set; }
    public DateTime? LastOpened { get; set; }

    /// <summary>When it was revoked, and by whom; none while it isn't.</summary>
    public DateTime? Revoked { get; set; }
    public string? RevokedBy { get; set; }
}
