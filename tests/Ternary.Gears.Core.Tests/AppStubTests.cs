using Ternary.Gears.Projects;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>The app's name in its address (<c>/apps/{environment}/{stub}/</c>): its default, and what it may be.</summary>
public class AppStubTests
{
    [Theory]
    [InlineData("Risk App", "risk-app")]
    [InlineData("RiskApp", "risk-app")]
    [InlineData("CRM  Link!", "crm-link")]
    [InlineData("Online Shop 2", "online-shop-2")]
    public void The_default_is_the_projects_name_in_kebab_case(string name, string stub)
        => Assert.Equal(stub, ProjectService.DefaultStub(new GearsProject { Name = name, Slug = "fallback" }));

    [Fact]
    public void A_name_with_no_letters_or_digits_falls_back_to_the_slug()
        => Assert.Equal("my-slug", ProjectService.DefaultStub(new GearsProject { Name = "!!!", Slug = "my-slug" }));

    [Theory]
    [InlineData("risk-app", true)]
    [InlineData("crm2", true)]
    [InlineData("Risk-App", false)]
    [InlineData("risk--app", false)]
    [InlineData("-risk", false)]
    [InlineData("risk app", false)]
    [InlineData("", false)]
    // An old address's project id isn't a stub.
    [InlineData("65a1b2c3d4e5f60718293a41", false)]
    public void A_stub_is_lowercase_words_joined_by_dashes(string stub, bool valid)
        => Assert.Equal(valid, ProjectService.IsStub(stub));
}
