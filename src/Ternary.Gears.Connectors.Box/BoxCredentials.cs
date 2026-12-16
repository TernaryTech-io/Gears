using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;

namespace Ternary.Gears.Connectors.Box;

/// <summary>
/// A Box credential: an app signing in as itself (Box's Client Credentials Grant), or a person's
/// sign-in. The storage, picker and nodes take either.
/// </summary>
[CredentialShapes(typeof(BoxAppCredentials), typeof(BoxSignInCredentials))]
public interface IBoxCredentials
{
    /// <summary>A managed user to act as (Box's <c>As-User</c>); empty for the credential's own account.</summary>
    string AsUser { get; }

    /// <summary>Box's API address: Box's, unless a proxy or a test double stands in for it.</summary>
    string ApiUrl { get; }

    /// <summary>Box's upload address.</summary>
    string UploadUrl { get; }
}

/// <summary>Who a Box app signs in as.</summary>
public enum BoxSubject
{
    /// <summary>The enterprise: the app's own service account.</summary>
    Enterprise,
    /// <summary>A managed user of the enterprise.</summary>
    User
}

/// <summary>
/// A Box app (Server Authentication with Client Credentials Grant), signing in with its client id
/// and secret as the enterprise's service account, or as one of its users. The service account
/// sees what's shared with it (collaborations on folders), or, with As-User, what a user sees.
/// </summary>
[CredentialShape(Shape, "Box app", Kind = CredentialKind.Custom,
    Description = "A Box Platform app with Server Authentication (Client Credentials Grant), authorized by the enterprise's admin. Share folders with its service account, or act as a user.")]
public sealed class BoxAppCredentials : IBoxCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "box-app";

    /// <summary>The app's client id.</summary>
    [Required, Display(Name = "Client id", Description = "In the Box Developer Console: the app › Configuration › OAuth 2.0 Credentials.")]
    public string ClientId { get; set; } = "";

    /// <summary>The app's client secret.</summary>
    [Required, Display(Name = "Client secret"), CredentialField(Secret = true, Help = "In the Box Developer Console: the app › Configuration › OAuth 2.0 Credentials › Fetch Client Secret.")]
    public string ClientSecret { get; set; } = "";

    /// <summary>Who it signs in as.</summary>
    [Display(Name = "Sign in as", Description = "The enterprise (the app's service account), or one of its users.")]
    public BoxSubject Subject { get; set; } = BoxSubject.Enterprise;

    /// <summary>The enterprise's id, or the user's.</summary>
    [Required, Display(Name = "Enterprise or user id", Description = "The enterprise id (the Admin Console's Account & Billing, or the app's General Settings), or the user's id.")]
    public string SubjectId { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Act as", Description = "A managed user's id, to see what they see (the app needs 'Make API calls using the as-user header'). Empty to act as the account signed in.")]
    public string AsUser { get; set; } = "";

    /// <summary>Box's token address.</summary>
    [Required, Display(Name = "Token address", Description = "Leave it as it is, unless a proxy stands in for Box.")]
    public string TokenUrl { get; set; } = BoxConnector.TokenUrl;

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless a proxy stands in for Box.")]
    public string ApiUrl { get; set; } = BoxConnector.ApiUrl;

    /// <inheritdoc/>
    [Required, Display(Name = "Upload address", Description = "Leave it as it is, unless a proxy stands in for Box.")]
    public string UploadUrl { get; set; } = BoxConnector.UploadUrl;

    /// <summary>The OAuth 2 client this stands for: Box's token address, the client, and the subject as extra token parameters.</summary>
    /// <exception cref="GearsException">The subject's id is missing or isn't a number.</exception>
    public OAuth2ClientCredentials Client()
    {
        var subject = SubjectId.Trim();
        if (subject.Length == 0 || !subject.All(char.IsAsciiDigit))
            throw new GearsException(GearsError.Validation, $"Give the {(Subject == BoxSubject.User ? "user's" : "enterprise's")} id: a number, such as 1234567.");
        return new OAuth2ClientCredentials
        {
            ClientId = ClientId.Trim(),
            ClientSecret = ClientSecret,
            TokenUrl = TokenUrl,
            TokenParameters = $"box_subject_type={(Subject == BoxSubject.User ? "user" : "enterprise")}&box_subject_id={subject}"
        };
    }
}

/// <summary>
/// A person's Box sign-in (OAuth 2, authorization code): someone signs in once with Connect, and
/// the Gears server keeps the token fresh. Box gives a new refresh token with each refresh, which
/// the server keeps.
/// </summary>
[CredentialShape(Shape, "Box sign-in", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Someone signs in to Box once, with Connect. Needs a Box Platform app with User Authentication (OAuth 2.0), with Gears' callback as its redirect URI.")]
public sealed class BoxSignInCredentials : OAuth2SignInCredentials, IBoxCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "box-sign-in";

    /// <summary>Box's addresses as the form's defaults: people fill in only the client.</summary>
    public BoxSignInCredentials()
    {
        AuthorizeUrl = "https://account.box.com/api/oauth2/authorize";
        TokenUrl = BoxConnector.TokenUrl;
        // Box takes the scopes from the app's configuration, and its sign-in doesn't use PKCE.
        UsePkce = false;
    }

    /// <inheritdoc/>
    [Display(Name = "Act as", Description = "A managed user's id, for an admin's sign-in to see what they see. Empty to act as the person signed in.")]
    public string AsUser { get; set; } = "";

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless a proxy stands in for Box.")]
    public string ApiUrl { get; set; } = BoxConnector.ApiUrl;

    /// <inheritdoc/>
    [Required, Display(Name = "Upload address", Description = "Leave it as it is, unless a proxy stands in for Box.")]
    public string UploadUrl { get; set; } = BoxConnector.UploadUrl;
}

/// <summary>
/// Signs requests in to Box: an app gets a token with its secret and keeps it until a minute
/// before it expires; a sign-in uses the token the Gears server keeps fresh. Either acts as a
/// user when the credential says so.
/// </summary>
public sealed class BoxAuthentication : ICredentialAuthentication<IBoxCredentials>, IDisposable
{
    private static readonly ConditionalWeakTable<HttpMessageHandler, BoxAuthentication> ByHandler = [];
    private readonly OAuth2Authentication _oauth;

    /// <summary>Authentication whose token requests go through <paramref name="handler"/> (left open), or the shared OAuth 2 one.</summary>
    public BoxAuthentication(HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _oauth = handler is null && time is null ? OAuth2Authentication.Shared : new OAuth2Authentication(handler, time);
    }

    /// <summary>One for the process: app tokens are shared by everything using it.</summary>
    public static BoxAuthentication Shared { get; } = new();

    /// <summary>The one for requests sent through <paramref name="handler"/> (a test's fake), or <see cref="Shared"/>, so tokens are kept between clients.</summary>
    public static BoxAuthentication For(HttpMessageHandler? handler)
        => handler is null ? Shared : ByHandler.GetValue(handler, h => new BoxAuthentication(h));

    /// <inheritdoc/>
    /// <exception cref="GearsException">The subject is wrong, or a sign-in isn't connected or has expired.</exception>
    /// <exception cref="OAuth2Exception">Box refused the app's token.</exception>
    public async ValueTask ApplyAsync(HttpRequestMessage request, IBoxCredentials credentials, CancellationToken token)
    {
        var access = credentials switch
        {
            BoxAppCredentials app => await TokenAsync(app, token),
            BoxSignInCredentials signIn => _oauth.SignedIn(signIn),
            _ => throw new ArgumentException($"{credentials.GetType().Name} isn't a Box credential.", nameof(credentials))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.AccessToken);
        if (!string.IsNullOrWhiteSpace(credentials.AsUser))
            request.Headers.TryAddWithoutValidation("As-User", credentials.AsUser.Trim());
    }

    /// <summary>An app's token: the kept one while it's good, else a new one.</summary>
    /// <exception cref="GearsException">The subject is wrong.</exception>
    /// <exception cref="OAuth2Exception">Box refused it, with what to check.</exception>
    public async Task<OAuth2Token> TokenAsync(BoxAppCredentials credentials, CancellationToken token = default)
    {
        try
        {
            return await _oauth.ClientTokenAsync(credentials.Client(), token);
        }
        catch (OAuth2Exception e)
        {
            var hint = e.Message switch
            {
                _ when e.Message.Contains("unauthorized_client", StringComparison.Ordinal) || e.Message.Contains("not authorized", StringComparison.OrdinalIgnoreCase)
                    => "Box refused the app: an admin has to authorize it in the Admin Console (Integrations › Platform Apps Manager), and it needs Server Authentication (Client Credentials Grant).",
                _ when e.Error == "invalid_client" => "Box refused the client id or secret.",
                _ when e.Message.Contains("box_subject", StringComparison.Ordinal) || e.Error == "invalid_grant"
                    => $"Box refused the {(credentials.Subject == BoxSubject.User ? "user" : "enterprise")} id {credentials.SubjectId.Trim()}: check it, and that the app may act for it.",
                _ => null
            };
            throw new OAuth2Exception(e.Error, hint is null ? e.Message : $"{hint} ({e.Message})");
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!ReferenceEquals(_oauth, OAuth2Authentication.Shared))
            _oauth.Dispose();
    }
}

/// <summary>The Studio's Test button for Box credentials: signs in, and says who it is and what's in its top folder. It changes nothing.</summary>
public sealed class BoxCredentialTest : ICredentialTest<BoxAppCredentials>, ICredentialTest<BoxSignInCredentials>
{
    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(BoxAppCredentials credentials, IServiceProvider services, CancellationToken token)
        => TestAsync((IBoxCredentials)credentials, services, token);

    /// <inheritdoc/>
    public Task<CredentialTestResult> TestAsync(BoxSignInCredentials credentials, IServiceProvider services, CancellationToken token)
        => TestAsync((IBoxCredentials)credentials, services, token);

    private static async Task<CredentialTestResult> TestAsync(IBoxCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = BoxClient.For(credentials, services);
            var me = await client.MeAsync(token);
            var top = await client.ItemsAsync(BoxConnector.AllFiles, null, 100, token);
            var count = top.Entries.Count;
            var more = string.IsNullOrEmpty(top.NextMarker) ? "" : " or more";
            return CredentialTestResult.Success($"Signed in as {me.Login ?? me.Name ?? me.Id}; All Files has {count}{more} item{(count == 1 && more == "" ? "" : "s")} at the top.");
        }
        catch (BoxException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException or HttpRequestException or TimeoutException)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
