using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Ai;
using Ternary.Gears.Core.Tests;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Core.Tests.FakeAiProvider;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// AI-Studio-Plan step 3, through the running server: a chat's turn streamed back as it goes (one
/// JSON event a line), its changes committed as one commit marked as AI that the Model Builder
/// then reads; Builders only, and only while AI is on. The provider is <see cref="FakeAiProvider"/>,
/// in place of the AI client's HTTP handler.
/// </summary>
[Trait("Category", "Integration")]
public class AiChatServerTests
{
    [Fact]
    public async Task A_turn_streams_as_it_goes_and_its_changes_are_one_commit()
    {
        var provider = new FakeAiProvider(
            new Tool("save_model", """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }"""),
            new Text("I added a Customer with a name."));
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(GearsAi.ClientName).ConfigurePrimaryHttpMessageHandler(() => provider));
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Field Desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var viewer = await MemberAsync(app, owner, id, "vic@example.com", "Viewer");
        var turn = new { place = "model-builder", history = Array.Empty<object>(), message = "A customer list, please.", context = "The Model Builder." };

        // AI off: refused before anything streams.
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/ai/chat", turn, Json), 403, "forbidden");
        await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", apiKey = "sk-ant-test", model = "claude-opus-5-5", access = "Builders" }, Json));
        // A Viewer can't build.
        await Problem(await viewer.PostAsJsonAsync($"/api/projects/{id}/ai/chat", turn, Json), 403, "forbidden");

        var response = await owner.PostAsJsonAsync($"/api/projects/{id}/ai/chat", turn, Json);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        var events = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        // Its events in order (the reply's text in pieces).
        var types = events.Select(e => e.GetProperty("type").GetString()!).Aggregate(new List<string>(), (list, t) => { if (list.LastOrDefault() != t) list.Add(t); return list; });
        Assert.Equal(["tool", "result", "text", "saved", "done"], types);
        Assert.Equal("I added a Customer with a name.", string.Concat(events.Where(e => e.GetProperty("type").GetString() == "text").Select(e => e.GetProperty("text").GetString())));
        var saved = events.Single(e => e.GetProperty("type").GetString() == "saved");
        Assert.Equal("AI: Add the model Customer", saved.GetProperty("text").GetString());

        // The Model Builder reads it, saved, not built.
        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        Assert.Equal(["Customer"], model.GetProperty("document").GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        Assert.Equal(saved.GetProperty("commit").GetString(), model.GetProperty("document").GetProperty("baseCommit").GetString());
        // What it used is the owner's, in the Model Builder.
        var usage = await Ok<JsonElement>(await owner.GetAsync("/api/ai/usage"));
        Assert.Equal(2, usage.GetProperty("requests").GetInt32());
        // The turn log (AI-Build-Quality-Plan step 4): the turn, for administrators only.
        var turns = await Ok<JsonElement>(await owner.GetAsync("/api/ai/turns"));
        var logged = turns.EnumerateArray().Single();
        Assert.Equal(("Done", "model-builder", "A customer list, please."), (logged.GetProperty("outcome").GetString(), logged.GetProperty("where").GetString(), logged.GetProperty("prompt").GetString()));
        var whole = await Ok<JsonElement>(await owner.GetAsync($"/api/ai/turns/{logged.GetProperty("id").GetString()}"));
        Assert.Equal(["tool", "result", "text"], whole.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
        Assert.Equal(saved.GetProperty("commit").GetString(), whole.GetProperty("commit").GetString());
        await Problem(await viewer.GetAsync("/api/ai/turns"), 403, "forbidden");
        await Problem(await owner.GetAsync("/api/ai/turns/nothing"), 404, "not_found");

        // A place there isn't: said in the stream, which still ends.
        var odd = await (await owner.PostAsJsonAsync($"/api/projects/{id}/ai/chat", new { place = "kitchen", message = "Hi" }, Json)).Content.ReadAsStringAsync();
        Assert.Contains("There's no place kitchen", odd);
        Assert.EndsWith("{\"type\":\"done\"}\n", odd);
    }
}
