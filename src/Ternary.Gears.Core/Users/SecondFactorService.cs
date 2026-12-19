using System.Security.Cryptography;
using System.Text;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Users;

/// <summary>Where a user's second factor stands, for their Account page.</summary>
/// <param name="Enabled">They have an authenticator.</param>
/// <param name="EnabledAt">When they set it up, in UTC.</param>
/// <param name="RecoveryCodesLeft">How many unused recovery codes they have.</param>
/// <param name="Required">This instance requires it of them (a break-glass admin, with the setting on).</param>
/// <param name="CanUse">They sign in with a password; others get their second factor from their identity provider.</param>
public sealed record SecondFactorStatus(bool Enabled, DateTime? EnabledAt, int RecoveryCodesLeft, bool Required, bool CanUse);

/// <summary>An authenticator being set up: its secret, and the <c>otpauth://</c> address a QR code carries.</summary>
public sealed record SecondFactorSetup(string Secret, string Uri);

/// <summary>
/// A second factor for password sign-in (Authentication plan, AU10; decision 9): a time-based
/// one-time code from an authenticator app (TOTP, RFC 6238: SHA-1, six digits, 30 seconds), with
/// single-use recovery codes. Anyone with a password can turn it on; an instance setting requires
/// it of break-glass admins. People who sign in through an identity provider get theirs there.
/// </summary>
public sealed class SecondFactorService(IDataSourceProvider<IGearsRecord, Key> db, ISecretProtector protector, TimeProvider clock, SessionService sessions)
{
    /// <summary>A code's digits.</summary>
    public const int Digits = 6;

    /// <summary>How long a code lasts, in seconds.</summary>
    public const int Period = 30;

    /// <summary>How many recovery codes a user gets.</summary>
    public const int RecoveryCodeCount = 10;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string RecoveryAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    /// <summary>Where <paramref name="user"/>'s second factor stands.</summary>
    public SecondFactorStatus Status(GearsUser user)
        => new(user.TotpSecret is not null, user.TotpEnabledAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null,
            RecoveryHashes(user).Count, Required(user), user.PasswordHash is not null);

    /// <summary>Whether this instance requires a second factor of break-glass admins.</summary>
    public bool RequiredForBreakGlass() => db.Find<GearsInstance>(q => q.FirstOrDefault())?.RequireSecondFactorForBreakGlass == true;

    /// <summary>Requires a second factor of break-glass admins, or stops requiring it.</summary>
    public void SetRequiredForBreakGlass(bool on)
    {
        var instance = db.Find<GearsInstance>(q => q.FirstOrDefault()) ?? throw new GearsException(GearsError.Conflict, "Gears isn't set up yet.");
        instance.RequireSecondFactorForBreakGlass = on;
        db.Update(instance);
    }

    /// <summary>Whether this instance requires a second factor of <paramref name="user"/>.</summary>
    public bool Required(GearsUser user) => user.BreakGlass && RequiredForBreakGlass();

    /// <summary>Starts setting up an authenticator: a new secret, kept until a code from it confirms it.</summary>
    /// <param name="user">The user.</param>
    /// <param name="issuer">The name the authenticator app shows (the instance's).</param>
    /// <exception cref="GearsException">They sign in only through an identity provider.</exception>
    public SecondFactorSetup Start(GearsUser user, string issuer)
    {
        if (user.PasswordHash is null)
            throw new GearsException(GearsError.Conflict, "You sign in through an identity provider, which handles your second factor.");
        var secret = Base32(RandomNumberGenerator.GetBytes(20));
        user.TotpPendingSecret = protector.Protect(secret);
        db.Update(user);
        var label = Uri.EscapeDataString($"{issuer}:{user.Email}");
        return new(secret, $"otpauth://totp/{label}?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={Period}");
    }

    /// <summary>
    /// Finishes setting up the authenticator with a code from it: from now on a password sign-in
    /// needs a code too. The user's other sessions end.
    /// </summary>
    /// <returns>The recovery codes, shown this once.</returns>
    /// <exception cref="GearsException">No setup was started, or the code is wrong.</exception>
    public IReadOnlyList<string> Confirm(GearsUser user, string? code, Key? keepSession = null)
    {
        if (user.TotpPendingSecret is null)
            throw new GearsException(GearsError.Conflict, "Start setting up an authenticator first.");
        var secret = protector.Unprotect(user.TotpPendingSecret);
        if (Matching(secret, code, user.TotpLastStep) is not { } step)
            throw new GearsException(GearsError.Validation, "That code isn't right. Check the authenticator's clock, and enter the code it shows now.");
        user.TotpSecret = user.TotpPendingSecret;
        user.TotpPendingSecret = null;
        user.TotpLastStep = step;
        user.TotpEnabledAt = clock.GetUtcNow().UtcDateTime;
        var codes = NewRecoveryCodes(user);
        db.Update(user);
        sessions.EndAll(user.Id, keepSession);
        return codes;
    }

    /// <summary>
    /// Checks a code at sign-in: the authenticator's (each used once), or a recovery code, which is
    /// then spent.
    /// </summary>
    /// <returns>Whether it's right, and whether it was a recovery code.</returns>
    public (bool Ok, bool Recovery) Verify(GearsUser user, string? code)
    {
        if (user.TotpSecret is null || string.IsNullOrWhiteSpace(code))
            return (false, false);
        if (Matching(protector.Unprotect(user.TotpSecret), code, user.TotpLastStep) is { } step)
        {
            user.TotpLastStep = step;
            db.Update(user);
            return (true, false);
        }
        var hash = RecoveryHash(code);
        var hashes = RecoveryHashes(user);
        if (hashes.FirstOrDefault(h => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(h), Encoding.ASCII.GetBytes(hash))) is not { } used)
            return (false, false);
        hashes.Remove(used);
        user.TotpRecoveryCodes = string.Join(' ', hashes);
        db.Update(user);
        return (true, true);
    }

    /// <summary>New recovery codes, replacing the old ones, for a code from the authenticator.</summary>
    /// <exception cref="GearsException">No authenticator, or the code is wrong.</exception>
    public IReadOnlyList<string> RenewRecoveryCodes(GearsUser user, string? code)
    {
        if (user.TotpSecret is null)
            throw new GearsException(GearsError.Conflict, "Set up an authenticator first.");
        if (Matching(protector.Unprotect(user.TotpSecret), code, user.TotpLastStep) is not { } step)
            throw new GearsException(GearsError.Validation, "That code isn't right.");
        user.TotpLastStep = step;
        var codes = NewRecoveryCodes(user);
        db.Update(user);
        return codes;
    }

    /// <summary>Turns the user's second factor off: their own choice, or an admin's for someone who lost theirs.</summary>
    /// <param name="user">The user.</param>
    /// <param name="byAdmin">An admin's reset, which a break-glass admin's requirement doesn't stop: they set it up again at sign-in.</param>
    /// <exception cref="GearsException">It's required of them, and they asked themselves.</exception>
    public GearsUser Disable(GearsUser user, bool byAdmin = false)
    {
        if (!byAdmin && Required(user))
            throw new GearsException(GearsError.Conflict, "Break-glass admins need a second factor here. An admin can stop requiring it in Settings › Sign-in.");
        user.TotpSecret = null;
        user.TotpPendingSecret = null;
        user.TotpRecoveryCodes = null;
        user.TotpEnabledAt = null;
        user.TotpLastStep = 0;
        return db.Update(user);
    }

    /// <summary>The code for <paramref name="secret"/> (base32) at <paramref name="at"/>: RFC 6238 with SHA-1.</summary>
    public static string CodeAt(string secret, DateTimeOffset at) => Code(FromBase32(secret), at.ToUnixTimeSeconds() / Period);

    /// <summary>
    /// The time step a code matches, within a step either side of now for clocks a little off, and
    /// after <paramref name="lastStep"/>, so a code works only once.
    /// </summary>
    private long? Matching(string secret, string? code, long lastStep)
    {
        var digits = new string((code ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != Digits)
            return null;
        var key = FromBase32(secret);
        var now = clock.GetUtcNow().ToUnixTimeSeconds() / Period;
        for (var step = now - 1; step <= now + 1; step++)
            if (step > lastStep && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(key, step)), Encoding.ASCII.GetBytes(digits)))
                return step;
        return null;
    }

    private static string Code(byte[] key, long step)
    {
        var counter = new byte[8];
        for (var i = 7; i >= 0; i--, step >>= 8)
            counter[i] = (byte)(step & 0xff);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<string> NewRecoveryCodes(GearsUser user)
    {
        var codes = Enumerable.Range(0, RecoveryCodeCount)
            .Select(_ => RandomNumberGenerator.GetString(RecoveryAlphabet, 10))
            .Select(c => $"{c[..5]}-{c[5..]}").ToList();
        user.TotpRecoveryCodes = string.Join(' ', codes.Select(RecoveryHash));
        return codes;
    }

    private static List<string> RecoveryHashes(GearsUser user)
        => [.. (user.TotpRecoveryCodes ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>A recovery code's hash: its letters and digits, lower-case, so dashes and case don't matter.</summary>
    private static string RecoveryHash(string code)
    {
        var plain = new string(code.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(plain)));
    }

    private static string Base32(byte[] bytes)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    private static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.ToUpperInvariant().Where(c => c != '=' && !char.IsWhiteSpace(c)))
        {
            var value = Alphabet.IndexOf(c);
            if (value < 0)
                throw new FormatException("Not base32.");
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xff));
                bits -= 8;
            }
        }
        return [.. bytes];
    }
}
