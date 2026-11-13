using ClosedXML.Excel;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;

namespace Ternary.Gears.Core.Tests;

/// <summary>Models made from files, each column typed by its values (<see cref="ModelImport"/>).</summary>
public sealed class ModelImportTests
{
    private static PropertyModel Infer(params string?[] values) => ModelImport.Infer("Column", values);

    [Fact]
    public void Each_type_is_inferred_from_its_values()
    {
        Assert.Equal(PropertyType.Bool, Infer("true", "False", "yes", "NO").Type);
        Assert.Equal(PropertyType.Int, Infer("1", "-20", "300").Type);
        Assert.Equal(PropertyType.Long, Infer("1", "9000000000").Type);
        var money = Infer("12.5", "1,234.75", "3");
        Assert.Equal((PropertyType.Decimal, 18, 2), (money.Type, money.Precision, money.Scale));
        Assert.Equal(4, Infer("0.1234", "2").Scale);
        Assert.Equal(PropertyType.Guid, Infer("3f2504e0-4f89-11d3-9a0c-0305e82c3301").Type);
        Assert.Equal(PropertyType.Date, Infer("2024-03-01", "3/14/2024").Type);
        Assert.Equal(PropertyType.DateTime, Infer("2024-03-01T10:15:00Z", "2024-03-02").Type);
        Assert.Equal(PropertyType.DateTime, Infer("2024-03-01 10:15").Type);
        Assert.Equal(PropertyType.Time, Infer("09:30", "17:45:10", "6:05 PM").Type);
    }

    [Fact]
    public void Text_gets_a_rounded_length_and_blanks_make_it_optional()
    {
        var name = Infer("Mug", "Teapot", null, "  ");
        Assert.Equal((PropertyType.String, 50, true), (name.Type, name.MaxLength, name.Nullable));
        Assert.Equal(100, Infer(new string('x', 60)).MaxLength);
        var essay = Infer(new string('x', 5000));
        Assert.Equal((TextFormat.Plain, (int?)null), (essay.TextFormat, essay.MaxLength));
        // Leading zeros (a zip code) and mixed values stay text; nothing given is optional text.
        Assert.Equal(PropertyType.String, Infer("02134", "90210").Type);
        Assert.Equal(PropertyType.String, Infer("12", "twelve").Type);
        Assert.Equal((PropertyType.String, true), (Infer(null, "").Type, Infer(null, "").Nullable));
        Assert.False(Infer("1", "2").Nullable);
        Assert.Equal(TextCheck.Email, Infer("ana@example.com", "ben@example.org").Check);
        Assert.Equal(TextCheck.Url, Infer("https://example.com/a", "http://x.io").Check);
        Assert.Null(Infer("ana@example.com", "Ben").Check);
    }

    [Theory]
    [InlineData("first_name", "FirstName", "First Name")]
    [InlineData("first-name", "FirstName", "First Name")]
    [InlineData("firstName", "FirstName", "First Name")]
    [InlineData("FIRST_NAME", "FirstName", "First Name")]
    [InlineData("first name", "FirstName", "First Name")]
    [InlineData("date_of_birth", "DateOfBirth", "Date of Birth")]
    [InlineData("customer_id", "CustomerId", "Customer ID")]
    [InlineData("HTTPStatus", "HttpStatus", "HTTP Status")]
    [InlineData("address_line2", "AddressLine2", "Address Line2")]
    [InlineData("ID", "SourceId", "ID")]
    [InlineData("Price (USD)", "PriceUsd", "Price (USD)")]
    [InlineData("  e-Mail  address ", "EMailAddress", "e-Mail address")]
    [InlineData("email", "Email", null)]
    [InlineData("Name", "Name", null)]
    [InlineData("", "Column1", null)]
    public void Labels_from_files_are_in_title_case(string text, string property, string? label)
        => Assert.Equal(label, ModelImport.Label(text, property));

    [Fact]
    public void A_csv_file_becomes_a_model_named_after_it()
    {
        var csv = "ID;Product Name;Price;In Stock;Released;Zip\n7;Mug;12.50;yes;2024-03-01;02134\n8;Teapot;30;no;;90210\n";
        var result = ModelImport.FromCsv(csv, "order lines.csv");
        Assert.Null(result.Error);
        var model = Assert.Single(result.Models);
        Assert.Equal("OrderLine", model.Name);
        Assert.Equal(["SourceId:Int", "ProductName:String", "Price:Decimal", "InStock:Bool", "Released:Date", "Zip:String"],
            model.Properties.Select(p => $"{p.Name}:{p.Type}"));
        Assert.Equal("Product Name", model.Properties[1].Label);
        Assert.True(model.Properties.Single(p => p.Name == "Released").Nullable);
        Assert.Equal([0, 1, 2, 3, 4, 5], model.Properties.Select(p => p.Position ?? -1));
        Assert.Contains(result.Warnings, w => w.Contains("SourceId", StringComparison.Ordinal));
        // The models it makes are valid ones.
        Assert.Empty(ModelMapper.Validate(new ModelDocument { Models = [.. result.Models] }, Ternary.Data.DataSourceProvider.SqlLite));
    }

    [Fact]
    public void Csv_options_and_odd_headers()
    {
        Assert.Equal("\t", ModelImport.SeparatorOf("a\tb\tc\n1\t2\t3"));
        Assert.Equal(",", ModelImport.SeparatorOf("a,b;c,d\n"));
        var plain = ModelImport.FromCsv("1,Mug\n2,Teapot\n", "items.csv", ",", header: false);
        Assert.Equal(["Column1:Int", "Column2:String"], plain.Models[0].Properties.Select(p => $"{p.Name}:{p.Type}"));
        Assert.Equal("Item", plain.Models[0].Name);
        var odd = ModelImport.FromCsv("2nd place,class,Name,name,\n1,2,3,4,5\n", "Categories.csv");
        Assert.Equal(["Column2ndPlace", "Class", "Name", "Name2", "Empty"], odd.Models[0].Properties.Select(p => p.Name));
        Assert.Equal("Category", odd.Models[0].Name);
        Assert.NotNull(ModelImport.FromCsv("  ", "empty.csv").Error);
        Assert.Equal(["Box", "Address", "Status", "Order", "Category"], new[] { "Boxes", "Addresses", "Status", "Orders", "Categories" }.Select(ModelImport.Singular));
    }

    [Fact]
    public void A_workbook_makes_a_model_per_sheet_from_its_cells_types()
    {
        using var workbook = new XLWorkbook();
        var products = workbook.AddWorksheet("Products");
        products.Cell(1, 1).Value = "Name";
        products.Cell(1, 2).Value = "Price";
        products.Cell(1, 3).Value = "Released";
        products.Cell(1, 4).Value = "Active";
        products.Cell(2, 1).Value = "Mug";
        products.Cell(2, 2).Value = 12.5;
        products.Cell(2, 3).Value = new DateTime(2024, 3, 1);
        products.Cell(2, 4).Value = true;
        products.Cell(3, 1).Value = "Teapot";
        products.Cell(3, 2).Value = 30;
        products.Cell(3, 3).Value = new DateTime(2024, 4, 2, 9, 30, 0);
        products.Cell(3, 4).Value = false;
        workbook.AddWorksheet("Empty");
        var suppliers = workbook.AddWorksheet("Suppliers");
        suppliers.Cell(1, 1).Value = "Supplier";
        suppliers.Cell(2, 1).Value = "Acme";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var result = ModelImport.FromXlsx(stream);
        Assert.Null(result.Error);
        Assert.Equal(["Product", "Supplier"], result.Models.Select(m => m.Name));
        Assert.Equal(["Name:String", "Price:Decimal", "Released:DateTime", "Active:Bool"], result.Models[0].Properties.Select(p => $"{p.Name}:{p.Type}"));
        Assert.Contains(result.Warnings, w => w.StartsWith("Empty", StringComparison.Ordinal));
        // The Supplier sheet's one column can't be named after its model.
        Assert.Equal("SourceSupplier", result.Models[1].Properties.Single().Name);
    }

    private const string OrdersJson = """
        [
          { "id": 1001, "placed": "2026-11-01T09:30:00Z", "total": 120.5, "tags": ["rush", "gift"],
            "customer": { "id": 7, "name": "Ana Ruiz", "email": "ana@example.com" },
            "lineItems": [ { "sku": "MUG-1", "qty": 2, "price": 12.5 }, { "sku": "POT-2", "qty": 1, "price": 30 } ] },
          { "id": 1002, "placed": "2026-11-02T14:05:00Z", "total": 80, "tags": [],
            "customer": { "id": 8, "name": "Ben Okafor", "email": "ben@example.com", "phone": "555-0102" },
            "lineItems": [ { "sku": "MUG-1", "qty": 1, "price": 12.5, "note": "blue" } ] }
        ]
        """;

    private static string Describe(RecordModel m)
        => $"{m.Name}[{string.Join(", ", m.Properties.Select(p => $"{p.Name}:{p.Type}{(p.Array ? "[]" : "")}{(p.Nullable ? "?" : "")}")
            .Concat(m.Relations.Select(r => $"{r.Name}->{(r.Kind == RelationKind.HasMany ? "many " : "")}{r.Target}")))}]";

    [Fact]
    public void Json_records_make_related_models()
    {
        var result = ModelImport.FromJson(OrdersJson, "orders.json");
        Assert.Null(result.Error);
        Assert.Equal([
            "Order[SourceId:Int, Placed:DateTime, Total:Decimal, Tags:String[], Customer->Customer, LineItems->many LineItem]",
            "Customer[SourceId:Int, Name:String, Email:String, Phone:String?]",
            "LineItem[Sku:String, Qty:Int, Price:Decimal, Note:String?]"], result.Models.Select(Describe));
        // Members keep the file's order (relations among the properties), and the models are valid ones.
        Assert.Equal(4, result.Models[0].Relations.Single(r => r.Name == "Customer").Position);
        Assert.Equal(TextCheck.Email, result.Models[1].Properties.Single(p => p.Name == "Email").Check);
        Assert.Empty(ModelMapper.Validate(new ModelDocument { Models = [.. result.Models] }, Ternary.Data.DataSourceProvider.SqlLite));
    }

    [Fact]
    public void Yaml_reads_as_json_does()
    {
        const string yaml = """
            - id: 1001
              placed: 2026-11-01T09:30:00Z
              total: 120.5
              tags: [rush, gift]
              customer: { id: 7, name: Ana Ruiz, email: ana@example.com }
              lineItems:
                - { sku: MUG-1, qty: 2, price: 12.5 }
                - { sku: POT-2, qty: 1, price: 30 }
            - id: 1002
              placed: 2026-11-02T14:05:00Z
              total: 80
              tags: []
              customer: { id: 8, name: Ben Okafor, email: ben@example.com, phone: 555-0102 }
              lineItems:
                - { sku: MUG-1, qty: 1, price: 12.5, note: blue }
            """;
        var json = ModelImport.FromJson(OrdersJson, "orders.json").Models.Select(Describe);
        var result = ModelImport.FromYaml(yaml, "orders.yaml");
        Assert.Null(result.Error);
        Assert.Equal(json, result.Models.Select(Describe));
    }

    [Fact]
    public void Tree_shapes_and_problems()
    {
        // An object of lists: a model per list, named after it.
        var shop = ModelImport.FromJson("""{ "categories": [ { "name": "Mugs" } ], "suppliers": [ { "name": "Acme", "since": "2020-05-01" } ] }""", "shop.json");
        Assert.Equal(["Category[Name:String]", "Supplier[Name:String, Since:Date]"], shop.Models.Select(Describe));
        // One object: one record; a field that's an object here and text there is kept as JSON.
        var one = ModelImport.FromJson("""{ "title": "Settings", "theme": { "dark": true } }""", "app settings.json");
        Assert.Equal(["AppSetting[Title:String, Theme->Theme]", "Theme[Dark:Bool]"], one.Models.Select(Describe));
        var mixed = ModelImport.FromJson("""[ { "extra": { "a": 1 } }, { "extra": "none" } ]""", "rows.json");
        Assert.Equal(TextFormat.Json, mixed.Models[0].Properties.Single().TextFormat);
        Assert.Contains(mixed.Warnings, w => w.Contains("different shapes", StringComparison.Ordinal));
        // A field named for a has-one's key takes another name.
        var keyed = ModelImport.FromJson("""[ { "customerId": 7, "customer": { "name": "Ana" } } ]""", "orders.json");
        Assert.Equal("CustomerId2", keyed.Models[0].Properties.Single().Name);
        // So does one named for the key a list it's nested in keeps on it, and the result saves.
        var lines = ModelImport.FromJson("""[ { "number": "A1", "lines": [ { "orderId": 7, "item": "Mug" } ] } ]""", "orders.json");
        Assert.Equal("OrderId2", lines.Models.Single(m => m.Name == "Line").Properties[0].Name);
        Assert.Empty(ModelMapper.Validate(new ModelDocument { Models = [.. lines.Models] }, Ternary.Data.DataSourceProvider.PgSql));
        Assert.Empty(ModelMapper.Validate(new ModelDocument { Models = [.. keyed.Models] }, Ternary.Data.DataSourceProvider.SqlLite));
        // Not records, or not JSON / YAML.
        Assert.NotNull(ModelImport.FromJson("[1, 2, 3]", "n.json").Error);
        Assert.StartsWith("That isn't JSON", ModelImport.FromJson("{ nope", "n.json").Error, StringComparison.Ordinal);
        Assert.StartsWith("That isn't YAML", ModelImport.FromYaml("a: [1, 2", "n.yaml").Error, StringComparison.Ordinal);
    }

    private const string Shop = """
        Project shop { database_type: 'PostgreSQL' }

        // The people who buy.
        Table core.users as U [headercolor: #3498DB] {
          id integer [pk, increment]
          email varchar(320) [unique, not null, note: 'Where receipts go']
          "first name" varchar
          created_at timestamp [default: `now()`]
          Note: 'Everyone with an account'
        }

        Enum order_status {
          pending
          shipped [note: 'On its way']
          "on hold"
        }

        Table orders {
          id int [pk]
          user_id int [ref: > U.id, not null]
          status order_status
          total decimal(10, 2) [default: 0]
          tags text[]
          notes text
          meta jsonb
          placed date
          indexes {
            (user_id, placed) [unique]
            placed
          }
        }

        Table order_items {
          order_id int
          sku char(12) [pk]
          qty smallint [default: 1]
          weight float8
          shipped_at "timestamp with time zone"
          gift boolean [default: false]
          code uuid
          shape geometry
        }

        Ref items_orders: order_items.order_id > orders.id
        Ref { users.id - profiles.user_id }

        Table profiles {
          id int [pk]
          user_id int [unique]
          bio text
        }

        TableGroup sales { orders order_items }
        """;

    [Fact]
    public void Dbml_tables_refs_and_enums_make_models_and_datasets()
    {
        var result = ModelImport.FromDbml(Shop);
        Assert.Null(result.Error);
        Assert.Equal([
            "User[Email:String, FirstName:String?, CreatedAt:DateTime?]",
            "Order[Total:Decimal?, Tags:String[], Notes:String?, Meta:String?, Placed:Date?, User->User, Status->OrderStatus]",
            "OrderItem[Sku:String, Qty:Int?, Weight:Double?, ShippedAt:DateTime?, Gift:Bool?, Code:Guid?, Shape:String?, Order->Order]",
            "Profile[Bio:String?, User->User]"],
            result.Models.Select(Describe));
        var user = result.Models[0];
        Assert.Equal("Everyone with an account", user.Description);
        var email = user.Properties.Single(p => p.Name == "Email");
        Assert.Equal((320, true, false, "Where receipts go"), (email.MaxLength, email.Unique, email.Nullable, email.Description));
        Assert.Equal(("First Name", 255), (user.Properties[1].Label, user.Properties[1].MaxLength));
        var order = result.Models[1];
        Assert.Equal((10, 2, "0"), (order.Properties[0].Precision, order.Properties[0].Scale, order.Properties[0].Default));
        Assert.Equal((TextFormat.Plain, TextFormat.Json), (order.Properties.Single(p => p.Name == "Notes").TextFormat, order.Properties.Single(p => p.Name == "Meta").TextFormat));
        // The key column's place is its relation's; the enum's column is a dataset field.
        Assert.Equal(0, order.Relations.Single(r => r.Name == "User").Position);
        Assert.Equal(InverseKind.SingleSided, order.Relations.Single(r => r.Name == "Status").InverseRelation);
        var items = result.Models[2];
        Assert.Equal((true, false, 12), (items.Properties[0].Unique, items.Properties[0].Nullable, items.Properties[0].MaxLength));
        Assert.Equal(("1", "false"), (items.Properties.Single(p => p.Name == "Qty").Default, items.Properties.Single(p => p.Name == "Gift").Default));

        var status = Assert.Single(result.Datasets!);
        Assert.Equal("OrderStatus", status.Name);
        Assert.Equal(["pending:Pending", "shipped:Shipped", "on hold:On hold"], status.Values.Select(v => $"{v.Value}:{v.Display}"));

        Assert.Contains(result.Warnings, w => w.StartsWith("Project", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.StartsWith("TableGroup", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("`now()`", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("unique index (user_id, placed)", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("geometry", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("order_items.sku is its primary key", StringComparison.Ordinal));

        // With the dataset, they're a valid document.
        var document = new ModelDocument { Models = [.. result.Models], Datasets = [.. result.Datasets!] };
        Assert.Empty(ModelMapper.Validate(document, Ternary.Data.DataSourceProvider.PgSql));
    }

    [Fact]
    public void Dbml_types_and_problems()
    {
        string Of(string type) => ModelImport.DbmlType(type) is { } p ? $"{p.Type}{(p.Array ? "[]" : "")}{(p.MaxLength is { } n ? $"({n})" : "")}{(p.Precision is { } q ? $"({q},{p.Scale})" : "")}{(p.TextFormat is { } f ? $"/{f}" : "")}" : "none";
        Assert.Equal(["Int", "Long", "Decimal(18,2)", "Decimal(12,4)", "Double", "Bool", "Date", "Time", "DateTime", "DateTime", "Guid", "String(80)", "String/Plain", "String/Plain", "String/Json", "String[]", "none"],
            new[] { "INT", "bigserial", "money", "numeric(12, 4)", "double precision", "bit", "date", "timetz", "datetime2", "timestamp without time zone", "uniqueidentifier",
                "nvarchar(80)", "varchar(max)", "longtext", "json", "varchar[]", "point" }.Select(Of));

        Assert.StartsWith("That isn't DBML this reads. Line 2:", ModelImport.FromDbml("Table a {\n  id int [pk\n}").Error, StringComparison.Ordinal);
        Assert.Contains("Line 1", ModelImport.FromDbml("Tabel a { id int }").Error, StringComparison.Ordinal);
        Assert.Equal("There are no tables here.", ModelImport.FromDbml("Enum e { a }").Error);
        var missing = ModelImport.FromDbml("Table a { id int [pk]\n b_id int [ref: > b.id] }");
        Assert.Contains(missing.Warnings, w => w.Contains("isn't here", StringComparison.Ordinal));
        Assert.Equal("BId:Int?", missing.Models[0].Properties.Select(p => $"{p.Name}:{p.Type}{(p.Nullable ? "?" : "")}").Single());
    }
}
