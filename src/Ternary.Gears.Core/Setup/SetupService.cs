using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Setup;

/// <summary>
/// First-run setup: activate the instance against the Ternary platform (or an offline license
/// file) and create the first admin, always with a password: the break-glass account that signs
/// in whatever else is set up. Every setup call needs the one-time <see cref="SetupCode"/> that
/// the server logs on start, so whoever can read the server's log, not whoever reaches the page
/// first, sets the instance up.
/// </summary>
/// <remarks>
/// The Ternary platform only licenses: its account activates the instance but doesn't sign
/// anyone in. Instances set up by earlier versions may have admins with no password; while no
/// enabled admin has one, the server logs a <see cref="RecoveryCode"/> link for setting one.
/// </remarks>
public sealed class SetupService(
    IDataSourceProvider<IGearsRecord, Key> db,
    ILicensingClient client,
    LicenseService licenses,
    UserService users,
    ILogger<SetupService> logger)
{
    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<string, PendingActivation> _pending = new();

    /// <summary>The one-time code setup requires. Changes each time the process starts.</summary>
    public string SetupCode { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    /// <summary>The one-time code for setting an admin's password when no admin has one. Changes each time the process starts.</summary>
    public string RecoveryCode { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    /// <summary>Whether setup has completed.</summary>
    public bool IsComplete => licenses.Instance()?.Setup == SetupState.Complete;

    /// <summary>Whether setup has run but no enabled admin has a password, so nobody can sign in to manage the instance.</summary>
    public bool NeedsRecovery => IsComplete && !users.AnyAdminHasPassword();

    /// <summary>
    /// Logs the setup URL when setup hasn't run, or the recovery URL when no admin has a password.
    /// Call once the server knows its address.
    /// </summary>
    public void AnnounceIfNeeded(string? baseUrl)
    {
        if (!IsComplete)
            logger.LogWarning("Gears isn't set up yet. Open {SetupUrl} to activate this instance and create the first admin.",
                $"{baseUrl?.TrimEnd('/')}/setup?code={SetupCode}");
        else if (NeedsRecovery)
            logger.LogWarning("No admin of this instance has a password, so nobody can sign in to manage it. Open {RecoveryUrl} to set one.",
                $"{baseUrl?.TrimEnd('/')}/recover?code={RecoveryCode}");
    }

    /// <summary>
    /// Starts activation through a Ternary account sign-in (device flow). The first admin's
    /// details come now, and the password is checked and hashed straight away.
    /// </summary>
    /// <exception cref="GearsException">The code is wrong, setup has run, the input is invalid, or the platform failed.</exception>
    public async Task<DeviceAuthorization> StartActivationAsync(string setupCode, string instanceName, string email, string name, string password, CancellationToken token = default)
    {
        EnsureCanSetUp(setupCode);
        if (string.IsNullOrWhiteSpace(instanceName))
            throw new GearsException(GearsError.Validation, "Give the instance a name.");
        var admin = new PendingAdmin(UserService.NormalizeEmail(email), name?.Trim() ?? string.Empty, users.HashNewPassword(password));
        var authorization = await Platform(() => client.AuthorizeDeviceAsync(token));
        _pending[authorization.DeviceCode] = new PendingActivation(Guid.NewGuid(), instanceName.Trim(), admin);
        return authorization;
    }

    /// <summary>
    /// Polls a started activation once. When the account has approved, it activates the
    /// instance and creates the first admin with the password given at the start.
    /// </summary>
    /// <returns>The poll status, and the admin when activation completed.</returns>
    /// <exception cref="GearsException">The code is wrong, setup has run, or the platform failed.</exception>
    public async Task<(DeviceTokenStatus Status, GearsUser? Admin)> CompleteActivationAsync(string setupCode, string deviceCode, CancellationToken token = default)
    {
        EnsureCanSetUp(setupCode);
        if (!_pending.TryGetValue(deviceCode, out var pending))
            throw new GearsException(GearsError.NotFound, "That activation wasn't started here, or it has finished. Start again.");

        var poll = await Platform(() => client.PollDeviceTokenAsync(deviceCode, token));
        if (poll.Status != DeviceTokenStatus.Approved)
        {
            if (poll.Status is DeviceTokenStatus.Expired or DeviceTokenStatus.Denied)
                _pending.TryRemove(deviceCode, out _);
            return (poll.Status, null);
        }

        var activation = await Platform(() => client.ActivateAsync(poll.AccessToken!, pending.InstanceId, pending.Name, LicenseService.GearsVersion, token));
        _pending.TryRemove(deviceCode, out _);
        var admin = Finish(pending.InstanceId, pending.Name, activation.License, () =>
            users.CreateFirstAdmin(pending.Admin.Email, pending.Admin.Name, pending.Admin.PasswordHash));
        logger.LogInformation("Instance {InstanceId} activated for {Organization} by the Ternary account {Account}; first admin {Email}.",
            pending.InstanceId, activation.Organization.Name, activation.Account.Email, admin.Email);
        return (DeviceTokenStatus.Approved, admin);
    }

    /// <summary>Activates with an offline license file and creates a local admin with a password.</summary>
    /// <exception cref="GearsException">The code is wrong, setup has run, or the file or input is invalid.</exception>
    public GearsUser ActivateOffline(string setupCode, string licenseText, string instanceName, string email, string name, string password)
    {
        EnsureCanSetUp(setupCode);
        var claims = licenses.Verify(licenseText, out var error)
            ?? throw new GearsException(GearsError.Validation, $"The license file doesn't verify: {error}");
        if (!claims.Offline)
            throw new GearsException(GearsError.Validation, "That license was issued by activation, not as an offline file. Download an offline license from the portal.");
        var hash = users.HashNewPassword(password);
        var admin = Finish(claims.InstanceId, string.IsNullOrWhiteSpace(instanceName) ? "Gears" : instanceName.Trim(), licenseText.Trim(),
            () => users.CreateFirstAdmin(email, name, hash));
        logger.LogInformation("Instance {InstanceId} activated offline for {Organization}; first admin {Email}.",
            claims.InstanceId, claims.OrganizationName, admin.Email);
        return admin;
    }

    /// <summary>
    /// Sets the password of an enabled admin while no enabled admin has one (instances set up when
    /// Ternary accounts signed in).
    /// </summary>
    /// <exception cref="GearsException">The code is wrong, an admin already has a password, or the input is invalid.</exception>
    public GearsUser Recover(string recoveryCode, string email, string password)
    {
        lock (_lock)
        {
            if (!Matches(RecoveryCode, recoveryCode))
                throw new GearsException(GearsError.Forbidden, "The recovery code is wrong. Use the recovery link from the server's log.");
            if (!NeedsRecovery)
                throw new GearsException(GearsError.Conflict, "An admin already has a password. Ask them to reset yours.");
            var admin = users.SetRecoveryPassword(email, password);
            logger.LogWarning("The admin {Email} set a password with the recovery link.", admin.Email);
            return admin;
        }
    }

    private GearsUser Finish(Guid instanceId, string name, string license, Func<GearsUser> createAdmin)
    {
        lock (_lock)
        {
            if (IsComplete)
                throw new GearsException(GearsError.Conflict, "This instance is already set up.");
            var instance = licenses.Instance();
            if (instance is null)
                instance = db.Insert(new GearsInstance { InstanceId = instanceId, Name = name, License = license, LastCheckIn = DateTime.UtcNow });
            else
            {
                instance.InstanceId = instanceId;
                instance.Name = name;
                instance.License = license;
                instance.LastCheckIn = DateTime.UtcNow;
                db.Update(instance);
            }
            var admin = createAdmin();
            instance.Setup = SetupState.Complete;
            db.Update(instance);
            return admin;
        }
    }

    private void EnsureCanSetUp(string setupCode)
    {
        if (IsComplete)
            throw new GearsException(GearsError.Conflict, "This instance is already set up.");
        if (!Matches(SetupCode, setupCode))
            throw new GearsException(GearsError.Forbidden, "The setup code is wrong. Use the setup link from the server's log.");
    }

    private static bool Matches(string expected, string? given)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given?.Trim().ToLowerInvariant() ?? string.Empty));

    private static async Task<T> Platform<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (LicensingException ex)
        {
            throw new GearsException(GearsError.Platform, ex.Message, ex);
        }
    }

    private sealed record PendingActivation(Guid InstanceId, string Name, PendingAdmin Admin);

    private sealed record PendingAdmin(string Email, string Name, string PasswordHash);
}
