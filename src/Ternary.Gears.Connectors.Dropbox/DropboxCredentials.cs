using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>
/// A person's Dropbox sign-in (OAuth 2, authorization code with PKCE): someone signs in once with
/// Connect, and the Gears server keeps the token fresh. Dropbox has no app-only access to files,
/// so this is the only shape. <c>token_access_type=offline</c> asks for a refresh token.
/// </summary>
[CredentialShape(Shape, "Dropbox sign-in", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Someone signs in to Dropbox once, with Connect. Needs a Dropbox app (scoped access, Full Dropbox) with Gears' callback as its redirect URI.")]
public sealed class DropboxSignInCredentials : OAuth2SignInCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "dropbox-sign-in";

    /// <summary>Dropbox's addresses and the connector's scopes as the form's defaults: people fill in only the app key.</summary>
    public DropboxSignInCredentials()
    {
        AuthorizeUrl = DropboxConnector.AuthorizeUrl;
        TokenUrl = DropboxConnector.TokenUrl;
        Scopes = DropboxConnector.Scopes;
        ExtraParameters = "token_access_type=offline";
    }

    /// <summary>Dropbox's API address.</summary>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless a proxy stands in for Dropbox.")]
    public string ApiUrl { get; set; } = DropboxConnector.ApiUrl;

    /// <summary>Dropbox's content address.</summary>
    [Required, Display(Name = "Content address", Description = "Leave it as it is, unless a proxy stands in for Dropbox.")]
    public string ContentUrl { get; set; } = DropboxConnector.ContentUrl;
}

/// <summary>Signs requests in to Dropbox with the token the Gears server keeps fresh.</summary>
public sealed class DropboxAuthentication : ICredentialAuthentication<DropboxSignInCredentials>
{
    /// <summary>The one for the process.</summary>
    public static DropboxAuthentication Shared { get; } = new();

    /// <inheritdoc/>
    /// <exception cref="GearsException">The sign-in isn't connected, or has expired.</exception>
    public ValueTask ApplyAsync(HttpRequestMessage request, DropboxSignInCredentials credentials, CancellationToken token)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OAuth2Authentication.Shared.SignedIn(credentials).AccessToken);
        return ValueTask.CompletedTask;
    }
}

/// <summary>The Studio's Test button for a Dropbox sign-in: says who it is, whether there's a team space, and what's at the top. It changes nothing.</summary>
public sealed class DropboxCredentialTest : ICredentialTest<DropboxSignInCredentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(DropboxSignInCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = DropboxClient.For(credentials, services);
            var me = await client.AccountAsync(token);
            var top = await client.ListFolderAsync("", recursive: false, limit: 100, token: token);
            var count = top.Entries.Count;
            var more = top.HasMore ? " or more" : "";
            var team = me.RootInfo?.Tag == "team" ? ", with a team space" : "";
            return CredentialTestResult.Success($"Signed in as {me.Email ?? me.Name?.DisplayName ?? me.AccountId}{team}; their Dropbox has {count}{more} item{(count == 1 && more == "" ? "" : "s")} at the top.");
        }
        catch (DropboxException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException or HttpRequestException or TimeoutException)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
