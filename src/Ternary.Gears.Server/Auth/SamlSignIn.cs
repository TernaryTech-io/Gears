using System.Collections.Specialized;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.ServiceModel.Security;
using System.Text;
using System.Text.Json;
using System.Xml;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using ITfoxtec.Identity.Saml2.Schemas.Metadata;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;
using Ternary.Gears.Records;
using Ternary.Gears.Users;
using SamlHttpRequest = ITfoxtec.Identity.Saml2.Http.HttpRequest;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Sign-in with SAML 2.0 identity providers (Authentication plan, AU6), as the service provider:
/// a signed <c>AuthnRequest</c> by HTTP-Redirect, the answer by HTTP-POST to the assertion consumer
/// service, Gears' metadata, and single logout. Checks on top of the library's (signature against
/// the provider's pinned certificates, issuer, audience, conditions' times): exactly one assertion,
/// signatures only on the response or the assertion, a signature required, the destination and
/// the bearer confirmation's recipient, <c>InResponseTo</c> against the request this browser sent,
/// and each request and assertion used once.
/// </summary>
public static class SamlSignIn
{
    /// <summary>The start of the cookie's name that ties an answer to the browser that asked.</summary>
    public const string CookiePrefix = "gears.saml.";

    private const string Purpose = "Ternary.Gears.SamlRequest";
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(10);
    private const string Protocol = "urn:oasis:names:tc:SAML:2.0:protocol";
    private const string Assertion = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string DSig = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>The signature algorithms accepted: SHA-256 and up, never SHA-1.</summary>
    public static readonly string[] Algorithms =
    [
        Saml2SecurityAlgorithms.RsaSha256Signature, Saml2SecurityAlgorithms.RsaSha384Signature, Saml2SecurityAlgorithms.RsaSha512Signature,
        Saml2SecurityAlgorithms.RsaPssSha256Signature,
        Saml2SecurityAlgorithms.EcdsaSha256Signature, Saml2SecurityAlgorithms.EcdsaSha384Signature, Saml2SecurityAlgorithms.EcdsaSha512Signature
    ];

    public static string AcsPath(string slug) => $"/api/auth/sso/{slug}/acs";
    public static string MetadataPath(string slug) => $"/api/auth/sso/{slug}/metadata";
    public static string SloPath(string slug) => $"/api/auth/sso/{slug}/slo";

    /// <summary>What the tracking cookie holds: the request's id, and what to do with the answer.</summary>
    private sealed record Pending(string RequestId, string Provider, string? Next, string? Link);

    /// <summary>What a SAML session keeps for its single logout: the NameID, as the provider sent it.</summary>
    private sealed record LogoutHint(string NameId, string? Format, string? NameQualifier, string? SpNameQualifier);

    /// <summary>The library's settings for a provider: Gears' key pair, the provider's pinned certificates, and the strict checks.</summary>
    public static Saml2Configuration ConfigurationOf(IdentityProvider provider, HttpContext context)
    {
        var providers = context.RequestServices.GetRequiredService<IdentityProviderService>();
        var pkcs12 = providers.SamlSpCertificateOf(provider) ?? throw new GearsException(GearsError.Conflict, $"{provider.Name} has no certificate of Gears' own. Save it again.");
        var own = X509CertificateLoader.LoadPkcs12(pkcs12, null, X509KeyStorageFlags.EphemeralKeySet);
        var configuration = new Saml2Configuration
        {
            Issuer = provider.ClientId,
            SingleSignOnDestination = new Uri(provider.SamlSsoUrl!),
            SingleLogoutDestination = provider.SamlSloUrl is { Length: > 0 } slo ? new Uri(slo) : null,
            SignatureAlgorithm = Saml2SecurityAlgorithms.RsaSha256Signature,
            SigningCertificate = own,
            DecryptionCertificate = own,
            SignAuthnRequest = true,
            AllowedIssuer = provider.Issuer,
            // Only the provider's own certificates, as Settings › Sign-in has them: no chains, no
            // certificate from the message itself.
            CertificateValidationMode = X509CertificateValidationMode.None,
            RevocationMode = X509RevocationMode.NoCheck,
            AudienceRestricted = true,
            // Gears keeps its own replay cache, for requests and assertions.
            DetectReplayedTokens = false
        };
        configuration.AllowedAudienceUris.Add(provider.ClientId);
        configuration.SignatureValidationCertificates.AddRange(IdentityProviderService.SamlCertificatesOf(provider));
        configuration.SignatureValidationAlgorithms.AddRange(Algorithms);
        return configuration;
    }

    private static bool Secure(HttpContext context) => context.Request.IsHttps || IdentityProviderSchemes.PublicBase(context).StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static CookieOptions CookieOptions(HttpContext context, IdentityProvider provider)
    {
        // The answer comes back as a cross-site POST, which carries only a SameSite=None cookie,
        // and browsers take that only when it's Secure. Over plain http (development), Lax.
        var secure = Secure(context);
        return new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = secure ? SameSiteMode.None : SameSiteMode.Lax,
            Path = $"/api/auth/sso/{provider.Slug}",
            MaxAge = RequestLifetime,
            IsEssential = true
        };
    }

    /// <summary>Sends the browser to the provider with a signed request, and remembers the request in a cookie.</summary>
    public static IResult Start(HttpContext context, IdentityProvider provider, string next, string? linkUserId)
    {
        var configuration = ConfigurationOf(provider, context);
        var request = new Saml2AuthnRequest(configuration)
        {
            AssertionConsumerServiceUrl = new Uri(IdentityProviderSchemes.PublicBase(context) + AcsPath(provider.Slug)),
            ProtocolBinding = ProtocolBindings.HttpPost,
            NameIdPolicy = new NameIdPolicy
            {
                AllowCreate = true,
                Format = provider.SubjectAttribute is null ? NameIdentifierFormats.Persistent.OriginalString : null
            }
        };
        var binding = new Saml2RedirectBinding();
        binding.Bind(request);
        var pending = new Pending(request.IdAsString, provider.Id.ToString(), next, linkUserId);
        var protector = context.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose).ToTimeLimitedDataProtector();
        context.Response.Cookies.Append(CookiePrefix + provider.Slug, protector.Protect(JsonSerializer.Serialize(pending), RequestLifetime),
            CookieOptions(context, provider));
        return Results.Redirect(binding.RedirectLocation.OriginalString);
    }

    /// <summary>The assertion consumer service: checks the provider's answer and signs the user in.</summary>
    public static async Task AcsAsync(HttpContext context, IdentityProvider provider)
    {
        var cookieName = CookiePrefix + provider.Slug;
        var cookie = context.Request.Cookies[cookieName];
        context.Response.Cookies.Delete(cookieName, CookieOptions(context, provider));
        Pending? pending = null;
        try
        {
            if (cookie is not null)
                pending = JsonSerializer.Deserialize<Pending>(context.RequestServices.GetRequiredService<IDataProtectionProvider>()
                    .CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(cookie));
        }
        catch (CryptographicException)
        {
            pending = null;
        }
        var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync(context.RequestAborted) : null;
        var linking = pending?.Link is not null;
        if (pending is null || pending.Provider != provider.Id.ToString())
        {
            // Sign-in started by the provider (IdP-initiated) isn't taken: anyone could post an
            // answer for their own account into someone else's browser.
            IdentityProviderEvents.Fail(context, provider, false,
                "State: this browser didn't start a sign-in with the provider in the last 10 minutes (sign-in started at the provider isn't accepted).");
            return;
        }
        var problem = Check(context, provider, pending, form, out var identity, out var claims);
        if (problem is not null)
        {
            IdentityProviderEvents.Fail(context, provider, linking, problem);
            return;
        }
        await IdentityProviderEvents.CompleteAsync(context, provider, identity!, pending.Link, pending.Next, claims!);
    }

    private static string? Check(HttpContext context, IdentityProvider provider, Pending pending, IFormCollection? form,
        out ExternalIdentity? identity, out List<Claim>? claims)
    {
        identity = null;
        claims = null;
        var encoded = form?["SAMLResponse"].ToString();
        if (string.IsNullOrEmpty(encoded))
            return "The answer has no SAMLResponse.";
        string xml;
        try
        {
            xml = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            return "The SAMLResponse isn't base64.";
        }
        if (Structure(xml) is { } badShape)
            return badShape;

        var configuration = ConfigurationOf(provider, context);
        var response = new Saml2AuthnResponse(configuration);
        var binding = new Saml2PostBinding();
        var request = GenericRequest(context, form!);
        try
        {
            binding.ReadSamlResponse(request, response);
            if (response.Status != Saml2StatusCodes.Success)
                return $"Denied at the identity provider: it answered {response.Status}{(string.IsNullOrEmpty(response.StatusMessage) ? "" : $" ({response.StatusMessage})")}.";
            binding.Unbind(request, response);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Describe(e);
        }

        var acs = IdentityProviderSchemes.PublicBase(context) + AcsPath(provider.Slug);
        var token = response.Saml2SecurityToken;
        var assertion = token?.Assertion;
        if (assertion is null)
            return "The answer has no assertion.";
        // A signature the library checked: on the response (covering the assertion), or on the
        // assertion. An answer signed nowhere is refused.
        if (!RootSigned(xml) && assertion.Signature is null)
            return "Signature: neither the response nor its assertion is signed.";
        if (response.InResponseToAsString != pending.RequestId)
            return "InResponseTo: the answer isn't to the request this browser sent.";
        if (response.Destination is null || !SameAddress(response.Destination.OriginalString, acs))
            return $"Destination: the answer is for {response.Destination?.OriginalString ?? "no address"}, not {acs}.";
        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var bearer = assertion.Subject?.SubjectConfirmations.FirstOrDefault(c => c.Method?.OriginalString == "urn:oasis:names:tc:SAML:2.0:cm:bearer");
        var data = bearer?.SubjectConfirmationData;
        if (data is null)
            return "Subject: the assertion has no bearer confirmation.";
        if (data.Recipient is null || !SameAddress(data.Recipient.OriginalString, acs))
            return $"Recipient: the assertion is for {data.Recipient?.OriginalString ?? "no address"}, not {acs}.";
        if (data.InResponseTo?.Value is { } confirmed && confirmed != pending.RequestId)
            return "InResponseTo: the assertion isn't to the request this browser sent.";
        if (data.NotOnOrAfter is not { } until || until.ToUniversalTime() <= now - TimeSpan.FromMinutes(2))
            return "Lifetime: the assertion's confirmation has expired, or has no end.";
        var cache = context.RequestServices.GetRequiredService<SsoStateCache>();
        if (!cache.FirstUse($"saml-request\n{pending.RequestId}") || !cache.FirstUse($"saml-assertion\n{provider.Issuer}\n{assertion.Id.Value}"))
            return "Replay: this answer was used before.";

        // Who it is: the configured attribute, or a persistent NameID. Never an email: emails change hands.
        var nameId = assertion.Subject?.NameId;
        var attributes = response.ClaimsIdentity?.Claims.ToList() ?? [];
        string? subject;
        if (provider.SubjectAttribute is { } attribute)
        {
            subject = attributes.FirstOrDefault(c => c.Type == attribute)?.Value;
            if (string.IsNullOrEmpty(subject))
                return $"Subject: the assertion has no {attribute} attribute.";
        }
        else
        {
            var format = nameId?.Format?.OriginalString;
            if (nameId is null || string.IsNullOrEmpty(nameId.Value))
                return "Subject: the assertion has no NameID.";
            if (format is not null && format != NameIdentifierFormats.Persistent.OriginalString && format != NameIdentifierFormats.Unspecified.OriginalString)
                return $"Subject: the NameID's format is {format}. Gears needs a persistent NameID, or a subject attribute set for the provider.";
            subject = nameId.Value;
        }
        string? First(string type) => attributes.FirstOrDefault(c => c.Type == type)?.Value is { Length: > 0 } value ? value : null;
        identity = new ExternalIdentity(
            provider.Issuer, subject, First(provider.EmailClaim), provider.TrustEmails ? true : null, First(provider.NameClaim), [],
            [.. attributes.Where(c => c.Type == provider.GroupsClaim).Select(c => c.Value).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal)]);

        claims = [];
        var sessionIndex = assertion.Statements.OfType<Saml2AuthenticationStatement>().Select(s => s.SessionIndex).FirstOrDefault(s => !string.IsNullOrEmpty(s));
        if (sessionIndex is not null)
            claims.Add(new Claim(IdentityProviderEvents.ProviderSessionClaim, sessionIndex));
        if (nameId is { Value.Length: > 0 })
            claims.Add(new Claim(IdentityProviderEvents.ProviderIdTokenClaim,
                JsonSerializer.Serialize(new LogoutHint(nameId.Value, nameId.Format?.OriginalString, nameId.NameQualifier, nameId.SPNameQualifier))));
        return null;
    }

    /// <summary>
    /// The shape every answer must have, against signature wrapping: one Response at the root,
    /// exactly one assertion (plain or encrypted), and signatures only on the response or that
    /// assertion, each naming the element it's on.
    /// </summary>
    internal static string? Structure(string xml)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
        }
        catch (XmlException e)
        {
            return $"The SAMLResponse isn't XML a provider would send: {e.Message}";
        }
        var root = document.DocumentElement;
        if (root is null || root.LocalName != "Response" || root.NamespaceURI != Protocol)
            return "The SAMLResponse isn't a SAML Response.";
        // A refusal carries no assertion; the status is reported as it is.
        var status = root.GetElementsByTagName("StatusCode", Protocol).OfType<XmlElement>().FirstOrDefault()?.GetAttribute("Value");
        if (status != "urn:oasis:names:tc:SAML:2.0:status:Success")
            return null;
        var assertions = document.GetElementsByTagName("Assertion", Assertion).Count + document.GetElementsByTagName("EncryptedAssertion", Assertion).Count;
        if (assertions != 1)
            return $"Signature: the answer holds {assertions} assertions, not one (a sign of signature wrapping).";
        foreach (XmlElement signature in document.GetElementsByTagName("Signature", DSig))
        {
            if (signature.ParentNode is not XmlElement parent
                || !(parent == root || (parent.LocalName == "Assertion" && parent.NamespaceURI == Assertion && parent.ParentNode == root)))
                return "Signature: a signature is somewhere other than on the response or its assertion (a sign of signature wrapping).";
            var references = signature.GetElementsByTagName("Reference", DSig);
            var id = parent.GetAttribute("ID");
            if (references.Count != 1 || references[0] is not XmlElement reference || reference.GetAttribute("URI") != "#" + id || id.Length == 0)
                return "Signature: a signature doesn't name the element it's on (a sign of signature wrapping).";
        }
        return null;
    }

    private static bool RootSigned(string xml)
    {
        var document = new XmlDocument { XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        document.Load(reader);
        return document.DocumentElement!.ChildNodes.OfType<XmlElement>().Any(e => e.LocalName == "Signature" && e.NamespaceURI == DSig);
    }

    private static bool SameAddress(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.Ordinal);

    /// <summary>The request as the library reads it.</summary>
    private static SamlHttpRequest GenericRequest(HttpContext context, IFormCollection? form)
    {
        var query = new NameValueCollection();
        foreach (var (key, value) in context.Request.Query)
            query.Add(key, value.ToString());
        var fields = new NameValueCollection();
        if (form is not null)
            foreach (var (key, value) in form)
                fields.Add(key, value.ToString());
        return new SamlHttpRequest { Method = context.Request.Method, QueryString = context.Request.QueryString.Value ?? string.Empty, Query = query, Form = fields };
    }

    /// <summary>Which check failed, from the library's exception.</summary>
    private static string Describe(Exception e)
    {
        var text = e.InnerException is null ? e.Message : $"{e.Message} {e.InnerException.Message}";
        string check = e switch
        {
            ITfoxtec.Identity.Saml2.Cryptography.InvalidSignatureException => "Signature",
            SecurityTokenInvalidAudienceException => "Audience",
            SecurityTokenInvalidIssuerException => "Issuer",
            SecurityTokenExpiredException or SecurityTokenNotYetValidException or SecurityTokenInvalidLifetimeException => "Lifetime",
            _ when text.Contains("signature", StringComparison.OrdinalIgnoreCase) || text.Contains("certificate", StringComparison.OrdinalIgnoreCase) => "Signature",
            _ when text.Contains("audience", StringComparison.OrdinalIgnoreCase) => "Audience",
            _ when text.Contains("issuer", StringComparison.OrdinalIgnoreCase) => "Issuer",
            _ when text.Contains("NotOnOrAfter", StringComparison.OrdinalIgnoreCase) || text.Contains("expired", StringComparison.OrdinalIgnoreCase)
                || text.Contains("lifetime", StringComparison.OrdinalIgnoreCase) || text.Contains("NotBefore", StringComparison.OrdinalIgnoreCase) => "Lifetime",
            _ => "SAML"
        };
        return $"{check}: {text}";
    }

    /// <summary>Gears' metadata for the provider: its entity id, certificate, assertion consumer service and (when on) single logout.</summary>
    public static string Metadata(HttpContext context, IdentityProvider provider)
    {
        var configuration = ConfigurationOf(provider, context);
        var publicBase = IdentityProviderSchemes.PublicBase(context);
        var own = configuration.SigningCertificate;
        var descriptor = new SPSsoDescriptor
        {
            AuthnRequestsSigned = true,
            WantAssertionsSigned = true,
            SigningCertificates = [own],
            EncryptionCertificates = [own],
            AssertionConsumerServices = [new AssertionConsumerService { Binding = ProtocolBindings.HttpPost, Location = new Uri(publicBase + AcsPath(provider.Slug)), IsDefault = true }],
            NameIDFormats = provider.SubjectAttribute is null ? [NameIdentifierFormats.Persistent] : [NameIdentifierFormats.Persistent, NameIdentifierFormats.Unspecified]
        };
        if (provider.SignOutAtProvider)
            descriptor.SingleLogoutServices = [new SingleLogoutService { Binding = ProtocolBindings.HttpRedirect, Location = new Uri(publicBase + SloPath(provider.Slug)) }];
        var entity = new EntityDescriptor(configuration, signMetadata: false) { SPSsoDescriptor = descriptor };
        return new Saml2Metadata(entity).CreateMetadata().ToXml();
    }

    /// <summary>The provider's single logout with a <c>LogoutRequest</c> for the session's NameID, or <see langword="null"/>.</summary>
    public static string? SignOutAddress(HttpContext context, IdentityProvider provider, GearsSession session)
    {
        if (!provider.SignOutAtProvider || string.IsNullOrEmpty(provider.SamlSloUrl)
            || context.RequestServices.GetRequiredService<GearsTicketStore>().IdTokenOf(session) is not { } stored)
            return null;
        LogoutHint? hint;
        try
        {
            hint = JsonSerializer.Deserialize<LogoutHint>(stored);
        }
        catch (JsonException)
        {
            return null;
        }
        if (hint is null)
            return null;
        var configuration = ConfigurationOf(provider, context);
        var request = new Saml2LogoutRequest(configuration)
        {
            NameId = new Saml2NameIdentifier(hint.NameId, hint.Format is null ? null : new Uri(hint.Format))
            {
                NameQualifier = hint.NameQualifier,
                SPNameQualifier = hint.SpNameQualifier
            },
            SessionIndex = session.ProviderSessionId,
            Destination = new Uri(provider.SamlSloUrl)
        };
        var binding = new Saml2RedirectBinding();
        binding.Bind(request);
        return binding.RedirectLocation.OriginalString;
    }

    /// <summary>
    /// Single logout at Gears: the provider's answer to Gears' <c>LogoutRequest</c> (back to the
    /// sign-in page), or the provider's own <c>LogoutRequest</c>, which, signed, ends the sessions
    /// it names and is answered. Best effort, and only with single logout on.
    /// </summary>
    public static async Task<IResult> SingleLogoutAsync(HttpContext context, IdentityProvider provider)
    {
        var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync(context.RequestAborted) : null;
        var request = GenericRequest(context, form);
        Saml2Binding binding = HttpMethods.IsPost(context.Request.Method) ? new Saml2PostBinding() : new Saml2RedirectBinding();
        var configuration = ConfigurationOf(provider, context);
        var logger = context.RequestServices.GetRequiredService<ILogger<IdentityProviderSchemes>>();
        if (binding.IsResponse(request))
        {
            // Gears' session ended before it went to the provider: whatever the answer, back to sign in.
            try
            {
                binding.Unbind(request, new Saml2LogoutResponse(configuration));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogInformation("{Provider}'s answer to Gears' logout wasn't accepted: {Problem}", provider.Name, e.Message);
            }
            return Results.Redirect(IdentityProviderSchemes.PostLogoutPath);
        }
        if (!provider.SignOutAtProvider || !binding.IsRequest(request) || string.IsNullOrEmpty(provider.SamlSloUrl))
            return Results.NotFound();
        // Signed, always: the library checks a signature that's there.
        var signed = binding is Saml2RedirectBinding ? request.Query["Signature"] is { Length: > 0 } : form?["SAMLRequest"].ToString() is { Length: > 0 } posted
            && Encoding.UTF8.GetString(Convert.FromBase64String(posted)).Contains("Signature", StringComparison.Ordinal);
        var logout = new Saml2LogoutRequest(configuration);
        try
        {
            if (!signed)
                throw new ITfoxtec.Identity.Saml2.Cryptography.InvalidSignatureException("The logout request isn't signed.");
            binding.Unbind(request, logout);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("A single logout from {Provider} was refused: {Problem}", provider.Name, e.Message);
            return Results.BadRequest();
        }
        // The sessions of its SessionIndex; with none, the NameID's, when the NameID is the subject.
        var subject = provider.SubjectAttribute is null ? logout.NameId?.Value : null;
        if (!string.IsNullOrEmpty(logout.SessionIndex) || !string.IsNullOrEmpty(subject))
        {
            ProviderLogout.End(provider, new LogoutRequest(logout.SessionIndex, string.IsNullOrEmpty(logout.SessionIndex) ? subject : null), "Single", context);
            if (context.CurrentSessionId() is { } current && context.RequestServices.GetRequiredService<SessionService>().Find(current) is null)
                await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(context, GearsAuth.Cookie);
        }
        var answer = new Saml2LogoutResponse(configuration)
        {
            InResponseTo = logout.Id,
            Status = Saml2StatusCodes.Success,
            Destination = new Uri(provider.SamlSloUrl)
        };
        var reply = new Saml2RedirectBinding { RelayState = binding.RelayState };
        reply.Bind(answer);
        return Results.Redirect(reply.RedirectLocation.OriginalString);
    }
}
