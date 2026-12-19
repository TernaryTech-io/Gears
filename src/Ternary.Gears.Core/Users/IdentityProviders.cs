using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Users;

/// <summary>An identity provider's settings, as Settings › Sign-in sends them.</summary>
/// <param name="Name">The name on the sign-in button.</param>
/// <param name="Slug">The provider's part of its addresses.</param>
/// <param name="Enabled">Whether people can sign in with it.</param>
/// <param name="Issuer">The issuer, whose discovery document describes the provider.</param>
/// <param name="ClientId">The client id Gears is registered under.</param>
/// <param name="ClientSecret">A new client secret, or empty to keep the saved one.</param>
/// <param name="Scopes">The scopes, separated by spaces; empty for <c>openid profile email</c>.</param>
/// <param name="EmailClaim">The email's claim; empty for <c>email</c>.</param>
/// <param name="NameClaim">The name's claim; empty for <c>name</c>.</param>
/// <param name="GroupsClaim">The groups' claim; empty for <c>groups</c>.</param>
/// <param name="JustInTime">Create users at their first sign-in.</param>
/// <param name="LinkByVerifiedEmail">Link existing users by a verified email at their first sign-in.</param>
/// <param name="AllowedDomains">Email domains for just-in-time users and linking by email.</param>
/// <param name="RequiredAmr"><c>amr</c> values of which a token must carry one.</param>
/// <param name="AcrValues">The <c>acr_values</c> to ask for.</param>
/// <param name="AllowUnmapped">Let in people it created whose groups match none of its mappings.</param>
/// <param name="SignOutAtProvider">Signing out of Gears signs out at the provider too.</param>
public sealed record IdentityProviderInput(
    string? Name, string? Slug, bool Enabled, string? Issuer, string? ClientId, string? ClientSecret,
    string? Scopes = null, string? EmailClaim = null, string? NameClaim = null, string? GroupsClaim = null,
    bool JustInTime = false, bool LinkByVerifiedEmail = false, string? AllowedDomains = null, string? RequiredAmr = null, string? AcrValues = null,
    bool AllowUnmapped = false, bool SignOutAtProvider = false);

/// <summary>
/// The instance's identity providers (Authentication plan, AU3): adding, changing and removing
/// them, and the instance's "passwords for break-glass admins only" setting. The client secret is
/// protected at rest and never shown again.
/// </summary>
public sealed partial class IdentityProviderService(IDataSourceProvider<IGearsRecord, Key> db, ISecretProtector protector, LicenseService licenses, TimeProvider clock,
    GroupMappingService mappings)
{
    /// <summary>Raised after a provider is added, changed or removed, with its id, so its sign-in scheme follows.</summary>
    public event Action<Key>? Changed;

    /// <summary>Every provider, by name.</summary>
    public IReadOnlyList<IdentityProvider> List()
        => [.. db.Find<IdentityProvider>(q => q.ToList()).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The enabled providers, by name.</summary>
    public IReadOnlyList<IdentityProvider> Enabled() => [.. List().Where(p => p.Enabled)];

    /// <summary>A provider by id, or <see langword="null"/>.</summary>
    public IdentityProvider? Find(Key id) => db.Find<IdentityProvider>(q => q.FirstOrDefault(p => p.Id == id));

    /// <summary>A provider by slug, or <see langword="null"/>.</summary>
    public IdentityProvider? FindBySlug(string slug)
    {
        var normalized = (slug ?? string.Empty).Trim().ToLowerInvariant();
        return db.Find<IdentityProvider>(q => q.FirstOrDefault(p => p.Slug == normalized));
    }

    /// <summary>A provider by id.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.NotFound"/>.</exception>
    public IdentityProvider Get(Key id) => Find(id) ?? throw new GearsException(GearsError.NotFound, "No such identity provider.");

    /// <summary>The provider's client secret, or <see langword="null"/>.</summary>
    public string? ClientSecretOf(IdentityProvider provider)
        => provider.ClientSecret is { Length: > 0 } secret ? protector.Unprotect(secret) : null;

    /// <summary>Adds a provider.</summary>
    /// <param name="input">Its settings.</param>
    /// <param name="allowHttp">Whether an <c>http://</c> issuer is accepted: only in development and tests.</param>
    /// <exception cref="GearsException">The settings aren't valid, or the license is read-only.</exception>
    public IdentityProvider Create(IdentityProviderInput input, bool allowHttp = false)
    {
        var saved = db.Insert(Apply(new IdentityProvider { Kind = IdentityProviderKind.Oidc }, input, allowHttp, isNew: true));
        Changed?.Invoke(saved.Id);
        return saved;
    }

    /// <summary>Changes a provider. An empty client secret keeps the saved one.</summary>
    /// <exception cref="GearsException">No such provider, the settings aren't valid, or the license is read-only.</exception>
    public IdentityProvider Update(Key id, IdentityProviderInput input, bool allowHttp = false)
    {
        var existing = Get(id);
        var wasEnabled = existing.Enabled;
        var provider = Apply(existing, input, allowHttp, isNew: false);
        if (wasEnabled && !provider.Enabled)
            EnsureAnotherWayIn(id);
        var saved = db.Update(provider);
        Changed?.Invoke(saved.Id);
        return saved;
    }

    /// <summary>
    /// Removes a provider, every user's link to it and its group mappings. Users who had no other
    /// way in can't sign in until an admin gives them a password, or they're linked again. What
    /// its mappings gave stays, as if given by hand.
    /// </summary>
    /// <exception cref="GearsException">No such provider, or it's the last one while only break-glass admins have passwords.</exception>
    public void Delete(Key id)
    {
        licenses.EnsureWritable();
        var provider = Get(id);
        if (provider.Enabled)
            EnsureAnotherWayIn(id);
        var key = provider.Id.ToString();
        var links = db.Find<UserLogin>(q => q.Where(l => l.Provider == key).ToList()).ToList();
        if (links.Count > 0)
            db.Delete<UserLogin>(links);
        mappings.Forget(id);
        db.Delete(provider);
        Changed?.Invoke(id);
    }

    /// <summary>How many users are linked to the provider.</summary>
    public int LinkCount(Key id)
    {
        var key = id.ToString();
        return db.Find<UserLogin>(q => q.Where(l => l.Provider == key).ToList()).Count();
    }

    /// <summary>Whether only break-glass admins may sign in with a password.</summary>
    public bool PasswordsForBreakGlassOnly() => db.Find<GearsInstance>(q => q.FirstOrDefault())?.PasswordsForBreakGlassOnly == true;

    /// <summary>Sets whether only break-glass admins may sign in with a password.</summary>
    /// <exception cref="GearsException">It's turned on with no enabled identity provider, or setup isn't done.</exception>
    public void SetPasswordsForBreakGlassOnly(bool on)
    {
        licenses.EnsureWritable();
        var instance = db.Find<GearsInstance>(q => q.FirstOrDefault()) ?? throw new GearsException(GearsError.Conflict, "Finish setup first.");
        if (on && Enabled().Count == 0)
            throw new GearsException(GearsError.Conflict, "Turn on an identity provider first: with passwords for break-glass admins only, everyone else signs in through one.");
        instance.PasswordsForBreakGlassOnly = on;
        db.Update(instance);
    }

    /// <summary>
    /// Whether the issuer lets anyone have an account (Google, Microsoft's multi-tenant
    /// endpoints), so just-in-time users need allowed domains.
    /// </summary>
    public static bool IsOpenToAnyone(string issuer)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri))
            return false;
        if (uri.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase))
            return true;
        var tenant = uri.AbsolutePath.Trim('/').Split('/')[0];
        return uri.Host.Equals("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
            && tenant.ToLowerInvariant() is "common" or "organizations" or "consumers";
    }

    /// <summary>The provider's allowed email domains, lower-case.</summary>
    public static IReadOnlyList<string> DomainsOf(IdentityProvider provider) => Words(provider.AllowedDomains);

    /// <summary>Whether <paramref name="email"/>'s domain is one the provider allows (any, when it lists none).</summary>
    public static bool AllowsDomain(IdentityProvider provider, string email)
    {
        var domains = DomainsOf(provider);
        var at = email.LastIndexOf('@');
        return domains.Count == 0 || (at > 0 && domains.Contains(email[(at + 1)..].ToLowerInvariant()));
    }

    /// <summary>The values of a list separated by spaces or commas, lower-case and without repeats.</summary>
    public static IReadOnlyList<string> Words(string? list)
        => [.. (list ?? string.Empty).Split([' ', ',', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLowerInvariant()).Distinct()];

    private void EnsureAnotherWayIn(Key id)
    {
        if (PasswordsForBreakGlassOnly() && !Enabled().Any(p => p.Id != id))
            throw new GearsException(GearsError.Conflict,
                "This is the last identity provider on, and only break-glass admins sign in with a password. Let everyone use passwords again first (Settings › Sign-in).");
    }

    private IdentityProvider Apply(IdentityProvider provider, IdentityProviderInput input, bool allowHttp, bool isNew)
    {
        licenses.EnsureWritable();
        var edition = licenses.Status().Claims?.Edition ?? Edition.Community;
        if (!EditionFeatures.For(edition).Oidc)
            throw new GearsException(GearsError.Forbidden, "This edition doesn't include sign-in with OpenID Connect.");

        List<string> problems = [];
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 60)
            problems.Add("Give it a name of up to 60 characters, for the sign-in button.");
        var slug = input.Slug?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!SlugPattern().IsMatch(slug))
            problems.Add("The slug is up to 40 lower-case letters, digits and hyphens, starting and ending with a letter or digit.");
        else if (FindBySlug(slug) is { } other && other.Id != provider.Id)
            problems.Add($"Another identity provider has the slug {slug}.");
        var issuer = input.Issuer?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri) || issuerUri.Scheme is not ("https" or "http")
            || !string.IsNullOrEmpty(issuerUri.Query) || !string.IsNullOrEmpty(issuerUri.Fragment))
            problems.Add("The issuer is the provider's https address, such as https://id.example.com.");
        else if (issuerUri.Scheme == "http" && !allowHttp)
            problems.Add("The issuer must be an https address.");
        var clientId = input.ClientId?.Trim() ?? string.Empty;
        if (clientId.Length == 0)
            problems.Add("Enter the client id the provider gave Gears.");
        var secret = input.ClientSecret?.Trim();
        var hasSecret = !string.IsNullOrEmpty(secret) || (!isNew && !string.IsNullOrEmpty(provider.ClientSecret));
        if (input.Enabled && !hasSecret)
            problems.Add("Enter the client secret: Gears signs in as a confidential client.");
        var scopes = Words(string.IsNullOrWhiteSpace(input.Scopes) ? "openid profile email" : input.Scopes);
        if (!scopes.Contains("openid"))
            problems.Add("The scopes must include openid.");
        var domains = Words(input.AllowedDomains);
        if (domains.FirstOrDefault(d => !DomainPattern().IsMatch(d)) is { } bad)
            problems.Add($"{bad} isn't an email domain (such as example.com).");
        if (input.LinkByVerifiedEmail && domains.Count == 0)
            problems.Add("Linking by email needs the email domains it trusts.");
        if (input.JustInTime && domains.Count == 0 && IsOpenToAnyone(issuer))
            problems.Add("Anyone can have an account at this provider: list the email domains that may create users.");
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join('\n', problems));

        provider.Name = name;
        provider.Slug = slug;
        provider.Enabled = input.Enabled;
        provider.Issuer = issuer;
        provider.ClientId = clientId;
        if (!string.IsNullOrEmpty(secret))
            provider.ClientSecret = protector.Protect(secret);
        provider.Scopes = string.Join(' ', scopes);
        provider.EmailClaim = Claim(input.EmailClaim, "email");
        provider.NameClaim = Claim(input.NameClaim, "name");
        provider.GroupsClaim = Claim(input.GroupsClaim, "groups");
        provider.JustInTime = input.JustInTime;
        provider.LinkByVerifiedEmail = input.LinkByVerifiedEmail;
        provider.AllowedDomains = domains.Count == 0 ? null : string.Join(' ', domains);
        provider.RequiredAmr = Words(input.RequiredAmr) is { Count: > 0 } amr ? string.Join(' ', amr) : null;
        provider.AcrValues = string.IsNullOrWhiteSpace(input.AcrValues) ? null : input.AcrValues.Trim();
        provider.AllowUnmapped = input.AllowUnmapped;
        provider.SignOutAtProvider = input.SignOutAtProvider;
        provider.Updated = clock.GetUtcNow().UtcDateTime;
        return provider;
    }

    private static string Claim(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,38}[a-z0-9])?$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex DomainPattern();
}
