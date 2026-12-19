using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>
/// Users: creating them, passwords, sign-in and admin rights, within the license's seats. Keeps
/// at least one enabled admin, and at least one enabled break-glass admin
/// (<see cref="GearsUser.BreakGlass"/>).
/// </summary>
/// <remarks>Disabling a user or resetting their password ends their sessions (<see cref="SessionService"/>).</remarks>
public sealed class UserService(IDataSourceProvider<IGearsRecord, Key> db, LicenseService licenses, IPasswordHasher<GearsUser> hasher, SessionService sessions)
{
    /// <summary>The shortest password accepted.</summary>
    public const int MinimumPasswordLength = 12;

    /// <summary>Every user, by name.</summary>
    public IReadOnlyList<GearsUser> List() => [.. db.Find<GearsUser>(q => q.ToList()).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>A user by id.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.NotFound"/>.</exception>
    public GearsUser Get(Key id)
        => All().FirstOrDefault(u => u.Id == id) ?? throw new GearsException(GearsError.NotFound, "No such user.");

    /// <summary>The seat <paramref name="user"/> takes.</summary>
    public SeatKind SeatOf(GearsUser user) => LicenseService.SeatOf(user, Projects.Memberships.Effective(db));

    /// <summary>A user by email, or <see langword="null"/>.</summary>
    public GearsUser? FindByEmail(string email)
    {
        var normalized = NormalizeEmail(email);
        return db.Find<GearsUser>(q => q.FirstOrDefault(u => u.Email == normalized));
    }

    /// <summary>The user linked to an external sign-in, or <see langword="null"/>.</summary>
    /// <param name="provider">The <see cref="IdentityProvider"/>'s id.</param>
    /// <param name="subject">The user's id at the provider.</param>
    /// <param name="issuer">The issuer, which must match the link's when given.</param>
    public GearsUser? FindByExternalLogin(string provider, string subject, string? issuer = null)
    {
        var login = FindLogin(provider, subject);
        // A link with no issuer yet (made by SCIM, AU9) takes the provider's at the first sign-in.
        return login is null || (issuer is not null && login.Issuer.Length > 0 && login.Issuer != issuer) ? null : All().FirstOrDefault(u => u.Id == login.UserId);
    }

    /// <summary>
    /// Fills in the issuer of a link made without one (by SCIM, AU9) from the first sign-in, so a
    /// subject is matched only within its issuer from then on.
    /// </summary>
    public void AdoptIssuer(string provider, string subject, string issuer)
    {
        if (FindLogin(provider, subject) is { Issuer.Length: 0 } login && issuer.Length > 0)
        {
            login.Issuer = issuer;
            db.Update(login);
        }
    }

    private UserLogin? FindLogin(string provider, string subject)
        => db.Find<UserLogin>(q => q.FirstOrDefault(l => l.Provider == provider && l.Subject == subject));

    /// <summary>
    /// The names of the identity providers a user has linked (a provider's id when it's gone).
    /// Ternary account links left by earlier versions are left out: Ternary accounts no longer
    /// sign in.
    /// </summary>
    public IReadOnlyList<string> LoginsOf(Key userId)
    {
        var names = db.Find<IdentityProvider>(q => q.ToList()).ToDictionary(p => p.Id.ToString(), p => p.Name);
        return [.. LinksOf(userId).Select(l => names.GetValueOrDefault(l.Provider, l.Provider)).Distinct()];
    }

    /// <summary>An identity provider's name by its id, or <see langword="null"/> for none (made by hand) or one that's gone.</summary>
    public string? ProviderName(string? providerId)
        => providerId is null ? null : db.Find<IdentityProvider>(q => q.ToList()).FirstOrDefault(p => p.Id.ToString() == providerId)?.Name;

    /// <summary>The identity-provider links of a user, without Ternary account links from earlier versions.</summary>
    public IReadOnlyList<UserLogin> LinksOf(Key userId)
        => [.. db.Find<UserLogin>(q => q.Where(l => l.UserId == userId).ToList()).Where(l => l.Provider != GearsUser.TernaryProvider)];

    /// <summary>Links an external sign-in to a user.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="provider">The <see cref="IdentityProvider"/>'s id.</param>
    /// <param name="subject">The user's id at the provider.</param>
    /// <param name="issuer">The issuer that vouched for the subject.</param>
    /// <exception cref="GearsException">It's already linked to someone, the user already has a link to this provider, or the user is a break-glass admin.</exception>
    public void Link(Key userId, string provider, string subject, string issuer = "")
    {
        if (Get(userId).BreakGlass)
            throw new GearsException(GearsError.Conflict, "A break-glass admin signs in only with a password, so it can't be linked to an identity provider.");
        if (FindLogin(provider, subject) is { } existing)
        {
            if (existing.UserId == userId)
                return;
            throw new GearsException(GearsError.Conflict, "That account is already linked to another user.");
        }
        if (LinksOf(userId).Any(l => l.Provider == provider))
            throw new GearsException(GearsError.Conflict, "You're already linked to another account at this identity provider. Unlink it first.");
        db.Insert(new UserLogin { UserId = userId, Provider = provider, Subject = subject, Issuer = issuer });
    }

    /// <summary>Removes a user's link to an identity provider.</summary>
    /// <exception cref="GearsException">There's no such link, or it's the user's only way to sign in.</exception>
    public void Unlink(Key userId, string provider)
    {
        var user = Get(userId);
        var links = LinksOf(userId);
        var link = links.FirstOrDefault(l => l.Provider == provider) ?? throw new GearsException(GearsError.NotFound, "You aren't linked to that identity provider.");
        if (user.PasswordHash is null && links.Count == 1)
            throw new GearsException(GearsError.Conflict, "It's your only way to sign in. Set a password or link another identity provider first.");
        db.Delete(link);
    }

    /// <summary>
    /// Creates a user from an identity provider's sign-in (just-in-time), with no password. Like
    /// any new user it's a viewer, so it needs room under the license's viewer cap.
    /// </summary>
    /// <exception cref="GearsException">A duplicate email, or no room in the license.</exception>
    public GearsUser CreateFromProvider(string email, string name, string provider)
    {
        licenses.EnsureWritable();
        licenses.EnsureSeatChange(SeatKind.None, SeatKind.None, newUser: true);
        var user = Insert(email, name, null, isAdmin: false, mustChangePassword: false);
        user.CreatedBy = provider;
        return db.Update(user);
    }

    /// <summary>
    /// Updates a user's email and name from what their identity provider says, at sign-in. Email
    /// is a profile field: the link, not the email, says who someone is.
    /// </summary>
    /// <returns>The user, saved when anything changed.</returns>
    /// <exception cref="GearsException"><see cref="GearsError.Conflict"/>: another user has the email.</exception>
    public GearsUser UpdateProfile(GearsUser user, string? email, string? name)
    {
        var changed = false;
        if (!string.IsNullOrWhiteSpace(email) && NormalizeEmail(email) is var normalized && normalized != user.Email)
        {
            if (FindByEmail(normalized) is not null)
                throw new GearsException(GearsError.Conflict, $"Another user has the email {normalized}.");
            user.Email = normalized;
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(name) && name.Trim() != user.Name)
        {
            user.Name = name.Trim();
            changed = true;
        }
        return changed ? db.Update(user) : user;
    }

    /// <summary>Whether only break-glass admins may sign in with a password (<see cref="GearsInstance.PasswordsForBreakGlassOnly"/>).</summary>
    public bool PasswordsForBreakGlassOnly() => db.Find<GearsInstance>(q => q.FirstOrDefault())?.PasswordsForBreakGlassOnly == true;

    /// <summary>
    /// Creates a user. A new user is a viewer until given a project role, so it needs room under
    /// the viewer cap; a new admin needs a free seat.
    /// </summary>
    /// <param name="email">The sign-in email.</param>
    /// <param name="name">The display name.</param>
    /// <param name="password">A local password, or <see langword="null"/> for a user who signs in externally.</param>
    /// <param name="isAdmin">Whether the user is an instance admin.</param>
    /// <param name="mustChangePassword">Whether the password is temporary and must be changed at first sign-in.</param>
    /// <exception cref="GearsException">Invalid input, a duplicate email, or no room in the license.</exception>
    public GearsUser Create(string email, string name, string? password, bool isAdmin = false, bool mustChangePassword = true)
    {
        licenses.EnsureWritable();
        licenses.EnsureSeatChange(SeatKind.None, isAdmin ? SeatKind.Builder : SeatKind.None, newUser: true);
        return Insert(email, name, password is null ? null : HashNewPassword(password), isAdmin, mustChangePassword && password is not null);
    }

    /// <summary>
    /// Creates the first admin during setup, with the password hashed by <see cref="HashNewPassword"/>.
    /// The license allows at least one seat in every edition.
    /// </summary>
    internal GearsUser CreateFirstAdmin(string email, string name, string passwordHash)
        => Insert(email, name, passwordHash, isAdmin: true, mustChangePassword: false, breakGlass: true);

    /// <summary>Checks a new password and hashes it, so setup needn't hold the password itself while it waits.</summary>
    /// <exception cref="GearsException">The password is too weak.</exception>
    public string HashNewPassword(string password)
    {
        ValidatePassword(password);
        return hasher.HashPassword(new GearsUser(), password);
    }

    /// <summary>Whether an enabled admin has a password, so someone can always sign in to manage the instance.</summary>
    public bool AnyAdminHasPassword() => All().Any(u => u.IsAdmin && !u.Disabled && u.PasswordHash is not null);

    /// <summary>Sets a password for an enabled admin who has none (recovery, when no admin can sign in).</summary>
    /// <exception cref="GearsException">No enabled admin with that email, or the password is too weak.</exception>
    internal GearsUser SetRecoveryPassword(string email, string password)
    {
        var user = FindByEmail(email);
        if (user is null || !user.IsAdmin || user.Disabled)
            throw new GearsException(GearsError.Validation, "No enabled admin has that email.");
        user.PasswordHash = HashNewPassword(password);
        user.MustChangePassword = false;
        user.BreakGlass = true;
        return db.Update(user);
    }

    /// <summary>
    /// Sets a temporary password for an admin from the server itself (<c>reset-admin</c>), for when
    /// no admin can sign in. Whoever can run it already controls the instance, so it skips the
    /// license check, enables the admin, and makes them a break-glass admin.
    /// </summary>
    /// <returns>The admin, and the temporary password to give them.</returns>
    /// <exception cref="GearsException">No admin has that email.</exception>
    public (GearsUser Admin, string TemporaryPassword) ResetFromServer(string email)
    {
        var user = FindByEmail(email);
        if (user is null || !user.IsAdmin)
            throw new GearsException(GearsError.NotFound, $"No admin has the email {email}.");
        var temporary = NewTemporaryPassword();
        user.PasswordHash = hasher.HashPassword(user, temporary);
        user.MustChangePassword = true;
        user.Disabled = false;
        user.BreakGlass = true;
        // A lost authenticator is as likely as a lost password (AU10): set up again at sign-in if required.
        user.TotpSecret = null;
        user.TotpPendingSecret = null;
        user.TotpRecoveryCodes = null;
        user.TotpEnabledAt = null;
        var saved = db.Update(user);
        sessions.EndAll(user.Id);
        return (saved, temporary);
    }

    /// <summary>
    /// For instances from before break-glass admins: when no user is one, every enabled admin with
    /// a password becomes one, so nobody is locked out and the rule that one must exist holds.
    /// Safe to call on every start.
    /// </summary>
    /// <returns>How many admins were marked.</returns>
    public int EnsureBreakGlass()
    {
        var all = All();
        if (all.Any(u => u.BreakGlass))
            return 0;
        var marked = 0;
        foreach (var admin in all.Where(u => u.IsAdmin && !u.Disabled && u.PasswordHash is not null))
        {
            admin.BreakGlass = true;
            db.Update(admin);
            marked++;
        }
        return marked;
    }

    /// <summary>Notes a successful sign-in.</summary>
    public void SignedIn(GearsUser user, DateTime at)
    {
        user.LastSignIn = at;
        db.Update(user);
    }

    private GearsUser Insert(string email, string name, string? passwordHash, bool isAdmin, bool mustChangePassword, bool breakGlass = false)
    {
        var normalized = NormalizeEmail(email);
        if (FindByEmail(normalized) is not null)
            throw new GearsException(GearsError.Conflict, $"A user with the email {normalized} already exists.");
        var user = new GearsUser
        {
            Email = normalized,
            Name = string.IsNullOrWhiteSpace(name) ? normalized : name.Trim(),
            IsAdmin = isAdmin,
            MustChangePassword = mustChangePassword,
            PasswordHash = passwordHash,
            BreakGlass = breakGlass
        };
        return db.Insert(user);
    }

    /// <summary>The user with this email and password, or <see langword="null"/>. Disabled users can't sign in.</summary>
    public GearsUser? VerifyPassword(string email, string password)
    {
        var (user, outcome) = CheckPassword(email, password);
        return outcome == SignInOutcome.Success ? user : null;
    }

    /// <summary>
    /// Checks an email and password. The outcome is for the sign-in log only: callers tell the
    /// person just that the email or password is wrong, whatever the reason, except for
    /// <see cref="SignInOutcome.PasswordNotAllowed"/>, which comes only after the right password.
    /// </summary>
    /// <returns>The user when one has the email (even when the check fails), and the outcome.</returns>
    public (GearsUser? User, SignInOutcome Outcome) CheckPassword(string email, string password)
    {
        GearsUser? user;
        try
        {
            user = FindByEmail(email);
        }
        catch (GearsException)
        {
            user = null; // not an email address
        }
        if (user is null || user.Disabled || user.PasswordHash is null)
        {
            // Spend about the same time either way, so timing doesn't reveal which emails exist.
            hasher.HashPassword(new GearsUser(), password);
            return (user, user is null ? SignInOutcome.UnknownEmail : user.Disabled ? SignInOutcome.Disabled : SignInOutcome.NoPassword);
        }
        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
            return (user, SignInOutcome.WrongPassword);
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password);
            user = db.Update(user);
        }
        if (!user.BreakGlass && PasswordsForBreakGlassOnly())
            return (user, SignInOutcome.PasswordNotAllowed);
        return (user, SignInOutcome.Success);
    }

    /// <summary>Changes a user's own password. External-only users may set a first password without a current one.</summary>
    /// <exception cref="GearsException">The current password is wrong, or the new one is too weak.</exception>
    public void ChangePassword(Key userId, string? currentPassword, string newPassword)
    {
        var user = Get(userId);
        if (user.PasswordHash is not null
            && hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword ?? string.Empty) == PasswordVerificationResult.Failed)
            throw new GearsException(GearsError.Validation, "The current password is wrong.");
        ValidatePassword(newPassword);
        user.PasswordHash = hasher.HashPassword(user, newPassword);
        user.MustChangePassword = false;
        db.Update(user);
    }

    /// <summary>Sets a random temporary password that must be changed at next sign-in, and ends the user's sessions.</summary>
    /// <returns>The temporary password, to give to the user.</returns>
    public string ResetPassword(Key userId)
    {
        licenses.EnsureWritable();
        var user = Get(userId);
        var temporary = NewTemporaryPassword();
        user.PasswordHash = hasher.HashPassword(user, temporary);
        user.MustChangePassword = true;
        db.Update(user);
        sessions.EndAll(user.Id);
        return temporary;
    }

    /// <summary>
    /// Updates a user's name and admin, disabled and break-glass flags, within the seats and
    /// keeping one enabled admin and one enabled break-glass admin.
    /// </summary>
    /// <exception cref="GearsException">
    /// No free seat; it would leave no enabled admin or break-glass admin; or a break-glass admin
    /// who isn't an admin, has no password, or is linked to an identity provider.
    /// </exception>
    public GearsUser Update(Key userId, string? name, bool? isAdmin, bool? disabled, bool? breakGlass = null)
    {
        licenses.EnsureWritable();
        var user = Get(userId);
        var members = Projects.Memberships.Effective(db);
        var before = LicenseService.SeatOf(user, members);
        if (name is not null)
            user.Name = string.IsNullOrWhiteSpace(name) ? user.Email : name.Trim();
        if (isAdmin is { } admin)
        {
            // Set by hand: an identity provider's mapping no longer decides it.
            user.IsAdmin = admin;
            user.AdminSource = null;
        }
        if (disabled is { } off)
        {
            user.Disabled = off;
            // By hand: only an admin turns them on again, not a provider (AU9).
            user.DisabledBy = null;
        }
        if (breakGlass is { } glass)
            user.BreakGlass = glass;
        if (user.BreakGlass)
        {
            if (!user.IsAdmin)
                throw new GearsException(GearsError.Conflict, breakGlass == true
                    ? "Only admins can be break-glass admins."
                    : "A break-glass admin stays an admin. Take break-glass off first.");
            if (user.PasswordHash is null)
                throw new GearsException(GearsError.Conflict, "A break-glass admin needs a password. Reset it first.");
            if (LoginsOf(user.Id).Count > 0)
                throw new GearsException(GearsError.Conflict, "A break-glass admin signs in only with a password, and this user is linked to an identity provider.");
        }

        var after = LicenseService.SeatOf(user, members);
        licenses.EnsureSeatChange(before, after);
        if ((!user.IsAdmin || user.Disabled) && !All().Any(u => u.Id != user.Id && u.IsAdmin && !u.Disabled))
            throw new GearsException(GearsError.Conflict, "Gears needs at least one enabled admin.");
        if ((!user.BreakGlass || user.Disabled) && !All().Any(u => u.Id != user.Id && u.BreakGlass && u.IsAdmin && !u.Disabled))
            throw new GearsException(GearsError.Conflict, "Gears needs at least one enabled break-glass admin, who can always sign in with a password.");
        var saved = db.Update(user);
        if (disabled == true)
            sessions.EndAll(user.Id);
        return saved;
    }

    /// <summary>
    /// Turns a user off for an identity provider over SCIM (AU9): signed out everywhere, as when
    /// an admin does it, but the provider can turn them on again.
    /// </summary>
    public GearsUser DisableFromProvider(Key userId, string provider)
    {
        var user = Update(userId, null, null, disabled: true);
        user.DisabledBy = provider;
        return db.Update(user);
    }

    /// <summary>Turns on a user <paramref name="provider"/> turned off (AU9); one an admin turned off stays off.</summary>
    /// <exception cref="GearsException">No room in the license for their seat.</exception>
    public GearsUser EnableFromProvider(Key userId, string provider)
    {
        var user = Get(userId);
        return user.Disabled && user.DisabledBy == provider ? Update(userId, null, null, disabled: false) : user;
    }

    /// <summary>
    /// Whether the user must set up a second factor before doing anything else (AU10): a
    /// break-glass admin without one, where this instance requires it.
    /// </summary>
    public bool MustSetUpSecondFactor(GearsUser user)
        => user.BreakGlass && user.TotpSecret is null && db.Find<GearsInstance>(q => q.FirstOrDefault())?.RequireSecondFactorForBreakGlass == true;

    /// <summary>Changes a user's own display name.</summary>
    public GearsUser Rename(Key userId, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new GearsException(GearsError.Validation, "Enter a name.");
        var user = Get(userId);
        user.Name = name.Trim();
        return db.Update(user);
    }

    /// <summary>Throws unless <paramref name="password"/> is long enough.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.Validation"/>.</exception>
    public static void ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinimumPasswordLength)
            throw new GearsException(GearsError.Validation, $"Passwords need at least {MinimumPasswordLength} characters.");
    }

    /// <summary>The email trimmed and lower-cased.</summary>
    /// <exception cref="GearsException">It isn't an email address.</exception>
    public static string NormalizeEmail(string email)
    {
        var trimmed = email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!MailAddress.TryCreate(trimmed, out var address) || address.Address != trimmed)
            throw new GearsException(GearsError.Validation, $"'{email}' isn't an email address.");
        return trimmed;
    }

    private static string NewTemporaryPassword()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('+', 'x').Replace('/', 'y');

    private List<GearsUser> All() => [.. db.Find<GearsUser>(q => q.ToList())];
}
