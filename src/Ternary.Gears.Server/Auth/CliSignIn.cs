using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// <c>gears login</c> in the browser (Authentication plan, AU8). Someone signed in to the Studio,
/// by any method, approves the CLI, and Gears issues the CLI a personal access token.
/// </summary>
/// <remarks>
/// <para>
/// <b>Browser:</b> the CLI listens on a loopback address and opens <c>/cli/authorize</c> with that
/// address, a PKCE challenge (S256) and a state. Approving gives a one-time code, sent to the
/// loopback address; the CLI trades it, with the PKCE verifier, for a token at
/// <c>/api/cli/token</c>. The code is bound to the user, the challenge and the address, and lasts
/// <see cref="SignInOptions.CliCodeLifetime"/>.
/// </para>
/// <para>
/// <b>Device code</b> (RFC 8628's shape), for a machine with no browser: the CLI asks for a device
/// code and a short user code, and shows the user code and <c>/cli/device</c>. Someone signed in
/// enters the code there and approves. The CLI polls <c>/api/cli/token</c> with the device code.
/// </para>
/// <para>
/// Pending codes are kept in memory, hashed, so they don't survive a restart; a sign-in started
/// before one simply starts again. Only the token is kept, by <see cref="AccessTokenService"/>.
/// </para>
/// </remarks>
public sealed class CliSignIn(TimeProvider clock, IOptions<SignInOptions> options)
{
    /// <summary>The user code's letters: no vowels (no words) and nothing easily misread.</summary>
    private const string UserCodeLetters = "BCDFGHJKLMNPQRSTVWXZ";

    /// <summary>Pending sign-ins beyond this are refused until some expire.</summary>
    private const int MaxPending = 1000;

    private readonly ConcurrentDictionary<string, PendingCode> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PendingDevice> _devices = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _userCodes = new(StringComparer.Ordinal);

    private sealed record PendingCode(Key UserId, string Challenge, string RedirectUri, string Name, DateTimeOffset Expires);

    private sealed class PendingDevice(string userCode, string name, DateTimeOffset expires)
    {
        public string UserCode { get; } = userCode;
        public string Name { get; } = name;
        public DateTimeOffset Expires { get; } = expires;
        public Key? ApprovedBy { get; set; }
        public bool Denied { get; set; }
        public DateTimeOffset? LastPoll { get; set; }
        public TimeSpan Interval { get; set; }
    }

    /// <summary>A device sign-in, as the CLI is told of it.</summary>
    public sealed record DeviceStart(string DeviceCode, string UserCode, int Interval, int ExpiresIn);

    /// <summary>What the Studio shows before someone approves a device.</summary>
    public sealed record DeviceRequest(string Name, string UserCode);

    /// <summary>What a poll or a code exchange comes to.</summary>
    public enum Outcome { Approved, Pending, SlowDown, Denied, Expired, Invalid }

    /// <summary>
    /// Whether <paramref name="redirectUri"/> is the CLI's own listener: <c>http</c> at 127.0.0.1,
    /// [::1] or localhost, with a port and no user, query or fragment.
    /// </summary>
    public static bool IsLoopback(string? redirectUri)
        => Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttp
            && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip))
            && !uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);

    /// <summary>A name for the token the CLI gets: what the CLI says it is, trimmed and kept short.</summary>
    public static string TokenName(string? name)
    {
        var clean = new string((name ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? "Gears CLI" : clean.Length > 80 ? clean[..80] : clean;
    }

    /// <summary>A one-time code for <paramref name="userId"/>, for the CLI at <paramref name="redirectUri"/>.</summary>
    /// <exception cref="GearsException">The address isn't a loopback one, or the challenge isn't S256.</exception>
    public string Authorize(Key userId, string redirectUri, string codeChallenge, string? method, string? name)
    {
        if (!IsLoopback(redirectUri))
            throw new GearsException(GearsError.Validation, "The CLI's address must be http on this machine (127.0.0.1, [::1] or localhost) with a port.");
        if (!string.Equals(method, "S256", StringComparison.Ordinal) || codeChallenge is not { Length: 43 } || !codeChallenge.All(IsBase64Url))
            throw new GearsException(GearsError.Validation, "The CLI's PKCE challenge must be S256.");
        Prune();
        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _codes[Hash(code)] = new PendingCode(userId, codeChallenge, redirectUri, TokenName(name), clock.GetUtcNow() + options.Value.CliCodeLifetime);
        return code;
    }

    /// <summary>The user a code was given to, if the verifier and address match; the code is used up either way.</summary>
    public (Outcome Outcome, Key? UserId, string? Name) Exchange(string? code, string? verifier, string? redirectUri)
    {
        if (string.IsNullOrEmpty(code) || !_codes.TryRemove(Hash(code), out var pending))
            return (Outcome.Invalid, null, null);
        if (pending.Expires <= clock.GetUtcNow())
            return (Outcome.Expired, null, null);
        if (verifier is not { Length: >= 43 and <= 128 } || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))),
                Encoding.ASCII.GetBytes(pending.Challenge)))
            return (Outcome.Invalid, null, null);
        if (!string.Equals(redirectUri, pending.RedirectUri, StringComparison.Ordinal))
            return (Outcome.Invalid, null, null);
        return (Outcome.Approved, pending.UserId, pending.Name);
    }

    /// <summary>Starts a device sign-in.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.Busy"/> when too many are pending.</exception>
    public DeviceStart StartDevice(string? name)
    {
        Prune();
        if (_devices.Count >= MaxPending)
            throw new GearsException(GearsError.Busy, "Too many sign-ins are waiting. Try again in a few minutes.");
        var lifetime = options.Value.CliDeviceLifetime;
        var interval = options.Value.CliPollInterval;
        var deviceCode = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        string userCode;
        do
            userCode = NewUserCode();
        while (!_userCodes.TryAdd(userCode, Hash(deviceCode)));
        _devices[Hash(deviceCode)] = new PendingDevice(userCode, TokenName(name), clock.GetUtcNow() + lifetime) { Interval = interval };
        return new DeviceStart(deviceCode, userCode, (int)Math.Ceiling(interval.TotalSeconds), (int)lifetime.TotalSeconds);
    }

    /// <summary>The pending device sign-in with this user code, for the Studio to show.</summary>
    public DeviceRequest? FindDevice(string? userCode)
        => Device(userCode) is { } device && device.ApprovedBy is null && !device.Denied ? new DeviceRequest(device.Name, device.UserCode) : null;

    /// <summary>Approves (or refuses) the device sign-in with this user code, for <paramref name="userId"/>.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.NotFound"/>: no such code, or it's expired or used.</exception>
    public string Decide(string? userCode, Key userId, bool approve)
    {
        var device = Device(userCode);
        if (device is null || device.ApprovedBy is not null || device.Denied)
            throw new GearsException(GearsError.NotFound, "That code isn't waiting for approval. Check it, or run gears login again for a new one.");
        lock (device)
        {
            if (approve)
                device.ApprovedBy = userId;
            else
                device.Denied = true;
        }
        return device.Name;
    }

    /// <summary>Where a device sign-in stands, for the CLI's poll; an approved one is used up.</summary>
    public (Outcome Outcome, Key? UserId, string? Name) Poll(string? deviceCode)
    {
        if (string.IsNullOrEmpty(deviceCode) || !_devices.TryGetValue(Hash(deviceCode), out var device))
            return (Outcome.Invalid, null, null);
        var now = clock.GetUtcNow();
        if (device.Expires <= now)
        {
            Forget(Hash(deviceCode), device);
            return (Outcome.Expired, null, null);
        }
        lock (device)
        {
            if (device.Denied)
            {
                Forget(Hash(deviceCode), device);
                return (Outcome.Denied, null, null);
            }
            if (device.ApprovedBy is { } user)
            {
                Forget(Hash(deviceCode), device);
                return (Outcome.Approved, user, device.Name);
            }
            // Polling faster than asked: slow down, by 5 seconds each time (RFC 8628, 3.5). Half
            // the interval is allowed for, since requests don't arrive exactly on time.
            var early = device.LastPoll is { } last && now - last < device.Interval / 2;
            device.LastPoll = now;
            if (early)
            {
                device.Interval += TimeSpan.FromSeconds(5);
                return (Outcome.SlowDown, null, null);
            }
            return (Outcome.Pending, null, null);
        }
    }

    private PendingDevice? Device(string? userCode)
    {
        var normalized = NormalizeUserCode(userCode);
        if (normalized is null || !_userCodes.TryGetValue(normalized, out var hash) || !_devices.TryGetValue(hash, out var device))
            return null;
        return device.Expires > clock.GetUtcNow() ? device : null;
    }

    private void Forget(string hash, PendingDevice device)
    {
        _devices.TryRemove(hash, out _);
        _userCodes.TryRemove(device.UserCode, out _);
    }

    private void Prune()
    {
        var now = clock.GetUtcNow();
        foreach (var (key, code) in _codes)
            if (code.Expires <= now)
                _codes.TryRemove(key, out _);
        foreach (var (key, device) in _devices)
            if (device.Expires <= now)
                Forget(key, device);
    }

    /// <summary>"bcdf ghjk", "BCDF-GHJK" and "BCDFGHJK" are the same code.</summary>
    public static string? NormalizeUserCode(string? userCode)
    {
        var letters = new string((userCode ?? string.Empty).Where(char.IsLetter).Select(char.ToUpperInvariant).ToArray());
        return letters.Length == 8 && letters.All(c => UserCodeLetters.Contains(c)) ? $"{letters[..4]}-{letters[4..]}" : null;
    }

    private static string NewUserCode()
    {
        Span<char> code = stackalloc char[8];
        for (var i = 0; i < code.Length; i++)
            code[i] = UserCodeLetters[RandomNumberGenerator.GetInt32(UserCodeLetters.Length)];
        return $"{code[..4]}-{code[4..]}";
    }

    private static bool IsBase64Url(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
