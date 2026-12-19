using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>
/// Who an identity provider says someone is, from a token that was already checked (signature,
/// issuer, audience, expiry, nonce and state).
/// </summary>
/// <param name="Issuer">The token's issuer (<c>iss</c>).</param>
/// <param name="Subject">The user's id at the provider (<c>sub</c>), which never changes.</param>
/// <param name="Email">The email, if the provider sent one.</param>
/// <param name="EmailVerified">The provider's <c>email_verified</c>, or <see langword="null"/> when it didn't say.</param>
/// <param name="Name">The display name, if sent.</param>
/// <param name="Amr">How the user authenticated (<c>amr</c>), lower-case.</param>
/// <param name="Groups">The provider's groups claim, as sent (for AU4's mappings).</param>
/// <param name="HostedDomain">Google's Workspace domain (<c>hd</c>), which checks the allowed domains there (AU7).</param>
public sealed record ExternalIdentity(string Issuer, string Subject, string? Email, bool? EmailVerified, string? Name, IReadOnlyCollection<string> Amr,
    IReadOnlyCollection<string>? Groups = null, string? HostedDomain = null);

/// <summary>How an identity provider's sign-in or link ended.</summary>
/// <param name="User">The user, when one matched (even when refused).</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Detail">More about a refusal, for the sign-in log.</param>
public sealed record ExternalSignInResult(GearsUser? User, SignInOutcome Outcome, string? Detail = null)
{
    /// <summary>Whether the sign-in or link went through.</summary>
    public bool Succeeded => Outcome is SignInOutcome.Success or SignInOutcome.Linked;
}

/// <summary>
/// Signs in, and links, the users an identity provider vouches for (Authentication plan, AU3).
/// A user is matched by (provider, issuer, subject), never by email. Someone with no link gets
/// in only by the provider's settings: linking by a verified email in an allowed domain, or
/// just-in-time creation within the license. Then the provider's group mappings bring the user's
/// admin flag, project roles and User Groups in line with their groups (AU4).
/// </summary>
public sealed class ExternalSignIn(UserService users, GroupMappingService mappings)
{
    /// <summary>
    /// Signs in the user <paramref name="identity"/> names, linking or creating them as the
    /// provider allows, and syncs what the provider's mappings give them. Once a provider has
    /// mappings, someone it created whose groups match none is refused, unless it allows them.
    /// </summary>
    public ExternalSignInResult SignIn(IdentityProvider provider, ExternalIdentity identity)
    {
        var result = Match(provider, identity);
        if (!result.Succeeded || result.User is null)
            return result;
        var sync = mappings.Apply(provider, result.User, mappings.GroupsAtSignIn(provider, result.User.Id, identity.Groups ?? []));
        if (!sync.Matched && !provider.AllowUnmapped && sync.User.CreatedBy == provider.Id.ToString()
            && (mappings.AnyFor(provider.Id) || OnlyMappedMayJoin(provider)))
            return new(sync.User, SignInOutcome.NoMapping, Join(GroupsDetail(identity), sync.Describe()));
        return new(sync.User, result.Outcome, Join(result.Detail, sync.Describe()));
    }

    private static string? Join(string? first, string? second)
        => first is null ? second : second is null ? first : $"{first} {second}";

    /// <summary>
    /// A provider anyone can join, with no allowed domains: only people in a mapped group get in
    /// as users it made, even before it has mappings (AU7).
    /// </summary>
    private static bool OnlyMappedMayJoin(IdentityProvider provider)
        => IdentityProviderService.IsOpenToAnyone(provider) && IdentityProviderService.DomainsOf(provider).Count == 0;

    /// <summary>Whether the provider allows the email's domain; at Google, the Workspace domain's (<c>hd</c>), which Google vouches for.</summary>
    private static bool DomainAllowed(IdentityProvider provider, ExternalIdentity identity, string email)
    {
        if (provider.Vendor != IdentityProviderVendor.Google)
            return IdentityProviderService.AllowsDomain(provider, email);
        var domains = IdentityProviderService.DomainsOf(provider);
        return domains.Count == 0 || (identity.HostedDomain is { Length: > 0 } hd && domains.Contains(hd.ToLowerInvariant()));
    }

    private static string? DomainDetail(IdentityProvider provider, ExternalIdentity identity)
        => provider.Vendor == IdentityProviderVendor.Google
            ? identity.HostedDomain is { Length: > 0 } hd ? $"Its Google Workspace domain is {hd}." : "It isn't a Google Workspace account (no hd claim)."
            : null;

    private static string GroupsDetail(ExternalIdentity identity)
        => $"Their groups ([{string.Join(", ", identity.Groups ?? [])}]) match none of the provider's mappings.";

    private ExternalSignInResult Match(IdentityProvider provider, ExternalIdentity identity)
    {
        if (MissingFactor(provider, identity) is { } mfa)
            return mfa;
        var providerId = provider.Id.ToString();
        var linked = users.FindByExternalLogin(providerId, identity.Subject, identity.Issuer);
        if (linked is not null)
        {
            users.AdoptIssuer(providerId, identity.Subject, identity.Issuer);
            if (linked.Disabled)
                return new(linked, SignInOutcome.Disabled);
            try
            {
                return new(users.UpdateProfile(linked, identity.Email, identity.Name), SignInOutcome.Success);
            }
            catch (GearsException e) when (e.Error == GearsError.Conflict)
            {
                return new(linked, SignInOutcome.EmailTaken, e.Message);
            }
            catch (GearsException e) when (e.Error == GearsError.Validation)
            {
                // Not an email address: keep the one Gears has.
                return new(users.UpdateProfile(linked, null, identity.Name), SignInOutcome.Success, e.Message);
            }
        }

        if (string.IsNullOrWhiteSpace(identity.Email))
            return new(null, SignInOutcome.NoEmail, $"The token has no {provider.EmailClaim} claim.");
        string email;
        try
        {
            email = UserService.NormalizeEmail(identity.Email);
        }
        catch (GearsException e)
        {
            return new(null, SignInOutcome.NoEmail, e.Message);
        }
        var existing = users.FindByEmail(email);

        if (existing is not null && provider.LinkByVerifiedEmail)
        {
            if (identity.EmailVerified != true)
                return new(existing, SignInOutcome.EmailNotVerified, identity.EmailVerified is null ? "The token has no email_verified claim." : "email_verified is false.");
            if (!DomainAllowed(provider, identity, email))
                return new(existing, SignInOutcome.DomainNotAllowed, DomainDetail(provider, identity));
            if (existing.Disabled)
                return new(existing, SignInOutcome.Disabled);
            if (existing.BreakGlass)
                return new(existing, SignInOutcome.NotLinked, "A break-glass admin signs in only with a password.");
            if (users.LinksOf(existing.Id).Any(l => l.Provider == providerId))
                return new(existing, SignInOutcome.AlreadyLinked, "The user with this email is linked to another account at this provider.");
            users.Link(existing.Id, providerId, identity.Subject, identity.Issuer);
            return new(users.UpdateProfile(existing, null, identity.Name), SignInOutcome.Success, "Linked by verified email.");
        }

        if (existing is not null)
            return provider.JustInTime
                ? new(existing, SignInOutcome.EmailTaken, "A Gears user already has this email; they can link the provider from their Account page.")
                : new(existing, SignInOutcome.NotLinked);
        if (!provider.JustInTime)
            return new(null, SignInOutcome.NotLinked);

        // A domain list is only as good as the provider's word that the email is the user's.
        if (IdentityProviderService.DomainsOf(provider).Count > 0)
        {
            if (identity.EmailVerified != true)
                return new(null, SignInOutcome.EmailNotVerified, identity.EmailVerified is null ? "The token has no email_verified claim." : "email_verified is false.");
            if (!DomainAllowed(provider, identity, email))
                return new(null, SignInOutcome.DomainNotAllowed, DomainDetail(provider, identity));
        }
        // Once a provider has mappings, they decide who it creates; at a provider anyone can
        // join, with no domains, they do from the start.
        if (!provider.AllowUnmapped && (mappings.AnyFor(provider.Id) || OnlyMappedMayJoin(provider)) && !mappings.Matches(provider.Id, identity.Groups ?? []))
            return new(null, SignInOutcome.NoMapping, GroupsDetail(identity));
        GearsUser created;
        try
        {
            created = users.CreateFromProvider(email, identity.Name ?? email, providerId);
        }
        catch (GearsException e) when (e.Error is GearsError.LicenseLimit or GearsError.LicenseExpired)
        {
            return new(null, SignInOutcome.NoRoom, e.Message);
        }
        users.Link(created.Id, providerId, identity.Subject, identity.Issuer);
        return new(created, SignInOutcome.Success, "Created just in time.");
    }

    /// <summary>Links the account <paramref name="identity"/> names to a signed-in user (Account › Sign-in methods).</summary>
    public ExternalSignInResult Link(IdentityProvider provider, ExternalIdentity identity, Key userId)
    {
        GearsUser user;
        try
        {
            user = users.Get(userId);
        }
        catch (GearsException)
        {
            return new(null, SignInOutcome.NotLinked, "The user who asked to link is gone.");
        }
        if (user.Disabled)
            return new(user, SignInOutcome.Disabled);
        if (MissingFactor(provider, identity) is { } mfa)
            return mfa with { User = user };
        var providerId = provider.Id.ToString();
        if (users.FindByExternalLogin(providerId, identity.Subject) is { } owner && owner.Id != user.Id)
            return new(user, SignInOutcome.AlreadyLinked, $"The account is linked to {owner.Email}.");
        try
        {
            users.Link(user.Id, providerId, identity.Subject, identity.Issuer);
        }
        catch (GearsException e)
        {
            return new(user, SignInOutcome.AlreadyLinked, e.Message);
        }
        return new(user, SignInOutcome.Linked);
    }

    private static ExternalSignInResult? MissingFactor(IdentityProvider provider, ExternalIdentity identity)
    {
        var required = IdentityProviderService.Words(provider.RequiredAmr);
        return required.Count == 0 || required.Any(identity.Amr.Contains)
            ? null
            : new(null, SignInOutcome.MfaRequired, $"amr was [{string.Join(", ", identity.Amr)}]; it needs one of [{string.Join(", ", required)}].");
    }
}
