using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.Extensions.Options;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// A GitHub provider's OAuth 2 settings (Authentication plan, AU7): github.com, or GitHub
/// Enterprise Server at the provider's address, with PKCE.
/// </summary>
internal sealed class ConfigureGitHub(IServiceProvider services) : IConfigureNamedOptions<OAuthOptions>
{
    public void Configure(OAuthOptions options)
    {
    }

    public void Configure(string? name, OAuthOptions options)
    {
        if (name is null || IdentityProviderSchemes.ProviderOf(name, services) is not { Kind: IdentityProviderKind.GitHub } provider)
            return;
        var web = GitHubSignIn.WebBase(provider);
        options.ClientId = provider.ClientId;
        options.ClientSecret = services.GetRequiredService<IdentityProviderService>().ClientSecretOf(provider) ?? string.Empty;
        options.AuthorizationEndpoint = web + "/login/oauth/authorize";
        options.TokenEndpoint = web + "/login/oauth/access_token";
        options.UserInformationEndpoint = GitHubSignIn.ApiBase(provider) + "/user";
        options.CallbackPath = IdentityProviderSchemes.CallbackPath(provider.Slug);
        options.SignInScheme = GearsAuth.Cookie;
        options.SaveTokens = false;
        options.UsePkce = true;
        options.Scope.Clear();
        foreach (var scope in IdentityProviderService.Words(provider.Scopes))
            options.Scope.Add(scope);
        options.Events = new OAuthEvents
        {
            OnCreatingTicket = GitHubSignIn.CreatingTicketAsync,
            OnTicketReceived = IdentityProviderEvents.TicketReceivedAsync,
            OnRemoteFailure = IdentityProviderEvents.RemoteFailureAsync
        };
    }
}

/// <summary>
/// Who GitHub says signed in, from its API: the numeric user id (never the login, which users can
/// change), the primary verified email, and organizations and teams as group values (<c>org</c>,
/// <c>org/team</c>) for the mappings.
/// </summary>
public static class GitHubSignIn
{
    private const int MaxPages = 10;

    /// <summary>The site's address: github.com, or the Enterprise Server's.</summary>
    public static string WebBase(IdentityProvider provider) => provider.Issuer.TrimEnd('/');

    /// <summary>The API's address: api.github.com, or the Enterprise Server's <c>/api/v3</c>.</summary>
    public static string ApiBase(IdentityProvider provider)
        => string.Equals(WebBase(provider), IdentityProviderService.GitHubDotCom, StringComparison.OrdinalIgnoreCase)
            ? "https://api.github.com"
            : WebBase(provider) + "/api/v3";

    /// <remarks>
    /// A refusal is thrown: the OAuth handler ignores a failed result here, and sends what's
    /// thrown to <see cref="IdentityProviderEvents.RemoteFailureAsync"/>.
    /// </remarks>
    internal static async Task CreatingTicketAsync(OAuthCreatingTicketContext context)
    {
        var services = context.HttpContext.RequestServices;
        if (IdentityProviderSchemes.ProviderOf(context.Scheme.Name, services) is not { } provider || context.Identity is not { } identity)
            throw new AuthenticationFailureException("The identity provider was removed during the sign-in.");
        var api = ApiBase(provider);
        async Task<(JsonDocument? Body, string? Next, int Status)> GetAsync(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.AccessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Ternary-Gears", "1"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await context.Backchannel.SendAsync(request, context.HttpContext.RequestAborted);
            if (!response.IsSuccessStatusCode)
                return (null, null, (int)response.StatusCode);
            var next = response.Headers.TryGetValues("Link", out var links) ? NextLink(string.Join(',', links)) : null;
            return (JsonDocument.Parse(await response.Content.ReadAsStringAsync(context.HttpContext.RequestAborted)), next, (int)response.StatusCode);
        }
        async Task<List<JsonElement>?> GetAllAsync(string url)
        {
            var all = new List<JsonElement>();
            string? next = url;
            for (var page = 0; next is not null && page < MaxPages; page++)
            {
                var (body, nextPage, _) = await GetAsync(next);
                if (body is null)
                    return null;
                using (body)
                    all.AddRange(body.RootElement.EnumerateArray().Select(e => e.Clone()));
                // The access token goes with each page: only to GitHub's own API.
                next = nextPage is not null && nextPage.StartsWith(api + "/", StringComparison.OrdinalIgnoreCase) ? nextPage : null;
            }
            return all;
        }

        var (user, _, userStatus) = await GetAsync(api + "/user");
        if (user is null)
            throw new AuthenticationFailureException($"GitHub's /user answered {userStatus}.");
        string id;
        string login;
        string? name;
        using (user)
        {
            var root = user.RootElement;
            id = root.GetProperty("id").GetRawText();
            login = root.GetProperty("login").GetString() ?? string.Empty;
            name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        }
        identity.AddClaim(new Claim("sub", id));
        identity.AddClaim(new Claim("iss", WebBase(provider)));
        identity.AddClaim(new Claim("login", login));
        identity.AddClaim(new Claim("name", string.IsNullOrWhiteSpace(name) ? login : name));

        // The primary email, if GitHub has verified it; another verified one otherwise.
        if (await GetAllAsync(api + "/user/emails?per_page=100") is { } emails)
        {
            var verified = emails.Where(e => e.TryGetProperty("verified", out var v) && v.ValueKind == JsonValueKind.True).ToList();
            var chosen = verified.FirstOrDefault(e => e.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True);
            if (chosen.ValueKind == JsonValueKind.Undefined && verified.Count > 0)
                chosen = verified[0];
            if (chosen.ValueKind != JsonValueKind.Undefined && chosen.GetProperty("email").GetString() is { Length: > 0 } email)
            {
                identity.AddClaim(new Claim("email", email));
                identity.AddClaim(new Claim("email_verified", "true"));
            }
        }

        // Organizations and teams need read:org. Without them, mappings would take away what
        // they gave, so a provider with mappings refuses the sign-in instead.
        var orgs = await GetAllAsync(api + "/user/orgs?per_page=100");
        var teams = await GetAllAsync(api + "/user/teams?per_page=100");
        if (orgs is null || teams is null)
        {
            if (services.GetRequiredService<GroupMappingService>().AnyFor(provider.Id))
                throw new AuthenticationFailureException("Groups: GitHub's organizations and teams couldn't be read. Give the provider the read:org scope, and grant the app access to the organization.");
            return;
        }
        var groups = orgs.Select(o => o.GetProperty("login").GetString())
            .Concat(teams.Select(t => $"{t.GetProperty("organization").GetProperty("login").GetString()}/{t.GetProperty("slug").GetString()}"))
            .Where(g => !string.IsNullOrEmpty(g))
            .Distinct(StringComparer.Ordinal);
        foreach (var group in groups)
            identity.AddClaim(new Claim("groups", group!));
    }

    /// <summary>The <c>rel="next"</c> address of a <c>Link</c> header, or <see langword="null"/>.</summary>
    internal static string? NextLink(string header)
    {
        foreach (var part in header.Split(','))
        {
            var pieces = part.Split(';');
            if (pieces.Length > 1 && pieces.Skip(1).Any(p => p.Trim() == "rel=\"next\""))
                return pieces[0].Trim().TrimStart('<').TrimEnd('>');
        }
        return null;
    }
}
