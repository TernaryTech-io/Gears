using Microsoft.OpenApi;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.ApiDocs;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The API documentation's OpenAPI document (API documentation plan, step 1): it covers what a
/// service key may do, with each model's schema from its properties, and it's valid OpenAPI 3.1.
/// </summary>
public class OpenApiBuilderTests
{
    /// <summary>A shop: products (every kind of property), customers and their orders, a dataset, a file and a database.</summary>
    private static ModelDocument Shop()
    {
        var document = new ModelDocument
        {
            Interface = "IOnlineShop",
            Models =
            [
                new RecordModel
                {
                    Name = "Product", Description = "Something the shop sells.",
                    Properties =
                    [
                        new PropertyModel { Name = "Name", Required = true, MaxLength = 100, Description = "What it's called." },
                        new PropertyModel { Name = "Price", Type = PropertyType.Decimal, Minimum = "0" },
                        new PropertyModel { Name = "InStock", Type = PropertyType.Bool, Default = "true" },
                        new PropertyModel { Name = "Released", Type = PropertyType.Date, Nullable = true },
                        new PropertyModel { Name = "Sku", Check = TextCheck.Pattern, Pattern = "^[A-Z]{3}-[0-9]{4}$" },
                        new PropertyModel { Name = "SupportEmail", Check = TextCheck.Email },
                        new PropertyModel { Name = "Photo", File = true, Nullable = true },
                        new PropertyModel { Name = "Labels", Array = true }
                    ]
                },
                new RecordModel
                {
                    Name = "Customer",
                    Properties = [new PropertyModel { Name = "Name", Required = true }],
                    Relations = [new RelationModel { Name = "Orders", Kind = RelationKind.HasMany, Target = "Order", InverseProperty = "Customer" }]
                },
                new RecordModel
                {
                    Name = "Order",
                    Properties = [new PropertyModel { Name = "Total", Type = PropertyType.Decimal }],
                    Relations = [new RelationModel { Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer", InverseProperty = "Orders" }]
                },
                new RecordModel
                {
                    Name = "Supplier", Source = "Suppliers",
                    Properties = [new PropertyModel { Name = "Company" }, new PropertyModel { Name = "Rating", Type = PropertyType.Int }]
                },
                new RecordModel
                {
                    Name = "Contact", Source = "CRMDatabase", StoredName = "contacts",
                    Properties = [new PropertyModel { Name = "ContactId", Type = PropertyType.Int, Key = 0 }, new PropertyModel { Name = "FullName" }]
                }
            ],
            Datasets = [new DatasetModel { Name = "Status", Values = [new DatasetValue { Value = "Active" }, new DatasetValue { Value = "Retired" }] }],
            DataSources =
            [
                new DataSourceModel { Name = "Suppliers", Kind = DataSourceKind.Csv, FileName = "suppliers.csv" },
                new DataSourceModel { Name = "CRMDatabase", Kind = DataSourceKind.Database, Database = new DatabaseConnection { ReadOnly = true } }
            ]
        };
        return document;
    }

    /// <summary>The shop's API: Product without Delete, Order left out, the file's and the database's models in.</summary>
    private static OpenApiDocument Build(ModelDocument? document = null)
    {
        document ??= Shop();
        var settings = ApiSettings.Apply(document, new(),
        [
            new("Product", Include: true, Create: true, Read: true, Update: true, Delete: false),
            new("Order", Include: false, Create: true, Read: true, Update: true, Delete: true),
            new("Supplier", Include: true, Create: false, Read: true, Update: false, Delete: false),
            new("Contact", Include: true, Create: false, Read: true, Update: false, Delete: false)
        ]);
        return OpenApiBuilder.Build(new ApiDocsSource("Online Shop", "development", "Development", "v3", document, ApiSettings.Endpoints(document, settings)));
    }

    private static HashSet<string> Methods(OpenApiDocument document, string path)
        => document.Paths.TryGetValue(path, out var item) ? [.. item.Operations!.Keys.Select(m => m.Method)] : [];

    [Fact]
    public void It_covers_what_a_service_key_may_do()
    {
        var document = Build();

        Assert.Equal("Online Shop API", document.Info.Title);
        Assert.Equal("v3", document.Info.Version);
        Assert.Equal("/development/api", document.Servers![0].Url);

        // Product: everything but Delete, and add or change (Create and Update).
        Assert.Equal(["GET", "POST", "PUT"], Methods(document, "/online-shop/product").Order());
        Assert.Equal(["GET", "PUT"], Methods(document, "/online-shop/product/{key}").Order());
        Assert.Equal(["POST"], Methods(document, "/online-shop/product/query"));
        Assert.Equal(["POST"], Methods(document, "/online-shop/product/upsert"));

        // Order is left out, and so is Customer's relation to it.
        Assert.DoesNotContain(document.Paths.Keys, p => p.Contains("/order"));
        Assert.Equal(["DELETE", "GET", "POST", "PUT"], Methods(document, "/online-shop/customer").Order());
        Assert.False(document.Components!.Schemas!.ContainsKey("Order"));

        // A dataset is the project's, at its own address.
        Assert.Contains("GET", Methods(document, "/online-shop/status"));

        // A file's model is only read: a page or a query, by no key; at its data source's address.
        Assert.Equal(["GET"], Methods(document, "/suppliers/supplier"));
        Assert.Equal(["POST"], Methods(document, "/suppliers/supplier/query"));
        Assert.DoesNotContain("/suppliers/supplier/{key}", document.Paths.Keys);
        // A database's (an acronym stays one word): read, by its key as text.
        Assert.Equal(["GET"], Methods(document, "/crm-database/contact"));
        Assert.Equal(["GET"], Methods(document, "/crm-database/contact/{key}"));

        // Product has a File property: the project's file routes.
        Assert.Equal(["POST"], Methods(document, "/online-shop/files"));
        Assert.Equal(["DELETE", "GET", "PUT"], Methods(document, "/online-shop/files/{key}").Order());

        // The models are grouped by data source (x-tagGroups): the project's, with its files, then each External Data Source's, by name.
        var groups = ((JsonNodeExtension)document.Extensions!["x-tagGroups"]).Node.AsArray();
        Assert.Equal(["Online Shop", "CRM Database", "Suppliers"], groups.Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal(["Customer", "Product", "Status", "Files"], groups[0]!["tags"]!.AsArray().Select(t => t!.GetValue<string>()));

        // Every operation needs the key, and has a unique id.
        Assert.Single(document.Security!);
        var ids = document.Paths.Values.SelectMany(p => p.Operations!.Values).Select(o => o.OperationId).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void A_models_schema_follows_its_properties()
    {
        var schemas = Build().Components!.Schemas!;
        var product = schemas["Product"];
        var properties = product.Properties!;

        Assert.Equal(["name"], product.Required!);
        Assert.Equal(JsonSchemaType.String, properties["name"].Type);
        Assert.Equal(100, properties["name"].MaxLength);
        Assert.Equal("What it's called.", properties["name"].Description);
        Assert.Equal(JsonSchemaType.Number, properties["price"].Type);
        Assert.Equal("0", properties["price"].Minimum);
        Assert.Equal(JsonSchemaType.Boolean, properties["inStock"].Type);
        Assert.Equal("true", properties["inStock"].Default!.ToJsonString());
        Assert.Equal(JsonSchemaType.String | JsonSchemaType.Null, properties["released"].Type);
        Assert.Equal("date", properties["released"].Format);
        // A file that may be missing: its value, or null.
        Assert.Equal(JsonSchemaType.Null, properties["photo"].OneOf![1].Type);
        Assert.Equal("^[A-Z]{3}-[0-9]{4}$", properties["sku"].Pattern);
        Assert.Equal("email", properties["supportEmail"].Format);
        Assert.Equal(JsonSchemaType.Array, properties["labels"].Type);
        // The key, who changed it and its token come from the API, not from what's sent.
        Assert.True(properties["id"].ReadOnly);
        Assert.True(properties["version"].ReadOnly);
        Assert.Contains("timeStamp", properties.Keys);

        // A has-one relation is its key (Order is in the API with the defaults).
        var defaults = Shop();
        var order = OpenApiBuilder.Build(new ApiDocsSource("Online Shop", "development", "Development", "v3", defaults, ApiSettings.Endpoints(defaults, new())))
            .Components!.Schemas!["Order"].Properties!;
        Assert.Equal("^[0-9a-f]{24}$", order["customerId"].Pattern);
        Assert.Equal(JsonSchemaType.String | JsonSchemaType.Null, order["customerId"].Type);
        // A file's and a database's records have no version.
        Assert.DoesNotContain("version", schemas["Supplier"].Properties!.Keys);
        Assert.DoesNotContain("id", schemas["Supplier"].Properties!.Keys);
        Assert.Contains("id", schemas["Contact"].Properties!.Keys);
        Assert.DoesNotContain("version", schemas["Contact"].Properties!.Keys);

        // Examples are made from the types.
        Assert.Equal("jane@example.com", product.Examples![0]!["supportEmail"]!.GetValue<string>());
        Assert.Equal("2026-01-31", product.Examples[0]!["released"]!.GetValue<string>());
    }

    [Fact]
    public void Its_json_and_yaml_are_valid_openapi_and_the_same_on_every_build()
    {
        var json = OpenApiBuilder.ToJson(Build());
        Assert.Equal(json, OpenApiBuilder.ToJson(Build()));
        Assert.Contains("\"openapi\": \"3.1", json);

        var read = OpenApiDocument.Parse(json, "json");
        Assert.Empty(read.Diagnostic!.Errors);
        Assert.Empty(read.Document!.Validate(ValidationRuleSet.GetDefaultRuleSet()) ?? []);
        Assert.Equal("Online Shop API", read.Document.Info.Title);

        var yaml = OpenApiBuilder.ToYaml(Build());
        Assert.StartsWith("openapi: ", yaml.TrimStart());
        var parsed = new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml);
        Assert.Contains("paths", parsed.Keys);
    }

    [Fact]
    public void An_interface_is_named_by_its_words()
    {
        Assert.Equal("online-shop", ApiRoutes.Segment("IOnlineShop"));
        Assert.Equal("crm-database", ApiRoutes.Segment("ICRMDatabase"));
        Assert.Equal("risk-app", ApiRoutes.Segment("IRiskApp"));
        Assert.Equal("order-line", ApiRoutes.ModelSegment("OrderLine"));
    }

    /// <summary>
    /// The Studio's documentation page is tested (e2e/docs.spec.ts) on this shop's document, kept in
    /// web/studio/e2e/fixtures/openapi.json. When the builder changes, set GEARS_UPDATE_FIXTURES=1 and
    /// run this test to write it again.
    /// </summary>
    [Fact]
    public void The_studios_fixture_is_the_builders_document()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Ternary.Gears.slnx")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Ternary.Gears.slnx wasn't found above the test output.");
        var fixture = Path.Combine(root, "web", "studio", "e2e", "fixtures", "openapi.json");
        var json = OpenApiBuilder.ToJson(Build()).ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("GEARS_UPDATE_FIXTURES") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fixture)!);
            File.WriteAllText(fixture, json);
        }
        Assert.True(File.Exists(fixture) && File.ReadAllText(fixture).ReplaceLineEndings("\n") == json,
            "web/studio/e2e/fixtures/openapi.json isn't the builder's document: run this test with GEARS_UPDATE_FIXTURES=1.");
    }

    [Fact]
    public void A_model_with_nothing_allowed_isnt_documented()
    {
        var document = Shop();
        var settings = ApiSettings.Apply(document, new(), [new("Customer", Include: true, Create: false, Read: false, Update: false, Delete: false)]);
        var built = OpenApiBuilder.Build(new ApiDocsSource("Online Shop", "testing", "Testing", "v1", document, ApiSettings.Endpoints(document, settings)));
        Assert.DoesNotContain(built.Paths.Keys, p => p.StartsWith("/online-shop/customer", StringComparison.Ordinal));
        Assert.Equal("/testing/api", built.Servers![0].Url);
    }
}
