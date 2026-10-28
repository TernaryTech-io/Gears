using System.Collections.Concurrent;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Signs in with a Ternary account on an activated instance: the same device flow as setup,
/// then the account is matched to a user by its linked Ternary login.
/// </summary>
/// <remarks>
/// Only linked accounts can sign in (except with the dev licensing stub, which links by email).
/// Linking by matching email would let whoever controls a
/// platform account with that email take over the local user, so it waits for the platform to
/// guarantee verified emails.
/// </remarks>
public sealed class TernarySignIn(ILicensingClient client, UserService users, Microsoft.Extensions.Options.IOptions<LicensingOptions> licensing)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pending = new();

    /// <summary>Starts a sign-in.</summary>
    public async Task<DeviceAuthorization> StartAsync(CancellationToken token)
    {
        foreach (var stale in _pending.Where(p => p.Value < DateTimeOffset.UtcNow).Select(p => p.Key).ToList())
            _pending.TryRemove(stale, out _);
        var authorization = await Platform(() => client.AuthorizeDeviceAsync(token));
        _pending[authorization.DeviceCode] = DateTimeOffset.UtcNow.AddSeconds(Math.Max(authorization.ExpiresIn, 60));
        return authorization;
    }

    /// <summary>Polls once; when approved, returns the linked user.</summary>
    /// <exception cref="GearsException">Not started here, or the account isn't linked to a user.</exception>
    public async Task<(DeviceTokenStatus Status, GearsUser? User)> CompleteAsync(string deviceCode, CancellationToken token)
    {
        if (!_pending.ContainsKey(deviceCode))
            throw new GearsException(GearsError.NotFound, "That sign-in wasn't started here, or it has finished. Start again.");
        var poll = await Platform(() => client.PollDeviceTokenAsync(deviceCode, token));
        if (poll.Status != DeviceTokenStatus.Approved)
        {
            if (poll.Status is DeviceTokenStatus.Expired or DeviceTokenStatus.Denied)
                _pending.TryRemove(deviceCode, out _);
            return (poll.Status, null);
        }
        _pending.TryRemove(deviceCode, out _);
        var account = await Platform(() => client.GetAccountAsync(poll.AccessToken!, token));
        var user = users.FindByExternalLogin(GearsUser.TernaryProvider, account.Id);
        if (user is null && licensing.Value.Mode == LicensingMode.Dev && users.FindByEmail(account.Email) is { } byEmail)
        {
            // Dev stub only: its account is local, so linking by email can't hand anyone else's user over.
            users.Link(byEmail.Id, GearsUser.TernaryProvider, account.Id);
            user = byEmail;
        }
        if (user is null || user.Disabled)
            throw new GearsException(GearsError.Unauthorized, $"The Ternary account {account.Email} isn't linked to a user here. Ask an admin to add you.");
        return (DeviceTokenStatus.Approved, user);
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
}
