using System.Collections.Specialized;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using ITfoxtec.Identity.Saml2.Schemas.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;
using SamlHttpRequest = ITfoxtec.Identity.Saml2.Http.HttpRequest;

namespace Ternary.Gears.Server.Tests;

/// <summary>Who the fake SAML provider says signed in.</summary>
public sealed record FakeSamlUser(string NameId, string? Email, string? Name = null, string[]? Groups = null, string? SessionIndex = "session-1",
    string NameIdFormat = "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent");

/// <summary>How the fake SAML provider spoils an answer, for the failure tests.</summary>
public sealed record FakeSamlTamper
{
    public bool Unsigned { get; init; }
    public bool OtherCertificate { get; init; }
    public bool Sha1 { get; init; }
    public string? Audience { get; init; }
    public string? Issuer { get; init; }
    public bool Expired { get; init; }
    public string? Recipient { get; init; }
    public string? Destination { get; init; }
    public string? InResponseTo { get; init; }
    public Saml2StatusCodes Status { get; init; } = Saml2StatusCodes.Success;

    /// <summary>What's signed.</summary>
    public Saml2AuthnResponseSignTypes Sign { get; init; } = Saml2AuthnResponseSignTypes.SignResponse;

    /// <summary>Encrypt the assertion for Gears' certificate.</summary>
    public bool Encrypt { get; init; }
}

/// <summary>A request Gears sent the provider, as the provider read it.</summary>
public sealed record FakeSamlRequest(string Id, string AssertionConsumerServiceUrl, string Issuer, bool Signed, string? NameIdFormat);

/// <summary>
/// A SAML 2.0 identity provider for tests, on a loopback port for its metadata. The test plays the
/// browser: it reads Gears' request from the redirect, then posts what this provider answers.
/// </summary>
public sealed class FakeSamlIdentityProvider : IAsyncDisposable
{
    private readonly WebApplication _app;

    public X509Certificate2 Certificate { get; } = NewCertificate("CN=Fake SAML IdP");
    private readonly X509Certificate2 _otherCertificate = NewCertificate("CN=Fake SAML IdP");

    /// <summary>Gears' certificate, from its metadata, once the test has read it.</summary>
    public X509Certificate2? GearsCertificate { get; set; }

    public string BaseUrl { get; private set; } = string.Empty;
    public string EntityId => BaseUrl + "/saml";
    public string SsoUrl => BaseUrl + "/sso";
    public string SloUrl => BaseUrl + "/slo";
    public string MetadataUrl => BaseUrl + "/metadata";

    private FakeSamlIdentityProvider(WebApplication app) => _app = app;

    public static async Task<FakeSamlIdentityProvider> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var idp = new FakeSamlIdentityProvider(app);
        app.MapGet("/metadata", () => Results.Content(idp.MetadataXml(), "application/samlmetadata+xml"));
        await app.StartAsync();
        idp.BaseUrl = app.Urls.First().TrimEnd('/');
        return idp;
    }

    private static X509Certificate2 NewCertificate(string subject)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private Saml2Configuration Configuration(FakeSamlTamper? tamper = null)
    {
        tamper ??= new();
        var configuration = new Saml2Configuration
        {
            Issuer = tamper.Issuer ?? EntityId,
            SingleSignOnDestination = new Uri(SsoUrl),
            SingleLogoutDestination = new Uri(SloUrl),
            SignatureAlgorithm = tamper.Sha1 ? Saml2SecurityAlgorithms.RsaSha1Signature : Saml2SecurityAlgorithms.RsaSha256Signature,
            SigningCertificate = tamper.Unsigned ? null : tamper.OtherCertificate ? _otherCertificate : Certificate,
            AuthnResponseSignType = tamper.Sign,
            EncryptionCertificate = tamper.Encrypt ? GearsCertificate : null,
            CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.None,
            RevocationMode = X509RevocationMode.NoCheck
        };
        if (GearsCertificate is not null)
            configuration.SignatureValidationCertificates.Add(GearsCertificate);
        return configuration;
    }

    /// <summary>The provider's metadata: its entity id, signing certificate, and single sign-on and logout by HTTP-Redirect.</summary>
    public string MetadataXml()
    {
        var entity = new EntityDescriptor(Configuration(), signMetadata: false)
        {
            IdPSsoDescriptor = new IdPSsoDescriptor
            {
                WantAuthnRequestsSigned = true,
                SigningCertificates = [Certificate],
                SingleSignOnServices = [new SingleSignOnService { Binding = ProtocolBindings.HttpRedirect, Location = new Uri(SsoUrl) }],
                SingleLogoutServices = [new SingleLogoutService { Binding = ProtocolBindings.HttpRedirect, Location = new Uri(SloUrl) }],
                NameIDFormats = [NameIdentifierFormats.Persistent]
            }
        };
        return new Saml2Metadata(entity).CreateMetadata().ToXml();
    }

    private static SamlHttpRequest FromUrl(Uri url)
    {
        var query = new NameValueCollection();
        foreach (var (key, value) in QueryHelpers.ParseQuery(url.Query))
            query.Add(key, value.ToString());
        return new SamlHttpRequest { Method = "GET", QueryString = url.Query, Query = query };
    }

    /// <summary>Reads the request Gears redirected to the provider, checking its signature with Gears' certificate when it's known.</summary>
    public FakeSamlRequest ReadRequest(Uri redirect)
    {
        var request = FromUrl(redirect);
        var authn = new Saml2AuthnRequest(Configuration());
        var binding = new Saml2RedirectBinding();
        if (GearsCertificate is not null)
            binding.Unbind(request, authn);
        else
            binding.ReadSamlRequest(request, authn);
        return new FakeSamlRequest(authn.IdAsString, authn.AssertionConsumerServiceUrl!.OriginalString, authn.Issuer, request.Query["Signature"] is not null,
            authn.NameIdPolicy?.Format);
    }

    /// <summary>The <c>SAMLResponse</c> the provider posts back, as base64.</summary>
    public string Response(FakeSamlRequest request, FakeSamlUser user, FakeSamlTamper? tamper = null)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(ResponseXml(request, user, tamper).OuterXml));

    /// <summary>The answer's XML, for the tests that rework it.</summary>
    public XmlDocument ResponseXml(FakeSamlRequest request, FakeSamlUser user, FakeSamlTamper? tamper = null)
    {
        tamper ??= new();
        var configuration = Configuration(tamper);
        List<Claim> attributes = [];
        if (user.Email is { } email)
            attributes.Add(new Claim("email", email));
        if (user.Name is { } name)
            attributes.Add(new Claim("name", name));
        foreach (var group in user.Groups ?? [])
            attributes.Add(new Claim("groups", group));
        var inResponseTo = new Saml2Id(tamper.InResponseTo ?? request.Id);
        var response = new Saml2AuthnResponse(configuration)
        {
            InResponseTo = inResponseTo,
            Status = tamper.Status,
            Destination = new Uri(tamper.Destination ?? request.AssertionConsumerServiceUrl),
            NameId = new Saml2NameIdentifier(user.NameId, new Uri(user.NameIdFormat)),
            SessionIndex = user.SessionIndex,
            ClaimsIdentity = new ClaimsIdentity(attributes)
        };
        if (tamper.Status == Saml2StatusCodes.Success)
        {
            var now = DateTime.UtcNow - (tamper.Expired ? TimeSpan.FromHours(2) : TimeSpan.Zero);
            var descriptor = new SecurityTokenDescriptor
            {
                Subject = response.ClaimsIdentity,
                Audience = tamper.Audience ?? request.Issuer,
                Issuer = configuration.Issuer,
                IssuedAt = now,
                NotBefore = now.AddMinutes(-1),
                Expires = now.AddMinutes(10)
            };
            var authentication = new Saml2AuthenticationStatement(new Saml2AuthenticationContext(AuthnContextClassTypes.PasswordProtectedTransport))
            {
                SessionIndex = user.SessionIndex,
                AuthenticationInstant = now
            };
            var confirmation = new Saml2SubjectConfirmation(new Uri("urn:oasis:names:tc:SAML:2.0:cm:bearer"), new Saml2SubjectConfirmationData
            {
                Recipient = new Uri(tamper.Recipient ?? request.AssertionConsumerServiceUrl),
                InResponseTo = inResponseTo,
                NotOnOrAfter = now.AddMinutes(5)
            });
            response.CreateSecurityToken(descriptor, authentication, confirmation);
        }
        var binding = new Saml2PostBinding();
        binding.Bind(response);
        return binding.XmlDocument;
    }

    /// <summary>Reads the logout request Gears redirected to the provider.</summary>
    public Saml2LogoutRequest ReadLogoutRequest(Uri redirect)
    {
        var logout = new Saml2LogoutRequest(Configuration());
        new Saml2RedirectBinding().Unbind(FromUrl(redirect), logout);
        return logout;
    }

    /// <summary>The provider's own logout request to Gears' single logout, as the address the browser goes to.</summary>
    public Uri LogoutRequest(string gearsSlo, string nameId, string? sessionIndex, bool signed = true)
    {
        var configuration = Configuration(new FakeSamlTamper { Unsigned = !signed });
        var logout = new Saml2LogoutRequest(configuration)
        {
            NameId = new Saml2NameIdentifier(nameId, NameIdentifierFormats.Persistent),
            SessionIndex = sessionIndex,
            Destination = new Uri(gearsSlo)
        };
        var binding = new Saml2RedirectBinding();
        binding.Bind(logout);
        return binding.RedirectLocation;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
