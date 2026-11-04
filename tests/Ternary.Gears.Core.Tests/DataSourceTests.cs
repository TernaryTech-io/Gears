using Ternary.Data;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// External data sources in the model document: their models sit among the models, kept apart
/// from the Project Database's in validation, the diff and the options file; and a CSV file's
/// columns read with the Csv library and the data source's settings.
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
        document.DataSources.Add(new() { Name = "Sheet", Kind = DataSourceKind.Xlsx });
        document.Models.Add(new() { Name = "Stray", Source = "Nowhere" });

        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql);
        Assert.Contains(issues, i => i.Path == "models[0].properties[2].column" && i.Message == "Again: another property reads column 0.");
        Assert.Contains(issues, i => i.Path == "models[0].properties[3].type");
        Assert.Contains(issues, i => i.Path == "models[0].properties[4].column" && i.Message == "Loose: choose the column it reads.");
        Assert.Contains(issues, i => i.Path == "models[0].relations[0].name");
        Assert.Contains(issues, i => i.Path == "models[0].name" && i.Message.StartsWith("There's another model or dataset named Customer"));
        Assert.Contains(issues, i => i.Path == "dataSources[1].name" && i.Message == "There's another data source named customer list.");
        Assert.Contains(issues, i => i.Path == "dataSources[2].kind");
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
}
