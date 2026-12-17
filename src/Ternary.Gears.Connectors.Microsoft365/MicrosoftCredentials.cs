using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>
/// A Microsoft credential: an Entra ID app signing in as itself, a person's work or school
/// sign-in, or a personal account's sign-in. The storage, pickers and nodes take any of them.
/// </summary>
[CredentialShapes(typeof(MicrosoftAppCredentials), typeof(MicrosoftSignInCredentials), typeof(MicrosoftPersonalCredentials))]
public interface IMicrosoftCredentials
{
    /// <summary>Microsoft Graph's address: Microsoft's, unless a national cloud, a proxy or a test double stands in for it.</summary>
    string ApiUrl { get; }
}

/// <summary>
/// An app registered in Microsoft Entra ID, signing in as itself with its secret (the client
/// credentials grant). It reaches what an admin granted it: every site and OneDrive with
/// <c>Sites.ReadWrite.All</c> or <c>Files.ReadWrite.All</c>, or only the sites given to it with
/// <c>Sites.Selected</c>. With no person signed in, a OneDrive is a user's, named by their email.
/// </summary>
[CredentialShape(Shape, "Microsoft Entra ID app", Kind = CredentialKind.Custom,
    Description = "An app registration's client id and secret, with Microsoft Graph application permissions an admin consented to (Sites.Selected, or Sites.ReadWrite.All / Files.ReadWrite.All).")]
public sealed class MicrosoftAppCredentials : IMicrosoftCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "microsoft-app";

    /// <summary>The tenant: its id, or a domain of it.</summary>
    [Required, Display(Name = "Tenant", Description = "The directory (tenant) id from the app's Overview page, or one of its domains (contoso.onmicrosoft.com).")]
    public string Tenant { get; set; } = "";

    /// <summary>The app's client id.</summary>
    [Required, Display(Name = "Client id", Description = "The application (client) id from the app's Overview page.")]
    public string ClientId { get; set; } = "";

    /// <summary>The app's client secret.</summary>
    [Required, Display(Name = "Client secret"),
     CredentialField(Secret = true, Help = "In Entra ID: App registrations › the app › Certificates & secrets › New client secret. Copy its Value (not its id).")]
    public string ClientSecret { get; set; } = "";

    /// <summary>The scope asked for.</summary>
    [Required, Display(Name = "Scope", Description = "Leave it as it is: it asks for the permissions an admin granted the app.")]
    public string Scope { get; set; } = Microsoft365Connector.AppScope;

    /// <summary>Entra ID's sign-in address.</summary>
    [Required, Display(Name = "Sign-in address", Description = "Leave it as it is, unless the tenant is in a national cloud.")]
    public string LoginUrl { get; set; } = Microsoft365Connector.LoginUrl;

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless the tenant is in a national cloud or a proxy stands in for Microsoft Graph.")]
    public string ApiUrl { get; set; } = Microsoft365Connector.ApiUrl;

    /// <summary>The OAuth 2 client this stands for: the tenant's token address, the client and the scope.</summary>
    /// <exception cref="GearsException">The tenant is missing, or is one that only people sign in to.</exception>
    public OAuth2ClientCredentials Client()
    {
        var tenant = Tenant.Trim();
        if (tenant.Length == 0)
            throw new GearsException(GearsError.Validation, "Give the app's tenant: its directory (tenant) id, from the app's Overview page.");
        if (tenant.ToLowerInvariant() is "common" or "organizations" or "consumers")
            throw new GearsException(GearsError.Validation, $"An app signs in to one tenant, not '{tenant}': give its directory (tenant) id.");
        if (!tenant.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
            throw new GearsException(GearsError.Validation, $"'{tenant}' isn't a tenant id or domain.");
        var login = LoginUrl.EndsWith('/') ? LoginUrl : LoginUrl + "/";
        return new OAuth2ClientCredentials
        {
            ClientId = ClientId.Trim(),
            ClientSecret = ClientSecret,
            TokenUrl = $"{login}{tenant}/oauth2/v2.0/token",
            Scopes = Scope
        };
    }
}

/// <summary>
/// A person's Microsoft sign-in (OAuth 2, authorization code): someone signs in once with Connect,
/// and the Gears server keeps the token fresh. It reaches what that person can: their OneDrive,
/// and the SharePoint sites they're a member of.
/// </summary>
[CredentialShape(Shape, "Microsoft sign-in", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Someone signs in to Microsoft once, with Connect. Needs an app registration in Entra ID (a Web platform) with Gears' callback as its redirect URI, and a client secret. " + TenantHelp)]
public sealed class MicrosoftSignInCredentials : OAuth2SignInCredentials, IMicrosoftCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "microsoft-sign-in";

    /// <summary>Microsoft's addresses (for work and school accounts) and the scopes the connector needs, as the form's defaults: people fill in only the client.</summary>
    public MicrosoftSignInCredentials()
    {
        AuthorizeUrl = Microsoft365Connector.LoginUrl + "organizations/oauth2/v2.0/authorize";
        TokenUrl = Microsoft365Connector.LoginUrl + "organizations/oauth2/v2.0/token";
        Scopes = Microsoft365Connector.SignInScopes;
    }

    /// <summary>Why the addresses have <c>organizations</c> in them, and what else goes there.</summary>
    public const string TenantHelp = "The addresses' organizations lets anyone with a work or school account sign in. Put a tenant id there to keep to one tenant, "
        + "or common to let personal Microsoft accounts sign in too (for a personal OneDrive, leave Sites.ReadWrite.All out of the scopes). "
        + "For only a personal OneDrive, the OneDrive personal sign-in has its addresses filled in.";

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless the tenant is in a national cloud or a proxy stands in for Microsoft Graph.")]
    public string ApiUrl { get; set; } = Microsoft365Connector.ApiUrl;
}

/// <summary>
/// A personal Microsoft account's sign-in (Outlook.com, Hotmail, Live), for their own OneDrive:
/// a Microsoft sign-in whose addresses go through <c>consumers</c>, so the account signs in as
/// itself (through a tenant's address, it would be that tenant's guest, whose OneDrive is the
/// tenant's), and whose scopes leave SharePoint out (a personal account has none).
/// </summary>
[CredentialShape(Shape, "OneDrive personal sign-in", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Someone signs in to their personal Microsoft account (Outlook.com, Hotmail, Live) once, with Connect, for their own OneDrive. "
        + "Needs an app registration in Entra ID (a Web platform) whose supported account types include personal Microsoft accounts, "
        + "with Gears' callback as its redirect URI, and a client secret. Its storages are OneDrives, with User left empty.")]
public sealed class MicrosoftPersonalCredentials : OAuth2SignInCredentials, IMicrosoftCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "microsoft-personal";

    /// <summary>Microsoft's addresses for personal accounts and the scopes a OneDrive needs, as the form's defaults: people fill in only the client.</summary>
    public MicrosoftPersonalCredentials()
    {
        AuthorizeUrl = $"{Microsoft365Connector.LoginUrl}{Microsoft365Connector.PersonalTenant}/oauth2/v2.0/authorize";
        TokenUrl = $"{Microsoft365Connector.LoginUrl}{Microsoft365Connector.PersonalTenant}/oauth2/v2.0/token";
        Scopes = Microsoft365Connector.PersonalScopes;
    }

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless a proxy stands in for Microsoft Graph.")]
    public string ApiUrl { get; set; } = Microsoft365Connector.ApiUrl;
}

/// <summary>
/// Signs requests in to Microsoft Graph: an app gets a token with its secret and keeps it until a
/// minute before it expires; a sign-in uses the token the Gears server keeps fresh.
/// </summary>
public sealed class MicrosoftAuthentication : ICredentialAuthentication<IMicrosoftCredentials>, IDisposable
{
    private static readonly ConditionalWeakTable<HttpMessageHandler, MicrosoftAuthentication> ByHandler = [];
    private readonly OAuth2Authentication _oauth;

    /// <summary>Authentication whose token requests go through <paramref name="handler"/> (left open), or the shared OAuth 2 one.</summary>
    public MicrosoftAuthentication(HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _oauth = handler is null && time is null ? OAuth2Authentication.Shared : new OAuth2Authentication(handler, time);
    }

    /// <summary>One for the process: app tokens are shared by everything using it.</summary>
    public static MicrosoftAuthentication Shared { get; } = new();

    /// <summary>The one for requests sent through <paramref name="handler"/> (a test's fake), or <see cref="Shared"/>, so tokens are kept between clients.</summary>
    public static MicrosoftAuthentication For(HttpMessageHandler? handler)
        => handler is null ? Shared : ByHandler.GetValue(handler, h => new MicrosoftAuthentication(h));

    /// <inheritdoc/>
    /// <exception cref="GearsException">The tenant is wrong, or a sign-in isn't connected or has expired.</exception>
    /// <exception cref="OAuth2Exception">Entra ID refused the app's token.</exception>
    public async ValueTask ApplyAsync(HttpRequestMessage request, IMicrosoftCredentials credentials, CancellationToken token)
    {
        var access = credentials switch
        {
            MicrosoftAppCredentials app => await TokenAsync(app, token),
            MicrosoftSignInCredentials signIn => _oauth.SignedIn(signIn),
            MicrosoftPersonalCredentials personal => _oauth.SignedIn(personal),
            _ => throw new ArgumentException($"{credentials.GetType().Name} isn't a Microsoft credential.", nameof(credentials))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.AccessToken);
    }

    /// <summary>An app's token: the kept one while it's good, else a new one.</summary>
    /// <exception cref="GearsException">The tenant is wrong.</exception>
    /// <exception cref="OAuth2Exception">Entra ID refused it, with what to check.</exception>
    public async Task<OAuth2Token> TokenAsync(MicrosoftAppCredentials credentials, CancellationToken token = default)
    {
        try
        {
            return await _oauth.ClientTokenAsync(credentials.Client(), token);
        }
        catch (OAuth2Exception e)
        {
            throw new OAuth2Exception(e.Error, Explain(e, credentials));
        }
    }

    /// <summary>Entra ID's refusal, with what to check for its usual codes (<c>AADSTS…</c>).</summary>
    private static string Explain(OAuth2Exception e, MicrosoftAppCredentials credentials)
    {
        var message = e.Message;
        string? hint = message switch
        {
            _ when message.Contains("AADSTS7000215", StringComparison.Ordinal) => "The client secret is wrong: copy the secret's Value, not its id.",
            _ when message.Contains("AADSTS7000222", StringComparison.Ordinal) => "The client secret has expired: make a new one.",
            _ when message.Contains("AADSTS700016", StringComparison.Ordinal) => $"Tenant {credentials.Tenant} has no app {credentials.ClientId}: check the client id and the tenant.",
            _ when message.Contains("AADSTS90002", StringComparison.Ordinal) => $"There's no tenant {credentials.Tenant}: give its directory (tenant) id.",
            _ => null
        };
        return hint is null ? message : $"{hint} ({message})";
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!ReferenceEquals(_oauth, OAuth2Authentication.Shared))
            _oauth.Dispose();
    }
}

/// <summary>
/// The Studio's Test button for Microsoft credentials: signs in, and says who it is (a sign-in)
/// or which tenant (an app), and how much it reaches. It changes nothing.
/// </summary>
public sealed class MicrosoftCredentialTest : ICredentialTest<MicrosoftAppCredentials>, ICredentialTest<MicrosoftSignInCredentials>,
    ICredentialTest<MicrosoftPersonalCredentials>
{
    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(MicrosoftAppCredentials credentials, IServiceProvider services, CancellationToken token)
        => GuardAsync(async () =>
        {
            using var client = GraphClient.For(credentials, services);
            var reach = await client.TrySearchSitesAsync(token);
            return CredentialTestResult.Success(reach is { } sites
                ? $"Signed in to tenant {credentials.Tenant.Trim()}; it finds {sites.Count}{(sites.More ? " or more" : "")} SharePoint site{(sites.Count == 1 && !sites.More ? "" : "s")}."
                : $"Signed in to tenant {credentials.Tenant.Trim()}. It can't search for sites, as with Sites.Selected: paste a site's address in a storage's Site.");
        });

    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(MicrosoftSignInCredentials credentials, IServiceProvider services, CancellationToken token)
        => SignedInAsync(credentials, services, token);

    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(MicrosoftPersonalCredentials credentials, IServiceProvider services, CancellationToken token)
        => SignedInAsync(credentials, services, token);

    /// <summary>A sign-in's test: who's signed in, and their OneDrive.</summary>
    private static Task<CredentialTestResult> SignedInAsync(IMicrosoftCredentials credentials, IServiceProvider services, CancellationToken token)
        => GuardAsync(async () =>
        {
            using var client = GraphClient.For(credentials, services);
            var me = await client.MeAsync(token);
            // A personal account signed in through a tenant's address is that tenant's guest
            // (name#EXT#@tenant): its OneDrive would be the tenant's, not their own.
            if (me.UserPrincipalName?.Contains("#EXT#", StringComparison.OrdinalIgnoreCase) == true)
                return CredentialTestResult.Failure($"Signed in as a guest of a tenant ({me.UserPrincipalName}), not as the account itself. "
                    + "For a personal OneDrive, put consumers (or common) in the addresses in place of the tenant id, and sign in again.");
            var drive = await client.MyDriveAsync(token);
            var who = me.UserPrincipalName ?? me.Mail ?? me.DisplayName ?? "the person";
            return CredentialTestResult.Success(drive is null
                ? $"Signed in as {who}, who has no OneDrive."
                : $"Signed in as {who}; their OneDrive is {drive.Name ?? "there"}.");
        });

    private static async Task<CredentialTestResult> GuardAsync(Func<Task<CredentialTestResult>> test)
    {
        try
        {
            return await test();
        }
        catch (GraphException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException or HttpRequestException or TimeoutException)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
