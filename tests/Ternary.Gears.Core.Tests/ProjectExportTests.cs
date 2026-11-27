using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Integrations;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Sharing;

namespace Ternary.Gears.Core.Tests;

/// <summary>Project-Export-Plan step 1: the export document, what it needs, and an import's checks and plan.</summary>
public class ProjectExportTests
{
    private static readonly string Logo = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);

    private static GearsExport Sample()
    {
        var export = new GearsExport
        {
            Name = "Tracker", Provider = "PgSql", ExportedAt = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc),
            Model = new ModelDocument
            {
                Models = [new RecordModel { Name = "Project" }, new RecordModel { Name = "Contract", FileType = true }, new RecordModel { Name = "Tally", View = true }],
                DataSources = [new DataSourceModel { Name = "Ledger", Database = new DatabaseConnection { Secret = "Ledger.Connection" } }]
            }
        };
        export.Files[".gears/theme.json"] = JsonNode.Parse("""{ "accent": "teal" }""");
        export.Files[".gears/pages/Projects.json"] = JsonNode.Parse("""{ "name": "Projects", "components": [] }""");
        export.Files[".gears/storage.json"] = JsonNode.Parse("""{ "storages": [ { "name": "Drive", "kind": "S3", "credential": "Drive.Key" }, { "name": "Archive", "kind": "Path" } ] }""");
        export.Files[".gears/navigation.json"] = JsonNode.Parse("""{ "menu": [], "hidden": [], "access": { "Ledger": ["Finance", " finance ", "Audit"] } }""");
        export.Files[".gears/workflows/intake.json"] = JsonNode.Parse("""
            { "name": "intake", "nodes": [
                { "id": "a", "type": "HttpRequest", "settings": { "url": "https://example.com", "auth": "bearer", "secret": "Api.Token" } },
                { "id": "b", "type": "Email", "settings": { "to": "a@example.com" } },
                { "id": "c", "type": "HttpRequest", "settings": { "secret": "{{ secretName }}" } } ],
              "connections": [] }
            """);
        export.Assets[".gears/assets/logo.png"] = Logo;
        export.SavedQueries.Add(new ExportedQuery("q1", "Open projects", """{ "source": "Project" }"""));
        return export;
    }

    private static StorageKindInfo? Kind(string kind) => kind == "S3"
        ? new StorageKindInfo("S3", "S3-compatible bucket", null, "s3", [new NodeSettingField("bucket", "string", "Bucket", null, true), new NodeSettingField("prefix", "string", "Folder", null, false)], "s3")
        : null;

    [Fact]
    public void An_export_names_what_it_needs_never_their_values()
    {
        var export = Sample();
        ProjectExport.Need(export, Kind, NodeHost.Standard);
        var needs = export.Needs;

        var credential = Assert.Single(needs.Credentials);
        Assert.Equal(("Drive.Key", "s3"), (credential.Name, credential.Shape));
        Assert.Equal(["Storage Drive"], credential.UsedBy);
        Assert.Equal(["Drive", "Archive"], needs.Storages.Select(s => s.Name));
        Assert.Equal(["bucket", "prefix"], needs.Storages[0].Settings);
        Assert.Empty(needs.Storages[1].Settings);
        // A node's secret, and a data source's connection; an expression names none.
        Assert.Equal(["Api.Token", "Ledger.Connection"], needs.Secrets.Select(s => s.Name));
        Assert.Equal(["Workflow intake"], needs.Secrets[0].UsedBy);
        Assert.Equal(["Data source Ledger"], needs.Secrets[1].UsedBy);
        Assert.True(needs.Mail);
        Assert.Equal(["Audit", "Finance"], needs.Groups);
    }

    [Fact]
    public void An_export_reads_back_as_it_was_written()
    {
        var export = Sample();
        var read = ProjectImport.Read(export.ToJson());

        Assert.Equal(GearsExport.CurrentFormat, read.Format);
        Assert.Equal(ExportKind.Project, read.Kind);
        Assert.Equal(export.Files.Keys, read.Files.Keys);
        Assert.Equal(Logo, read.Assets[".gears/assets/logo.png"]);
        Assert.Equal(["Project", "Contract", "Tally"], read.Model!.Models.Select(m => m.Name));
        Assert.Contains("\"kind\": \"Project\"", export.ToJson());
    }

    [Theory]
    [InlineData("""{ "files": {} }""", "no gears-export format")]
    [InlineData("""{ "format": "gears-export/9" }""", "this Gears reads gears-export/1")]
    [InlineData("""{ "format": "gears-export/1", "files": { ".gears/../secrets.json": {} } }""", "isn't a .gears JSON file")]
    [InlineData("""{ "format": "gears-export/1", "files": { "src/Program.json": {} } }""", "isn't a .gears JSON file")]
    [InlineData("""{ "format": "gears-export/1", "files": { ".gears/pages/x.cs": {} } }""", "isn't a .gears JSON file")]
    [InlineData("""{ "format": "gears-export/1", "files": { ".gears/model.json": {} } }""", "is the model's")]
    [InlineData("""{ "format": "gears-export/1", "assets": { ".gears/assets/run.exe": "AA==" } }""", "isn't the logo or a page file")]
    [InlineData("""{ "format": "gears-export/1", "assets": { ".gears/assets/pages/a.png": "not base64!" } }""", "isn't base64")]
    [InlineData("""{ "format": "gears-export/1", "savedQueries": [ { "id": "", "name": "x", "definition": "{}" } ] }""", "no id or name")]
    [InlineData("not json", "It isn't a Gears export")]
    public void An_import_refuses_what_isnt_a_safe_export(string json, string problem)
    {
        var refused = Assert.Throws<GearsException>(() => ProjectImport.Read(json));
        Assert.Equal(GearsError.Validation, refused.Error);
        Assert.Contains(problem, refused.Message);
    }

    [Fact]
    public void An_exports_items_are_its_models_files_entries_assets_and_queries()
    {
        var items = ProjectImport.ItemsOf(Sample()).Select(i => $"{i.Kind}:{i.Name}").ToList();

        Assert.Equal([
            "dataSource:Ledger", "fileType:Contract", "logo:logo", "model:Project", "model:Tally", "navigation:navigation", "page:Projects",
            "query:Open projects", "storage:Archive", "storage:Drive", "theme:theme", "workflow:intake"], items);
    }

    [Fact]
    public void A_plan_says_what_is_new_the_same_or_clashing_and_writes_nothing()
    {
        var incoming = Sample();
        var target = Sample();
        target.Files[".gears/theme.json"] = JsonNode.Parse("""{ "accent": "red" }""");
        target.Files.Remove(".gears/pages/Projects.json");
        target.Model!.Models[0].Name = "PROJECT"; // names match case aside

        var plan = ProjectImport.Plan(incoming, target, "PgSql");
        ImportItemStatus Of(string kind, string name) => plan.Items.Single(i => i.Kind == kind && i.Name == name).Status;

        Assert.Equal(ImportItemStatus.Clash, Of("theme", "theme"));
        Assert.Equal(ImportItemStatus.New, Of("page", "Projects"));
        Assert.Equal(ImportItemStatus.Clash, Of("model", "Project"));
        Assert.Equal(ImportItemStatus.Same, Of("workflow", "intake"));
        Assert.Empty(plan.Warnings);
        // Into a new project, everything is new.
        Assert.All(ProjectImport.Plan(incoming, null, "PgSql").Items, i => Assert.Equal(ImportItemStatus.New, i.Status));
    }

    [Fact]
    public void A_plan_on_another_provider_warns_about_what_is_the_designs_own()
    {
        var plan = ProjectImport.Plan(Sample(), null, "SqlLite");

        Assert.Contains(plan.Warnings, w => w.Contains("designed on PgSql, and goes on SqlLite"));
        Assert.Contains(plan.Warnings, w => w.StartsWith("Tally reads a view"));
        Assert.Equal(2, plan.Warnings.Count);
    }

    [Theory]
    [InlineData(".gears/assets/logo.png", true)]
    [InlineData(".gears/assets/logo.svg", true)]
    [InlineData(".gears/assets/pages/plan.pdf", true)]
    [InlineData(".gears/assets/pages/deep/plan.pdf", true)]
    [InlineData(".gears/assets/other.png", false)]
    [InlineData(".gears/assets/pages/x.json", false)]
    [InlineData(".gears/nodes/Acme.nupkg", false)]
    public void Only_the_logo_and_page_files_travel_as_assets(string path, bool asset)
        => Assert.Equal(asset, ProjectExport.IsAsset(path));
}
