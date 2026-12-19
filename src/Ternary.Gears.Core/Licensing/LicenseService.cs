using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Licensing;

/// <summary>
/// The instance's license: verifies it, computes usage (projects and seats), enforces the limits,
/// and checks in with the platform.
/// </summary>
/// <remarks>
/// Seats: an enabled user takes a <em>builder</em> seat when they're an admin or an Owner,
/// Builder or Developer on any project, and an <em>editor</em> seat when their highest role
/// anywhere is Editor. Everyone else enabled is a viewer.
/// </remarks>
public sealed class LicenseService(
    IDataSourceProvider<IGearsRecord, Key> db,
    ILicensingClient client,
    IOptions<LicensingOptions> options,
    TimeProvider clock,
    ILogger<LicenseService> logger,
    DevLicenseKey? devKey = null)
{
    /// <summary>The Gears version reported to the platform.</summary>
    public static string GearsVersion { get; } =
        typeof(LicenseService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>The keys licenses must be signed with: the platform's, plus the dev key in dev mode.</summary>
    public IReadOnlyList<SecurityKey> TrustedKeys
    {
        get
        {
            List<SecurityKey> keys = [];
            if (!string.IsNullOrWhiteSpace(options.Value.TrustedKeys))
                keys.AddRange(new JsonWebKeySet(options.Value.TrustedKeys).GetSigningKeys());
            if (options.Value.Mode == LicensingMode.Dev && devKey is not null)
                keys.Add(devKey.SecurityKey);
            return keys;
        }
    }

    private IEnumerable<string> Issuers
        => options.Value.Mode == LicensingMode.Dev ? [LicenseToken.PlatformIssuer, LicenseToken.DevIssuer] : [LicenseToken.PlatformIssuer];

    /// <summary>Verifies <paramref name="token"/> against the trusted keys.</summary>
    public LicenseClaims? Verify(string token, out string? error)
        => LicenseToken.Read(token, TrustedKeys, Issuers, out error);

    /// <summary>The instance record, if setup has created it.</summary>
    public GearsInstance? Instance() => db.Find<GearsInstance>(q => q.FirstOrDefault());

    /// <summary>The license's state, claims and the current usage.</summary>
    public LicenseStatus Status()
    {
        var usage = Usage();
        var instance = Instance();
        if (instance?.License is not { } token)
            return new LicenseStatus(LicenseState.Missing, null, usage, null);
        var claims = Verify(token, out var error);
        if (claims is null)
            return new LicenseStatus(LicenseState.Invalid, null, usage, error);
        if (claims.InstanceId != instance.InstanceId)
            return new LicenseStatus(LicenseState.Invalid, null, usage, "The license belongs to another instance.");

        var now = clock.GetUtcNow();
        if (now >= claims.Expires)
            return new LicenseStatus(LicenseState.Expired, claims, usage, instance.LastCheckInError);
        var lastCheckIn = instance.LastCheckIn is { } last ? new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Utc)) : claims.IssuedAt;
        var state = !claims.Offline && now - lastCheckIn > options.Value.WarnAfter ? LicenseState.Warning : LicenseState.Valid;
        return new LicenseStatus(state, claims, usage, instance.LastCheckInError);
    }

    /// <summary>Projects and seats in use.</summary>
    public LicenseUsage Usage()
    {
        var users = db.Find<GearsUser>(q => q.ToList()).Where(u => !u.Disabled).ToList();
        var members = Projects.Memberships.Effective(db);
        var projects = db.Find<GearsProject>(q => q.ToList()).Count();
        int builders = 0, editors = 0, viewers = 0;
        foreach (var user in users)
        {
            switch (SeatOf(user, members))
            {
                case SeatKind.Builder: builders++; break;
                case SeatKind.Editor: editors++; break;
                default: viewers++; break;
            }
        }
        return new LicenseUsage(projects, builders, editors, viewers);
    }

    /// <summary>The seat <paramref name="user"/> takes given <paramref name="members"/>.</summary>
    public static SeatKind SeatOf(GearsUser user, IEnumerable<ProjectMember> members)
    {
        if (user.Disabled)
            return SeatKind.None;
        if (user.IsAdmin)
            return SeatKind.Builder;
        var highest = members.Where(m => m.UserId == user.Id).Select(m => (ProjectRole?)m.Role).Max();
        return highest switch
        {
            >= ProjectRole.Builder => SeatKind.Builder,
            ProjectRole.Editor => SeatKind.Editor,
            _ => SeatKind.None
        };
    }

    /// <summary>Throws unless another project fits the license.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.LicenseLimit"/> or <see cref="GearsError.LicenseExpired"/>.</exception>
    public void EnsureCanAddProject()
    {
        var status = EnsureCanGrow();
        if (!EditionLimits.Allows(status.Claims!.Limits.MaxProjects, status.Usage.Projects))
            throw new GearsException(GearsError.LicenseLimit,
                $"The {status.Claims.Edition} edition allows {status.Claims.Limits.MaxProjects} project(s). Upgrade the license to add more.");
    }

    /// <summary>
    /// Throws unless a user can move from seat <paramref name="current"/> to <paramref name="next"/>:
    /// a user who gains a seat needs a free one, and a new viewer (<paramref name="newUser"/>)
    /// needs room under the viewer cap.
    /// </summary>
    /// <exception cref="GearsException"><see cref="GearsError.LicenseLimit"/> or <see cref="GearsError.LicenseExpired"/>.</exception>
    public void EnsureSeatChange(SeatKind current, SeatKind next, bool newUser = false)
    {
        var gainsSeat = current == SeatKind.None && next != SeatKind.None;
        var newViewer = newUser && next == SeatKind.None;
        if (!gainsSeat && !newViewer)
            return;
        var status = EnsureCanGrow();
        var limits = status.Claims!.Limits;
        if (gainsSeat && !EditionLimits.Allows(limits.MaxSeats, status.Usage.Seats))
            throw new GearsException(GearsError.LicenseLimit,
                $"All {limits.MaxSeats} seats of the {status.Claims.Edition} edition are taken. Viewers don't need a seat; upgrade the license for more.");
        if (newViewer && !EditionLimits.Allows(limits.MaxViewers, status.Usage.Viewers))
            throw new GearsException(GearsError.LicenseLimit,
                $"The {status.Claims.Edition} edition allows {limits.MaxViewers} viewers.");
    }

    /// <summary>
    /// Throws unless the users whose memberships change from <paramref name="before"/> to
    /// <paramref name="after"/> fit: everyone who gains a seat needs a free one. For a change to a
    /// group, which reaches all its members at once (AU12).
    /// </summary>
    /// <exception cref="GearsException"><see cref="GearsError.LicenseLimit"/> or <see cref="GearsError.LicenseExpired"/>.</exception>
    public void EnsureSeatChanges(IEnumerable<GearsUser> users, IReadOnlyCollection<ProjectMember> before, IReadOnlyCollection<ProjectMember> after)
    {
        var gaining = users.Count(u => SeatOf(u, before) == SeatKind.None && SeatOf(u, after) != SeatKind.None);
        if (gaining == 0)
            return;
        var status = EnsureCanGrow();
        var limits = status.Claims!.Limits;
        if (!EditionLimits.Allows(limits.MaxSeats, status.Usage.Seats, gaining))
            throw new GearsException(GearsError.LicenseLimit,
                $"This needs {gaining} more seat(s), and the {status.Claims.Edition} edition has {Math.Max(limits.MaxSeats - status.Usage.Seats, 0)} free. Viewers don't need a seat; upgrade the license for more.");
    }

    /// <summary>Throws when writes are blocked (a paid license that expired).</summary>
    /// <exception cref="GearsException"><see cref="GearsError.LicenseExpired"/>.</exception>
    public void EnsureWritable()
    {
        var status = Status();
        if (status.ReadOnly)
            throw new GearsException(GearsError.LicenseExpired, "The license has expired, so this instance is read-only. Refresh or renew the license.");
    }

    private LicenseStatus EnsureCanGrow()
    {
        var status = Status();
        if (status.GrowthBlocked || status.Claims is null)
            throw new GearsException(GearsError.LicenseExpired,
                status.State == LicenseState.Missing ? "This instance has no license yet." : "The license has expired or doesn't verify. Refresh or renew it to add projects or seats.");
        return status;
    }

    /// <summary>
    /// Checks in with the platform: reports usage and stores the refreshed license. Failures are
    /// recorded on the instance and logged, not thrown, unless <paramref name="throwOnError"/>.
    /// </summary>
    public async Task<LicenseStatus> CheckInAsync(bool throwOnError = false, CancellationToken token = default)
    {
        var instance = Instance();
        if (instance?.License is null)
            return Status();
        if (Verify(instance.License, out _) is { Offline: true })
            return Status(); // Offline licenses are renewed by uploading a new file.

        try
        {
            var result = await client.CheckInAsync(instance.License, instance.InstanceId, GearsVersion, Usage(), token);
            if (result.Revoked)
            {
                instance.LastCheckInError = "The platform revoked this license.";
                logger.LogWarning("The Ternary platform revoked the license of instance {InstanceId}.", instance.InstanceId);
            }
            else if (result.License is { } license)
            {
                if (Verify(license, out var error) is null)
                    throw new LicensingException($"The platform sent a license that doesn't verify: {error}");
                instance.License = license;
                instance.LastCheckIn = clock.GetUtcNow().UtcDateTime;
                instance.LastCheckInError = null;
            }
            db.Update(instance);
        }
        catch (LicensingException ex)
        {
            instance.LastCheckInError = ex.Message;
            db.Update(instance);
            logger.LogWarning(ex, "Check-in for instance {InstanceId} failed.", instance.InstanceId);
            if (throwOnError)
                throw new GearsException(GearsError.Platform, ex.Message, ex);
        }
        return Status();
    }

    /// <summary>Replaces the license with an uploaded offline license file.</summary>
    /// <exception cref="GearsException">The file doesn't verify, or belongs to another instance.</exception>
    public LicenseStatus ApplyLicenseFile(string text)
    {
        var instance = Instance() ?? throw new GearsException(GearsError.SetupRequired, "Run setup first.");
        var claims = Verify(text, out var error)
            ?? throw new GearsException(GearsError.Validation, $"The license file doesn't verify: {error}");
        if (claims.InstanceId != instance.InstanceId)
            throw new GearsException(GearsError.Validation, "The license file was issued for another instance.");
        instance.License = text.Trim();
        instance.LastCheckIn = clock.GetUtcNow().UtcDateTime;
        instance.LastCheckInError = null;
        db.Update(instance);
        return Status();
    }
}

/// <summary>The kind of seat a user takes.</summary>
public enum SeatKind
{
    /// <summary>No seat: a viewer, or disabled.</summary>
    None,
    /// <summary>An editor seat.</summary>
    Editor,
    /// <summary>A builder seat (admins, Owners, Builders, Developers).</summary>
    Builder
}
