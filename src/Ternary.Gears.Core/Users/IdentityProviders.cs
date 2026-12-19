using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
/// <param name="SignOutAtProvider">Signing out of Gears signs out at the provider too (for SAML, single logout).</param>
/// <param name="Kind">What it speaks; only when it's added.</param>
/// <param name="SamlMetadataUrl">SAML: where its metadata was read from.</param>
/// <param name="SamlSsoUrl">SAML: its single sign-on address.</param>
/// <param name="SamlSloUrl">SAML: its single logout address.</param>
/// <param name="SamlCertificates">SAML: its signing certificates, base64 or PEM, one a line.</param>
/// <param name="SubjectAttribute">SAML: the attribute holding the user's immutable id, or empty for the NameID.</param>
/// <param name="TrustEmails">SAML: count its emails as verified.</param>
/// <param name="Vendor">Whose OpenID Connect provider it is; empty to tell from the issuer.</param>
/// <param name="AllowedTenants">Entra: the tenant ids that may sign in, for a multi-tenant issuer.</param>
public sealed record IdentityProviderInput(
    string? Name, string? Slug, bool Enabled, string? Issuer, string? ClientId, string? ClientSecret,
    string? Scopes = null, string? EmailClaim = null, string? NameClaim = null, string? GroupsClaim = null,
    bool JustInTime = false, bool LinkByVerifiedEmail = false, string? AllowedDomains = null, string? RequiredAmr = null, string? AcrValues = null,
    bool AllowUnmapped = false, bool SignOutAtProvider = false, IdentityProviderKind? Kind = null, string? SamlMetadataUrl = null, string? SamlSsoUrl = null,
    string? SamlSloUrl = null, string? SamlCertificates = null, string? SubjectAttribute = null, bool TrustEmails = false,
    IdentityProviderVendor? Vendor = null, string? AllowedTenants = null);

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

    /// <summary>The enabled providers the edition includes, by name: SAML ones only with Department and Enterprise.</summary>
    public IReadOnlyList<IdentityProvider> Enabled() => [.. List().Where(p => p.Enabled && Included(p))];

    /// <summary>Whether the license's edition includes the provider's kind.</summary>
    public bool Included(IdentityProvider provider)
        => provider.Kind != IdentityProviderKind.Saml || EditionFeatures.For(licenses.Status().Claims?.Edition ?? Edition.Community).Saml;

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

    /// <summary>A SAML provider's own certificate for Gears (PKCS #12), or <see langword="null"/>.</summary>
    public byte[]? SamlSpCertificateOf(IdentityProvider provider)
        => provider.SamlSpCertificate is { Length: > 0 } stored ? Convert.FromBase64String(protector.Unprotect(stored)) : null;

    /// <summary>A SAML provider's signing certificates, as they're stored.</summary>
    public static IReadOnlyList<X509Certificate2> SamlCertificatesOf(IdentityProvider provider)
        => [.. (provider.SamlCertificates ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(c)))];

    /// <summary>The provider's client secret, or <see langword="null"/>.</summary>
    public string? ClientSecretOf(IdentityProvider provider)
        => provider.ClientSecret is { Length: > 0 } secret ? protector.Unprotect(secret) : null;

    /// <summary>Adds a provider.</summary>
    /// <param name="input">Its settings.</param>
    /// <param name="allowHttp">Whether an <c>http://</c> issuer is accepted: only in development and tests.</param>
    /// <exception cref="GearsException">The settings aren't valid, or the license is read-only.</exception>
    public IdentityProvider Create(IdentityProviderInput input, bool allowHttp = false)
    {
        var provider = new IdentityProvider { Kind = input.Kind ?? IdentityProviderKind.Oidc };
        var saved = db.Insert(Apply(provider, input, allowHttp, isNew: true));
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

    /// <summary>GitHub's own address, for a GitHub provider with no GitHub Enterprise Server address.</summary>
    public const string GitHubDotCom = "https://github.com";

    /// <summary>
    /// Whether anyone can have an account at the provider: GitHub, Google, or Entra's
    /// multi-tenant endpoints with no allowed tenants. Just-in-time users there need allowed
    /// domains, or a mapped group.
    /// </summary>
    public static bool IsOpenToAnyone(IdentityProvider provider)
        => provider.Kind == IdentityProviderKind.GitHub
            || provider.Vendor == IdentityProviderVendor.Google
            || (IsEntraMultiTenant(provider.Issuer) && Words(provider.AllowedTenants).Count == 0)
            || (provider.Vendor == IdentityProviderVendor.Generic && IsOpenToAnyone(provider.Issuer));

    /// <summary>Whether the issuer is one of Entra's multi-tenant endpoints: <c>common</c>, <c>organizations</c> or <c>consumers</c> in the place of a tenant.</summary>
    public static bool IsEntraMultiTenant(string issuer)
        => Uri.TryCreate(issuer, UriKind.Absolute, out var uri)
            && uri.AbsolutePath.Trim('/').Split('/')[0].ToLowerInvariant() is "common" or "organizations" or "consumers";

    /// <summary>The vendor an issuer's address names: Google's or Microsoft's sign-in, or any other.</summary>
    public static IdentityProviderVendor VendorOf(string issuer)
        => !Uri.TryCreate(issuer, UriKind.Absolute, out var uri) ? IdentityProviderVendor.Generic
            : uri.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) ? IdentityProviderVendor.Google
            : uri.Host.Equals("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase) ? IdentityProviderVendor.Entra
            : IdentityProviderVendor.Generic;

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
        if (input.Kind is { } kind && kind != provider.Kind)
            throw new GearsException(GearsError.Validation, "A provider's kind can't change: add another.");
        var saml = provider.Kind == IdentityProviderKind.Saml;
        var gitHub = provider.Kind == IdentityProviderKind.GitHub;
        if (!saml && !EditionFeatures.For(edition).Oidc)
            throw new GearsException(GearsError.Forbidden, "This edition doesn't include sign-in with OpenID Connect.");
        if (saml && !EditionFeatures.For(edition).Saml)
            throw new GearsException(GearsError.Forbidden, "Sign-in with SAML 2.0 comes with the Department and Enterprise editions.");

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
        if (gitHub && issuer.Length == 0)
            issuer = GitHubDotCom;
        var clientId = input.ClientId?.Trim() ?? string.Empty;
        var secret = input.ClientSecret?.Trim();
        var scopes = Words(string.IsNullOrWhiteSpace(input.Scopes) ? (gitHub ? "read:user user:email read:org" : "openid profile email") : input.Scopes);
        var vendor = gitHub || saml ? IdentityProviderVendor.Generic : input.Vendor ?? VendorOf(issuer);
        var tenants = Words(input.AllowedTenants);
        SamlSettings? samlSettings = null;
        if (saml)
        {
            if (issuer.Length is 0 or > 1024)
                problems.Add("Enter the provider's entity id, from its metadata.");
            if (clientId.Length is 0 or > 1024)
                problems.Add("Enter Gears' entity id at the provider.");
            samlSettings = ReadSaml(input, allowHttp, problems);
            if (!string.IsNullOrWhiteSpace(input.RequiredAmr) || !string.IsNullOrWhiteSpace(input.AcrValues))
                problems.Add("A second factor (amr, acr_values) is for OpenID Connect providers: a SAML provider asks for it on its side.");
        }
        else
        {
            if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri) || issuerUri.Scheme is not ("https" or "http")
                || !string.IsNullOrEmpty(issuerUri.Query) || !string.IsNullOrEmpty(issuerUri.Fragment))
                problems.Add("The issuer is the provider's https address, such as https://id.example.com.");
            else if (issuerUri.Scheme == "http" && !allowHttp)
                problems.Add("The issuer must be an https address.");
            if (clientId.Length == 0)
                problems.Add("Enter the client id the provider gave Gears.");
            var hasSecret = !string.IsNullOrEmpty(secret) || (!isNew && !string.IsNullOrEmpty(provider.ClientSecret));
            if (input.Enabled && !hasSecret)
                problems.Add("Enter the client secret: Gears signs in as a confidential client.");
            if (!gitHub && !scopes.Contains("openid"))
                problems.Add("The scopes must include openid.");
            if (gitHub && !scopes.Contains("user:email"))
                problems.Add("GitHub's scopes must include user:email, for the user's verified email.");
            if (gitHub && (!string.IsNullOrWhiteSpace(input.RequiredAmr) || !string.IsNullOrWhiteSpace(input.AcrValues)))
                problems.Add("GitHub doesn't say how someone signed in: a second factor is required in the GitHub organization's settings.");
            if (gitHub && input.SignOutAtProvider)
                problems.Add("GitHub has no sign-out for other sites.");
            if (vendor == IdentityProviderVendor.Entra && IsEntraMultiTenant(issuer) && tenants.Count == 0 && input.Enabled)
                problems.Add("A multi-tenant Entra issuer lets in every Microsoft tenant: list the tenant ids that may sign in.");
            if (tenants.FirstOrDefault(t => !Guid.TryParse(t, out _)) is { } badTenant)
                problems.Add($"{badTenant} isn't a tenant id (a GUID, from Entra's overview page).");
            if (tenants.Count > 0 && !(vendor == IdentityProviderVendor.Entra && IsEntraMultiTenant(issuer)))
                problems.Add("Allowed tenants are for a multi-tenant Entra issuer (organizations or common).");
            if (input.TrustEmails || !string.IsNullOrWhiteSpace(input.SubjectAttribute))
                problems.Add("Trusting emails and a subject attribute are for SAML providers: OpenID Connect has email_verified and sub.");
        }
        var domains = Words(input.AllowedDomains);
        if (domains.FirstOrDefault(d => !DomainPattern().IsMatch(d)) is { } bad)
            problems.Add($"{bad} isn't an email domain (such as example.com).");
        if (input.LinkByVerifiedEmail && domains.Count == 0)
            problems.Add("Linking by email needs the email domains it trusts.");
        if (saml && input.LinkByVerifiedEmail && !input.TrustEmails)
            problems.Add("Linking by email needs the provider's emails trusted as verified: SAML doesn't say whether they are.");
        if (saml && input.JustInTime && domains.Count > 0 && !input.TrustEmails)
            problems.Add("Email domains for new users need the provider's emails trusted as verified: SAML doesn't say whether they are.");
        var open = gitHub || vendor == IdentityProviderVendor.Google || (IsEntraMultiTenant(issuer) && tenants.Count == 0)
            || (vendor == IdentityProviderVendor.Generic && !saml && IsOpenToAnyone(issuer));
        if (input.JustInTime && domains.Count == 0 && open && input.AllowUnmapped)
            problems.Add("Anyone can have an account at this provider: list the email domains that may create users, or let in only people whose groups match a mapping.");
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join('\n', problems));

        provider.Name = name;
        provider.Slug = slug;
        provider.Vendor = vendor;
        provider.AllowedTenants = tenants.Count == 0 ? null : string.Join(' ', tenants);
        provider.Enabled = input.Enabled;
        provider.Issuer = issuer;
        provider.ClientId = clientId;
        if (!saml && !string.IsNullOrEmpty(secret))
            provider.ClientSecret = protector.Protect(secret);
        if (samlSettings is { } s)
        {
            provider.SamlMetadataUrl = s.MetadataUrl;
            provider.SamlSsoUrl = s.SsoUrl;
            provider.SamlSloUrl = s.SloUrl;
            provider.SamlCertificates = s.Certificates;
            provider.SubjectAttribute = s.SubjectAttribute;
            provider.TrustEmails = input.TrustEmails;
            // Gears' own key pair for this provider, made once.
            provider.SamlSpCertificate ??= protector.Protect(Convert.ToBase64String(NewSpCertificate(slug)));
        }
        provider.Scopes = string.Join(' ', scopes);
        // GitHub's are Gears' own, from its API; Google's groups are its Workspace domain.
        provider.EmailClaim = gitHub ? "email" : Claim(input.EmailClaim, "email");
        provider.NameClaim = gitHub ? "name" : Claim(input.NameClaim, "name");
        provider.GroupsClaim = gitHub ? "groups" : Claim(input.GroupsClaim, vendor == IdentityProviderVendor.Google ? "hd" : "groups");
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

    private sealed record SamlSettings(string? MetadataUrl, string SsoUrl, string? SloUrl, string Certificates, string? SubjectAttribute);

    /// <summary>A SAML provider's addresses and certificates, checked; the problems go in <paramref name="problems"/>.</summary>
    private static SamlSettings? ReadSaml(IdentityProviderInput input, bool allowHttp, List<string> problems)
    {
        string? Address(string? value, string what, bool required)
        {
            var text = value?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                if (required)
                    problems.Add($"Enter the provider's {what}, from its metadata.");
                return null;
            }
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || (uri.Scheme == "http" && !allowHttp))
            {
                problems.Add($"The {what} must be an https address.");
                return null;
            }
            return text;
        }
        var metadata = Address(input.SamlMetadataUrl, "metadata address", false);
        var sso = Address(input.SamlSsoUrl, "single sign-on address", true);
        var slo = Address(input.SamlSloUrl, "single logout address", false);
        List<string> certificates = [];
        foreach (var block in SplitCertificates(input.SamlCertificates))
        {
            try
            {
                using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(block));
                certificates.Add(Convert.ToBase64String(certificate.RawData));
            }
            catch (Exception e) when (e is FormatException or CryptographicException)
            {
                problems.Add("A signing certificate couldn't be read: paste each in base64 or PEM.");
            }
        }
        if (certificates.Count == 0)
            problems.Add("Enter the provider's signing certificate, from its metadata: Gears trusts only the certificates given here.");
        if (input.SignOutAtProvider && slo is null)
            problems.Add("Single logout needs the provider's single logout address.");
        var subject = string.IsNullOrWhiteSpace(input.SubjectAttribute) ? null : input.SubjectAttribute.Trim();
        return sso is null ? null : new SamlSettings(metadata, sso, slo, string.Join('\n', certificates.Distinct()), subject);
    }

    /// <summary>Certificates pasted as PEM blocks, or as base64 one a line.</summary>
    private static IEnumerable<string> SplitCertificates(string? text)
    {
        var value = text ?? string.Empty;
        if (value.Contains("-----BEGIN", StringComparison.Ordinal))
            return PemPattern().Matches(value).Select(m => WhiteSpacePattern().Replace(m.Groups[1].Value, string.Empty));
        return value.Split(['\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => WhiteSpacePattern().Replace(c, string.Empty)).Where(c => c.Length > 0);
    }

    /// <summary>A self-signed RSA certificate for Gears at a SAML provider, good for ten years (PKCS #12, no password).</summary>
    private byte[] NewSpCertificate(string slug)
    {
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest($"CN=Gears SAML ({slug})", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        var now = clock.GetUtcNow();
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return certificate.Export(X509ContentType.Pkcs12);
    }

    [GeneratedRegex(@"-----BEGIN CERTIFICATE-----(.*?)-----END CERTIFICATE-----", RegexOptions.Singleline)]
    private static partial Regex PemPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpacePattern();

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,38}[a-z0-9])?$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex DomainPattern();
}
