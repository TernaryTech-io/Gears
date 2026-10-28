using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Ternary.Gears.Licensing;

/// <summary>
/// A stand-in for the Ternary platform, for development and tests until the platform exists.
/// Device sign-ins are approved on the first poll as <see cref="LicensingOptions.DevAccount"/>,
/// and licenses are signed with <see cref="DevLicenseKey"/>, which only dev mode trusts.
/// </summary>
public sealed class DevLicensingClient(DevLicenseKey key, IOptions<LicensingOptions> options, TimeProvider clock) : ILicensingClient
{
    private readonly ConcurrentDictionary<string, bool> _devices = new();

    private LicensingOptions Options => options.Value;

    private PlatformAccount Account => new(Options.DevAccount.Id, Options.DevAccount.Email, Options.DevAccount.Name);

    /// <inheritdoc/>
    public Task<DeviceAuthorization> AuthorizeDeviceAsync(CancellationToken token = default)
    {
        var deviceCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var userCode = $"DEV-{RandomNumberGenerator.GetInt32(1000, 9999)}";
        _devices[deviceCode] = false;
        return Task.FromResult(new DeviceAuthorization(deviceCode, userCode, "about:blank#dev-stub-approves-automatically", null, 600, 1));
    }

    /// <inheritdoc/>
    public Task<DeviceTokenResult> PollDeviceTokenAsync(string deviceCode, CancellationToken token = default)
        => Task.FromResult(_devices.TryRemove(deviceCode, out _)
            ? new DeviceTokenResult(DeviceTokenStatus.Approved, $"dev:{deviceCode}")
            : new DeviceTokenResult(DeviceTokenStatus.Expired));

    /// <inheritdoc/>
    public Task<PlatformAccount> GetAccountAsync(string accessToken, CancellationToken token = default)
        => accessToken.StartsWith("dev:", StringComparison.Ordinal)
            ? Task.FromResult(Account)
            : throw new LicensingException("The dev licensing stub only accepts its own access tokens.");

    /// <inheritdoc/>
    public async Task<ActivationResult> ActivateAsync(string accessToken, Guid instanceId, string instanceName, string gearsVersion, CancellationToken token = default)
    {
        var account = await GetAccountAsync(accessToken, token);
        var organization = new PlatformOrganization(Options.DevAccount.OrganizationId, Options.DevAccount.OrganizationName);
        return new ActivationResult(Issue(instanceId, offline: false), account, organization);
    }

    /// <inheritdoc/>
    public Task<CheckInResult> CheckInAsync(string license, Guid instanceId, string gearsVersion, LicenseUsage usage, CancellationToken token = default)
        => Task.FromResult(new CheckInResult(false, Issue(instanceId, offline: false)));

    /// <summary>Issues a dev license for <see cref="LicensingOptions.DevEdition"/>: 30 days, or 365 offline.</summary>
    public string Issue(Guid instanceId, bool offline, TimeSpan? lifetime = null)
    {
        var now = clock.GetUtcNow();
        var claims = new LicenseClaims
        {
            InstanceId = instanceId,
            OrganizationId = Options.DevAccount.OrganizationId,
            OrganizationName = Options.DevAccount.OrganizationName,
            Edition = Options.DevEdition,
            Limits = EditionLimits.For(Options.DevEdition),
            Offline = offline,
            IssuedAt = now,
            Expires = now + (lifetime ?? TimeSpan.FromDays(offline ? 365 : 30))
        };
        return LicenseToken.Write(claims, key.SecurityKey, LicenseToken.DevIssuer);
    }
}

/// <summary>
/// The dev stub's signing key. Without a key file it lives only as long as the process, so dev
/// licenses stop verifying after a restart; give it a file (<see cref="LicensingOptions.DevKeyPath"/>)
/// to keep a dev instance working across restarts.
/// </summary>
public sealed class DevLicenseKey : IDisposable
{
    private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The key, for signing and verifying.</summary>
    public SecurityKey SecurityKey { get; }

    /// <summary>Creates a key, or loads one from <paramref name="path"/> (PEM), creating the file when missing.</summary>
    public DevLicenseKey(string? path = null)
    {
        if (path is not null && File.Exists(path))
            _ecdsa.ImportFromPem(File.ReadAllText(path));
        else if (path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, _ecdsa.ExportECPrivateKeyPem());
        }
        SecurityKey = new ECDsaSecurityKey(_ecdsa) { KeyId = "gears-dev" };
    }

    /// <inheritdoc/>
    public void Dispose() => _ecdsa.Dispose();
}
