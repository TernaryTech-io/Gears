using Microsoft.Data.Sqlite;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Reading a database's schema into models (Database Data Sources, step 3), on a SQLite file made
/// as another application would have it: an identity key, a composite key with a foreign key EF's
/// conventions wouldn't find, a text key named <c>id</c>, a column models don't hold, and a view.
/// </summary>
public sealed class DatabaseSchemaTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ternary-gears-tests", "schema", Guid.NewGuid().ToString("N"))).FullName;
    private readonly string _connection;

    public DatabaseSchemaTests()
    {
        _connection = $"Data Source={Path.Combine(_folder, "crm.db")}";
        using var connection = new SqliteConnection(_connection);
        connection.Open();
        foreach (var sql in new[]
        {
            "CREATE TABLE crm_customers (customer_id INTEGER PRIMARY KEY AUTOINCREMENT, full_name TEXT NOT NULL, email VARCHAR(200) NULL UNIQUE, photo BLOB NULL)",
            "CREATE TABLE crm_countries (id TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL)",
            "CREATE TABLE crm_order_lines (order_no INTEGER NOT NULL, line_no INTEGER NOT NULL, cust INTEGER NOT NULL REFERENCES crm_customers (customer_id), "
                + "qty INTEGER NOT NULL, price NUMERIC(10, 2) NULL, PRIMARY KEY (order_no, line_no))",
            "CREATE INDEX ix_order_lines_cust ON crm_order_lines (cust)",
            "CREATE VIEW crm_customer_names AS SELECT customer_id, full_name FROM crm_customers"
        })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    [Fact]
    public void The_tables_and_views_are_listed()
    {
        var tables = DatabaseSchemaReader.Tables(DataSourceProvider.SqlLite, _connection);
        Assert.Equal(["crm_countries", "crm_customers", "crm_customer_names", "crm_order_lines"], tables.Select(t => t.Name));
        var view = tables.Single(t => t.View);
        Assert.Equal(("crm_customer_names", 2, false), (view.Name, view.Columns, view.Keyed));
        Assert.True(tables.Single(t => t.Name == "crm_order_lines").Keyed);
    }

    [Fact]
    public void Tables_become_models_with_their_columns_keys_and_foreign_keys()
    {
        var result = DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection,
            [new(null, "crm_customers"), new(null, "crm_order_lines"), new(null, "crm_countries"), new(null, "crm_customer_names")], taken: ["Product"]);
        Assert.Equal(["CrmCustomer", "CrmOrderLine", "CrmCountry", "CrmCustomerName"], result.Models.Select(m => m.Name));

        // A model keeps its table's name; a property its column's.
        var customer = result.Models[0];
        Assert.Equal("crm_customers", customer.StoredName);
        Assert.Equal(["CustomerId", "FullName", "Email"], customer.Properties.Select(p => p.Name));
        Assert.Equal(["customer_id", "full_name", "email"], customer.Properties.Select(p => p.StoredName));
        Assert.Equal(["Customer ID", "Full Name", null], customer.Properties.Select(p => p.Label));
        var id = customer.Properties[0];
        Assert.Equal((PropertyType.Long, 0, KeyGenerated.Database), (id.Type, id.Key, id.Generated));
        var name = customer.Properties[1];
        Assert.Equal((PropertyType.String, false, true, null), (name.Type, name.Nullable, name.Required, name.Key));
        var email = customer.Properties[2];
        Assert.Equal((true, true, true), (email.Nullable, email.Indexed, email.Unique));
        // A BLOB isn't a type models hold.
        Assert.Contains(result.Warnings, w => w.StartsWith("CrmCustomer: photo"));

        // A composite key, given by the app, and a foreign key named cust.
        var line = result.Models[1];
        Assert.True(line.Properties.Count == 5, string.Join(" | ", result.Warnings));
        Assert.Equal([0, 1, null, null, null], line.Properties.Select(p => p.Key));
        Assert.All(line.Properties.Take(2), p => Assert.Equal(KeyGenerated.None, p.Generated));
        Assert.True(line.Properties.Single(p => p.Name == "Cust").Indexed);
        Assert.Equal(PropertyType.Decimal, line.Properties.Single(p => p.Name == "Price").Type);
        var relation = Assert.Single(line.Relations);
        Assert.Equal(("CrmCustomer", RelationKind.HasOne, "Cust", InverseKind.SingleSided), (relation.Target, relation.Kind, relation.ForeignKey, relation.InverseRelation));

        // A column named id is the model's: CrmCountryId. A text key is the app's.
        var country = result.Models[2];
        Assert.Equal(("CrmCountryId", "id", 0, KeyGenerated.None), (country.Properties[0].Name, country.Properties[0].StoredName, country.Properties[0].Key, country.Properties[0].Generated));

        // A view without a key is read-only.
        var view = result.Models[3];
        Assert.True(view.View);
        Assert.All(view.Properties, p => Assert.Null(p.Key));
        Assert.Contains(result.Warnings, w => w.Contains("crm_customer_names") && w.Contains("read-only"));
    }

    [Fact]
    public void A_foreign_key_points_to_a_model_read_before_and_names_stay_apart()
    {
        // The lines alone: the customers' table hasn't been read, so there's no relation yet.
        var alone = DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection, [new(null, "crm_order_lines")]);
        Assert.Empty(alone.Models[0].Relations);
        Assert.Contains(alone.Warnings, w => w.Contains("hasn't been read"));

        // Read before, as the data source's Customer: the relation points to it. A name in use gets a number.
        var later = DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection, [new(null, "crm_order_lines")],
            taken: ["CrmOrderLine"], existing: [new(null, "crm_customers", "Customer")]);
        Assert.Equal("CrmOrderLine2", later.Models[0].Name);
        Assert.Equal("Customer", Assert.Single(later.Models[0].Relations).Target);
    }

    [Fact]
    public void Check_again_follows_the_database_and_keeps_the_builders_names()
    {
        Execute("CREATE TABLE crm_regions (code TEXT NOT NULL PRIMARY KEY, label TEXT NOT NULL, legacy TEXT NULL)");
        var models = DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection,
            [new(null, "crm_customers"), new(null, "crm_order_lines"), new(null, "crm_regions")]).Models.ToList();
        // The Builder's own: a name, a label, a form setting.
        var customer = models[0];
        customer.Name = "Customer";
        models[1].Relations[0].Target = "Customer";
        var fullName = customer.Properties.Single(p => p.StoredName == "full_name");
        (fullName.Name, fullName.Label, fullName.Form) = ("Name", "Customer name", new PropertyForm { ReadOnly = true });

        // Unchanged: nothing to say.
        var same = DatabaseSchemaReader.Check(DataSourceProvider.SqlLite, _connection, models);
        Assert.True(same.Changes.Count == 0, string.Join(" | ", same.Changes.Select(c => $"{c.Target}: {c.Description}")));

        // The other application changes its database.
        Execute("ALTER TABLE crm_customers ADD COLUMN phone VARCHAR(30) NULL");
        Execute("DROP TABLE crm_regions");
        Execute("CREATE TABLE crm_regions (code TEXT NOT NULL PRIMARY KEY, label VARCHAR(50) NULL)");
        Execute("DROP TABLE crm_order_lines");

        var checkedAgain = DatabaseSchemaReader.Check(DataSourceProvider.SqlLite, _connection, models);
        var changes = checkedAgain.Changes;
        Assert.Contains(changes, c => c is { Target: "Customer.Phone", Risk: ChangeRisk.Safe } && c.Description.StartsWith("New column phone"));
        Assert.Contains(changes, c => c.Target == "CrmRegion.Label" && c.Risk == ChangeRisk.Risky && c.Description.Contains("now optional") && c.Description.Contains("length none → 50"));
        Assert.Contains(changes, c => c.Target == "CrmRegion.Legacy" && c.Risk == ChangeRisk.Risky && c.Description.Contains("marked missing"));
        Assert.Contains(changes, c => c.Target == "CrmOrderLine" && c.Risk == ChangeRisk.Risky && c.Description.Contains("isn't in the database"));

        var after = checkedAgain.Models;
        var name = after[0].Properties.Single(p => p.StoredName == "full_name");
        Assert.Equal(("Name", "Customer name", true), (name.Name, name.Label, name.Form!.ReadOnly));
        Assert.Equal(30, after[0].Properties.Single(p => p.Name == "Phone").MaxLength);
        // A column that's gone keeps its property, marked missing.
        Assert.Equal(["Code", "Label", "Legacy"], after[2].Properties.Select(p => p.Name));
        Assert.True(after[2].Properties[1].Nullable);
        Assert.Equal([false, false, true], after[2].Properties.Select(p => p.Missing));
        // The table that's gone keeps its model, as it was, marked missing; the input isn't changed.
        Assert.True(after[1].Missing);
        Assert.Equal(models[1].Properties.Count, after[1].Properties.Count);
        Assert.False(models[2].Properties[2].Missing);

        // Still gone: warnings, not changes. Accepting again changes nothing.
        var again = DatabaseSchemaReader.Check(DataSourceProvider.SqlLite, _connection, after);
        Assert.True(again.Changes.Count == 0, string.Join(" | ", again.Changes.Select(c => $"{c.Target}: {c.Description}")));
        Assert.Contains(again.Warnings, w => w.StartsWith("CrmRegion.Legacy:") && w.Contains("still missing"));
        Assert.Contains(again.Warnings, w => w.StartsWith("CrmOrderLine:") && w.Contains("still missing"));

        // The column comes back: the mark goes.
        Execute("ALTER TABLE crm_regions ADD COLUMN legacy TEXT NULL");
        var back = DatabaseSchemaReader.Check(DataSourceProvider.SqlLite, _connection, after);
        Assert.Contains(back.Changes, c => c is { Target: "CrmRegion.Legacy", Risk: ChangeRisk.Safe } && c.Description.Contains("is back"));
        Assert.False(back.Models[2].Properties[2].Missing);
    }

    [Fact]
    public async Task Reading_live_leaves_out_what_check_again_marked_missing()
    {
        Execute("INSERT INTO crm_customers (full_name, email) VALUES ('Ada Lovelace', 'ada@example.com')");
        var models = DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection, [new(null, "crm_customers"), new(null, "crm_order_lines")]).Models.ToList();
        var source = new DataSourceOptions("CRM", null, DataSourceKind.Database, null, null, null, Models: models,
            Database: new DatabaseConnection { Provider = DataSourceProvider.SqlLite, Secret = "Crm.ConnectionString" });

        // The model reads its table and columns by their own names.
        var query = DatabaseReads.Translate(source, new QueryModel { Source = "CrmCustomer", Columns = ["FullName", "Email"] });
        Assert.Contains("\"crm_customers\"", query.Text);
        Assert.Contains("\"full_name\" AS \"FullName\"", query.Text);
        var read = await new QueryRunner().RunAsync(DataSourceProvider.SqlLite, _connection, query);
        Assert.Equal("Ada Lovelace", Assert.Single(read.Rows)[0]);

        // A column marked missing isn't read; a model marked missing isn't either, and says why.
        models[0].Properties.Single(p => p.StoredName == "email").Missing = true;
        Assert.DoesNotContain(QuerySchema.ForDatabase(models[0]).Fields, f => f.Name == "Email");
        var all = DatabaseReads.Translate(source, new QueryModel { Source = "CrmCustomer" });
        Assert.DoesNotContain("email", all.Text);
        Assert.Throws<GearsException>(() => DatabaseReads.Translate(source, new QueryModel { Source = "CrmCustomer", Columns = ["Email"] }));
        models[1].Missing = true;
        Assert.Equal(["CrmCustomer"], DatabaseReads.Schema(source).Select(s => s.Name));
        var gone = Assert.Throws<GearsException>(() => DatabaseReads.Translate(source, new QueryModel { Source = "CrmOrderLine" }));
        Assert.Contains("marked it missing", gone.Message);
    }

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection(_connection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Nothing_is_made_or_changed()
    {
        var missing = Path.Combine(_folder, "missing.db");
        Assert.Throws<GearsException>(() => DatabaseSchemaReader.Tables(DataSourceProvider.SqlLite, $"Data Source={missing}"));
        Assert.False(File.Exists(missing));
        Assert.Throws<GearsException>(() => DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection, [new(null, "no_such_table")]));
        // A provider Gears doesn't read is refused before anything is reached.
        Assert.Throws<GearsException>(() => DatabaseSchemaReader.Tables(DataSourceProvider.MariaDb, "Server=localhost;Database=crm"));
    }

    public void Dispose()
    {
        Ternary.Gears.Data.SqlitePools.Release(_connection);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }
}
