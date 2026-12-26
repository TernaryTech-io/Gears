using System.Text.Json.Nodes;
using Gears.Automation;
using Gears.Modeling;
using Gears.Sharing;

namespace Gears.Core.Tests;

/// <summary>Project-Export-Plan step 2: what a piece uses, all the way down, and a piece's export.</summary>
public class ExportDependenciesTests
{
    internal static GearsExport Project()
    {
        var export = new GearsExport
        {
            Name = "Tracker", Provider = "PgSql",
            Model = new ModelDocument
            {
                Models =
                [
                    new RecordModel
                    {
                        Name = "Project", Relations = [new RelationModel { Name = "Client", Target = "Client" }],
                        Properties = [new PropertyModel { Name = "Budget", Conversions = [new PropertyConversion { Converter = "Money" }] }]
                    },
                    new RecordModel { Name = "Client" },
                    new RecordModel { Name = "Contract", FileType = true, FileCategory = "Docs" },
                    new RecordModel { Name = "Invoice", FileType = true, FileCategory = "Docs" },
                    new RecordModel { Name = "Unused" },
                    new RecordModel { Name = "Ledger", Source = "Books" }
                ],
                DataSources = [new DataSourceModel { Name = "Books" }]
            }
        };
        export.Files[".gears/converters.json"] = JsonNode.Parse("""{ "converters": [ { "name": "Money" }, { "name": "Dates" } ], "uses": [] }""");
        export.Files[".gears/file-categories.json"] = JsonNode.Parse("""{ "categories": [ { "name": "Docs", "fileTypes": ["Contract", "Invoice"] } ] }""");
        export.Files[".gears/storage.json"] = JsonNode.Parse("""{ "storages": [ { "name": "Drive", "kind": "Path", "rules": [ { "path": "/in", "fileType": "Contract" } ] }, { "name": "Other", "kind": "Path" } ] }""");
        export.Files[".gears/pages/Projects.json"] = JsonNode.Parse("""
            { "name": "Projects",
              "data": [ { "id": "d1", "name": "open", "kind": "query", "query": "q1" }, { "id": "d2", "name": "ledger", "source": "Books", "model": "Ledger" } ],
              "components": [
                { "id": "m", "type": "module", "props": { "module": "Project form" } },
                { "id": "i", "type": "image", "props": { "src": { "from": "page", "name": "plan.png" } } },
                { "id": "f", "type": "recordFiles", "props": { "model": "Project", "storage": "Drive", "fileTypes": "Invoice, Contract" } } ],
              "events": [ { "id": "e", "event": "load", "action": "runAutomation", "params": { "kind": "workflow", "name": "intake" } } ] }
            """);
        export.Files[".gears/pages/Other.json"] = JsonNode.Parse("""{ "name": "Other" }""");
        export.Files[".gears/modules/Project form.json"] = JsonNode.Parse("""{ "name": "Project form", "data": [ { "id": "d", "name": "p", "model": "Project" } ] }""");
        export.Files[".gears/workflows/intake.json"] = JsonNode.Parse("""
            { "name": "intake", "nodes": [
                { "id": "l", "type": "ListFiles", "settings": { "storage": "Other" } },
                { "id": "t", "type": "SetFileType", "settings": { "type": "Invoice" } },
                { "id": "s", "type": "Import", "settings": { "model": "Client" } } ], "connections": [] }
            """);
        export.Files[".gears/navigation.json"] = JsonNode.Parse("""{ "menu": [ { "name": "Projects", "children": [ { "name": "Other", "children": [] } ] } ], "hidden": [], "access": {} }""");
        export.Assets[".gears/assets/pages/plan.png"] = "AAEC";
        export.Assets[".gears/assets/pages/unused.png"] = "AAEC";
        export.Assets[".gears/assets/logo.png"] = "AAEC";
        export.SavedQueries.Add(new ExportedQuery("q1", "Open projects", """{ "source": "Project" }"""));
        export.SavedQueries.Add(new ExportedQuery("q2", "Unused query", """{ "source": "Unused" }"""));
        return export;
    }

    private static List<string> Names(IEnumerable<ExportDependency> found) => [.. found.Select(d => $"{d.Kind}:{d.Name}").Order()];

    [Fact]
    public void A_pages_dependencies_are_found_all_the_way_down()
    {
        var found = ExportDependencies.Of(Project(), [new ItemRef("page", "Projects")], NodeHost.Standard);

        Assert.Equal([
            "converter:Money", "dataSource:Books", "fileCategory:Docs", "fileType:Contract", "fileType:Invoice", "model:Client", "model:Ledger", "model:Project",
            "module:Project form", "pageFile:plan.png", "query:Open projects", "storage:Drive", "storage:Other", "workflow:intake"], Names(found));
        // Each says what uses it first.
        Assert.Equal("Page Projects", found.Single(d => d.Name == "Project form").UsedBy);
        Assert.Equal("Workflow intake", found.Single(d => d.Name == "Other").UsedBy);
    }

    [Fact]
    public void A_workflows_dependencies_are_what_its_nodes_pick()
    {
        var found = ExportDependencies.Of(Project(), [new ItemRef("workflow", "intake")], NodeHost.Standard);

        Assert.Equal(["fileCategory:Docs", "fileType:Contract", "fileType:Invoice", "model:Client", "storage:Other"], Names(found));
    }

    [Fact]
    public void A_settings_list_of_models_file_types_or_storages_is_each_a_dependency()
    {
        var project = Project();
        project.Files[".gears/workflows/search.json"] = JsonNode.Parse("""
            { "name": "search", "nodes": [
                { "id": "r", "type": "ReadRecordsForSearch", "settings": { "models": ["Client", "Project"] } },
                { "id": "f", "type": "ReadFilesForSearch", "settings": { "fileTypes": ["Contract"], "storages": ["", "Other"] } } ], "connections": [] }
            """);
        var found = ExportDependencies.Of(project, [new ItemRef("workflow", "search")], NodeHost.Standard);

        Assert.Equal(["converter:Money", "fileCategory:Docs", "fileType:Contract", "fileType:Invoice", "model:Client", "model:Project", "storage:Other"], Names(found));
    }

    [Fact]
    public void A_models_dependencies_are_its_relations_converters_and_category_and_chosen_ones_arent_offered()
    {
        var found = ExportDependencies.Of(Project(), [new ItemRef("model", "project"), new ItemRef("model", "Client")], NodeHost.Standard);

        Assert.Equal(["converter:Money"], Names(found));
        Assert.Equal(["fileCategory:Docs", "fileType:Contract", "fileType:Invoice"], Names(ExportDependencies.Of(Project(), [new ItemRef("storage", "Drive")], NodeHost.Standard)));
        // The menu offers its pages (and what they use).
        var menu = Names(ExportDependencies.Of(Project(), [new ItemRef("navigation", "navigation")], NodeHost.Standard));
        Assert.Contains("page:Other", menu);
        Assert.Contains("page:Projects", menu);
    }

    [Fact]
    public void A_piece_holds_only_what_was_chosen_with_its_needs()
    {
        var piece = ExportDependencies.Piece(Project(),
            [new ItemRef("workflow", "intake"), new ItemRef("model", "Client"), new ItemRef("storage", "Other"), new ItemRef("converter", "Money"), new ItemRef("pageFile", "plan.png"),
             new ItemRef("query", "Open projects")], "Intake", _ => null, NodeHost.Standard);

        Assert.Equal((ExportKind.Piece, "Intake"), (piece.Kind, piece.Name));
        Assert.Equal(["Client"], piece.Model!.Models.Select(m => m.Name));
        Assert.Empty(piece.Model.DataSources);
        Assert.Equal([".gears/converters.json", ".gears/storage.json", ".gears/workflows/intake.json"], piece.Files.Keys);
        Assert.Equal(["Other"], piece.Files[".gears/storage.json"]!["storages"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()));
        Assert.Equal(["Money"], piece.Files[".gears/converters.json"]!["converters"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()));
        Assert.Equal([".gears/assets/pages/plan.png"], piece.Assets.Keys);
        Assert.Equal(["Open projects"], piece.SavedQueries.Select(q => q.Name));
        Assert.Equal(["Other"], piece.Needs.Storages.Select(s => s.Name));
        // It reads back as an export.
        Assert.Equal(ExportKind.Piece, ProjectImport.Read(piece.ToJson()).Kind);
    }

    [Fact]
    public void A_piece_without_models_has_no_model()
        => Assert.Null(ExportDependencies.Piece(Project(), [new ItemRef("page", "Other")], "Other", _ => null, NodeHost.Standard).Model);
}
