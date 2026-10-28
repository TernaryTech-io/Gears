namespace Ternary.Gears.Licensing;

/// <summary>Where licenses come from.</summary>
public enum LicensingMode
{
    /// <summary>The Ternary platform (production).</summary>
    Platform,
    /// <summary>The local stub (<see cref="DevLicensingClient"/>): development and tests only.</summary>
    Dev
}

/// <summary>Licensing settings, section <c>Gears:Licensing</c>.</summary>
public sealed class LicensingOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Gears:Licensing";

    /// <summary>Platform or the dev stub.</summary>
    public LicensingMode Mode { get; set; } = LicensingMode.Platform;

    /// <summary>The licensing API's base URL.</summary>
    public string PlatformUrl { get; set; } = "https://platform.ternary.tech/api/licensing/v1";

    /// <summary>
    /// The platform's public signing keys, as a JWK set (JSON). Empty until the platform
    /// publishes its keys; ship them with the release that first talks to the platform.
    /// </summary>
    public string? TrustedKeys { get; set; }

    /// <summary>How often the instance checks in.</summary>
    public TimeSpan CheckInInterval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>How long after the last successful check-in Gears starts warning.</summary>
    public TimeSpan WarnAfter { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The edition the dev stub licenses.</summary>
    public Edition DevEdition { get; set; } = Edition.Community;

    /// <summary>The PEM file for the dev stub's signing key; <see langword="null"/> keeps it in memory.</summary>
    public string? DevKeyPath { get; set; }

    /// <summary>The account the dev stub signs everyone in as.</summary>
    public DevAccountOptions DevAccount { get; set; } = new();
}

/// <summary>The dev stub's account and organization.</summary>
public sealed class DevAccountOptions
{
    /// <summary>The account id.</summary>
    public string Id { get; set; } = "dev-account";

    /// <summary>The account email.</summary>
    public string Email { get; set; } = "dev@ternary.local";

    /// <summary>The account name.</summary>
    public string Name { get; set; } = "Dev Admin";

    /// <summary>The organization id.</summary>
    public string OrganizationId { get; set; } = "dev-org";

    /// <summary>The organization name.</summary>
    public string OrganizationName { get; set; } = "Dev Organization";
}
