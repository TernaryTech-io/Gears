using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using ITfoxtec.Identity.Saml2.Schemas.Metadata;
using Microsoft.AspNetCore.WebUtilities;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>Authentication plan AU6: sign-in with SAML 2.0 identity providers, against a fake one.</summary>
public partial class SsoTests
{
    private const string SamlSlug = "fusion";

    private static async Task<JsonElement> AddSamlProviderAsync(HttpClient admin, FakeSamlIdentityProvider idp, Action<Dictionary<string, object?>>? change = null)
    {
        var metadata = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers/saml-metadata", new { url = idp.MetadataUrl }, Json));
        Assert.True(metadata.GetProperty("ok").GetBoolean(), metadata.GetProperty("problems").ToString());
        var body = new Dictionary<string, object?>
        {
            ["name"] = "FusionAuth", ["slug"] = SamlSlug, ["enabled"] = true, ["kind"] = "Saml",
            ["issuer"] = metadata.GetProperty("entityId").GetString(), ["clientId"] = "",
            ["samlMetadataUrl"] = idp.MetadataUrl, ["samlSsoUrl"] = metadata.GetProperty("ssoUrl").GetString(),
            ["samlSloUrl"] = metadata.GetProperty("sloUrl").GetString(), ["samlCertificates"] = metadata.GetProperty("certificates").GetString(),
            ["justInTime"] = true
        };
        change?.Invoke(body);
        var provider = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/identity-providers", body, Json));
        // The provider learns Gears' certificate from Gears' metadata, as FusionAuth would.
        var spMetadata = await admin.GetStringAsync(new Uri(provider.GetProperty("saml").GetProperty("metadataUri").GetString()!).PathAndQuery);
        idp.GearsCertificate = new EntityDescriptor().ReadSPSsoDescriptor(spMetadata).SPSsoDescriptor.SigningCertificates.First();
        return provider;
    }

    private static async Task<FakeSamlRequest> SamlStartAsync(Browser browser, FakeSamlIdentityProvider idp)
    {
        var start = await browser.GetAsync($"/api/auth/sso/{SamlSlug}/start");
        Assert.True((int)start.StatusCode == 302, $"{(int)start.StatusCode}: {await start.Content.ReadAsStringAsync()}");
        Assert.StartsWith(idp.SsoUrl + "?", start.Headers.Location!.OriginalString);
        return idp.ReadRequest(start.Headers.Location!);
    }

    private static async Task<string> SamlPostAsync(Browser browser, string samlResponse)
    {
        var answer = await browser.SendAsync(HttpMethod.Post, $"/api/auth/sso/{SamlSlug}/acs",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["SAMLResponse"] = samlResponse }));
        Assert.True((int)answer.StatusCode == 302, $"{(int)answer.StatusCode}: {await answer.Content.ReadAsStringAsync()}");
        return answer.Headers.Location!.OriginalString;
    }

    private static async Task<string> ProblemDetailAsync(HttpResponseMessage response, int status, string error)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        var problem = JsonDocument.Parse(body).RootElement;
        Assert.Equal(error, problem.GetProperty("error").GetString());
        return problem.GetProperty("title").GetString() ?? string.Empty;
    }

    private static string Encode(XmlDocument document) => Convert.ToBase64String(Encoding.UTF8.GetBytes(document.OuterXml));

    [Fact]
    public async Task Saml_SignsInWithASignedAnswer_CreatesJustInTime_AndGivesMappedGroups()
    {
        using var app = NewApp();
        await using var idp = await FakeSamlIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddSamlProviderAsync(admin, idp);
        var saml = provider.GetProperty("saml");
        Assert.Equal($"http://localhost/api/auth/sso/{SamlSlug}/metadata", provider.GetProperty("clientId").GetString());
        Assert.Equal($"http://localhost/api/auth/sso/{SamlSlug}/acs", provider.GetProperty("redirectUri").GetString());
        Assert.Equal("CN=Fake SAML IdP", Assert.Single(saml.GetProperty("certificateDetails").EnumerateArray()).GetProperty("subject").GetString());
        Assert.Contains(await Ok<JsonElement>(await new Browser(app).GetAsync("/api/auth/providers")) is var choices ? choices.GetProperty("providers").EnumerateArray() : default,
            p => p.GetProperty("slug").GetString() == SamlSlug);
        var shop = await ProjectAsync(admin, "Shop");
        await MapAsync(admin, provider.GetProperty("id").GetString()!, new { group = "builders", target = "ProjectRole", projectId = shop, role = "Builder" });

        // Gears signs its request, asks for a persistent NameID, and sends the answer back to its ACS.
        var browser = new Browser(app);
        var request = await SamlStartAsync(browser, idp);
        Assert.True(request.Signed);
        Assert.Equal($"http://localhost/api/auth/sso/{SamlSlug}/acs", request.AssertionConsumerServiceUrl);
        Assert.Equal(NameIdentifierFormats.Persistent.OriginalString, request.NameIdFormat);
        Assert.Equal("/projects", await SamlPostAsync(browser, idp.Response(request, new FakeSamlUser("fa-user-1", "pat@example.com", "Pat", ["builders"]))));
        var me = await browser.MeAsync();
        Assert.Equal("pat@example.com", me.GetProperty("email").GetString());
        Assert.Equal("Builder", MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value.GetProperty("role").GetString());
        var login = Single<UserLogin>(app, l => l.Subject == "fa-user-1");
        Assert.Equal(idp.EntityId, login.Issuer);
        var session = Single<GearsSession>(app, s => s.ProviderSubject == "fa-user-1");
        Assert.Equal("session-1", session.ProviderSessionId);

        // An encrypted assertion, signed itself, is taken too; the same person signs in again.
        var again = new Browser(app);
        request = await SamlStartAsync(again, idp);
        Assert.Equal("/projects", await SamlPostAsync(again, idp.Response(request, new FakeSamlUser("fa-user-1", "pat@example.com", "Pat", ["builders"]),
            new FakeSamlTamper { Encrypt = true, Sign = Saml2AuthnResponseSignTypes.SignAssertion })));
        Assert.Equal(me.GetProperty("id").GetString(), (await again.MeAsync()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Saml_RefusesEveryAnswerThatFailsACheck()
    {
        using var app = NewApp();
        await using var idp = await FakeSamlIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        await AddSamlProviderAsync(admin, idp);
        var user = new FakeSamlUser("fa-user-1", "pat@example.com", "Pat");

        async Task Refused(Func<FakeSamlRequest, string> answer, string check)
        {
            var browser = new Browser(app);
            var request = await SamlStartAsync(browser, idp);
            Assert.StartsWith($"/login?sso=SsoFailed&provider={SamlSlug}", await SamlPostAsync(browser, answer(request)));
            Assert.False(browser.SignedIn);
            var detail = Events(app).Last().Detail ?? string.Empty;
            Assert.True(detail.StartsWith(check, StringComparison.Ordinal), $"Expected {check}, got: {detail}");
        }

        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Unsigned = true }), "Signature");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { OtherCertificate = true }), "Signature");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Sha1 = true }), "Signature");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Audience = "https://another-app.example.com" }), "Audience");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Issuer = "https://elsewhere.example.com/saml" }), "Issuer");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Expired = true }), "Lifetime");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Recipient = "https://elsewhere.example.com/acs" }), "Recipient");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Destination = "https://elsewhere.example.com/acs" }), "Destination");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { InResponseTo = "_another-request" }), "InResponseTo");
        await Refused(r => idp.Response(r, user, new FakeSamlTamper { Status = Saml2StatusCodes.Responder }), "Denied");
        await Refused(r => idp.Response(r, user with { NameIdFormat = NameIdentifierFormats.Email.OriginalString }), "Subject");

        // Changed after signing.
        await Refused(r =>
        {
            var document = idp.ResponseXml(r, user);
            NameId(document).InnerText = "someone-else";
            return Encode(document);
        }, "Signature");

        // Signature wrapping: the signed assertion kept, another one beside it, and inside an extension.
        await Refused(r =>
        {
            var document = idp.ResponseXml(r, user);
            var signed = Assertions(document)[0];
            var forged = (XmlElement)signed.CloneNode(true);
            NameId(forged).InnerText = "someone-else";
            forged.SetAttribute("ID", "_forged");
            signed.ParentNode!.InsertBefore(forged, signed);
            return Encode(document);
        }, "Signature");
        await Refused(r =>
        {
            var document = idp.ResponseXml(r, user, new FakeSamlTamper { Sign = Saml2AuthnResponseSignTypes.SignAssertion });
            var signed = Assertions(document)[0];
            var forged = (XmlElement)signed.CloneNode(true);
            foreach (var signature in forged.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#").Cast<XmlNode>().ToList())
                signature.ParentNode!.RemoveChild(signature);
            NameId(forged).InnerText = "someone-else";
            var extensions = document.CreateElement("samlp", "Extensions", "urn:oasis:names:tc:SAML:2.0:protocol");
            signed.ParentNode!.ReplaceChild(forged, signed);
            extensions.AppendChild(signed);
            document.DocumentElement!.InsertAfter(extensions, document.DocumentElement.FirstChild);
            return Encode(document);
        }, "Signature");

        // A good answer works once: not again, and not into a browser that didn't ask.
        var browser = new Browser(app);
        var request = await SamlStartAsync(browser, idp);
        var good = idp.Response(request, user);
        var cookies = new Dictionary<string, string>(browser.Cookies);
        Assert.Equal("/projects", await SamlPostAsync(browser, good));
        var replayer = new Browser(app).WithCookies(cookies.Where(c => c.Key != GearsAuth.CookieName).ToDictionary());
        Assert.StartsWith("/login?sso=SsoFailed", await SamlPostAsync(replayer, good));
        Assert.StartsWith("Replay", Events(app).Last().Detail);
        Assert.StartsWith("/login?sso=SsoFailed", await SamlPostAsync(new Browser(app), good));
        Assert.StartsWith("State", Events(app).Last().Detail);
    }

    private static XmlElement[] Assertions(XmlDocument document)
        => [.. document.GetElementsByTagName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion").Cast<XmlElement>()];

    private static XmlElement NameId(XmlNode node)
        => (node is XmlDocument document ? document.DocumentElement! : (XmlElement)node)
            .GetElementsByTagName("NameID", "urn:oasis:names:tc:SAML:2.0:assertion").Cast<XmlElement>().First();

    [Fact]
    public async Task Saml_ComesWithDepartmentAndEnterprise_AndChecksWhatItsGiven()
    {
        using (var community = NewApp(Edition.Community))
        {
            await using var idp = await FakeSamlIdentityProvider.StartAsync();
            var admin = await community.ActivateAsync();
            await Problem(await admin.PostAsJsonAsync("/api/identity-providers", new
            {
                name = "FusionAuth", slug = SamlSlug, enabled = true, kind = "Saml", issuer = idp.EntityId, samlSsoUrl = idp.SsoUrl,
                samlCertificates = Convert.ToBase64String(idp.Certificate.RawData)
            }, Json), 403, "forbidden");
        }

        using var app = NewApp(Edition.Department);
        await using var fake = await FakeSamlIdentityProvider.StartAsync();
        var owner = await app.ActivateAsync();
        var missing = await ProblemDetailAsync(await owner.PostAsJsonAsync("/api/identity-providers", new { name = "FusionAuth", slug = SamlSlug, enabled = true, kind = "Saml" }, Json),
            400, "validation");
        foreach (var expected in new[] { "entity id", "single sign-on address", "signing certificate" })
            Assert.Contains(expected, missing);
        var unverified = await ProblemDetailAsync(await owner.PostAsJsonAsync("/api/identity-providers", new
        {
            name = "FusionAuth", slug = SamlSlug, enabled = true, kind = "Saml", issuer = fake.EntityId, samlSsoUrl = fake.SsoUrl,
            samlCertificates = Convert.ToBase64String(fake.Certificate.RawData), linkByVerifiedEmail = true, allowedDomains = "example.com"
        }, Json), 400, "validation");
        Assert.Contains("trusted as verified", unverified);
        await MemberAsync(app, owner, null, "lee@ternary.local", null);

        // PEM is fine, and with the emails trusted, linking by email works.
        var pem = fake.Certificate.ExportCertificatePem();
        var provider = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/identity-providers", new
        {
            name = "FusionAuth", slug = SamlSlug, enabled = true, kind = "Saml", issuer = fake.EntityId, samlSsoUrl = fake.SsoUrl,
            samlCertificates = pem, linkByVerifiedEmail = true, allowedDomains = "ternary.local", trustEmails = true
        }, Json));
        fake.GearsCertificate = new EntityDescriptor().ReadSPSsoDescriptor(
            await owner.GetStringAsync($"/api/auth/sso/{SamlSlug}/metadata")).SPSsoDescriptor.SigningCertificates.First();
        var browser = new Browser(app);
        var request = await SamlStartAsync(browser, fake);
        Assert.Equal("/projects", await SamlPostAsync(browser, fake.Response(request, new FakeSamlUser("fa-lee", "lee@ternary.local", "Lee"))));
        Assert.Equal("lee@ternary.local", (await browser.MeAsync()).GetProperty("email").GetString());
        Assert.Equal("Linked by verified email.", Events(app).Last().Detail);

        // The kind stays what it was.
        await Problem(await owner.PutAsJsonAsync($"/api/identity-providers/{provider.GetProperty("id").GetString()}", new
        {
            name = "FusionAuth", slug = SamlSlug, enabled = true, kind = "Oidc", issuer = "https://id.example.com", clientId = "x", clientSecret = "y"
        }, Json), 400, "validation");
    }

    [Fact]
    public async Task Saml_SingleLogout_SignsOutAtTheProvider_AndTakesItsSignedRequests()
    {
        using var app = NewApp();
        await using var idp = await FakeSamlIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddSamlProviderAsync(admin, idp, b => b["signOutAtProvider"] = true);
        var slo = provider.GetProperty("saml").GetProperty("singleLogoutUri").GetString()!;
        Assert.Contains("SingleLogoutService", await admin.GetStringAsync($"/api/auth/sso/{SamlSlug}/metadata"));

        async Task<Browser> SignInAsync(string sessionIndex)
        {
            var browser = new Browser(app);
            var request = await SamlStartAsync(browser, idp);
            Assert.Equal("/projects", await SamlPostAsync(browser, idp.Response(request, new FakeSamlUser("fa-user-1", "pat@example.com", "Pat", SessionIndex: sessionIndex))));
            return browser;
        }

        // Gears' logout: its session ends, and the browser goes to the provider with a signed
        // LogoutRequest for the NameID and SessionIndex.
        var first = await SignInAsync("session-a");
        var signOut = await first.SendAsync(HttpMethod.Post, "/api/auth/logout");
        Assert.Equal(200, (int)signOut.StatusCode);
        Assert.False(first.SignedIn);
        var redirect = new Uri((await signOut.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("redirect").GetString()!);
        Assert.StartsWith(idp.SloUrl + "?", redirect.OriginalString);
        var logout = idp.ReadLogoutRequest(redirect);
        Assert.Equal(("fa-user-1", "session-a"), (logout.NameId.Value, logout.SessionIndex));

        // The provider's own request: unsigned is refused; signed ends the session it names, and is answered.
        var second = await SignInAsync("session-b");
        var third = await SignInAsync("session-c");
        var unsigned = idp.LogoutRequest(slo, "fa-user-1", "session-b", signed: false);
        Assert.Equal(400, (int)(await new Browser(app).GetAsync(unsigned.PathAndQuery)).StatusCode);
        Assert.Equal(200, (int)(await second.GetAsync("/api/auth/me")).StatusCode);
        var answer = await new Browser(app).GetAsync(idp.LogoutRequest(slo, "fa-user-1", "session-b").PathAndQuery);
        Assert.Equal(302, (int)answer.StatusCode);
        Assert.StartsWith(idp.SloUrl + "?", answer.Headers.Location!.OriginalString);
        Assert.Contains("SAMLResponse=", answer.Headers.Location.OriginalString);
        Assert.Equal(401, (int)(await second.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(200, (int)(await third.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal((SignInOutcome.SignedOutByProvider, "Single logout ended 1 session."), (Events(app).Last().Outcome, Events(app).Last().Detail));
    }
}
