using Gears.ApiBuilder;
using Gears.Modeling;

namespace Gears.Core.Tests;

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
    public void Search_follows_Read_unless_it_is_turned_off()
    {
        var document = Shop();
        // Every model searches as it reads; Search isn't kept while it follows Read.
        Assert.All(ApiSettings.Endpoints(document, new()), e => Assert.Equal(e.Read, e.Search));
        var off = ApiSettings.Apply(document, new(), [new("Product", true, true, true, true, true, Search: false)]);
        Assert.False(off.Models["Product"].Search);
        var product = ApiSettings.Endpoints(document, off).Single(e => e.Model == "Product");
        Assert.True(product is { Read: true, Search: false, Changed: true });
        Assert.Equal(["Product: Search off"], ApiSettings.Describe(ApiSettings.Endpoints(document, new()), ApiSettings.Endpoints(document, off)));
        // A change that doesn't name Search (the Studio before SR2) keeps what's saved.
        var kept = ApiSettings.Apply(document, off, [new("Product", true, false, true, true, true)]);
        Assert.False(kept.Models["Product"].Search);
        // On again, it follows Read and isn't kept.
        Assert.Empty(ApiSettings.Apply(document, off, [new("Product", true, true, true, true, true, Search: true)]).Models);
        // Searching needs Read.
        var error = Assert.Throws<GearsException>(() => ApiSettings.Apply(document, new(), [new("Product", true, true, false, true, true, Search: true)]));
        Assert.Contains("needs Read", error.Message);
        // A file without Search searches as it reads.
        var file = ApiSettings.Parse("""{ "models": { "Product": { "include": true, "read": false } } }""");
        Assert.False(ApiSettings.Endpoints(document, file).Single(e => e.Model == "Product").Search);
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
