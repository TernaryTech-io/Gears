using Microsoft.Data.Sqlite;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;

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
    public void Nothing_is_made_or_changed()
    {
        var missing = Path.Combine(_folder, "missing.db");
        Assert.Throws<GearsException>(() => DatabaseSchemaReader.Tables(DataSourceProvider.SqlLite, $"Data Source={missing}"));
        Assert.False(File.Exists(missing));
        Assert.Throws<GearsException>(() => DatabaseSchemaReader.Models(DataSourceProvider.SqlLite, _connection, [new(null, "no_such_table")]));
        Assert.Throws<GearsException>(() => DatabaseSchemaReader.Tables(DataSourceProvider.MongoDb, "mongodb://localhost/crm"));
    }

    public void Dispose()
    {
        Ternary.Gears.Data.SqlitePools.Release(_connection);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }
}
