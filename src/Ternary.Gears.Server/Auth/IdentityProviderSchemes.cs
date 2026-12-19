using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Makes each enabled identity provider an authentication scheme, added and removed at runtime as
/// providers change (Authentication plan, AU3). A scheme is named for the provider's id, so it
/// survives a new slug; its callback is <c>/api/auth/sso/{slug}/callback</c>.
/// </summary>
public sealed class IdentityProviderSchemes
{
    /// <summary>The start of every identity provider's scheme name.</summary>
    public const string Prefix = "idp-";

    /// <summary>The HTTP client that reads providers' discovery documents for Settings › Sign-in.</summary>
    public const string HttpClientName = "gears-sso";

    private readonly IAuthenticationSchemeProvider _schemes;
    private readonly IOptionsMonitorCache<OpenIdConnectOptions> _cache;
    private readonly IOptionsMonitorCache<OAuthOptions> _oauthCache;
    private readonly IdentityProviderService _providers;
    private readonly Lock _gate = new();

    public IdentityProviderSchemes(IAuthenticationSchemeProvider schemes, IOptionsMonitorCache<OpenIdConnectOptions> cache,
        IOptionsMonitorCache<OAuthOptions> oauthCache, IdentityProviderService providers)
    {
        _schemes = schemes;
        _cache = cache;
        _oauthCache = oauthCache;
        _providers = providers;
        providers.Changed += _ => Sync();
    }

    /// <summary>The scheme of the provider with this id.</summary>
    public static string SchemeOf(Key providerId) => Prefix + providerId;

    /// <summary>The path the provider sends people back to.</summary>
    public static string CallbackPath(string slug) => $"/api/auth/sso/{slug}/callback";

    /// <summary>The path of the provider's back-channel logout (AU5).</summary>
    public static string BackChannelPath(string slug) => $"/api/auth/sso/{slug}/backchannel";

    /// <summary>The path of the provider's front-channel logout (AU5).</summary>
    public static string FrontChannelPath(string slug) => $"/api/auth/sso/{slug}/frontchannel";

    /// <summary>Where a provider's sign-out page sends people back to (AU5).</summary>
    public const string PostLogoutPath = "/login";

    /// <summary>Gears' public address: the configured one, or this request's.</summary>
    public static string PublicBase(HttpContext context)
        => context.RequestServices.GetRequiredService<IOptions<GearsServerOptions>>().Value.PublicUrl is { Length: > 0 } configured
            ? configured.TrimEnd('/')
            : $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}";

    /// <summary>The OpenID Connect settings of a provider's scheme, with its configuration manager.</summary>
    public static OpenIdConnectOptions OptionsOf(IdentityProvider provider, IServiceProvider services)
        => services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(SchemeOf(provider.Id));

    /// <summary>Whether identity providers at <c>http://</c> addresses are accepted: in Development, or when <see cref="SignInOptions.AllowHttpIdentityProviders"/> says.</summary>
    public static bool AllowsHttp(IServiceProvider services)
        => services.GetRequiredService<IHostEnvironment>().IsDevelopment()
            || services.GetRequiredService<IOptionsMonitor<SignInOptions>>().CurrentValue.AllowHttpIdentityProviders;

    /// <summary>Brings the schemes in line with the enabled providers, and drops their cached options so changed settings apply.</summary>
    public void Sync()
    {
        lock (_gate)
        {
            var enabled = _providers.Enabled().Where(p => p.Kind is IdentityProviderKind.Oidc or IdentityProviderKind.GitHub).ToDictionary(p => SchemeOf(p.Id));
            var current = _schemes.GetAllSchemesAsync().GetAwaiter().GetResult().Where(s => s.Name.StartsWith(Prefix, StringComparison.Ordinal)).ToList();
            foreach (var scheme in current)
            {
                _cache.TryRemove(scheme.Name);
                _oauthCache.TryRemove(scheme.Name);
                if (!enabled.TryGetValue(scheme.Name, out var provider) || scheme.DisplayName != provider.Name || scheme.HandlerType != HandlerOf(provider))
                    _schemes.RemoveScheme(scheme.Name);
            }
            foreach (var (name, provider) in enabled)
                _schemes.TryAddScheme(new AuthenticationScheme(name, provider.Name, HandlerOf(provider)));
        }
    }

    private static Type HandlerOf(IdentityProvider provider)
        => provider.Kind == IdentityProviderKind.GitHub ? typeof(OAuthHandler<OAuthOptions>) : typeof(OpenIdConnectHandler);

    /// <summary>The provider a scheme belongs to, or <see langword="null"/>.</summary>
    public static IdentityProvider? ProviderOf(string scheme, IServiceProvider services)
        => scheme.StartsWith(Prefix, StringComparison.Ordinal) && Key.TryParse(scheme[Prefix.Length..], out var id)
            ? services.GetRequiredService<IdentityProviderService>().Find(id)
            : null;
}

/// <summary>
/// An identity provider's OpenID Connect settings, from its record: the authorization code flow
/// with PKCE as a confidential client, answers by <c>form_post</c>, and strict token checks on top
/// of the handler's own (signature against the provider's keys, issuer, audience, expiry, nonce
/// and state).
/// </summary>
internal sealed class ConfigureIdentityProvider(IServiceProvider services) : IConfigureNamedOptions<OpenIdConnectOptions>
{
    /// <summary>
    /// An Entra multi-tenant token's issuer: the configured issuer with the token's tenant in the
    /// place of <c>organizations</c> (or <c>common</c>), from a tenant on the provider's list.
    /// </summary>
    internal static string EntraIssuer(string issuer, SecurityToken token, string configured, IReadOnlyList<string> allowed)
    {
        var tenant = token switch
        {
            Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jwt when jwt.TryGetPayloadValue<string>("tid", out var t) => t,
            System.IdentityModel.Tokens.Jwt.JwtSecurityToken old => old.Claims.FirstOrDefault(c => c.Type == "tid")?.Value,
            _ => null
        };
        if (string.IsNullOrEmpty(tenant))
            throw new SecurityTokenInvalidIssuerException("Issuer: the token names no tenant (tid).");
        if (!allowed.Contains(tenant.ToLowerInvariant()))
            throw new SecurityTokenInvalidIssuerException($"Issuer: tenant {tenant} isn't one of the provider's allowed tenants.");
        var uri = new Uri(configured);
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        segments[0] = tenant;
        var expected = $"{uri.GetLeftPart(UriPartial.Authority)}/{string.Join('/', segments)}";
        if (!string.Equals(expected.TrimEnd('/'), issuer.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            throw new SecurityTokenInvalidIssuerException($"Issuer: {issuer} isn't tenant {tenant}'s issuer ({expected}).");
        return issuer;
    }

    /// <summary>The signing algorithms accepted: asymmetric only, so never <c>none</c>, nor an HMAC keyed with a public key.</summary>
    public static readonly string[] Algorithms =
    [
        SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512
    ];

    public void Configure(OpenIdConnectOptions options)
    {
    }

    public void Configure(string? name, OpenIdConnectOptions options)
    {
        if (name is null || IdentityProviderSchemes.ProviderOf(name, services) is not { } provider)
            return;
        var providers = services.GetRequiredService<IdentityProviderService>();
        options.Authority = provider.Issuer;
        options.ClientId = provider.ClientId;
        options.ClientSecret = providers.ClientSecretOf(provider);
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.FormPost;
        options.UsePkce = true;
        options.CallbackPath = IdentityProviderSchemes.CallbackPath(provider.Slug);
        options.SignInScheme = GearsAuth.Cookie;
        // Gears keeps none of the provider's tokens: they only prove who someone is, once.
        options.SaveTokens = false;
        options.UseTokenLifetime = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.MapInboundClaims = false;
        options.DisableTelemetry = true;
        options.RequireHttpsMetadata = !IdentityProviderSchemes.AllowsHttp(services);
        options.Scope.Clear();
        foreach (var scope in IdentityProviderService.Words(provider.Scopes))
            options.Scope.Add(scope);

        // Keep the issuer (to record the link under it) and take the provider's own claims from
        // the user info too.
        options.ClaimActions.Remove("iss");
        foreach (var claim in new[] { provider.EmailClaim, provider.NameClaim, "email_verified", "hd" })
            options.ClaimActions.MapUniqueJsonKey(claim, claim);
        options.ClaimActions.MapJsonKey(provider.GroupsClaim, provider.GroupsClaim);

        var validation = options.TokenValidationParameters;
        validation.ValidAlgorithms = Algorithms;
        validation.RequireSignedTokens = true;
        validation.RequireExpirationTime = true;
        validation.ValidateIssuer = true;
        validation.ValidateAudience = true;
        validation.ValidateLifetime = true;
        validation.ClockSkew = TimeSpan.FromMinutes(2);
        validation.NameClaimType = provider.NameClaim;
        // Entra's multi-tenant endpoints name their issuer with {tenantid} in it: the token's
        // tenant fills it in, and must be one the provider allows (AU7).
        if (provider.Vendor == IdentityProviderVendor.Entra && IdentityProviderService.IsEntraMultiTenant(provider.Issuer))
        {
            var allowed = IdentityProviderService.Words(provider.AllowedTenants);
            var configured = provider.Issuer;
            validation.IssuerValidator = (issuer, token, _) => EntraIssuer(issuer, token, configured, allowed);
        }

        options.Events = new OpenIdConnectEvents
        {
            OnRedirectToIdentityProvider = IdentityProviderEvents.RedirectToProviderAsync,
            OnMessageReceived = IdentityProviderEvents.MessageReceivedAsync,
            OnTokenValidated = IdentityProviderEvents.TokenValidatedAsync,
            OnTicketReceived = IdentityProviderEvents.TicketReceivedAsync,
            OnRemoteFailure = IdentityProviderEvents.RemoteFailureAsync
        };
    }
}

/// <summary>
/// What Gears does at each step of an identity provider's sign-in: it asks with Gears' public
/// address, refuses a replayed answer, and, once the handler has checked the token, signs in (or
/// links) the user by Gears' own rules (<see cref="ExternalSignIn"/>), logging every refusal with
/// its reason.
/// </summary>
internal static class IdentityProviderEvents
{
    /// <summary>The property holding the id of the signed-in user who asked to link the provider.</summary>
    public const string LinkItem = "gears:link";

    /// <summary>The claim holding the identity provider's id, in a session's ticket.</summary>
    public const string ProviderClaim = "gears:provider";

    /// <summary>The claim holding the user's subject at the identity provider.</summary>
    public const string ProviderSubjectClaim = "gears:provider-sub";

    /// <summary>The claim holding the identity provider's session id (<c>sid</c>).</summary>
    public const string ProviderSessionClaim = "gears:provider-sid";

    /// <summary>
    /// The claim carrying the sign-in's ID token to the ticket store, which keeps it protected
    /// on the session and takes it out of the ticket (AU5).
    /// </summary>
    public const string ProviderIdTokenClaim = "gears:provider-id-token";

    private const string IdTokenItem = "gears:id-token";
    private const string SessionIdItem = "gears:sid";

    public static async Task RedirectToProviderAsync(RedirectContext context)
    {
        var services = context.HttpContext.RequestServices;
        // Behind a proxy, the address the provider sends people back to is Gears' public one.
        if (services.GetRequiredService<IOptions<GearsServerOptions>>().Value.PublicUrl is { Length: > 0 } publicUrl)
            context.ProtocolMessage.RedirectUri = publicUrl.TrimEnd('/') + context.Options.CallbackPath;
        if (IdentityProviderSchemes.ProviderOf(context.Scheme.Name, services)?.AcrValues is { Length: > 0 } acr)
            context.ProtocolMessage.AcrValues = acr;
        // form_post where the provider offers it; otherwise the code comes back in the query.
        if (context.Options.ConfigurationManager is { } manager)
        {
            var configuration = await manager.GetConfigurationAsync(context.HttpContext.RequestAborted);
            if (configuration.ResponseModesSupported.Count > 0 && !configuration.ResponseModesSupported.Contains(OpenIdConnectResponseMode.FormPost))
                context.ProtocolMessage.ResponseMode = null;
        }
    }

    /// <summary>
    /// An answer's state is accepted once: a second use is a replay. Read from the request, as the
    /// handler has already swapped the message's state for the properties it protected.
    /// </summary>
    public static Task MessageReceivedAsync(MessageReceivedContext context)
    {
        var request = context.HttpContext.Request;
        var state = request.HasFormContentType ? request.Form["state"].ToString() : request.Query["state"].ToString();
        if (state.Length > 0 && !context.HttpContext.RequestServices.GetRequiredService<SsoStateCache>().FirstUse(state))
            context.Fail("State: this sign-in answer was used before (a replay).");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Refuses an ID token that isn't signed. The handler checks a signature that's there, but in
    /// the code flow it accepts a token with none (<c>alg: none</c>) from the token endpoint,
    /// trusting TLS, as OpenID Connect allows; Gears always wants the signature.
    /// </summary>
    public static Task TokenValidatedAsync(TokenValidatedContext context)
    {
        var token = context.SecurityToken;
        if (token is null || string.IsNullOrEmpty(token.RawSignature) || !ConfigureIdentityProvider.Algorithms.Contains(token.Header.Alg))
        {
            context.Fail($"Signature: the ID token isn't signed with an accepted algorithm (alg: {token?.Header.Alg ?? "unknown"}).");
            return Task.CompletedTask;
        }
        // For logout (AU5): the token itself, as the hint when signing out at the provider, and
        // its session id, which the provider's logout names. Read from the token, as the user
        // info doesn't carry the sid.
        if (context.Properties is { } properties)
        {
            if ((context.TokenEndpointResponse?.IdToken ?? context.ProtocolMessage?.IdToken) is { Length: > 0 } idToken)
                properties.Items[IdTokenItem] = idToken;
            if (token.Claims.FirstOrDefault(c => c.Type == "sid")?.Value is { Length: > 0 } sid)
                properties.Items[SessionIdItem] = sid;
        }
        return EntraGroupsAsync(context, token);
    }

    /// <summary>
    /// Past 200 groups (or 150 in some tokens), Entra leaves the groups out of the token and names
    /// Graph instead (<c>_claim_names</c>). Gears reads them from Graph then, with the access token,
    /// which needs <c>GroupMember.Read.All</c>. If that fails and the provider has mappings, the
    /// sign-in is refused: without the groups, the mappings would take away what they gave.
    /// </summary>
    private static async Task EntraGroupsAsync(TokenValidatedContext context, System.IdentityModel.Tokens.Jwt.JwtSecurityToken token)
    {
        var services = context.HttpContext.RequestServices;
        if (IdentityProviderSchemes.ProviderOf(context.Scheme.Name, services) is not { Vendor: IdentityProviderVendor.Entra } provider
            || token.Claims.FirstOrDefault(c => c.Type == "_claim_names")?.Value is not { } names
            || !names.Contains("\"groups\"", StringComparison.Ordinal)
            || context.Principal?.Identity is not ClaimsIdentity identity)
            return;
        var graph = services.GetRequiredService<IOptionsMonitor<SignInOptions>>().CurrentValue.GraphUrl.TrimEnd('/');
        var groups = new List<string>();
        string? problem = null;
        if (context.TokenEndpointResponse?.AccessToken is not { Length: > 0 } accessToken)
            problem = "there's no access token to read Graph with";
        else
        {
            var http = services.GetRequiredService<IHttpClientFactory>().CreateClient(IdentityProviderSchemes.HttpClientName);
            string? next = $"{graph}/v1.0/me/transitiveMemberOf/microsoft.graph.group?$select=id&$top=999";
            for (var page = 0; next is not null && page < 50; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, next);
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
                using var response = await http.SendAsync(request, context.HttpContext.RequestAborted);
                if (!response.IsSuccessStatusCode)
                {
                    problem = $"Graph answered {(int)response.StatusCode} (the app needs GroupMember.Read.All, with admin consent)";
                    break;
                }
                using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(context.HttpContext.RequestAborted));
                foreach (var group in body.RootElement.GetProperty("value").EnumerateArray())
                    if (group.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value)
                        groups.Add(value);
                next = body.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
            }
        }
        if (problem is null)
        {
            foreach (var group in groups.Distinct(StringComparer.Ordinal))
                identity.AddClaim(new Claim(provider.GroupsClaim, group));
            return;
        }
        if (services.GetRequiredService<GroupMappingService>().AnyFor(provider.Id))
            context.Fail($"Groups: Entra left the groups out of the token (too many), and {problem}. Give the app GroupMember.Read.All, or have Entra send only the groups assigned to the application.");
    }

    public static async Task TicketReceivedAsync(TicketReceivedContext context)
    {
        context.HandleResponse();
        var http = context.HttpContext;
        var linking = context.Properties?.Items.TryGetValue(LinkItem, out var linkUser) == true ? linkUser : null;
        if (IdentityProviderSchemes.ProviderOf(context.Scheme.Name, http.RequestServices) is not { } provider || context.Principal is not { } principal)
        {
            Fail(http, null, linking is not null, "The identity provider was removed during the sign-in.");
            return;
        }
        List<Claim> claims = [];
        string? Item(string name) => context.Properties?.Items.TryGetValue(name, out var value) == true ? value : null;
        if ((Item(SessionIdItem) ?? principal.FindFirstValue("sid")) is { Length: > 0 } sid)
            claims.Add(new(ProviderSessionClaim, sid));
        if (Item(IdTokenItem) is { Length: > 0 } idToken)
            claims.Add(new(ProviderIdTokenClaim, idToken));
        // The handler moves the properties' redirect address to ReturnUri before this event.
        await CompleteAsync(http, provider, IdentityOf(provider, principal), linking, context.ReturnUri, claims);
    }

    /// <summary>
    /// The end of a sign-in through any provider, once its answer is checked: links the provider
    /// to the user who asked, or signs the user in by Gears' rules (<see cref="ExternalSignIn"/>),
    /// logging a refusal with its reason, and sends the browser on.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="provider">The provider.</param>
    /// <param name="identity">Who the provider says it is.</param>
    /// <param name="linking">The id of the signed-in user who asked to link the provider, or <see langword="null"/> for a sign-in.</param>
    /// <param name="returnUri">Where to go after signing in.</param>
    /// <param name="sessionClaims">More claims for the session, for the provider's logout.</param>
    public static async Task CompleteAsync(HttpContext http, IdentityProvider provider, ExternalIdentity identity, string? linking, string? returnUri,
        IEnumerable<Claim> sessionClaims)
    {
        var services = http.RequestServices;
        var log = services.GetRequiredService<SignInLog>();
        var providerId = provider.Id.ToString();
        var people = services.GetRequiredService<ExternalSignIn>();

        if (linking is not null)
        {
            var linked = Key.TryParse(linking, out var userId)
                ? people.Link(provider, identity, userId)
                : new ExternalSignInResult(null, SignInOutcome.NotLinked, "The link request named no user.");
            log.Record(linked.User, identity.Email, "sso", linked.Outcome, http.ClientIp(), http.UserAgent(), providerId, linked.Detail);
            http.Response.Redirect($"/account?link={linked.Outcome}&provider={Uri.EscapeDataString(provider.Slug)}");
            return;
        }

        var result = people.SignIn(provider, identity);
        if (!result.Succeeded)
        {
            log.Record(result.User, identity.Email, "sso", result.Outcome, http.ClientIp(), http.UserAgent(), providerId, result.Detail);
            http.Response.Redirect($"/login?sso={result.Outcome}&provider={Uri.EscapeDataString(provider.Slug)}");
            return;
        }
        List<Claim> claims = [new(ProviderClaim, providerId), new(ProviderSubjectClaim, identity.Subject), .. sessionClaims];
        await GearsAuth.SignInAsync(http, result.User!, "sso", claims, providerId, result.Detail);
        http.Response.Redirect(LocalPath(returnUri) ?? "/projects");
    }

    /// <summary>Logs a sign-in (or link) that failed a check, and sends the browser back with it.</summary>
    public static void Fail(HttpContext http, IdentityProvider? provider, bool linking, string detail)
    {
        http.RequestServices.GetRequiredService<SignInLog>().Record(null, null, "sso", SignInOutcome.SsoFailed, http.ClientIp(), http.UserAgent(),
            provider?.Id.ToString(), detail);
        var slug = provider is null ? string.Empty : "&provider=" + Uri.EscapeDataString(provider.Slug);
        http.Response.Redirect((linking ? "/account?link=SsoFailed" : "/login?sso=SsoFailed") + slug);
    }

    public static Task RemoteFailureAsync(RemoteFailureContext context)
    {
        context.HandleResponse();
        var http = context.HttpContext;
        Fail(http, IdentityProviderSchemes.ProviderOf(context.Scheme.Name, http.RequestServices), context.Properties?.Items.ContainsKey(LinkItem) == true,
            Describe(context.Failure));
        return Task.CompletedTask;
    }

    /// <summary>Who the checked token says the user is.</summary>
    public static ExternalIdentity IdentityOf(IdentityProvider provider, ClaimsPrincipal principal)
    {
        var subject = principal.FindFirst("sub");
        var issuer = principal.FindFirstValue("iss") ?? subject?.Issuer ?? provider.Issuer;
        var verified = principal.FindFirstValue("email_verified");
        bool? emailVerified = bool.TryParse(verified, out var isVerified) ? isVerified : null;
        var id = subject?.Value ?? string.Empty;
        if (provider.Vendor == IdentityProviderVendor.Entra)
        {
            // Entra's sub differs per app; the object id is the user's across the tenant (and
            // the issuer names the tenant). Entra says an email's domain is the tenant's own with
            // xms_edov, as it has no email_verified.
            if (principal.FindFirstValue("oid") is { Length: > 0 } oid)
                id = oid;
            if (emailVerified is null && bool.TryParse(principal.FindFirstValue("xms_edov"), out var domainVerified))
                emailVerified = domainVerified ? true : null;
        }
        return new ExternalIdentity(
            issuer,
            id,
            principal.FindFirstValue(provider.EmailClaim),
            emailVerified,
            principal.FindFirstValue(provider.NameClaim),
            [.. principal.FindAll("amr").Select(c => c.Value.ToLowerInvariant())],
            // Exact values, case and all: an id where the provider has ids (AU4).
            [.. principal.FindAll(provider.GroupsClaim).Select(c => c.Value).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal)],
            principal.FindFirstValue("hd"));
    }

    /// <summary>A path on this site to go to after signing in, or <see langword="null"/> for anything else.</summary>
    public static string? LocalPath(string? path)
        => path is { Length: > 0 } && path[0] == '/' && !path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith("/\\", StringComparison.Ordinal)
            ? path
            : null;

    /// <summary>Which check failed, then the handler's own message.</summary>
    public static string Describe(Exception? failure)
    {
        var messages = new List<string>();
        for (var e = failure; e is not null && messages.Count < 3; e = e.InnerException)
            messages.Add(e.Message);
        var text = string.Join(" ", messages);
        string? check = null;
        foreach (var (codes, name) in Checks)
            if (codes.Any(text.Contains))
            {
                check = name;
                break;
            }
        return check is null || text.StartsWith(check + ":", StringComparison.Ordinal) ? text : $"{check}: {text}";
    }

    private static readonly (string[] Codes, string Name)[] Checks =
    [
        (["IDX10214", "IDX10208", "IDX10231"], "Audience"),
        (["IDX10205", "IDX10204", "IDX10211", "IDX10260"], "Issuer"),
        (["IDX10223", "IDX10222", "IDX10225", "IDX10230"], "Lifetime"),
        (["IDX21323", "IDX21321", "IDX21322", "IDX21324", "IDX21325", "IDX21326", "IDX21327", "IDX21328", "IDX21329", "IDX21349", "IDX21350"], "Nonce"),
        (["IDX10504", "IDX10503", "IDX10511", "IDX10500", "IDX10501", "IDX10508", "IDX14100", "IDX10517", "IDX10520", "IDX10696", "IDX10697", "IDX14102"], "Signature"),
        (["Correlation failed", "oauth state was missing or invalid"], "State"),
        (["access_denied"], "Denied at the identity provider"),
        (["IDX20803", "IDX20804", "IDX20807"], "Discovery")
    ];
}

/// <summary>
/// The <c>state</c> values of identity providers' answers already used, so a captured answer
/// can't be posted again. Kept past the handler's 15-minute limit on a sign-in, after which the
/// state is refused anyway.
/// </summary>
public sealed class SsoStateCache(TimeProvider clock)
{
    private static readonly TimeSpan Keep = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _used = new(StringComparer.Ordinal);

    /// <summary>Whether this is the first use of <paramref name="state"/>; remembers it either way.</summary>
    public bool FirstUse(string state)
    {
        var now = clock.GetUtcNow();
        if (_used.Count > 256)
            foreach (var (key, at) in _used)
                if (now - at > Keep)
                    _used.TryRemove(key, out _);
        return _used.TryAdd(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state))), now);
    }
}
