using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The Database Data Sources' generated code (Database Data Sources, step 6): an interface, a
/// record over each table and a data source per database, for its own provider; what Check again
/// marked missing left out; and the API host's registration.
/// </summary>
public class DatabaseCodeTests(ITestOutputHelper output)
{
    private static DataSourceOptions Crm(bool readOnly = true)
    {
        var account = new RecordModel
        {
            Name = "CrmAccount", StoredName = "crm_accounts", Schema = "crm", Source = "CRM Database",
            Properties =
            [
                new() { Name = "AccountId", StoredName = "account_id", Type = PropertyType.Int, Key = 0, Generated = KeyGenerated.Database, StoreType = "INT" },
                new() { Name = "FullName", StoredName = "full_name", Type = PropertyType.String, Required = true, MaxLength = 100, Label = "Full Name" },
                new() { Name = "Fax", StoredName = "fax", Type = PropertyType.String, Nullable = true, Missing = true }
            ]
        };
        var contact = new RecordModel
        {
            Name = "CrmContact", StoredName = "crm_contacts", Source = "CRM Database",
            Properties =
            [
                new() { Name = "ContactNo", StoredName = "contact_no", Type = PropertyType.Int, Key = 0, Generated = KeyGenerated.None },
                new() { Name = "LineNo", StoredName = "line_no", Type = PropertyType.Int, Key = 1, Generated = KeyGenerated.None },
                new() { Name = "AccountId", StoredName = "account_id", Type = PropertyType.Int, Nullable = true },
                new() { Name = "Price", StoredName = "price", Type = PropertyType.Decimal, Nullable = true, Precision = 10, Scale = 2 }
            ],
            Relations = [new() { Name = "Account", Target = "CrmAccount", Kind = RelationKind.HasOne, ForeignKey = "AccountId" }]
        };
        var gone = new RecordModel { Name = "CrmOld", StoredName = "crm_old", Source = "CRM Database", Missing = true };
        return new DataSourceOptions("CRM Database", "The CRM's database.", DataSourceKind.Database, null, null, null, Models: [account, contact, gone],
            Database: new DatabaseConnection { Provider = DataSourceProvider.MsSql, ReadOnly = readOnly, Secret = "CrmDatabase.ConnectionString" });
    }

    [Fact]
    public void A_database_becomes_external_records_and_its_own_data_source()
    {
        var code = CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [Crm()]), new CodeGenerationOptions { IncludeProject = false, IncludeScaffolds = false })
            .GetValueOrThrow();
        string File(string name) => code.Sources.Single(f => f.Path == $"{name}.g.cs").Content;
        var account = File("CrmAccount");
        output.WriteLine(account);
        output.WriteLine(File("CrmContact"));

        Assert.Contains("[DbTable(\"crm_accounts\", Schema = \"crm\")]", account);
        Assert.Contains("public partial class CrmAccount : ExternalRecord, ICRMDatabase", account);
        Assert.Contains("[DbColumn(\"account_id\", TypeName = \"INT\")]", account);
        Assert.Contains("[DbKey(Generated = KeyGeneration.Database)]", account);
        Assert.Contains("[Display(Name = \"Full Name\")]", account);
        // A column Check again marked missing isn't read or written.
        Assert.DoesNotContain("Fax", account);

        var contact = File("CrmContact");
        Assert.Contains("[DbKey(Order = 1, Generated = KeyGeneration.None)]", contact);
        Assert.Contains("[DbColumn(\"price\", Precision = 10, Scale = 2)]", contact);
        Assert.Contains("ForeignKey = \"AccountId\"", contact);
        Assert.Contains("public CrmAccount? Account { get; set; }", contact);
        // A table that's missing isn't generated.
        Assert.DoesNotContain(code.Sources, f => f.Path.Contains("CrmOld"));

        Assert.Contains("[DatabaseDataSource(\"CRM Database\")]", File("ICRMDatabase"));
        var db = File("CRMDatabaseDb");
        Assert.Contains("[ReadOnlyAccess]", db);
        Assert.Contains("public class CRMDatabaseDb : MsSqlDataSource<CRMDatabaseDb, ICRMDatabase>", db);
        Assert.DoesNotContain("[ReadOnlyAccess]", CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [Crm(readOnly: false)])).GetValueOrThrow()
            .Sources.Single(f => f.Path == "CRMDatabaseDb.g.cs").Content);
    }

    [Fact]
    public void The_api_registers_each_database_on_its_own_connection()
    {
        var text = DatabaseCode.Registration("Shop", [Crm()]);
        Assert.Contains("using Ternary.Data.MsSql;", text);
        Assert.Contains("[assembly: HostingStartup(typeof(Shop.Api.GearsDatabases))]", text);
        Assert.Contains("if (ModelLibrary.DatabaseSettings(context.Configuration, typeof(ICRMDatabase)) is { } crmDatabase)", text);
        Assert.Contains("services.UseMsSqlDataSource(typeof(ICRMDatabase), crmDatabase);", text);
        Assert.Equal("CRMDatabase", DatabaseCode.ConfigurationName(Crm()));
        Assert.Equal([DataSourceProvider.MsSql], DatabaseCode.ExtraProviders([Crm()], DataSourceProvider.PgSql));
        Assert.Empty(DatabaseCode.ExtraProviders([Crm()], DataSourceProvider.MsSql));
    }

    [Fact]
    public void The_api_builder_lets_keys_write_only_a_read_write_connection()
    {
        var document = new ModelDocument
        {
            Models = [.. Crm().Models!],
            DataSources = [new DataSourceModel { Name = "CRM Database", Kind = DataSourceKind.Database, Database = new DatabaseConnection { Provider = DataSourceProvider.MsSql, ReadOnly = true } }]
        };
        var endpoint = ApiSettings.Endpoints(document, new()).Single(e => e.Model == "CrmAccount");
        Assert.Equal((ApiModelKind.Database, false, false, true, false), (endpoint.Kind, endpoint.Writable, endpoint.Include, endpoint.Read, endpoint.Create));
        var writes = new ApiEndpointSetting("CrmAccount", true, true, true, true, true);
        Assert.Throws<GearsException>(() => ApiSettings.Apply(document, new(), [writes]));

        document.DataSources[0].Database!.ReadOnly = false;
        var saved = ApiSettings.Apply(document, new(), [writes]);
        endpoint = ApiSettings.Endpoints(document, saved).Single(e => e.Model == "CrmAccount");
        Assert.Equal((true, true, true), (endpoint.Writable, endpoint.Create, endpoint.Delete));
    }
}
