using System.Text.Json.Serialization;

namespace Ternary.Gears.Licensing;

/// <summary>A Gears edition. The license token carries it as a camelCase string.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Edition>))]
public enum Edition
{
    /// <summary>Free, for self-hosters: 1 project, 5 seats.</summary>
    Community,
    /// <summary>3 projects, 10 seats.</summary>
    SmallBusiness,
    /// <summary>5 projects, 25 seats.</summary>
    Department,
    /// <summary>Unlimited.</summary>
    Enterprise
}

/// <summary>An edition's limits. <c>-1</c> means unlimited.</summary>
/// <param name="MaxProjects">Projects on the instance.</param>
/// <param name="MaxSeats">Builder and editor seats, combined.</param>
/// <param name="MaxViewers">Users without a seat.</param>
public sealed record EditionLimits(int MaxProjects, int MaxSeats, int MaxViewers)
{
    /// <summary>The value that means unlimited.</summary>
    public const int Unlimited = -1;

    /// <summary>The published limits of <paramref name="edition"/>. Viewer caps are proposals (see Ternary-Platform-Plan.md).</summary>
    public static EditionLimits For(Edition edition) => edition switch
    {
        Edition.Community => new(1, 5, 100),
        Edition.SmallBusiness => new(3, 10, 500),
        Edition.Department => new(5, 25, 2500),
        _ => new(Unlimited, Unlimited, Unlimited)
    };

    /// <summary>Whether <paramref name="adding"/> more on top of <paramref name="current"/> stays within <paramref name="limit"/>.</summary>
    public static bool Allows(int limit, int current, int adding = 1) => limit == Unlimited || current + adding <= limit;
}

/// <summary>
/// What an edition may use beyond its limits, decided in Gears so the license's contract doesn't
/// change (Authentication plan, decision 1).
/// </summary>
/// <param name="Oidc">Sign-in with OpenID Connect identity providers: every edition.</param>
/// <param name="Saml">Sign-in with SAML 2.0 identity providers (AU6): Department and Enterprise.</param>
/// <param name="Scim">Provisioning by identity providers over SCIM 2.0 (AU9, decision 11): Department and Enterprise.</param>
public sealed record EditionFeatures(bool Oidc, bool Saml, bool Scim)
{
    /// <summary>The features of <paramref name="edition"/>.</summary>
    public static EditionFeatures For(Edition edition)
    {
        var paid = edition is Edition.Department or Edition.Enterprise;
        return new(Oidc: true, Saml: paid, Scim: paid);
    }
}

/// <summary>The claims of a verified license token (see the Gears contract in Ternary-Platform-Plan.md).</summary>
public sealed record LicenseClaims
{
    /// <summary>The instance the license belongs to (<c>sub</c>).</summary>
    public required Guid InstanceId { get; init; }

    /// <summary>The licensed organization (<c>org</c>).</summary>
    public required string OrganizationId { get; init; }

    /// <summary>The organization's name (<c>orgName</c>).</summary>
    public required string OrganizationName { get; init; }

    /// <summary>The edition.</summary>
    public required Edition Edition { get; init; }

    /// <summary>The limits.</summary>
    public required EditionLimits Limits { get; init; }

    /// <summary>Issued as an offline license file rather than by activation.</summary>
    public bool Offline { get; init; }

    /// <summary>When it was issued.</summary>
    public required DateTimeOffset IssuedAt { get; init; }

    /// <summary>When it expires: the end of the check-in grace period.</summary>
    public required DateTimeOffset Expires { get; init; }
}

/// <summary>How the current license stands.</summary>
public enum LicenseState
{
    /// <summary>No license: setup hasn't run.</summary>
    Missing,
    /// <summary>The token doesn't verify. Treated like an expired license.</summary>
    Invalid,
    /// <summary>Valid and recently checked in.</summary>
    Valid,
    /// <summary>Valid, but check-ins have been failing; it expires soon.</summary>
    Warning,
    /// <summary>Expired. Paid editions are read-only; Community only blocks growth.</summary>
    Expired
}

/// <summary>What the instance uses, as reported at check-in.</summary>
/// <param name="Projects">Projects.</param>
/// <param name="BuilderSeats">Admins and users who are Owner, Builder or Developer on any project.</param>
/// <param name="EditorSeats">Users whose highest role anywhere is Editor.</param>
/// <param name="Viewers">Enabled users without a seat.</param>
public sealed record LicenseUsage(int Projects, int BuilderSeats, int EditorSeats, int Viewers)
{
    /// <summary>Builder and editor seats together.</summary>
    public int Seats => BuilderSeats + EditorSeats;
}

/// <summary>The license, its state and usage.</summary>
public sealed record LicenseStatus(LicenseState State, LicenseClaims? Claims, LicenseUsage Usage, string? Error)
{
    /// <summary>Whether writes are blocked: an expired or invalid paid license.</summary>
    public bool ReadOnly => State is LicenseState.Expired or LicenseState.Invalid && Claims?.Edition != Edition.Community;

    /// <summary>Whether new projects and seats are blocked, in every edition.</summary>
    public bool GrowthBlocked => State is LicenseState.Expired or LicenseState.Invalid or LicenseState.Missing;
}
