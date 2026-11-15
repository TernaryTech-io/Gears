using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>The API Builder's settings: defaults, saving only what differs, external models read only, renames.</summary>
public class ApiSettingsTests
{
    private static ModelDocument Shop() => new()
    {
        Models =
        [
            new RecordModel { Name = "Product" },
            new RecordModel { Name = "Order" },
            new RecordModel { Name = "Customer", Source = "Customer List" }
        ],
        Datasets = [new DatasetModel { Name = "Status" }]
    };

    private static string Row(ApiEndpoint e)
        => $"{e.Model}:{e.Kind}:{(e.Include ? "in" : "out")}:{(e.Create ? "C" : "")}{(e.Read ? "R" : "")}{(e.Update ? "U" : "")}{(e.Delete ? "D" : "")}{(e.Changed ? "*" : "")}";

    [Fact]
    public void Models_take_the_defaults_until_set()
    {
        var endpoints = ApiSettings.Endpoints(Shop(), new());

        // The Project Database's models, then datasets, then External Data Sources' models.
        Assert.Equal(["Order:Model:in:CRUD", "Product:Model:in:CRUD", "Status:Dataset:in:CRUD", "Customer:External:out:R"], endpoints.Select(Row));
        Assert.Equal("Customer List", endpoints[^1].Source);
    }

    [Fact]
    public void Only_what_differs_from_the_defaults_is_kept()
    {
        var document = Shop();
        var file = ApiSettings.Apply(document, new(),
        [
            new("Product", true, true, true, true, false),
            new("Order", true, true, true, true, true),
            new("Customer", true, false, true, false, false)
        ]);

        Assert.Equal(["Customer", "Product"], file.Models.Keys);
        Assert.Equal(["Order:Model:in:CRUD", "Product:Model:in:CRU*", "Status:Dataset:in:CRUD", "Customer:External:in:R*"], ApiSettings.Endpoints(document, file).Select(Row));

        // Back to the default: its entry goes.
        var back = ApiSettings.Apply(document, file, [new("Product", true, true, true, true, true)]);
        Assert.Equal(["Customer"], back.Models.Keys);

        // A model the document no longer has is dropped.
        document.Models.RemoveAll(m => m.Name == "Customer");
        Assert.Empty(ApiSettings.Apply(document, back, []).Models);
    }

    [Fact]
    public void External_models_are_read_only_and_unknown_models_refused()
    {
        var document = Shop();
        var writes = Assert.Throws<GearsException>(() => ApiSettings.Apply(document, new(), [new("Customer", true, true, true, false, false)]));
        Assert.Contains("can only be read", writes.Message);
        var unknown = Assert.Throws<GearsException>(() => ApiSettings.Apply(document, new(), [new("Invoice", true, true, true, true, true)]));
        Assert.Contains("no model Invoice", unknown.Message);

        // A file edited by hand to give an external model writes still reads as read only.
        var file = new ApiSettingsFile();
        file.Models["Customer"] = new ApiModelSettings { Include = true, Create = true, Read = true, Update = true, Delete = true };
        Assert.Equal("Customer:External:in:R*", Row(ApiSettings.Endpoints(document, file).Single(e => e.Model == "Customer")));
    }

    [Fact]
    public void The_file_round_trips_and_renames_follow()
    {
        var root = Path.Combine(Path.GetTempPath(), "ternary-gears-api-settings", Guid.NewGuid().ToString("N"));
        try
        {
            var file = ApiSettings.Apply(Shop(), new(), [new("Product", false, true, true, true, true)]);
            ApiSettings.Write(root, file);
            Assert.Contains("\"include\": false", File.ReadAllText(Path.Combine(root, ApiSettings.Path)));

            Assert.True(ApiSettings.Rename(root, new Dictionary<string, string> { ["Item"] = "Product" }));
            Assert.Equal(["Item"], ApiSettings.Read(root).Models.Keys);
            Assert.False(ApiSettings.Rename(root, new Dictionary<string, string> { ["Thing"] = "Nothing" }));

            // With nothing left, the file goes.
            ApiSettings.Write(root, new());
            Assert.False(File.Exists(Path.Combine(root, ApiSettings.Path)));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Published_documentation_is_kept_through_endpoint_saves()
    {
        var root = Path.Combine(Path.GetTempPath(), "ternary-gears-api-settings", Guid.NewGuid().ToString("N"));
        try
        {
            // Published with every model at its defaults: the file stays, for the switch.
            ApiSettings.Write(root, new ApiSettingsFile { Documentation = new() { Enabled = true } });
            Assert.Contains("\"enabled\": true", File.ReadAllText(Path.Combine(root, ApiSettings.Path)));
            Assert.True(ApiSettings.Read(root).DocumentationEnabled);

            // Saving the endpoints keeps it.
            var saved = ApiSettings.Apply(Shop(), ApiSettings.Read(root), [new("Product", true, true, true, true, false)]);
            Assert.True(saved.DocumentationEnabled);

            // Turned off, it isn't written: the file has only the models, then nothing.
            saved.Documentation = new() { Enabled = false };
            ApiSettings.Write(root, saved);
            Assert.DoesNotContain("documentation", File.ReadAllText(Path.Combine(root, ApiSettings.Path)));
            ApiSettings.Write(root, new() { Documentation = new() { Enabled = false } });
            Assert.False(File.Exists(Path.Combine(root, ApiSettings.Path)));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_change_is_described_for_the_commit()
    {
        var document = Shop();
        var before = ApiSettings.Endpoints(document, new());
        var after = ApiSettings.Endpoints(document, ApiSettings.Apply(document, new(),
            [new("Product", true, true, true, true, false), new("Order", false, true, true, true, true), new("Customer", true, false, true, false, false)]));

        Assert.Equal(["Order: left out of the API", "Product: Delete off", "Customer: included in the API"], ApiSettings.Describe(before, after));
    }

    [Fact]
    public void The_settings_file_needs_no_app_restart()
        => Assert.True(Views.AppBuilderRules.IsRuntimeOnly(ApiSettings.Path));
}
