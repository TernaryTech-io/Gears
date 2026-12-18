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
    public SeatKind SeatOf(GearsUser user) => LicenseService.SeatOf(user, db.Find<ProjectMember>(q => q.ToList()));

    /// <summary>A user by email, or <see langword="null"/>.</summary>
    public GearsUser? FindByEmail(string email)
    {
        var normalized = NormalizeEmail(email);
        return db.Find<GearsUser>(q => q.FirstOrDefault(u => u.Email == normalized));
    }

    /// <summary>The user linked to an external sign-in, or <see langword="null"/>.</summary>
    public GearsUser? FindByExternalLogin(string provider, string subject)
    {
        var login = db.Find<UserLogin>(q => q.FirstOrDefault(l => l.Provider == provider && l.Subject == subject));
        return login is null ? null : All().FirstOrDefault(u => u.Id == login.UserId);
    }

    /// <summary>
    /// The identity providers a user has linked. Ternary account links left by earlier versions
    /// are left out: Ternary accounts no longer sign in.
    /// </summary>
    public IReadOnlyList<string> LoginsOf(Key userId)
        => [.. db.Find<UserLogin>(q => q.ToList()).Where(l => l.UserId == userId && l.Provider != GearsUser.TernaryProvider).Select(l => l.Provider).Distinct()];

    /// <summary>Links an external sign-in to a user.</summary>
    /// <exception cref="GearsException">It's already linked to someone, or the user is a break-glass admin.</exception>
    public void Link(Key userId, string provider, string subject)
    {
        if (Get(userId).BreakGlass)
            throw new GearsException(GearsError.Conflict, "A break-glass admin signs in only with a password, so it can't be linked to an identity provider.");
        if (FindByExternalLogin(provider, subject) is { } existing)
        {
            if (existing.Id == userId)
                return;
            throw new GearsException(GearsError.Conflict, "That account is already linked to another user.");
        }
        db.Insert(new UserLogin { UserId = userId, Provider = provider, Subject = subject });
    }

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
    /// person just that the email or password is wrong, whatever the reason.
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
            db.Update(user);
        }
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
        var members = db.Find<ProjectMember>(q => q.ToList()).ToList();
        var before = LicenseService.SeatOf(user, members);
        if (name is not null)
            user.Name = string.IsNullOrWhiteSpace(name) ? user.Email : name.Trim();
        if (isAdmin is { } admin)
            user.IsAdmin = admin;
        if (disabled is { } off)
            user.Disabled = off;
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
