using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Core.Tests;

/// <summary>Authentication plan AU3: identity providers' settings, and who their sign-ins let in.</summary>
public class ExternalSignInTests
{
    private static IdentityProviderInput Input(string issuer = "https://id.example.com", bool justInTime = false, string? domains = null, bool linkByEmail = false)
        => new("Pocket ID", "pocket", true, issuer, "gears", "secret", JustInTime: justInTime, AllowedDomains: domains, LinkByVerifiedEmail: linkByEmail);

    private static ExternalIdentity Identity(string subject, string? email, bool? verified = true, string issuer = "https://id.example.com")
        => new(issuer, subject, email, verified, null, []);

    [Fact]
    public async Task Settings_AreChecked_AndTheSecretIsProtected()
    {
        using var host = new GearsHost(Edition.Enterprise);
        await host.ActivateAsync();
        var providers = host.Services.GetRequiredService<IdentityProviderService>();

        Invalid(() => providers.Create(Input("http://id.example.com"))); // https only
        Invalid(() => providers.Create(Input() with { Slug = "-bad" }));
        Invalid(() => providers.Create(Input() with { ClientSecret = null })); // enabled needs a secret
        Invalid(() => providers.Create(Input() with { Scopes = "profile email" })); // no openid
        Invalid(() => providers.Create(Input(linkByEmail: true))); // linking by email needs domains
        Invalid(() => providers.Create(Input(domains: "not a domain")));
        // Anyone can have a Google account: just-in-time users there need allowed domains.
        Invalid(() => providers.Create(Input("https://accounts.google.com", justInTime: true)));
        Invalid(() => providers.Create(Input("https://login.microsoftonline.com/common/v2.0", justInTime: true)));
        Assert.False(IdentityProviderService.IsOpenToAnyone("https://login.microsoftonline.com/0b6e7c1e-1f2a-4c3b-9d8e-123456789abc/v2.0"));

        var provider = providers.Create(Input("http://localhost:1411", justInTime: true, domains: "Example.com, example.org"), allowHttp: true);
        Assert.Equal("example.com example.org", provider.AllowedDomains);
        Assert.Equal("x:terces", provider.ClientSecret); // the test host's protector
        Assert.Equal("secret", providers.ClientSecretOf(provider));
        // An empty secret keeps the saved one.
        provider = providers.Update(provider.Id, Input("http://localhost:1411") with { ClientSecret = "" }, allowHttp: true);
        Assert.Equal("secret", providers.ClientSecretOf(provider));
        Invalid(() => providers.Create(Input() with { Name = "Another" })); // the slug is taken

        static void Invalid(Action action) => Assert.Equal(GearsError.Validation, Assert.Throws<GearsException>(action).Error);
    }

    [Fact]
    public async Task Users_AreMatchedByIssuerAndSubject_NeverByEmailAlone()
    {
        using var host = new GearsHost(Edition.Enterprise);
        await host.ActivateAsync();
        var providers = host.Services.GetRequiredService<IdentityProviderService>();
        var signIn = host.Services.GetRequiredService<ExternalSignIn>();
        var provider = providers.Create(Input());

        // No link, no just-in-time, no linking by email: an email that matches a user isn't enough.
        var sam = host.Users.Create("sam@example.com", "Sam", "correct horse battery");
        Assert.Equal(SignInOutcome.NotLinked, signIn.SignIn(provider, Identity("sam-1", "sam@example.com")).Outcome);

        Assert.Equal(SignInOutcome.Linked, signIn.Link(provider, Identity("sam-1", "sam@example.com"), sam.Id).Outcome);
        Assert.Equal(sam.Id, signIn.SignIn(provider, Identity("sam-1", "sam@example.com")).User!.Id);
        // Another user can't take the same account, and Sam can't link a second one at the same provider.
        var lee = host.Users.Create("lee@example.com", "Lee", "correct horse battery");
        Assert.Equal(SignInOutcome.AlreadyLinked, signIn.Link(provider, Identity("sam-1", null), lee.Id).Outcome);
        Assert.Equal(SignInOutcome.AlreadyLinked, signIn.Link(provider, Identity("sam-2", null), sam.Id).Outcome);

        // The same subject from another issuer is someone else.
        Assert.Equal(SignInOutcome.NotLinked, signIn.SignIn(provider, Identity("sam-1", "sam@example.com", issuer: "https://other.example.com")).Outcome);

        // A disabled user is refused.
        host.Users.Update(sam.Id, null, null, disabled: true);
        Assert.Equal(SignInOutcome.Disabled, signIn.SignIn(provider, Identity("sam-1", "sam@example.com")).Outcome);

        // Sam's only other way in is the password, so the link can go; a user with no password keeps their last link.
        host.Users.Update(sam.Id, null, null, disabled: false);
        host.Users.Unlink(sam.Id, provider.Id.ToString());
        Assert.Empty(host.Users.LinksOf(sam.Id));
        providers.Update(provider.Id, Input(justInTime: true));
        provider = providers.Get(provider.Id);
        var pat = signIn.SignIn(provider, Identity("pat-1", "pat@example.com")).User!;
        Assert.Equal(provider.Id.ToString(), pat.CreatedBy);
        Assert.Equal(["Pocket ID"], host.Users.LoginsOf(pat.Id));
        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => host.Users.Unlink(pat.Id, provider.Id.ToString())).Error);

        // Removing the provider removes its links.
        providers.Delete(provider.Id);
        Assert.Empty(host.Users.LinksOf(pat.Id));
    }
}
