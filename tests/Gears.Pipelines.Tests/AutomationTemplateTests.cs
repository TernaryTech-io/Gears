using System.Reflection;
using System.Text.Json.Nodes;
using Gears.Data.Query;
using Gears.Automation;
using Gears.Pipelines.Standard;

namespace Gears.Pipelines.Tests;

/// <summary>
/// File-Storage-Plan S8 step 6: Gears' automation templates. Each builds an ordinary definition
/// that checks clean, from its values (defaults filling what isn't given); a value it needs is
/// asked for.
/// </summary>
public sealed class AutomationTemplateTests
{
    private static readonly Dictionary<string, Dictionary<string, string?>> Values = new()
    {
        ["index"] = new() { ["storage"] = "Share" },
        ["tiering"] = new() { ["to"] = "Archive", ["fileType"] = "Invoice" },
        ["backup"] = new() { ["to"] = "Backup", ["email"] = "ops@example.com" },
        ["intake"] = new() { ["storage"] = "Share", ["folder"] = "/Inbox", ["fileType"] = "Drawing", ["pattern"] = "PRJ-{Number}_*.pdf", ["model"] = "Project", ["email"] = "ops@example.com" },
        ["orphans"] = new() { ["purge"] = "true", ["days"] = "30" },
        ["search"] = new() { ["credential"] = "search-engine" }
    };

    [Fact]
    public void Each_template_builds_a_definition_that_checks_clean()
    {
        Assert.Equal(["backup", "index", "intake", "orphans", "search", "tiering"], AutomationTemplates.All.Select(t => t.Id).Order());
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

        // Search: its changes and its rebuild (nightly, or by hand) meet at one index node, and its items' values are kept a week.
        var search = AutomationTemplates.Create(AutomationTemplates.Find("search")!, "search", Values["search"]);
        Assert.Equal(7, search.KeepStatesDays);
        Assert.Equal((nameof(SearchTakeMode.Changes), nameof(SearchTakeMode.Rebuild)),
            (search.Nodes.Single(n => n.Id == "changes").Settings["mode"]!.GetValue<string>(), search.Nodes.Single(n => n.Id == "everything").Settings["mode"]!.GetValue<string>()));
        Assert.Equal(("OpenSearch", "search-engine", "gears"), (search.Nodes.Single(n => n.Type == "IndexForSearch").Settings["engine"]!.GetValue<string>(),
            search.Nodes.Single(n => n.Type == "IndexForSearch").Settings["credential"]!.GetValue<string>(), search.Nodes.Single(n => n.Type == "IndexForSearch").Settings["prefix"]!.GetValue<string>()));
        Assert.Equal(["everything"], search.Connections.Where(c => c.From is "nightly" or "rebuild").Select(c => c.To).Distinct());
        // What it indexes, for the server's search: everything, until its read nodes tick some.
        Assert.Equal((null, true), (Search.SearchCoverage.Of(search).Models, Search.SearchCoverage.Of(search).AllFiles));
        search.Nodes.Single(n => n.Id == "records").Settings["models"] = new JsonArray("Employee");
        search.Nodes.Single(n => n.Id == "files").Settings["fileTypes"] = new JsonArray("Unclassified");
        var some = Search.SearchCoverage.Of(search);
        Assert.Equal(["Employee"], some.Models!);
        Assert.False(some.AllFiles);
        Assert.True(new Search.EngineTarget("OpenSearch", "c", "gears", null!, "r", "f", some).Answers(new Search.SearchPlan(new Search.SearchTarget("employee"), null, Search.SearchKinds.Records, [], "Name")));
        Assert.False(new Search.EngineTarget("OpenSearch", "c", "gears", null!, "r", "f", some).Answers(new Search.SearchPlan(new Search.SearchTarget("Department"), null, Search.SearchKinds.Records, [], "Name")));
        // Files: only a search whose criteria keep to the indexed file types (Is empty is Unclassified).
        bool Files(params FilterNode[] criteria) => new Search.EngineTarget("OpenSearch", "c", "gears", null!, "r", "f", some)
            .Answers(new Search.SearchPlan(new Search.SearchTarget(Querying.QuerySchema.FilesSource, criteria.Length == 0 ? null : new FilterGroup { Children = [.. criteria] }),
                null, Search.SearchKinds.Files, [], "FileName"));
        FilterCondition Type(FilterOperator op, params string[] values) => new() { Field = "FileType", Operator = op, Value = values.FirstOrDefault(), Values = [.. values] };
        Assert.False(Files());
        Assert.True(Files(Type(FilterOperator.IsEmpty)));
        Assert.True(Files(Type(FilterOperator.Equals, "unclassified"), new FilterCondition { Field = "FileName", Operator = FilterOperator.Contains, Value = "resume" }));
        Assert.False(Files(Type(FilterOperator.In, "Unclassified", "Contract")));
        Assert.False(Files(Type(FilterOperator.NotEquals, "Contract")));
        Assert.False(Files(new FilterGroup { Logic = FilterLogic.Or, Children = [Type(FilterOperator.IsEmpty), Type(FilterOperator.Equals, "Contract")] }));
        // SR6: an engine that can't match part of a metadata value, case aside (Elasticsearch), leaves those searches to the database.
        var noPatterns = new Connectors.Testing.InMemorySearchEngine { PatternsInFlattened = false };
        bool Metadata(Connectors.ISearchEngine engine, FilterOperator op) => new Search.EngineTarget("Elasticsearch", "c", "gears", engine, "r", "f")
            .Answers(new Search.SearchPlan(new Search.SearchTarget(Querying.QuerySchema.FilesSource, new FilterGroup
            {
                Children = [new FilterGroup { Logic = FilterLogic.Or, Children = [new FilterCondition { Field = "Metadata.region", Operator = op, Value = "ort" }] }]
            }), null, Search.SearchKinds.Files, [], "FileName"));
        Assert.All([FilterOperator.Contains, FilterOperator.NotContains, FilterOperator.StartsWith, FilterOperator.EndsWith], op => Assert.False(Metadata(noPatterns, op)));
        Assert.True(Metadata(noPatterns, FilterOperator.Equals));
        Assert.True(Metadata(new Connectors.Testing.InMemorySearchEngine(), FilterOperator.Contains));
        // A node with storages too: both must be kept to.
        search.Nodes.Single(n => n.Id == "files").Settings["storages"] = new JsonArray("Box-Storage");
        some = Search.SearchCoverage.Of(search);
        Assert.False(Files(Type(FilterOperator.IsEmpty)));
        Assert.True(Files(Type(FilterOperator.IsEmpty), new FilterCondition { Field = "Storage", Operator = FilterOperator.Equals, Value = "box-storage" }));

        // The form picks the credential from the Vault's engine credentials, as the node's setting does: the chosen engine's (SR6).
        var template = AutomationTemplates.Find("search")!;
        Assert.Equal((TemplateParameterType.Credential, "opensearch,elasticsearch", "engine"),
            template.Parameters.Where(p => p.Name == "credential").Select(p => (p.Type, p.Kinds, p.Of)).Single());
        var engines = template.Parameters.Single(p => p.Name == "engine");
        Assert.Equal((TemplateParameterType.Choice, "OpenSearch"), (engines.Type, engines.Default));
        Assert.Equal(["OpenSearch:opensearch", "Elasticsearch:elasticsearch"], engines.Choices!.Select(c => $"{c.Value}:{c.Kinds}"));
        var credential = typeof(IndexForSearchSettings).GetProperty(nameof(IndexForSearchSettings.Credential))!.GetCustomAttribute<PicksAttribute>()!;
        Assert.Equal(("opensearch,elasticsearch", nameof(IndexForSearchSettings.Engine)), (credential.Kinds, credential.Of));
        Assert.Equal(SettingPicks.SearchEngine, typeof(IndexForSearchSettings).GetProperty(nameof(IndexForSearchSettings.Engine))!.GetCustomAttribute<PicksAttribute>()!.Picks);
        // Elasticsearch, chosen: the node says so.
        var elastic = AutomationTemplates.Create(template, "search", new Dictionary<string, string?>(Values["search"]) { ["engine"] = "Elasticsearch" });
        Assert.Equal("Elasticsearch", elastic.Nodes.Single(n => n.Type == "IndexForSearch").Settings["engine"]!.GetValue<string>());

        var orphans = AutomationTemplates.Create(AutomationTemplates.Find("orphans")!, "orphans", Values["orphans"]);
        Assert.True(orphans.Nodes.Single(n => n.Type == "DeleteFile").Settings["purge"]!.GetValue<bool>());
        Assert.Equal("Orphaned", orphans.Nodes.Single(n => n.Type == "ListFiles").Settings["status"]!.GetValue<string>());
    }

    [Fact]
    public void Index_a_storage_scans_hourly_daily_or_only_by_hand()
    {
        var template = AutomationTemplates.Find("index")!;
        Assert.Equal(["hourly", "daily", "manual"], template.Parameters.Single(p => p.Name == "schedule").Choices!.Select(c => c.Value));

        var hourly = AutomationTemplates.Create(template, "scan-share", Values["index"]);
        Assert.Equal("scan-share", hourly.Name);
        Assert.Equal("Share", hourly.Nodes.Single(n => n.Type == "ScanStorage").Settings["storage"]!.GetValue<string>());
        Assert.Equal("hours", hourly.Nodes.Single(n => n.Type == "ScheduleTrigger").Settings["every"]!.GetValue<string>());
        // Scan now starts it at its Manual trigger, whatever its schedule.
        Assert.Contains(hourly.Nodes, n => n.Id == Files.IndexPipelines.ManualNode && n.Type == "ManualTrigger");

        var daily = AutomationTemplates.Create(template, "nightly", new Dictionary<string, string?> { ["storage"] = "Share", ["schedule"] = "Daily", ["at"] = "23:30" });
        var trigger = daily.Nodes.Single(n => n.Type == "ScheduleTrigger").Settings;
        Assert.Equal(("day", "23:30"), (trigger["every"]!.GetValue<string>(), trigger["at"]!.GetValue<string>()));
        Assert.Contains("Each day at 23:30", daily.Description);

        var manual = AutomationTemplates.Create(template, "by-hand", new Dictionary<string, string?> { ["storage"] = "Share", ["schedule"] = "manual" });
        Assert.DoesNotContain(manual.Nodes, n => n.Type == "ScheduleTrigger");
        Assert.DoesNotContain(PipelineChecks.Check(manual, NodeHost.Standard), i => i.Severity == IssueSeverity.Error);

        Assert.Contains("isn't scanned", Assert.Throws<GearsException>(() => AutomationTemplates.Create(template, "x", new Dictionary<string, string?> { ["storage"] = "App files" })).Message);
        Assert.Equal("Scan is one of Every hour, Each day, Only on Scan now.",
            Assert.Throws<GearsException>(() => AutomationTemplates.Create(template, "x", new Dictionary<string, string?> { ["storage"] = "Share", ["schedule"] = "weekly" })).Message);
    }

    [Fact]
    public void A_value_a_template_needs_is_asked_for()
    {
        var missing = Assert.Throws<GearsException>(() => AutomationTemplates.Create(AutomationTemplates.Find("tiering")!, "cold", new Dictionary<string, string?>()));
        Assert.Equal("Hot to cold tiering needs To storage.", missing.Message);
        Assert.Throws<GearsException>(() => AutomationTemplates.Create(AutomationTemplates.Find("orphans")!, "x", new Dictionary<string, string?> { ["days"] = "soon" }));
    }
}
