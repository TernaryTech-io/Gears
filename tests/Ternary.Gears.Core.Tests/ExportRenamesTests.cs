using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Sharing;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Project-Export-Plan step 3b, Keep both: an item of an import takes a new name, and what refers
/// to it in the import follows. On the dependency tests' sample project.
/// </summary>
public class ExportRenamesTests
{
    private static GearsExport Renamed(string kind, string from, string to) => ExportRenames.Rename(ExportDependenciesTests.Project(), kind, from, to, NodeHost.Standard);

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    [Fact]
    public void A_model_renamed_is_renamed_where_pages_queries_and_nodes_name_it()
    {
        var export = Renamed("model", "client", "Customer");

        Assert.Contains(export.Model!.Models, m => m.Name == "Customer");
        Assert.DoesNotContain(export.Model.Models, m => m.Name == "Client");
        Assert.Equal("Customer", export.Model.Models.Single(m => m.Name == "Project").Relations[0].Target);
        // The workflow's Import node picks it.
        Assert.Equal("Customer", Text(export.Files[".gears/workflows/intake.json"]!["nodes"]![2]!["settings"]!["model"]));
        // The original isn't changed.
        Assert.Contains(ExportDependenciesTests.Project().Model!.Models, m => m.Name == "Client");

        var project = Renamed("model", "Project", "Job");
        Assert.Equal("Job", Text(project.Files[".gears/modules/Project form.json"]!["data"]![0]!["model"]));
        Assert.Equal("Job", Text(project.Files[".gears/pages/Projects.json"]!["components"]![2]!["props"]!["model"]));
        Assert.Equal("Job", Text(JsonNode.Parse(project.SavedQueries.Single(q => q.Name == "Open projects").Definition)!["source"]));
        // A data source's model keeps its own name: the page's data item reading Books' Ledger is left.
        Assert.Equal("Ledger", Text(project.Files[".gears/pages/Projects.json"]!["data"]![1]!["model"]));
    }

    [Fact]
    public void A_file_type_renamed_follows_into_categories_rules_components_and_nodes()
    {
        var export = Renamed("fileType", "Invoice", "Bill");

        Assert.Equal(["Contract", "Bill"], export.Files[".gears/file-categories.json"]!["categories"]![0]!["fileTypes"]!.AsArray().Select(Text));
        Assert.Equal("Bill, Contract", Text(export.Files[".gears/pages/Projects.json"]!["components"]![2]!["props"]!["fileTypes"]));
        // Set file type's Type names it without saying it picks one.
        Assert.Equal("Bill", Text(export.Files[".gears/workflows/intake.json"]!["nodes"]![1]!["settings"]!["type"]));
        Assert.Equal("Contract", Text(Renamed("fileType", "Invoice", "Bill").Files[".gears/storage.json"]!["storages"]![0]!["rules"]![0]!["fileType"]));
        Assert.Equal("Deal", Text(Renamed("fileType", "Contract", "Deal").Files[".gears/storage.json"]!["storages"]![0]!["rules"]![0]!["fileType"]));
    }

    [Fact]
    public void Pages_modules_workflows_storages_converters_categories_and_page_files_follow()
    {
        var page = Renamed("page", "Other", "Archive page");
        Assert.True(page.Files.ContainsKey(".gears/pages/Archive page.json"));
        Assert.False(page.Files.ContainsKey(".gears/pages/Other.json"));
        Assert.Equal("Archive page", Text(page.Files[".gears/pages/Archive page.json"]!["name"]));
        Assert.Equal("Archive page", Text(page.Files[".gears/navigation.json"]!["menu"]![0]!["children"]![0]!["name"]));

        var module = Renamed("module", "Project form", "Job form");
        Assert.True(module.Files.ContainsKey(".gears/modules/Job form.json"));
        Assert.Equal("Job form", Text(module.Files[".gears/pages/Projects.json"]!["components"]![0]!["props"]!["module"]));

        var workflow = Renamed("workflow", "intake", "intake-2");
        Assert.True(workflow.Files.ContainsKey(".gears/workflows/intake-2.json"));
        Assert.Equal("intake-2", Text(workflow.Files[".gears/pages/Projects.json"]!["events"]![0]!["params"]!["name"]));

        var storage = Renamed("storage", "Other", "Cold");
        Assert.Equal(["Drive", "Cold"], storage.Files[".gears/storage.json"]!["storages"]!.AsArray().Select(s => Text(s!["name"])));
        Assert.Equal("Cold", Text(storage.Files[".gears/workflows/intake.json"]!["nodes"]![0]!["settings"]!["storage"]));
        Assert.Equal("Hot", Text(Renamed("storage", "Drive", "Hot").Files[".gears/pages/Projects.json"]!["components"]![2]!["props"]!["storage"]));

        var converter = Renamed("converter", "Money", "Cash");
        Assert.Equal("Cash", converter.Model!.Models.Single(m => m.Name == "Project").Properties[0].Conversions![0].Converter);
        Assert.Equal(["Cash", "Dates"], converter.Files[".gears/converters.json"]!["converters"]!.AsArray().Select(c => Text(c!["name"])));

        var category = Renamed("fileCategory", "Docs", "Papers");
        Assert.All(category.Model!.Models.Where(m => m.FileType), m => Assert.Equal("Papers", m.FileCategory));

        var file = Renamed("pageFile", "plan.png", "site-plan.png");
        Assert.True(file.Assets.ContainsKey(".gears/assets/pages/site-plan.png"));
        Assert.Equal("site-plan.png", Text(file.Files[".gears/pages/Projects.json"]!["components"]![1]!["props"]!["src"]!["name"]));

        var query = Renamed("query", "Open projects", "Open jobs");
        Assert.Equal(["Open jobs", "Unused query"], query.SavedQueries.Select(q => q.Name));
        Assert.Equal("q1", query.SavedQueries[0].Id);
    }

    [Theory]
    [InlineData("navigation", "navigation", "Menu 2", "can only be skipped or replaced")]
    [InlineData("logo", "logo", "logo 2", "can only be skipped or replaced")]
    [InlineData("page", "Nowhere", "Somewhere", "has no page Nowhere")]
    [InlineData("page", "Other", "a/b", "isn't a name")]
    [InlineData("page", "Other", "  ", "isn't a name")]
    public void What_cant_be_renamed_is_refused(string kind, string from, string to, string problem)
        => Assert.Contains(problem, Assert.Throws<GearsException>(() => Renamed(kind, from, to)).Message);
}
