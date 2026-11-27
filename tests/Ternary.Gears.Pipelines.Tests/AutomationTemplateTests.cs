using Ternary.Gears.Automation;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// File-Storage-Plan S8 step 6: Gears' automation templates. Each builds an ordinary definition
/// that checks clean, from its values (defaults filling what isn't given); a value it needs is
/// asked for.
/// </summary>
public sealed class AutomationTemplateTests
{
    private static readonly Dictionary<string, Dictionary<string, string?>> Values = new()
    {
        ["tiering"] = new() { ["to"] = "Archive", ["fileType"] = "Invoice" },
        ["backup"] = new() { ["to"] = "Backup", ["email"] = "ops@example.com" },
        ["intake"] = new() { ["storage"] = "Share", ["folder"] = "/Inbox", ["fileType"] = "Drawing", ["pattern"] = "PRJ-{Number}_*.pdf", ["model"] = "Project", ["email"] = "ops@example.com" },
        ["orphans"] = new() { ["purge"] = "true", ["days"] = "30" }
    };

    [Fact]
    public void Each_template_builds_a_definition_that_checks_clean()
    {
        Assert.Equal(["backup", "intake", "orphans", "tiering"], AutomationTemplates.All.Select(t => t.Id).Order());
        foreach (var template in AutomationTemplates.All)
        {
            var definition = AutomationTemplates.Create(template, $"my-{template.Id}", Values[template.Id]);
            Assert.Equal($"my-{template.Id}", definition.Name);
            Assert.False(string.IsNullOrWhiteSpace(definition.Description));
            Assert.DoesNotContain(PipelineChecks.Check(definition, NodeHost.Standard), i => i.Severity == IssueSeverity.Error);
            Assert.All(definition.Nodes, n => Assert.NotNull(n.Position));
            // Every connection joins nodes it has, by an output the node gives.
            Assert.All(definition.Connections, c => Assert.Contains(definition.Nodes, n => n.Id == c.To));
        }
    }

    [Fact]
    public void Values_fill_the_nodes_settings_and_defaults_stand_in()
    {
        var tiering = AutomationTemplates.Create(AutomationTemplates.Find("tiering")!, "cold", Values["tiering"]);
        var list = tiering.Nodes.Single(n => n.Type == "ListFiles").Settings;
        Assert.Equal(("App files", 90, "Invoice"), (list["storage"]!.GetValue<string>(), list["unchangedDays"]!.GetValue<int>(), list["fileType"]!.GetValue<string>()));
        Assert.Equal("{{ file.folder }}", tiering.Nodes.Single(n => n.Type == "MoveFile").Settings["folder"]!.GetValue<string>());
        Assert.Equal("02:00", tiering.Nodes.Single(n => n.Type == "ScheduleTrigger").Settings["at"]!.GetValue<string>());

        // The backup replaces earlier copies and checks the copy; without an email, no report.
        var backup = AutomationTemplates.Create(AutomationTemplates.Find("backup")!, "nightly", new Dictionary<string, string?> { ["to"] = "Backup" });
        Assert.Equal(nameof(CopyExisting.Replace), backup.Nodes.Single(n => n.Type == "CopyFile").Settings["existing"]!.GetValue<string>());
        Assert.Equal("copy.id", backup.Nodes.Single(n => n.Type == "VerifyFile").Settings["file"]!.GetValue<string>());
        Assert.DoesNotContain(backup.Nodes, n => n.Type is "Gather" or "Email");
        Assert.Contains(AutomationTemplates.Create(AutomationTemplates.Find("backup")!, "nightly", Values["backup"]).Nodes, n => n.Type == "Gather");

        // Intake: what doesn't match goes to the email; a workflow starts at its File arrived trigger.
        var intake = AutomationTemplates.Create(AutomationTemplates.Find("intake")!, "intake", Values["intake"]);
        Assert.Contains(intake.Connections, c => c.From == "match" && c.Output == MatchFilesNode.NoMatch && c.To == "unmatched");
        Assert.Equal("/Inbox", intake.Nodes.Single(n => n.Type == "FileArrivedTrigger").Settings["folder"]!.GetValue<string>());

        var orphans = AutomationTemplates.Create(AutomationTemplates.Find("orphans")!, "orphans", Values["orphans"]);
        Assert.True(orphans.Nodes.Single(n => n.Type == "DeleteFile").Settings["purge"]!.GetValue<bool>());
        Assert.Equal("Orphaned", orphans.Nodes.Single(n => n.Type == "ListFiles").Settings["status"]!.GetValue<string>());
    }

    [Fact]
    public void A_value_a_template_needs_is_asked_for()
    {
        var missing = Assert.Throws<GearsException>(() => AutomationTemplates.Create(AutomationTemplates.Find("tiering")!, "cold", new Dictionary<string, string?>()));
        Assert.Equal("Hot to cold tiering needs To storage.", missing.Message);
        Assert.Throws<GearsException>(() => AutomationTemplates.Create(AutomationTemplates.Find("orphans")!, "x", new Dictionary<string, string?> { ["days"] = "soon" }));
    }
}
