using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>Users: creating them, passwords, sign-in and admin rights, within the license's seats.</summary>
public sealed class UserService(IDataSourceProvider<IGearsRecord, Key> db, LicenseService licenses, IPasswordHasher<GearsUser> hasher)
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

    /// <summary>The providers a user has linked, e.g. <c>ternary</c>.</summary>
    public IReadOnlyList<string> LoginsOf(Key userId)
        => [.. db.Find<UserLogin>(q => q.ToList()).Where(l => l.UserId == userId).Select(l => l.Provider).Distinct()];

    /// <summary>Links an external sign-in to a user.</summary>
    /// <exception cref="GearsException">It's already linked to someone.</exception>
    public void Link(Key userId, string provider, string subject)
    {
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
        return Insert(email, name, password, isAdmin, mustChangePassword && password is not null);
    }

    /// <summary>Creates the first admin during setup. The license allows at least one seat in every edition.</summary>
    internal GearsUser CreateFirstAdmin(string email, string name, string? password, (string Provider, string Subject)? externalLogin)
    {
        var user = Insert(email, name, password, isAdmin: true, mustChangePassword: false);
        if (externalLogin is { } login)
            Link(user.Id, login.Provider, login.Subject);
        return user;
    }

    private GearsUser Insert(string email, string name, string? password, bool isAdmin, bool mustChangePassword)
    {
        var normalized = NormalizeEmail(email);
        if (FindByEmail(normalized) is not null)
            throw new GearsException(GearsError.Conflict, $"A user with the email {normalized} already exists.");
        var user = new GearsUser
        {
            Email = normalized,
            Name = string.IsNullOrWhiteSpace(name) ? normalized : name.Trim(),
            IsAdmin = isAdmin,
            MustChangePassword = mustChangePassword
        };
        if (password is not null)
        {
            ValidatePassword(password);
            user.PasswordHash = hasher.HashPassword(user, password);
        }
        return db.Insert(user);
    }

    /// <summary>The user with this email and password, or <see langword="null"/>. Disabled users can't sign in.</summary>
    public GearsUser? VerifyPassword(string email, string password)
    {
        var user = FindByEmail(email);
        if (user is null || user.Disabled || user.PasswordHash is null)
        {
            // Spend about the same time either way, so timing doesn't reveal which emails exist.
            hasher.HashPassword(new GearsUser(), password);
            return null;
        }
        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
            return null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password);
            db.Update(user);
        }
        return user;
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

    /// <summary>Sets a random temporary password that must be changed at next sign-in.</summary>
    /// <returns>The temporary password, to give to the user.</returns>
    public string ResetPassword(Key userId)
    {
        licenses.EnsureWritable();
        var user = Get(userId);
        var temporary = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('+', 'x').Replace('/', 'y');
        user.PasswordHash = hasher.HashPassword(user, temporary);
        user.MustChangePassword = true;
        db.Update(user);
        return temporary;
    }

    /// <summary>Updates a user's name, admin flag and disabled flag, within the seats and keeping one enabled admin.</summary>
    /// <exception cref="GearsException">No free seat, or it would leave no enabled admin.</exception>
    public GearsUser Update(Key userId, string? name, bool? isAdmin, bool? disabled)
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

        var after = LicenseService.SeatOf(user, members);
        licenses.EnsureSeatChange(before, after);
        if ((!user.IsAdmin || user.Disabled) && !All().Any(u => u.Id != user.Id && u.IsAdmin && !u.Disabled))
            throw new GearsException(GearsError.Conflict, "Gears needs at least one enabled admin.");
        return db.Update(user);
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

    private List<GearsUser> All() => [.. db.Find<GearsUser>(q => q.ToList())];
}
