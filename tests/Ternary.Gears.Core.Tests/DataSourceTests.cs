using ClosedXML.Excel;
using Ternary.Data;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// External data sources in the model document: their models sit among the models, kept apart
/// from the Project Database's in validation, the diff and the options file; a CSV file's columns
/// read with the Csv library and the data source's settings; and a workbook's sheets, a model each.
/// </summary>
public class DataSourceTests
{
    /// <summary>A shop with a Product model, and a "Customer List" CSV read as Customer (its model last, or first).</summary>
    private static ModelDocument Shop(bool sourceFirst = false)
    {
        RecordModel product = new() { Name = "Product", Properties = [new() { Name = "Name", Type = PropertyType.String, MaxLength = 200 }] };
        RecordModel customer = new()
        {
            Name = "Customer", Source = "Customer List",
            Properties =
            [
                new() { Name = "FirstName", Type = PropertyType.String, MaxLength = 255, Column = 0, Label = "First Name" },
                new() { Name = "Spent", Type = PropertyType.Decimal, Column = 3 }
            ]
        };
        return new ModelDocument
        {
            Interface = "IOnlineShop",
            Models = sourceFirst ? [customer, product] : [product, customer],
            DataSources = [new() { Name = "Customer List", Kind = DataSourceKind.Csv, Csv = new() { Separator = ";" }, FileName = "customers.csv" }]
        };
    }

    [Fact]
    public void A_data_source_and_its_model_are_kept_in_the_options_file_and_read_back()
    {
        var document = Shop();
        Assert.Empty(ModelMapper.Validate(document, DataSourceProvider.PgSql));
        Assert.Equal("ICustomerList", ExternalDataSources.InterfaceName("Customer List"));
        Assert.Equal("ICustomerList", ExternalDataSources.InterfaceName("customer_list"));

        var options = ExternalDataSources.Options(document);
        var option = Assert.Single(options);
        Assert.Equal(("Customer List", ";", "customers.csv"), (option.Name, option.Csv!.Separator, option.FileName));
        Assert.Equal("Customer", option.Model!.Name);
        Assert.Null(option.Model.Source);
        Assert.Equal([0, 3], option.Model.Properties.Select(p => p.Column));

        // The Project Database's models are what the spec gets.
        var (own, positions) = ExternalDataSources.Without(document);
        Assert.Equal(["Product"], own.Models.Select(m => m.Name));
        Assert.Equal([0], positions);

        // Read back: the model is among the models again, marked with its data source and as read.
        var read = ExternalDataSources.Split(new ModelDocument { Interface = "IOnlineShop" }, options);
        var source = Assert.Single(read.DataSources);
        Assert.Equal("Customer List", source.OriginalName);
        var model = Assert.Single(read.Models);
        Assert.Equal(("Customer List", "Customer", "ICustomerList"), (model.Source, model.OriginalName, model.Interface));
        Assert.All(model.Properties, p => Assert.Equal(p.Name, p.OriginalName));
        Assert.True(ExternalDataSources.Same(options, ExternalDataSources.Options(read)));
        Assert.Empty(ExternalDataSources.CompareOptions(options, read));
    }

    [Fact]
    public void Changes_show_in_the_review()
    {
        var before = ExternalDataSources.Options(Shop());
        Assert.Contains(ExternalDataSources.CompareOptions([], Shop()), c => c.Target == "Customer List" && c.Description.StartsWith("New Csv data source, read as Customer (2 columns)"));

        var changed = ExternalDataSources.Split(new ModelDocument { Interface = "IOnlineShop" }, before);
        changed.Models[0].Properties[0].Name = "GivenName";
        Assert.Contains(ExternalDataSources.CompareOptions(before, changed), c => c.Risk == ChangeRisk.Safe && c.Description == "Changed its settings or model.");

        changed.DataSources.Clear();
        changed.Models.Clear();
        Assert.Contains(ExternalDataSources.CompareOptions(before, changed), c => c.Description.StartsWith("Removed."));
    }

    [Fact]
    public void Data_sources_and_their_models_are_checked()
    {
        var document = Shop(sourceFirst: true);
        // The Project Database's issues point at the right model when a data source's model comes first.
        document.Models[1].Name = "Customer";
        var customer = document.Models[0];
        customer.Properties.Add(new() { Name = "Again", Type = PropertyType.String, Column = 0 });
        customer.Properties.Add(new() { Name = "Tags", Type = PropertyType.String, Array = true, Column = 5 });
        customer.Properties.Add(new() { Name = "Loose", Type = PropertyType.String });
        customer.Relations.Add(new() { Name = "Product", Kind = RelationKind.HasOne, Target = "Product" });
        document.DataSources.Add(new() { Name = "customer list", Kind = DataSourceKind.Csv });
        document.DataSources.Add(new() { Name = "Sheet", Kind = DataSourceKind.Xlsx, Xlsx = new() { HeaderRow = 0 } });
        document.Models.Add(new() { Name = "Stray", Source = "Nowhere" });

        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql);
        Assert.Contains(issues, i => i.Path == "models[0].properties[2].column" && i.Message == "Again: another property reads column 0.");
        Assert.Contains(issues, i => i.Path == "models[0].properties[3].type");
        Assert.Contains(issues, i => i.Path == "models[0].properties[4].column" && i.Message == "Loose: choose the column it reads.");
        Assert.Contains(issues, i => i.Path == "models[0].relations[0].name");
        Assert.Contains(issues, i => i.Path == "models[0].name" && i.Message.StartsWith("There's another model or dataset named Customer"));
        Assert.Contains(issues, i => i.Path == "dataSources[1].name" && i.Message == "There's another data source named customer list.");
        Assert.Contains(issues, i => i.Path == "dataSources[2].xlsx.headerRow");
        Assert.Contains(issues, i => i.Path == "models[2].name" && i.Message.Contains("no such data source"));
    }

    [Fact]
    public void A_csv_file_is_previewed_as_its_data_source_reads_it()
    {
        const string text = "Title row\nCustomer Name;Email;Email\n\"Lovelace; Ada\";ada@example.com;a2\n# a comment\n\nTuring;alan@example.com;\n";
        var read = CsvPreview.Read(text, new CsvSettings { RowsToSkip = 1, Separator = ";" });
        Assert.Null(read.Error);
        Assert.Equal(["Customer Name", "Email", "Email2"], read.Columns);
        Assert.Equal(["Lovelace; Ada", "ada@example.com", "a2"], read.Rows[0]);
        Assert.Equal(2, read.Rows.Count);

        // Without a header row the columns are numbered, and every row is data.
        var plain = CsvPreview.Read("1,Ada\n2,Alan\n3,Grace\n", new CsvSettings { HeaderMode = CsvHeaderMode.HeaderAbsent });
        Assert.Equal(["Header0", "Header1"], plain.Columns);
        Assert.Equal(3, plain.Rows.Count);

        // Only a header row still names the columns; the start of a file drops its cut-off last line.
        Assert.Equal(["A", "B"], CsvPreview.Read("A,B\n", new CsvSettings()).Columns);
        var start = CsvPreview.Read("A,B\n1,2\n3,", new CsvSettings(), truncated: true);
        Assert.Equal([["1", "2"]], start.Rows);
    }

    /// <summary>A "Staff Book" workbook read as Employee (its Employees sheet) and Team (its Teams sheet).</summary>
    private static ModelDocument Staff() => new()
    {
        Interface = "IHelpdesk",
        Models =
        [
            new() { Name = "Employee", Source = "Staff Book", Sheet = "Employees", Properties = [new() { Name = "Name", Type = PropertyType.String, Column = 0 }] },
            new() { Name = "Team", Source = "Staff Book", Sheet = "Teams", Properties = [new() { Name = "Title", Type = PropertyType.String, Column = 0 }] }
        ],
        DataSources =
        [
            new()
            {
                Name = "Staff Book", Kind = DataSourceKind.Xlsx, Xlsx = new() { HeaderRow = 2 }, FileName = "staff.xlsx",
                Sheets = [new() { Name = "Employees", Columns = ["Name"] }, new() { Name = "Teams", Columns = ["Title"] }]
            }
        ]
    };

    [Fact]
    public void A_workbook_has_a_model_per_sheet_kept_in_the_options_file()
    {
        var document = Staff();
        Assert.Empty(ModelMapper.Validate(document, DataSourceProvider.SqlLite));

        var option = Assert.Single(ExternalDataSources.Options(document));
        Assert.Null(option.Model);
        Assert.Null(option.Csv);
        Assert.Equal(2, option.Xlsx!.HeaderRow);
        Assert.Equal([("Employee", "Employees"), ("Team", "Teams")], option.Models!.Select(m => (m.Name, m.Sheet!)));
        Assert.Equal(["Employees", "Teams"], option.Sheets!.Select(s => s.Name));
        Assert.Contains(ExternalDataSources.CompareOptions([], document), c => c.Description == "New Xlsx data source, read as Employee, Team.");

        var read = ExternalDataSources.Split(new ModelDocument { Interface = "IHelpdesk" }, [option]);
        Assert.Equal(["Employees", "Teams"], read.Models.Select(m => m.Sheet));
        Assert.All(read.Models, m => Assert.Equal("IStaffBook", m.Interface));
        Assert.Equal(["Name"], read.DataSources[0].Sheets[0].Columns);
        Assert.True(ExternalDataSources.Same([option], ExternalDataSources.Options(read)));

        // Each model reads a sheet of its own, named as Excel allows.
        document.Models[1].Sheet = "employees";
        document.Models.Add(new() { Name = "Nowhere", Source = "Staff Book", Properties = [new() { Name = "A", Type = PropertyType.String, Column = 0 }] });
        document.Models.Add(new() { Name = "Odd", Source = "Staff Book", Sheet = "Q1/Q2", Properties = [new() { Name = "A", Type = PropertyType.String, Column = 0 }] });
        var issues = ModelMapper.Validate(document, DataSourceProvider.SqlLite);
        Assert.Contains(issues, i => i.Path == "models[1].sheet" && i.Message == "Team: another model reads the sheet employees.");
        Assert.Contains(issues, i => i.Path == "models[2].sheet" && i.Message == "Nowhere: choose the sheet it reads.");
        Assert.Contains(issues, i => i.Path == "models[3].sheet" && i.Message.Contains("isn't a sheet name Excel allows"));
    }

    [Fact]
    public void A_workbook_is_previewed_a_sheet_at_a_time()
    {
        using var workbook = new XLWorkbook();
        var employees = workbook.AddWorksheet("Employees");
        employees.Cell(1, 1).Value = "Staff";
        employees.Cell(2, 1).Value = "Name";
        employees.Cell(2, 3).Value = "Salary";
        employees.Cell(3, 1).Value = "Ada";
        employees.Cell(3, 3).Value = 1200.5;
        employees.Cell(3, 3).Style.NumberFormat.Format = "#,##0.00";
        employees.Cell(5, 1).Value = "Alan";
        var teams = workbook.AddWorksheet("Teams");
        teams.Cell(4, 2).Value = "Title";
        teams.Cell(5, 2).Value = "Support";
        teams.Range(4, 2, 5, 2).CreateTable("tbl_Teams");
        workbook.AddWorksheet("Empty");
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        stream.Position = 0;
        var read = XlsxPreview.Read(stream, new XlsxSettings { HeaderRow = 2 });
        Assert.Null(read.Error);
        Assert.Equal(["Employees", "Teams", "Empty"], read.Sheets.Select(s => s.Name));
        // A blank header is named by its column's letter; a blank row isn't counted.
        Assert.Equal(["Name", "B", "Salary"], read.Sheets[0].Columns);
        Assert.Equal(2, read.Sheets[0].RowCount);
        Assert.Equal(["Ada", "", "1,200.50"], read.Sheets[0].Rows[0]);
        // A sheet with an Excel Table is read from the table, whatever the header row.
        Assert.Equal(("tbl_Teams", 1), (read.Sheets[1].Table, read.Sheets[1].RowCount));
        Assert.Equal(["Title"], read.Sheets[1].Columns);
        Assert.Empty(read.Sheets[2].Columns);

        Assert.NotNull(XlsxPreview.Read(new MemoryStream("Name;Email\n"u8.ToArray()), new XlsxSettings()).Error);
    }
}
