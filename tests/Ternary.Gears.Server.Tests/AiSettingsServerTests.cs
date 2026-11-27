using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// AI-Studio-Plan step 1, through the running server: Administration › AI is the administrators',
/// the key never comes back, anyone signed in learns whether they can use AI (and why not), and
/// the connection test reaches the provider through the SDKs (here an address nothing answers on,
/// so it says it couldn't). The SDKs' requests and replies are GearsAiTests'.
/// </summary>
[Trait("Category", "Integration")]
public class AiSettingsServerTests
{
    [Fact]
    public async Task The_provider_is_the_administrators_and_its_key_never_comes_back()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var builder = await MemberAsync(app, owner, null, "sam@example.com", null);

        Assert.False((await Ok<JsonElement>(await owner.GetAsync("/api/ai/status"))).GetProperty("available").GetBoolean());
        await Problem(await builder.GetAsync("/api/ai/settings"), 403, "forbidden");
        await Problem(await builder.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", apiKey = "k", model = "m" }, Json), 403, "forbidden");
        await Problem(await builder.PostAsJsonAsync("/api/ai/test", new { }, Json), 403, "forbidden");
        await Problem(await owner.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", model = "claude-opus-5-5", access = "Builders" }, Json), 400, "validation");

        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/ai/settings",
            new { enabled = true, protocol = "Messages", baseAddress = "http://127.0.0.1:9", apiKey = "sk-ant-secret", model = "claude-opus-5-5", access = "Administrators" }, Json));
        Assert.True(saved.GetProperty("hasKey").GetBoolean());
        var read = await owner.GetStringAsync("/api/ai/settings");
        Assert.DoesNotContain("sk-ant-secret", read);

        // Administrators only: the builder is told why not.
        Assert.True((await Ok<JsonElement>(await owner.GetAsync("/api/ai/status"))).GetProperty("available").GetBoolean());
        var theirs = await Ok<JsonElement>(await builder.GetAsync("/api/ai/status"));
        Assert.False(theirs.GetProperty("available").GetBoolean());
        Assert.Equal("Only administrators can use AI.", theirs.GetProperty("reason").GetString());

        // Nothing answers there: the test says so, and no tokens were used.
        var test = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/ai/test", new { }, Json));
        Assert.False(test.GetProperty("answered").GetBoolean());
        Assert.StartsWith("Gears couldn't reach the provider.", test.GetProperty("problem").GetString());
        Assert.Equal(0, (await Ok<JsonElement>(await owner.GetAsync("/api/ai/usage"))).GetProperty("requests").GetInt32());
    }
}
