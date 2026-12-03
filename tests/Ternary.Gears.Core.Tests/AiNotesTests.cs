using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Core.Tests.FakeAiProvider;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 7: what the AI remembers between chats. Notes about a builder (theirs alone,
/// in every project) and about a project (for everyone building it), found by keyword; a turn
/// starts with those in scope in view, and the AI keeps new ones with remember.
/// </summary>
public class AiNotesTests
{
    [Fact]
    public async Task Notes_are_a_builders_own_or_a_projects_and_found_by_words()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var pat = await host.ActivateAsync();
        var sam = new GearsUser { Id = Key.NewKey(), Name = "Sam", Email = "sam@example.com" };
        var desk = host.Projects.Create(pat, "Field Desk", null, DataSourceProvider.SqlLite);
        var shop = host.Projects.Create(pat, "Shop", null, DataSourceProvider.SqlLite);
        var notes = host.Services.GetRequiredService<AiNotes>();

        notes.Add(pat, null, "Pat likes short page titles.");
        notes.Add(pat, desk, "We call it Status, not State, for where a job is.", byAi: true);
        notes.Add(pat, shop, "Prices are in euros.");

        // Pat's in the desk: their own and the desk's; not the shop's. Sam's: the desk's only.
        Assert.Equal(["We call it Status, not State, for where a job is.", "Pat likes short page titles."], notes.InScope(pat, desk).Select(n => n.Text));
        Assert.Equal(["We call it Status, not State, for where a job is."], notes.InScope(sam, desk).Select(n => n.Text));
        Assert.Equal(["Pat likes short page titles."], notes.Mine(pat).Select(n => n.Text));
        Assert.True(notes.Of(desk).Single().ByAi);

        Assert.Equal("We call it Status, not State, for where a job is.", notes.Search(pat, desk, "what's the job status called?").Single().Text);
        Assert.Empty(notes.Search(pat, desk, "euros"));
        Assert.Empty(notes.Search(pat, desk, "a an"));

        var titles = notes.Mine(pat).Single();
        notes.Update(pat, null, titles.Id, "Pat likes short titles, two words at most.");
        Assert.Equal("Pat likes short titles, two words at most.", notes.Mine(pat).Single().Text);
        // Someone else's, or another project's: not there.
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => notes.Delete(sam, null, titles.Id)).Error);
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => notes.Delete(pat, shop, notes.Of(desk).Single().Id)).Error);
        Assert.Contains("at most 500", Assert.Throws<GearsException>(() => notes.Add(pat, null, new string('x', 501))).Message);
        Assert.Contains("Say what to remember", Assert.Throws<GearsException>(() => notes.Add(pat, null, "  ")).Message);

        var remembered = notes.Remembered(pat, desk);
        Assert.Contains("(about this project) We call it Status, not State", remembered);
        Assert.Contains("(about the builder) Pat likes short titles", remembered);
        Assert.Contains("no notes yet", notes.Remembered(sam, null));
    }

    [Fact]
    public async Task A_turn_starts_with_its_notes_and_keeps_new_ones()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var pat = await host.ActivateAsync();
        var desk = host.Projects.Create(pat, "Field Desk", null, DataSourceProvider.SqlLite);
        var notes = host.Services.GetRequiredService<AiNotes>();
        notes.Add(pat, null, "Pat likes short page titles.");
        var provider = new FakeAiProvider(
            new Tool("remember", """{ "text": "Jobs are scheduled by the day, not the hour.", "about": "project" }"""),
            new Text("Noted: jobs are scheduled by the day."));
        var ai = new GearsAi(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(), provider);
        ai.Save(new AiSettingsInput(true, AiProtocols.Messages, null, "sk-ant-test", "claude-opus-5-5"));
        var turns = new AiTurns(ai, host.Services.GetRequiredService<AiDrafts>(), host.Services.GetRequiredService<AiToolset>(), notes, host.Services.GetRequiredService<AiTurnLog>());

        var outcome = await turns.RunAsync(pat, desk, new AiTurnRequest(AiReference.Places.ModelBuilder, null, "We schedule jobs by the day, always."), _ => Task.CompletedTask,
            TestContext.Current.CancellationToken);

        // It started with Pat's note in view, and had the tools for notes.
        Assert.Contains("Pat likes short page titles.", provider.Requests[0].Body["system"]!.ToJsonString());
        Assert.Contains("\"remember\"", provider.Requests[0].Body["tools"]!.ToJsonString());
        Assert.Contains("remember it in a sentence", provider.Requests[0].Body["system"]!.ToJsonString());
        // It kept the project's note, as the AI's; nothing to commit.
        var kept = notes.Of(desk).Single();
        Assert.Equal(("Jobs are scheduled by the day, not the hour.", true, "project"), (kept.Text, kept.ByAi, kept.About));
        Assert.Null(outcome.Commit);
        Assert.False(host.Services.GetRequiredService<ProjectWorkspace>().Exists(desk));

        // Forget takes a note that's in scope; one that isn't stays.
        var tools = notes.Tools(pat, desk).ToDictionary(t => t.Name);
        Assert.Equal("Forgotten.", (await tools["forget"].InvokeAsync(new(new Dictionary<string, object?> { ["id"] = kept.Id })))?.ToString());
        Assert.Empty(notes.Of(desk));
        Assert.Contains("no such note", (await tools["forget"].InvokeAsync(new(new Dictionary<string, object?> { ["id"] = "nope" })))?.ToString());
        // Planning a new project: no project to remember it about.
        Assert.Contains("There's no project yet", (await notes.Tools(pat, null)[0].InvokeAsync(new(new Dictionary<string, object?> { ["text"] = "x", ["about"] = "project" })))?.ToString());
    }
}
