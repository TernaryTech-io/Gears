using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>What the sign-in page offers: a button for each enabled identity provider, and whether passwords are for break-glass admins only.</summary>
public sealed record SignInChoicesDto(IReadOnlyList<ProviderButtonDto> Providers, bool PasswordsForBreakGlassOnly);

/// <summary>An identity provider's sign-in button.</summary>
public sealed record ProviderButtonDto(string Slug, string Name);

/// <summary>One of your links to an identity provider.</summary>
public sealed record LinkedLoginDto(string ProviderId, string Name, string? Slug, bool Enabled, DateTime Linked);

/// <summary>Your sign-in methods: password, links, and the providers you could link.</summary>
public sealed record SignInMethodsDto(bool HasPassword, bool BreakGlass, IReadOnlyList<LinkedLoginDto> Links, IReadOnlyList<ProviderButtonDto> Available);

/// <summary>An identity provider as Settings › Sign-in shows it: never its secret.</summary>
public sealed record IdentityProviderDto(
    string Id, string Name, string Slug, IdentityProviderKind Kind, bool Enabled, string Issuer, string ClientId, bool HasSecret,
    string Scopes, string EmailClaim, string NameClaim, string GroupsClaim, bool JustInTime, bool LinkByVerifiedEmail,
    string? AllowedDomains, string? RequiredAmr, string? AcrValues, bool AllowUnmapped, bool SignOutAtProvider, string RedirectUri,
    string PostLogoutRedirectUri, string BackChannelLogoutUri, string FrontChannelLogoutUri, int Links, int Mappings, DateTime Updated);

/// <summary>A row of a provider's mapping table, with the names of what it gives (null when it's gone).</summary>
public sealed record GroupMappingDto(string Id, string Group, GroupMappingTarget Target, string? ProjectId, string? ProjectName, ProjectRole? Role,
    string? UserGroupId, string? UserGroupName, string? Environment);

/// <summary>What an issuer's discovery document says, and what Gears needs that it lacks.</summary>
public sealed record DiscoveryDto(
    bool Ok, string? Issuer, bool IssuerMatches, string? AuthorizationEndpoint, string? TokenEndpoint, string? UserInfoEndpoint,
    string? EndSessionEndpoint, int Keys, IReadOnlyList<string> Algorithms, IReadOnlyList<string> ResponseModes, bool Pkce,
    bool BackChannelLogout, bool FrontChannelLogout, IReadOnlyList<string> Problems);

public sealed record DiscoverRequest(string? Issuer);
public sealed record SignInSettingsDto(bool PasswordsForBreakGlassOnly, string RedirectBase);
public sealed record SignInSettingsRequest(bool PasswordsForBreakGlassOnly);

internal static class SsoEndpoints
{
    private const string LinkPurpose = "Ternary.Gears.SsoLink";
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Sign-in through identity providers (Authentication plan, AU3): the sign-in page's choices,
    /// starting a sign-in or a link, your links, and the admins' Settings › Sign-in.
    /// </summary>
    public static RouteGroupBuilder MapSsoEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/auth/providers", (IdentityProviderService providers) =>
            Results.Ok(new SignInChoicesDto([.. providers.Enabled().Select(p => new ProviderButtonDto(p.Slug, p.Name))], providers.PasswordsForBreakGlassOnly())))
            .AllowAnonymous();

        // A browser navigation: to the provider, which sends the person back to the callback
        // (handled by the provider's scheme). With link, a token from POST …/link, for the
        // signed-in user it names.
        api.MapGet("/auth/sso/{slug}/start", (string slug, string? next, string? link, IdentityProviderService providers,
            IDataProtectionProvider protection, HttpContext context) =>
        {
            var provider = EnabledProvider(providers, slug);
            var properties = new AuthenticationProperties { RedirectUri = IdentityProviderEvents.LocalPath(next) ?? "/projects" };
            if (link is not null)
            {
                string userId;
                try
                {
                    userId = protection.CreateProtector(LinkPurpose).ToTimeLimitedDataProtector().Unprotect(link);
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    return Results.Redirect("/account?link=Expired");
                }
                // Only the user who asked, in their own browser: otherwise someone could link
                // their account at the provider to another person's Gears user, or the reverse.
                if (context.User.Identity?.IsAuthenticated != true || context.CurrentUser().Id.ToString() != userId)
                    return Results.Redirect("/account?link=Expired");
                properties.RedirectUri = "/account";
                properties.Items[IdentityProviderEvents.LinkItem] = userId;
            }
            return Results.Challenge(properties, [IdentityProviderSchemes.SchemeOf(provider.Id)]);
        }).AllowAnonymous().RequireRateLimiting(GearsAuth.SignInRateLimit);

        // JSON, so another site can't start it: the address to go to, good for a few minutes.
        api.MapPost("/auth/sso/{slug}/link", (string slug, IdentityProviderService providers, IDataProtectionProvider protection, HttpContext context) =>
        {
            var user = context.CurrentUser();
            if (user.BreakGlass)
                throw new GearsException(GearsError.Conflict, "A break-glass admin signs in only with a password, so it can't be linked to an identity provider.");
            var provider = EnabledProvider(providers, slug);
            var token = protection.CreateProtector(LinkPurpose).ToTimeLimitedDataProtector().Protect(user.Id.ToString(), LinkLifetime);
            return Results.Ok(new { url = $"/api/auth/sso/{Uri.EscapeDataString(provider.Slug)}/start?link={Uri.EscapeDataString(token)}" });
        }).RequireAuthorization();

        // Back-channel logout (AU5): the provider's server posts a logout token. Answers as the
        // specification says: 200, or 400 with an OAuth error. Refusals go to the server's log,
        // not the sign-in log, which anyone could fill from here.
        api.MapPost("/auth/sso/{slug}/backchannel", async (string slug, IdentityProviderService providers, HttpContext context, ILogger<IdentityProviderSchemes> logger) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (providers.FindBySlug(slug) is not { } provider)
                return Results.NotFound();
            var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync(context.RequestAborted) : null;
            var token = form?["logout_token"].ToString();
            if (string.IsNullOrEmpty(token))
                return Results.BadRequest(new { error = "invalid_request", error_description = "No logout_token." });
            var (request, problem) = await ProviderLogout.CheckAsync(provider, token, context.RequestServices, context.RequestAborted);
            if (request is null)
            {
                logger.LogWarning("A back-channel logout from {Provider} was refused: {Problem}", provider.Name, problem);
                return Results.BadRequest(new { error = "invalid_request", error_description = problem });
            }
            ProviderLogout.End(provider, request, "Back-channel", context);
            return Results.Ok();
        }).AllowAnonymous().DisableAntiforgery();

        // Front-channel logout (AU5): the provider loads this in a hidden frame. Best effort: the
        // sid it names, or else this browser's session through it, if the cookie came along.
        api.MapGet("/auth/sso/{slug}/frontchannel", async (string slug, string? iss, string? sid, IdentityProviderService providers, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache, no-store";
            context.Response.Headers.Pragma = "no-cache";
            if (providers.FindBySlug(slug) is not { } provider)
                return Results.NotFound();
            // Entra sends the sid without the issuer, so the issuer is checked only when it's there.
            if (!string.IsNullOrEmpty(iss) && !SameIssuer(iss, provider, context))
                return Results.BadRequest();
            var current = context.CurrentSessionId() is { } id ? context.RequestServices.GetRequiredService<SessionService>().Find(id) : null;
            var mine = current is not null && current.Provider == provider.Id.ToString();
            if (!string.IsNullOrEmpty(sid))
                ProviderLogout.End(provider, new LogoutRequest(sid, null), "Front-channel", context);
            else if (mine)
                ProviderLogout.End(provider, new LogoutRequest(current!.ProviderSessionId, current.ProviderSubject), "Front-channel", context);
            if (mine && context.RequestServices.GetRequiredService<SessionService>().Find(current!.Id) is null)
                await context.SignOutAsync(GearsAuth.Cookie);
            return Results.Content("<!DOCTYPE html><title>Signed out</title>", "text/html");
        }).AllowAnonymous();

        api.MapGet("/auth/logins", (UserService users, IdentityProviderService providers, HttpContext context) =>
            Results.Ok(MethodsOf(context.CurrentUser(), users, providers))).RequireAuthorization();

        api.MapDelete("/auth/logins/{providerId}", (string providerId, UserService users, IdentityProviderService providers, SignInLog log, HttpContext context) =>
        {
            var user = context.CurrentUser();
            users.Unlink(user.Id, providerId);
            log.Record(user, null, "sso", SignInOutcome.Unlinked, context.ClientIp(), context.UserAgent(), providerId);
            return Results.Ok(MethodsOf(users.Get(user.Id), users, providers));
        }).RequireAuthorization();

        var admin = api.MapGroup("/identity-providers").RequireAuthorization();
        admin.MapGet("", (IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(providers.List().Select(p => Dto(p, providers, context)));
        });
        admin.MapPost("", (IdentityProviderInput input, IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(Dto(providers.Create(input, IdentityProviderSchemes.AllowsHttp(context.RequestServices)), providers, context));
        });
        admin.MapPut("/{id}", (string id, IdentityProviderInput input, IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(Dto(providers.Update(ParseId(id), input, IdentityProviderSchemes.AllowsHttp(context.RequestServices)), providers, context));
        });
        admin.MapDelete("/{id}", (string id, IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            providers.Delete(ParseId(id));
            return Results.NoContent();
        });
        admin.MapGet("/{id}/mappings", (string id, IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(MappingsOf(providers.Get(ParseId(id)).Id, context));
        });
        admin.MapPost("/{id}/mappings", (string id, GroupMappingInput input, IdentityProviderService providers, GroupMappingService mappings, HttpContext context) =>
        {
            context.RequireAdmin();
            var provider = providers.Get(ParseId(id));
            mappings.Add(provider.Id, input);
            return Results.Ok(MappingsOf(provider.Id, context));
        });
        admin.MapDelete("/{id}/mappings/{mappingId}", (string id, string mappingId, IdentityProviderService providers, GroupMappingService mappings, HttpContext context) =>
        {
            context.RequireAdmin();
            var provider = providers.Get(ParseId(id));
            mappings.Delete(provider.Id, Key.TryParse(mappingId, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such mapping."));
            return Results.Ok(MappingsOf(provider.Id, context));
        });
        admin.MapPost("/discover", async (DiscoverRequest request, IHttpClientFactory http, HttpContext context, CancellationToken token) =>
        {
            context.RequireAdmin();
            return Results.Ok(await DiscoverAsync(request.Issuer?.Trim() ?? string.Empty, http, IdentityProviderSchemes.AllowsHttp(context.RequestServices), token));
        });

        api.MapGet("/sign-in-settings", (IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(new SignInSettingsDto(providers.PasswordsForBreakGlassOnly(), PublicBase(context)));
        }).RequireAuthorization();
        api.MapPut("/sign-in-settings", (SignInSettingsRequest request, IdentityProviderService providers, HttpContext context) =>
        {
            context.RequireAdmin();
            providers.SetPasswordsForBreakGlassOnly(request.PasswordsForBreakGlassOnly);
            return Results.Ok(new SignInSettingsDto(providers.PasswordsForBreakGlassOnly(), PublicBase(context)));
        }).RequireAuthorization();
        return api;
    }

    private static bool SameIssuer(string iss, IdentityProvider provider, HttpContext context)
    {
        var configured = IdentityProviderSchemes.OptionsOf(provider, context.RequestServices).Configuration?.Issuer;
        return new[] { provider.Issuer, configured }.Any(i => i is not null && string.Equals(i.TrimEnd('/'), iss.TrimEnd('/'), StringComparison.Ordinal));
    }

    private static IdentityProvider EnabledProvider(IdentityProviderService providers, string slug)
        => providers.FindBySlug(slug) is { Enabled: true } provider
            ? provider
            : throw new GearsException(GearsError.NotFound, "No identity provider by that name is turned on.");

    private static Key ParseId(string id)
        => Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such identity provider.");

    private static SignInMethodsDto MethodsOf(GearsUser user, UserService users, IdentityProviderService providers)
    {
        var all = providers.List().ToDictionary(p => p.Id.ToString());
        var links = users.LinksOf(user.Id)
            .Select(l => all.TryGetValue(l.Provider, out var p)
                ? new LinkedLoginDto(l.Provider, p.Name, p.Slug, p.Enabled, Utc(l.Version.CreatedAt))
                : new LinkedLoginDto(l.Provider, l.Provider, null, false, Utc(l.Version.CreatedAt)))
            .ToList();
        var available = user.BreakGlass
            ? []
            : providers.Enabled().Where(p => links.All(l => l.ProviderId != p.Id.ToString())).Select(p => new ProviderButtonDto(p.Slug, p.Name)).ToList();
        return new SignInMethodsDto(user.PasswordHash is not null, user.BreakGlass, links, available);
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static IdentityProviderDto Dto(IdentityProvider p, IdentityProviderService providers, HttpContext context)
        => new(p.Id.ToString(), p.Name, p.Slug, p.Kind, p.Enabled, p.Issuer, p.ClientId, !string.IsNullOrEmpty(p.ClientSecret),
            p.Scopes, p.EmailClaim, p.NameClaim, p.GroupsClaim, p.JustInTime, p.LinkByVerifiedEmail, p.AllowedDomains, p.RequiredAmr, p.AcrValues,
            p.AllowUnmapped, p.SignOutAtProvider, PublicBase(context) + IdentityProviderSchemes.CallbackPath(p.Slug),
            PublicBase(context) + IdentityProviderSchemes.PostLogoutPath, PublicBase(context) + IdentityProviderSchemes.BackChannelPath(p.Slug),
            PublicBase(context) + IdentityProviderSchemes.FrontChannelPath(p.Slug), providers.LinkCount(p.Id),
            context.RequestServices.GetRequiredService<GroupMappingService>().List(p.Id).Count, Utc(p.Updated));

    private static IReadOnlyList<GroupMappingDto> MappingsOf(Key providerId, HttpContext context)
    {
        var db = context.RequestServices.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        var projects = db.Find<GearsProject>(q => q.ToList()).ToDictionary(p => p.Id.ToString(), p => p.Name);
        var groups = db.Find<GearsGroup>(q => q.ToList()).ToDictionary(g => g.Id.ToString());
        return [.. context.RequestServices.GetRequiredService<GroupMappingService>().List(providerId).Select(m =>
        {
            var group = m.UserGroupId is { } g ? groups.GetValueOrDefault(g) : null;
            return new GroupMappingDto(m.Id.ToString(), m.Group, m.Target, m.ProjectId, m.ProjectId is { } p ? projects.GetValueOrDefault(p) : null,
                m.Target == GroupMappingTarget.ProjectRole ? m.Role : null, m.UserGroupId, group?.Name, group?.Environment);
        })];
    }

    private static string PublicBase(HttpContext context) => IdentityProviderSchemes.PublicBase(context);

    /// <summary>Reads the issuer's discovery document and keys, and lists what Gears needs that's missing.</summary>
    private static async Task<DiscoveryDto> DiscoverAsync(string issuer, IHttpClientFactory http, bool allowHttp, CancellationToken token)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return Failed("Enter the issuer's address, such as https://id.example.com.");
        if (uri.Scheme == "http" && !allowHttp)
            return Failed("The issuer must be an https address.");
        OpenIdConnectConfiguration configuration;
        try
        {
            var retriever = new HttpDocumentRetriever(http.CreateClient(IdentityProviderSchemes.HttpClientName)) { RequireHttps = !allowHttp };
            configuration = await OpenIdConnectConfigurationRetriever.GetAsync(issuer.TrimEnd('/') + "/.well-known/openid-configuration", retriever, token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Failed($"The discovery document couldn't be read: {e.InnerException?.Message ?? e.Message}");
        }

        List<string> problems = [];
        var matches = string.Equals(configuration.Issuer?.TrimEnd('/'), issuer.TrimEnd('/'), StringComparison.Ordinal);
        if (!matches)
            problems.Add($"The document's issuer is {configuration.Issuer}, not the address entered. Use {configuration.Issuer}.");
        if (string.IsNullOrEmpty(configuration.AuthorizationEndpoint) || string.IsNullOrEmpty(configuration.TokenEndpoint))
            problems.Add("It has no authorization or token endpoint.");
        if (configuration.SigningKeys.Count == 0)
            problems.Add("It publishes no signing keys (jwks_uri).");
        var algorithms = configuration.IdTokenSigningAlgValuesSupported.ToList();
        if (algorithms.Count > 0 && !algorithms.Any(ConfigureIdentityProvider.Algorithms.Contains))
            problems.Add($"It signs ID tokens only with {string.Join(", ", algorithms)}; Gears accepts RS, PS and ES algorithms.");
        if (configuration.ResponseTypesSupported.Count > 0 && !configuration.ResponseTypesSupported.Contains("code"))
            problems.Add("It doesn't offer the authorization code flow.");
        var pkce = configuration.CodeChallengeMethodsSupported.Contains("S256");
        return new DiscoveryDto(problems.Count == 0, configuration.Issuer, matches, configuration.AuthorizationEndpoint, configuration.TokenEndpoint,
            configuration.UserInfoEndpoint, configuration.EndSessionEndpoint, configuration.SigningKeys.Count, algorithms,
            [.. configuration.ResponseModesSupported], pkce, Flag(configuration, "backchannel_logout_supported"), (bool.TryParse(configuration.FrontchannelLogoutSupported, out var front) && front), problems);

        // Logout support (for AU5), which the configuration class keeps as extra data.
        static bool Flag(OpenIdConnectConfiguration configuration, string name)
            => configuration.AdditionalData.TryGetValue(name, out var value) && bool.TryParse(value?.ToString(), out var on) && on;

        static DiscoveryDto Failed(string problem) => new(false, null, false, null, null, null, null, 0, [], [], false, false, false, [problem]);
    }
}
