using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Data.Types;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

public class ModelMapperTests
{
    /// <summary>A new "Online Shop" document: Product, Order and OrderLine.</summary>
    internal static ModelDocument Shop() => new()
    {
        Interface = "IOnlineShop",
        Models =
        [
            new RecordModel
            {
                Name = "Product",
                Properties =
                [
                    new() { Name = "Name", Type = PropertyType.String, Required = true, MaxLength = 200, Label = "Product name" },
                    new() { Name = "Price", Type = PropertyType.Decimal, Precision = 18, Scale = 2, Format = DataTypeFormat.Currency },
                    new() { Name = "Sku", Type = PropertyType.String, Nullable = true, Unique = true },
                    new() { Name = "Status", Type = PropertyType.String, Default = "active" }
                ]
            },
            new RecordModel
            {
                Name = "Order",
                Properties = [new() { Name = "Placed", Type = PropertyType.DateTime }],
                Relations = [new() { Name = "Lines", Kind = RelationKind.HasMany, Target = "OrderLine", InverseProperty = "Order" }]
            },
            new RecordModel
            {
                Name = "OrderLine",
                Properties = [new() { Name = "Quantity", Type = PropertyType.Int }],
                Relations =
                [
                    new() { Name = "Order", Kind = RelationKind.HasOne, Target = "Order", InverseProperty = "Lines" },
                    new() { Name = "Product", Kind = RelationKind.HasOne, Target = "Product" }
                ]
            }
        ]
    };

    private static CodeAssembly Empty() => CodeAssembly.Create("OnlineShop.Models");

    private static CodeAssembly Merge(ModelDocument document, CodeAssembly? spec = null)
        => ModelMapper.Merge(spec ?? Empty(), document, DataSourceProvider.PgSql);

    [Fact]
    public void NewDocument_MergesIntoAValidSpec_AndReadsBack()
    {
        var spec = Merge(Shop());

        Assert.True(spec.Validate().Success, spec.Validate().ToString());
        Assert.Contains(spec.Interfaces, i => i.Name == "IOnlineShop");
        Assert.Contains(spec.Classes, c => c.Name == "OnlineShopDb" && c.Modifiers == CodeClassModifiers.None);

        var read = ModelMapper.Read(spec);
        Assert.Equal("IOnlineShop", read.Interface);
        var product = read.Models.Single(m => m.Name == "Product");
        Assert.Equal("IOnlineShop", product.Interface);
        var price = product.Properties.Single(p => p.Name == "Price");
        Assert.Equal((PropertyType.Decimal, 18, 2, DataTypeFormat.Currency), (price.Type, price.Precision!.Value, price.Scale!.Value, price.Format!.Value));
        var name = product.Properties.Single(p => p.Name == "Name");
        Assert.Equal((true, 200, "Product name"), (name.Required, name.MaxLength!.Value, name.Label));
        Assert.True(product.Properties.Single(p => p.Name == "Sku").Unique);
        Assert.Equal("active", product.Properties.Single(p => p.Name == "Status").Default);
        var lines = read.Models.Single(m => m.Name == "Order").Relations.Single();
        Assert.Equal((RelationKind.HasMany, "OrderLine", "Order"), (lines.Kind, lines.Target, lines.InverseProperty));
    }

    [Fact]
    public void A_file_type_is_marked_on_its_class_reads_back_and_comes_off()
    {
        var document = Shop();
        document.Models.Add(new RecordModel
        {
            Name = "Contract", FileType = true,
            Properties = [new() { Name = "Counterparty", Type = PropertyType.String, MaxLength = 100 }, new() { Name = "SignedOn", Type = PropertyType.Date, Nullable = true }]
        });
        var spec = Merge(document);
        var read = ModelMapper.Read(spec);
        Assert.True(read.Models.Single(m => m.Name == "Contract").FileType);
        Assert.False(read.Models.Single(m => m.Name == "Product").FileType);
        Assert.True(CodeCompiler.Compile(spec).Success);

        read.Models.Single(m => m.Name == "Contract").FileType = false;
        Assert.False(ModelMapper.Read(Merge(read, spec)).Models.Single(m => m.Name == "Contract").FileType);
    }

    [Fact]
    public void GeneratedCode_Compiles()
    {
        _ = typeof(Ternary.Data.PgSql.PgSqlDataSourceFactory).Assembly;
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
        _ = typeof(System.ComponentModel.DataAnnotations.RequiredAttribute).Assembly;

        var result = CodeCompiler.Compile(Merge(Shop()));

        Assert.True(result.Success, result.ToString());
    }

    [Fact]
    public void RelationSettings_RoundTripAndShowInTheDiff()
    {
        var document = Shop();
        var lines = document.Models.Single(m => m.Name == "Order").Relations.Single();
        lines.InverseRelation = InverseKind.SingleSided;
        lines.StoreAsCollection = true;

        var read = ModelMapper.Read(Merge(document)).Models.Single(m => m.Name == "Order").Relations.Single();
        Assert.Equal((InverseKind.SingleSided, true), (read.InverseRelation!.Value, read.StoreAsCollection));
        // A relation without an explicit inverse kind gets the worked-out one, and reads back explicit.
        var order = ModelMapper.Read(Merge(Shop())).Models.Single(m => m.Name == "OrderLine").Relations.Single(r => r.Name == "Order");
        Assert.Equal(InverseKind.ToMany, order.InverseRelation);

        var before = ModelMapper.Read(Merge(Shop()));
        var after = ModelMapper.Read(Merge(Shop()));
        after.Models.Single(m => m.Name == "Order").Relations[0].StoreAsCollection = true;
        Assert.Equal(ChangeRisk.Risky, Assert.Single(ModelDiff.Compare(before, after)).Risk);
    }

    [Fact]
    public void Renames_PinTheStoredNames_SoDataIsKept()
    {
        var spec = Merge(Shop());
        var document = ModelMapper.Read(spec);
        var product = document.Models.Single(m => m.Name == "Product");
        product.Name = "Item";
        product.Properties.Single(p => p.Name == "Name").Name = "Title";
        // Relations name the target by its new name.
        document.Models.Single(m => m.Name == "OrderLine").Relations.Single(r => r.Name == "Product").Target = "Item";

        var renamed = Merge(document, spec);
        var read = ModelMapper.Read(renamed).Models.Single(m => m.Name == "Item");

        Assert.Equal("Product", read.StoredName);
        Assert.Equal("Name", read.Properties.Single(p => p.Name == "Title").StoredName);
        Assert.True(renamed.Validate().Success, renamed.Validate().ToString());
    }

    [Fact]
    public void Merge_KeepsWhatTheDesignerDoesntManage()
    {
        var spec = Merge(Shop());
        var product = spec.Classes.Single(c => c.Name == "Product");
        product.HasMethod(m => m.WithName("OnSaving"));
        product.HasProperty(p => p.WithName("Tags").WithType("List<string>"));
        product.Properties.Single(p => p.Name == "Name").HasAttribute<ObsoleteAttribute>();

        var document = ModelMapper.Read(spec);
        document.Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Price").Precision = 20;
        var merged = Merge(document, spec).Classes.Single(c => c.Name == "Product");

        Assert.Single(merged.Methods);
        Assert.Contains(merged.Properties, p => p.Name == "Tags");
        Assert.Contains(merged.Properties.Single(p => p.Name == "Name").Attributes, a => a.Type.Name == "ObsoleteAttribute");
    }

    [Fact]
    public void Validate_PointsAtTheField()
    {
        var document = Shop();
        var product = document.Models[0];
        product.Properties.Add(new() { Name = "Id", Type = PropertyType.Int });
        product.Properties.Add(new() { Name = "Weight", Type = PropertyType.Int, MaxLength = 4 });
        product.Properties.Add(new() { Name = "Cost", Type = PropertyType.Decimal, Default = "lots" });
        document.Models[1].Relations[0].Target = "Missing";

        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql);

        Assert.Contains(issues, i => i.Path == "models[0].properties[4].name");
        Assert.Contains(issues, i => i.Path == "models[0].properties[5].maxLength");
        Assert.Contains(issues, i => i.Path == "models[0].properties[6].default");
        Assert.Contains(issues, i => i.Path == "models[1].relations[0].target");
    }

    [Fact]
    public void Relations_AreRefusedOnMongoDb()
    {
        var issues = ModelMapper.Validate(Shop(), DataSourceProvider.MongoDb);

        Assert.Contains(issues, i => i.Path.EndsWith("relations[0].kind", StringComparison.Ordinal));
        Assert.Empty(ModelMapper.Validate(Shop(), DataSourceProvider.LiteDb));
    }

    [Fact]
    public void Diff_ClassifiesRisk()
    {
        var before = ModelMapper.Read(Merge(Shop()));
        var after = ModelMapper.Read(Merge(Shop()));
        var product = after.Models.Single(m => m.Name == "Product");
        product.Properties.Single(p => p.Name == "Name").Name = "Title";                             // rename: safe
        product.Properties.RemoveAll(p => p.Name == "Status");                                         // drop: destructive
        product.Properties.Add(new() { Name = "Stock", Type = PropertyType.Int });                     // required, no default: risky
        product.Properties.Add(new() { Name = "Notes", Type = PropertyType.String, Nullable = true }); // nullable: safe
        product.Properties.Single(p => p.Name == "Price").Type = PropertyType.Double;                  // type change: risky

        var changes = ModelDiff.Compare(before, after);

        Assert.Equal(ChangeRisk.Destructive, changes[0].Risk);
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Destructive && c.Target.EndsWith("Status", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Risky && c.Target.EndsWith("Stock", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Risky && c.Target.EndsWith("Price", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Safe && c.Target.EndsWith("Title", StringComparison.Ordinal) && c.Description.StartsWith("Renamed", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Safe && c.Target.EndsWith("Notes", StringComparison.Ordinal));
        Assert.Empty(ModelDiff.Compare(before, ModelMapper.Read(Merge(Shop()))));
    }

    [Theory]
    [InlineData("OnlineShop", "IOnlineShop")]
    [InlineData("Helpdesk", "IHelpdesk")]
    [InlineData("Contoso.Helpdesk", "IHelpdesk")]
    public void BaseInterface_ComesFromTheRootNamespace(string rootNamespace, string expected)
        => Assert.Equal(expected, ModelMapper.BaseInterfaceName(rootNamespace));

    [Fact]
    public void Validate_RefusesTheGeneratedClassNames()
    {
        var document = Shop();
        document.Models[0].Name = "OnlineShopDb";

        Assert.Contains(ModelMapper.Validate(document, DataSourceProvider.PgSql), i => i.Path == "models[0].name");
    }

    [Fact]
    public void Merge_RenamesTheOnlyInterface_ToTheBaseInterface()
    {
        var before = ModelMapper.Read(Merge(Shop()));
        var after = ModelMapper.Read(Merge(Shop()));
        after.Interface = "IShop";

        var spec = Merge(after, Merge(Shop()));

        Assert.Equal("IShop", Assert.Single(spec.Interfaces).Name);
        Assert.Contains(spec.Classes, c => c.Name == "ShopDb");
        Assert.DoesNotContain(spec.Classes, c => c.Name == "OnlineShopDb");
        Assert.All(ModelMapper.Read(spec).Models, m => Assert.Equal("IShop", m.Interface));
        var change = Assert.Single(ModelDiff.Compare(before, after));
        Assert.Equal((ChangeRisk.Safe, "IShop"), (change.Risk, change.Target));
    }

    [Fact]
    public void Merge_MovesModelsOfOlderCategories_OntoTheBaseInterface()
    {
        // A project from before categories were removed: Product in IOnlineShop, Ticket in ISupport.
        var spec = Merge(Shop());
        spec.HasRecord(spec.HasCategory("Support"), "Ticket");
        ModelMapper.RegenerateDataSources(spec, DataSourceProvider.PgSql);
        var before = ModelMapper.Read(spec);
        Assert.Null(before.Interface);
        Assert.Equal("ISupport", before.Models.Single(m => m.Name == "Ticket").Interface);

        var after = ModelMapper.Read(spec);
        after.Interface = "IOnlineShop";
        var merged = Merge(after, spec);

        Assert.Equal("IOnlineShop", Assert.Single(merged.Interfaces).Name);
        Assert.DoesNotContain(merged.Classes, c => c.Name == "SupportDb");
        Assert.All(ModelMapper.Read(merged).Models, m => Assert.Equal("IOnlineShop", m.Interface));
        var moved = Assert.Single(ModelDiff.Compare(before, after));
        Assert.Equal((ChangeRisk.Risky, "Ticket"), (moved.Risk, moved.Target));
    }

    /// <summary>Product with an array, long texts and a relation listed between properties.</summary>
    private static ModelDocument Kinds()
    {
        var document = Shop();
        var product = document.Models.Single(m => m.Name == "Product");
        product.Properties.Add(new() { Name = "Tags", Type = PropertyType.String, Array = true });
        product.Properties.Add(new() { Name = "Notes", Type = PropertyType.String, Nullable = true, TextFormat = TextFormat.Markdown });
        product.Properties.Add(new() { Name = "Specs", Type = PropertyType.String, Nullable = true, TextFormat = TextFormat.Json });
        product.Properties.Add(new() { Name = "Summary", Type = PropertyType.String, Nullable = true, TextFormat = TextFormat.Plain });
        product.Relations.Add(new() { Name = "Brand", Kind = RelationKind.HasOne, Target = "OrderLine" });
        // Brand between Name and Price; Tags first.
        string[] order = ["Tags", "Name", "Brand", "Price", "Sku", "Status", "Notes", "Specs", "Summary"];
        foreach (var p in product.Properties)
            p.Position = Array.IndexOf(order, p.Name);
        product.Relations.Single().Position = Array.IndexOf(order, "Brand");
        return document;
    }

    [Fact]
    public void Arrays_LongText_AndOrder_RoundTrip()
    {
        var spec = Merge(Kinds());
        Assert.True(spec.Validate().Success, spec.Validate().ToString());
        Assert.Empty(ModelMapper.Validate(Kinds(), DataSourceProvider.PgSql));

        var product = ModelMapper.Read(spec).Models.Single(m => m.Name == "Product");
        var tags = product.Properties.Single(p => p.Name == "Tags");
        Assert.Equal((true, PropertyType.String, false), (tags.Array, tags.Type, tags.Nullable));
        Assert.Equal(TextFormat.Markdown, product.Properties.Single(p => p.Name == "Notes").TextFormat);
        Assert.Equal(TextFormat.Json, product.Properties.Single(p => p.Name == "Specs").TextFormat);
        Assert.Equal(TextFormat.Plain, product.Properties.Single(p => p.Name == "Summary").TextFormat);
        Assert.DoesNotContain(product.Relations, r => r.Name == "Tags");

        // The class lists the members in the designer's order, with Brand's key just before it.
        var code = spec.Classes.Single(c => c.Name == "Product");
        Assert.Equal(["Tags", "Name", "BrandId", "Brand", "Price", "Sku", "Status", "Notes", "Specs", "Summary"], code.Properties.Select(p => p.Name));
        var members = product.Properties.Select(p => (p.Name, p.Position)).Concat(product.Relations.Select(r => (r.Name, r.Position)))
            .OrderBy(m => m.Position).Select(m => m.Name);
        Assert.Equal(["Tags", "Name", "Brand", "Price", "Sku", "Status", "Notes", "Specs", "Summary"], members);

        // JSON goes in the database's JSON column where there is one.
        var specs = code.Properties.Single(p => p.Name == "Specs");
        Assert.Contains(specs.Attributes.Single(a => a.Type.Name.StartsWith("DbColumn", StringComparison.Ordinal)).Arguments, a => a.Value == "jsonb");
        var sqlite = ModelMapper.Merge(Empty(), Kinds(), DataSourceProvider.SqlLite).Classes.Single(c => c.Name == "Product");
        Assert.DoesNotContain(sqlite.Properties.Single(p => p.Name == "Specs").Attributes, a => a.Type.Name.StartsWith("DbColumn", StringComparison.Ordinal));
    }

    [Fact]
    public void Arrays_AndLongText_Compile()
    {
        _ = typeof(Ternary.Data.PgSql.PgSqlDataSourceFactory).Assembly;
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
        _ = typeof(System.ComponentModel.DataAnnotations.RequiredAttribute).Assembly;

        var result = CodeCompiler.Compile(Merge(Kinds()));

        Assert.True(result.Success, result.ToString());
    }

    [Fact]
    public void LongText_KeepsADevelopersOwnDataType()
    {
        var spec = Merge(Shop());
        spec.Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Sku")
            .HasAttribute<System.ComponentModel.DataAnnotations.DataTypeAttribute>().HasPositionalArgument(System.ComponentModel.DataAnnotations.DataType.EmailAddress);

        var document = ModelMapper.Read(spec);
        Assert.Null(document.Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Sku").TextFormat);
        var merged = Merge(document, spec).Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Sku");

        Assert.Contains(merged.Attributes, a => a.Type.Name.StartsWith("DataType", StringComparison.Ordinal) && a.Arguments.Any(x => x.Value!.EndsWith("EmailAddress", StringComparison.Ordinal)));
    }

    [Fact]
    public void Validate_ArraysAndLongText()
    {
        var document = Shop();
        var product = document.Models[0];
        product.Properties.Add(new() { Name = "Sizes", Type = PropertyType.String, Array = true, MaxLength = 10 });
        product.Properties.Add(new() { Name = "Counts", Type = PropertyType.Int, Array = true, Default = "1" });
        product.Properties.Add(new() { Name = "Body", Type = PropertyType.String, TextFormat = TextFormat.Markdown, MaxLength = 100 });
        product.Properties.Add(new() { Name = "Score", Type = PropertyType.Int, TextFormat = TextFormat.Plain });

        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql);

        Assert.Contains(issues, i => i.Path == "models[0].properties[4].array");
        Assert.Contains(issues, i => i.Path == "models[0].properties[5].default");
        Assert.Contains(issues, i => i.Path == "models[0].properties[6].maxLength");
        Assert.Contains(issues, i => i.Path == "models[0].properties[7].textFormat");
    }

    [Fact]
    public void Diff_ArraysAndJson_AreRisky()
    {
        var before = ModelMapper.Read(Merge(Kinds()));
        var after = ModelMapper.Read(Merge(Kinds()));
        var product = after.Models.Single(m => m.Name == "Product");
        product.Properties.Single(p => p.Name == "Sku").Array = true;
        product.Properties.Single(p => p.Name == "Sku").Nullable = false;
        product.Properties.Single(p => p.Name == "Notes").TextFormat = TextFormat.Json;
        product.Properties.Single(p => p.Name == "Summary").TextFormat = TextFormat.Code;

        var changes = ModelDiff.Compare(before, after);

        Assert.Contains(changes, c => c.Risk == ChangeRisk.Risky && c.Target.EndsWith("Sku", StringComparison.Ordinal) && c.Description.StartsWith("Becomes an array", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Risky && c.Target.EndsWith("Notes", StringComparison.Ordinal) && c.Description.StartsWith("Becomes JSON", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Safe && c.Target.EndsWith("Summary", StringComparison.Ordinal));

        // A new array starts empty in existing rows, so it's safe.
        product.Properties.Add(new() { Name = "Sizes", Type = PropertyType.String, Array = true });
        Assert.Contains(ModelDiff.Compare(before, after), c => c.Risk == ChangeRisk.Safe && c.Target.EndsWith("Sizes", StringComparison.Ordinal));
    }

    [Fact]
    public void File_properties_round_trip_as_upload_and_are_checked()
    {
        var document = Shop();
        var product = document.Models.Single(m => m.Name == "Product");
        product.Properties.Add(new() { Name = "Manual", Type = PropertyType.String, Nullable = true, File = true });
        Assert.Empty(ModelMapper.Validate(document, DataSourceProvider.PgSql));
        var spec = Merge(document);
        Assert.True(spec.Validate().Success, spec.Validate().ToString());
        var code = spec.Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Manual");
        Assert.Contains(code.Attributes, a => a.Type.Name.StartsWith("DataType", StringComparison.Ordinal) && a.Arguments.Any(x => x.Value!.EndsWith("Upload", StringComparison.Ordinal)));
        var read = ModelMapper.Read(spec).Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Manual");
        Assert.Equal((true, PropertyType.String, (TextFormat?)null), (read.File, read.Type, read.TextFormat));
        Assert.False(ModelMapper.Read(spec).Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Name").File);

        // No longer a file: the attribute goes.
        product.Properties.Single(p => p.Name == "Manual").File = false;
        var plain = Merge(document, spec).Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Manual");
        Assert.DoesNotContain(plain.Attributes, a => a.Type.Name.StartsWith("DataType", StringComparison.Ordinal));

        // A file is text, and its largest size is within File Storage's; so are Files' items and theirs.
        var wrong = Shop();
        var model = wrong.Models.Single(m => m.Name == "Product");
        model.Properties.Add(new() { Name = "Scan", Type = PropertyType.Int, Nullable = true, File = true });
        model.Properties.Add(new() { Name = "Scans", Type = PropertyType.Int, Array = true, File = true });
        model.Properties.Add(new() { Name = "Photo", Type = PropertyType.String, Nullable = true, File = true, Form = new() { MaxSize = 500 } });
        model.Properties.Add(new() { Name = "Photos", Type = PropertyType.String, Array = true, File = true, Form = new() { MaxSize = 500 } });
        var issues = ModelMapper.Validate(wrong, DataSourceProvider.PgSql);
        Assert.Contains(issues, i => i.Path.EndsWith(".file", StringComparison.Ordinal) && i.Message.StartsWith("A file is kept as text", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path.EndsWith(".file", StringComparison.Ordinal) && i.Message.StartsWith("Files are kept as text", StringComparison.Ordinal));
        Assert.Equal(2, issues.Count(i => i.Path.EndsWith(".form.maxSize", StringComparison.Ordinal)));

        // With a storage, a file can be larger than App files take; the storage is a name, and only a file's.
        var stored = Shop();
        var filed = stored.Models.Single(m => m.Name == "Product");
        filed.Properties.Add(new() { Name = "Scan", Type = PropertyType.String, Nullable = true, File = true, Form = new() { MaxSize = 500, Storage = "Archive" } });
        filed.Properties.Add(new() { Name = "Video", Type = PropertyType.String, Nullable = true, File = true, Form = new() { Storage = "2 drives" } });
        filed.Properties.Add(new() { Name = "Notes", Type = PropertyType.String, Nullable = true, Form = new() { Storage = "Archive" } });
        filed.Properties.Add(new() { Name = "Tiny", Type = PropertyType.String, Nullable = true, File = true, Form = new() { MaxSize = 0, Storage = "Archive" } });
        var storageIssues = ModelMapper.Validate(stored, DataSourceProvider.PgSql).Where(i => i.Path.Contains(".form.", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, storageIssues.Count);
        Assert.Contains(storageIssues, i => i.Path.EndsWith(".form.storage", StringComparison.Ordinal) && i.Message.Contains("'2 drives' isn't a storage's name"));
        Assert.Contains(storageIssues, i => i.Path.EndsWith(".form.storage", StringComparison.Ordinal) && i.Message.StartsWith("Only a File or Files property", StringComparison.Ordinal));
        Assert.Contains(storageIssues, i => i.Path.EndsWith(".form.maxSize", StringComparison.Ordinal) && i.Message.Contains("at least 1 MB"));
    }

    [Fact]
    public void Files_properties_are_lists_of_uploads()
    {
        var document = Shop();
        var product = document.Models.Single(m => m.Name == "Product");
        product.Properties.Add(new() { Name = "Photos", Type = PropertyType.String, Array = true, File = true, Form = new() { Accept = "images", MaxSize = 5 } });
        Assert.Empty(ModelMapper.Validate(document, DataSourceProvider.PgSql));
        var spec = Merge(document);
        Assert.True(spec.Validate().Success, spec.Validate().ToString());
        var code = spec.Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Photos");
        Assert.Contains(code.Attributes, a => a.Type.Name.StartsWith("DataType", StringComparison.Ordinal) && a.Arguments.Any(x => x.Value!.EndsWith("Upload", StringComparison.Ordinal)));
        Assert.Contains(code.Attributes, a => a.Type.Name.StartsWith("DbHasMany", StringComparison.Ordinal));
        var read = ModelMapper.Read(spec).Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Photos");
        Assert.Equal((true, true, PropertyType.String), (read.File, read.Array, read.Type));

        // Back to a plain list: the attribute goes, the list stays.
        product.Properties.Single(p => p.Name == "Photos").File = false;
        var plain = Merge(document, spec).Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Photos");
        Assert.DoesNotContain(plain.Attributes, a => a.Type.Name.StartsWith("DataType", StringComparison.Ordinal));
        Assert.True(ModelMapper.Read(Merge(document, spec)).Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Photos").Array);
    }

    private static ModelDocument Checked()
    {
        var document = Shop();
        var product = document.Models.Single(m => m.Name == "Product");
        product.Properties.Add(new() { Name = "Email", Type = PropertyType.String, Nullable = true, MaxLength = 200, MinLength = 5, Check = TextCheck.Email });
        product.Properties.Add(new() { Name = "Code", Type = PropertyType.String, Nullable = true, MaxLength = 20, Check = TextCheck.Pattern, Pattern = "[A-Z]{3}-\\d{4}", PatternMessage = "Three letters, a dash, four digits." });
        product.Properties.Add(new() { Name = "Weight", Type = PropertyType.Decimal, Nullable = true, Minimum = "0.5" });
        product.Properties.Add(new() { Name = "Stock", Type = PropertyType.Int, Nullable = true, Minimum = "0", Maximum = "1000" });
        product.Properties.Add(new() { Name = "Launch", Type = PropertyType.Date, Nullable = true, Minimum = "2020-01-01", Maximum = "2030-12-31" });
        product.Properties.Add(new() { Name = "Opens", Type = PropertyType.Time, Nullable = true, Maximum = "18:00:00" });
        product.Properties.Add(new() { Name = "Site", Type = PropertyType.String, Nullable = true, MaxLength = 300, Check = TextCheck.Url });
        return document;
    }

    [Fact]
    public void Form_checks_round_trip_as_data_annotations()
    {
        Assert.Empty(ModelMapper.Validate(Checked(), DataSourceProvider.PgSql));
        var spec = Merge(Checked());
        Assert.True(spec.Validate().Success, spec.Validate().ToString());
        var code = spec.Classes.Single(c => c.Name == "Product");
        bool Has(string property, string attribute) => code.Properties.Single(p => p.Name == property).Attributes.Any(a => a.Type.Name.StartsWith(attribute, StringComparison.Ordinal));
        Assert.True(Has("Email", "EmailAddress") && Has("Email", "MinLength") && Has("Code", "RegularExpression") && Has("Site", "Url") && Has("Stock", "Range") && Has("Launch", "Range"));
        Assert.False(Has("Name", "Range") || Has("Name", "EmailAddress"));
        // A range's limits are invariant text, read so whatever the server's culture.
        var range = code.Properties.Single(p => p.Name == "Stock").Attributes.Single(a => a.Type.Name.StartsWith("Range", StringComparison.Ordinal));
        Assert.Equal(["ConvertValueInInvariantCulture", "ParseLimitsInInvariantCulture"], range.Arguments.Where(a => a.Name is not null).Select(a => a.Name!).Order());

        var read = ModelMapper.Read(spec).Models.Single(m => m.Name == "Product").Properties.ToDictionary(p => p.Name);
        Assert.Equal((5, TextCheck.Email), (read["Email"].MinLength, read["Email"].Check));
        Assert.Equal((TextCheck.Pattern, "[A-Z]{3}-\\d{4}", "Three letters, a dash, four digits."), (read["Code"].Check, read["Code"].Pattern, read["Code"].PatternMessage));
        // An open end is written as the type's extreme, and reads back as none.
        Assert.Equal(("0.5", (string?)null), (read["Weight"].Minimum, read["Weight"].Maximum));
        Assert.Equal(("0", "1000"), (read["Stock"].Minimum, read["Stock"].Maximum));
        Assert.Equal(("2020-01-01", "2030-12-31"), (read["Launch"].Minimum, read["Launch"].Maximum));
        Assert.Equal(((string?)null, "18:00:00"), (read["Opens"].Minimum, read["Opens"].Maximum));
        Assert.Equal(TextCheck.Url, read["Site"].Check);

        // Taking a check off removes its attribute; reading again doesn't change the spec.
        var again = ModelMapper.Read(spec);
        again.Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Email").Check = null;
        var merged = Merge(again, spec).Classes.Single(c => c.Name == "Product").Properties.Single(p => p.Name == "Email");
        Assert.DoesNotContain(merged.Attributes, a => a.Type.Name.StartsWith("EmailAddress", StringComparison.Ordinal));
        Assert.Empty(ModelDiff.Compare(ModelMapper.Read(spec), ModelMapper.Read(Merge(ModelMapper.Read(spec), spec))));
    }

    [Fact]
    public void Form_checks_compile()
    {
        _ = typeof(Ternary.Data.PgSql.PgSqlDataSourceFactory).Assembly;
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
        _ = typeof(System.ComponentModel.DataAnnotations.RequiredAttribute).Assembly;
        var result = CodeCompiler.Compile(Merge(Checked()));
        Assert.True(result.Success, result.ToString());
    }

    [Fact]
    public void Form_checks_and_settings_are_validated()
    {
        var document = Shop();
        var product = document.Models.Single(m => m.Name == "Product");
        product.Properties.Add(new() { Name = "A", Type = PropertyType.Int, Nullable = true, Check = TextCheck.Email });
        product.Properties.Add(new() { Name = "B", Type = PropertyType.String, Nullable = true, Check = TextCheck.Pattern, Pattern = "([a-z" });
        product.Properties.Add(new() { Name = "C", Type = PropertyType.Int, Nullable = true, Minimum = "10", Maximum = "5" });
        product.Properties.Add(new() { Name = "D", Type = PropertyType.Date, Nullable = true, Minimum = "soon" });
        product.Properties.Add(new() { Name = "E", Type = PropertyType.String, Nullable = true, MaxLength = 10, MinLength = 20 });
        product.Properties.Add(new() { Name = "F", Type = PropertyType.Decimal, Nullable = true, Form = new() { Input = "stepper", Mask = "000" } });
        product.Properties.Add(new() { Name = "G", Type = PropertyType.String, Nullable = true, Minimum = "1", Form = new() { Decimals = 2 } });

        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql).Select(i => i.Path[(i.Path.LastIndexOf(']') + 2)..]).ToList();
        Assert.Contains("check", issues);
        Assert.Contains("pattern", issues);
        Assert.Contains("minimum", issues);
        Assert.Contains("minLength", issues);
        Assert.Contains("form.input", issues);
        Assert.Contains("form.mask", issues);
        Assert.Contains("form.decimals", issues);
        // C's least is above its most, D's isn't a date, and G is text.
        Assert.Equal(3, issues.Count(i => i == "minimum"));
    }

    /// <summary>Order.Lines with no OrderLine.Order: the lines hold the order's key.</summary>
    private static ModelDocument OneSidedLines() => new()
    {
        Interface = "IOnlineShop",
        Models =
        [
            new RecordModel
            {
                Name = "Order",
                Properties = [new() { Name = "Placed", Type = PropertyType.DateTime }],
                Relations = [new() { Name = "Lines", Kind = RelationKind.HasMany, Target = "OrderLine" }]
            },
            new RecordModel { Name = "OrderLine", Properties = [new() { Name = "Quantity", Type = PropertyType.Int }] }
        ]
    };

    [Fact]
    public void Single_sided_has_many_keeps_a_key_property_on_its_target()
    {
        var document = OneSidedLines();
        Assert.Empty(ModelMapper.Validate(document, DataSourceProvider.PgSql));
        var key = Assert.Single(ModelMapper.ForeignKeysOf(document, document.Models[1]));
        Assert.Equal(("OrderId", "Order", "Order", true), (key.Name, key.Target, key.Model, key.Kept));
        Assert.Empty(ModelMapper.ForeignKeysOf(document, document.Models[0]));

        var spec = Merge(document);
        var line = spec.Classes.Single(c => c.Name == "OrderLine");
        var orderId = Assert.Single(line.Properties, p => p.Name == "OrderId");
        Assert.Equal((nameof(Key), true), (orderId.Type.Name, orderId.Type.Nullable));
        Assert.True(spec.Validate().Success, spec.Validate().ToString());

        // The key isn't one of the model's properties, and saving again doesn't add a second.
        var read = ModelMapper.Read(spec);
        Assert.DoesNotContain(read.Models.Single(m => m.Name == "OrderLine").Properties, p => p.Name == "OrderId");
        var again = Merge(read, spec);
        Assert.Single(again.Classes.Single(c => c.Name == "OrderLine").Properties, p => p.Name == "OrderId");

        // Pairing the relation (OrderLine.Order) gives the line its has-one's OrderId instead; dropping it, none.
        var paired = ModelMapper.Read(again);
        paired.Models.Single(m => m.Name == "Order").Relations[0].InverseProperty = "Order";
        paired.Models.Single(m => m.Name == "Order").Relations[0].InverseRelation = null;
        paired.Models.Single(m => m.Name == "OrderLine").Relations.Add(new() { Name = "Order", Kind = RelationKind.HasOne, Target = "Order", InverseProperty = "Lines" });
        Assert.Empty(ModelMapper.Validate(paired, DataSourceProvider.PgSql));
        var pairedSpec = Merge(paired, again);
        Assert.Single(pairedSpec.Classes.Single(c => c.Name == "OrderLine").Properties, p => p.Name == "OrderId");
        var dropped = ModelMapper.Read(again);
        dropped.Models.Single(m => m.Name == "Order").Relations.Clear();
        Assert.DoesNotContain(Merge(dropped, again).Classes.Single(c => c.Name == "OrderLine").Properties, p => p.Name == "OrderId");
    }

    [Fact]
    public void Single_sided_has_many_key_compiles()
    {
        _ = typeof(Ternary.Data.PgSql.PgSqlDataSourceFactory).Assembly;
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
        _ = typeof(System.ComponentModel.DataAnnotations.RequiredAttribute).Assembly;

        var result = CodeCompiler.Compile(Merge(OneSidedLines()));

        Assert.True(result.Success, result.ToString());
    }

    [Fact]
    public void Single_sided_has_many_key_name_must_be_free()
    {
        // A property of that name on the target.
        var named = OneSidedLines();
        named.Models[1].Properties.Add(new() { Name = "OrderId", Type = PropertyType.String, Nullable = true });
        Assert.Contains(ModelMapper.Validate(named, DataSourceProvider.PgSql), i => i.Path == "models[0].relations[0].target" && i.Message.Contains("OrderLine.OrderId"));

        // A second one from the same model.
        var twice = OneSidedLines();
        twice.Models[0].Relations.Add(new() { Name = "Returns", Kind = RelationKind.HasMany, Target = "OrderLine" });
        Assert.Contains(ModelMapper.Validate(twice, DataSourceProvider.PgSql), i => i.Path == "models[0].relations[1].inverseProperty" && i.Message.Contains("Returns"));

        // A has-one back to the owner that isn't paired with it.
        var unpaired = OneSidedLines();
        unpaired.Models[1].Relations.Add(new() { Name = "Order", Kind = RelationKind.HasOne, Target = "Order" });
        Assert.Contains(ModelMapper.Validate(unpaired, DataSourceProvider.PgSql), i => i.Message.Contains("Make it the other side of Order.Lines"));

        // A has many to a dataset, or a many-to-many, keeps no key.
        var toMany = OneSidedLines();
        toMany.Models[0].Relations[0].InverseRelation = InverseKind.ToMany;
        Assert.Empty(ModelMapper.ForeignKeysOf(toMany, toMany.Models[1]));
    }
}
