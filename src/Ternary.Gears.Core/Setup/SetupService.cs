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
/// file) and create the first admin. Every setup call needs the one-time <see cref="SetupCode"/>
/// that the server logs on start, so whoever can read the server's log, not whoever reaches the
/// page first, sets the instance up.
/// </summary>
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

    /// <summary>Whether setup has completed.</summary>
    public bool IsComplete => licenses.Instance()?.Setup == SetupState.Complete;

    /// <summary>Logs the setup URL when setup hasn't run. Call once the server knows its address.</summary>
    public void AnnounceIfNeeded(string? baseUrl)
    {
        if (!IsComplete)
            logger.LogWarning("Gears isn't set up yet. Open {SetupUrl} to activate this instance and create the first admin.",
                $"{baseUrl?.TrimEnd('/')}/setup?code={SetupCode}");
    }

    /// <summary>Starts activation through a Ternary account sign-in (device flow).</summary>
    /// <exception cref="GearsException">The code is wrong, setup has run, or the platform failed.</exception>
    public async Task<DeviceAuthorization> StartActivationAsync(string setupCode, string instanceName, CancellationToken token = default)
    {
        EnsureCanSetUp(setupCode);
        if (string.IsNullOrWhiteSpace(instanceName))
            throw new GearsException(GearsError.Validation, "Give the instance a name.");
        var authorization = await Platform(() => client.AuthorizeDeviceAsync(token));
        _pending[authorization.DeviceCode] = new PendingActivation(Guid.NewGuid(), instanceName.Trim());
        return authorization;
    }

    /// <summary>
    /// Polls a started activation once. When the account has approved, it activates the
    /// instance and creates the first admin, linked to the Ternary account.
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
            users.CreateFirstAdmin(activation.Account.Email, activation.Account.Name, password: null,
                (GearsUser.TernaryProvider, activation.Account.Id)));
        logger.LogInformation("Instance {InstanceId} activated for {Organization}; first admin {Email}.",
            pending.InstanceId, activation.Organization.Name, admin.Email);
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
        UserService.ValidatePassword(password);
        var admin = Finish(claims.InstanceId, string.IsNullOrWhiteSpace(instanceName) ? "Gears" : instanceName.Trim(), licenseText.Trim(),
            () => users.CreateFirstAdmin(email, name, password, externalLogin: null));
        logger.LogInformation("Instance {InstanceId} activated offline for {Organization}; first admin {Email}.",
            claims.InstanceId, claims.OrganizationName, admin.Email);
        return admin;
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
        var expected = Encoding.UTF8.GetBytes(SetupCode);
        var given = Encoding.UTF8.GetBytes(setupCode?.Trim().ToLowerInvariant() ?? string.Empty);
        if (!CryptographicOperations.FixedTimeEquals(expected, given))
            throw new GearsException(GearsError.Forbidden, "The setup code is wrong. Use the setup link from the server's log.");
    }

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

    private sealed record PendingActivation(Guid InstanceId, string Name);
}
