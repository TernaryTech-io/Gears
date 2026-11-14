using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Modeling.Import;
using Lite = LiteDB;
using Mongo = MongoDB.Bson;
using MongoDriver = MongoDB.Driver;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// A document database's collections read into models by sampling (Database Data Sources, step 7),
/// checked again, and generated: on a LiteDB file, and on MongoDB when <c>TERNARY_MONGODB</c> is a
/// server login that can create databases (skipped without it).
/// </summary>
public class DocumentSchemaTests(ITestOutputHelper output)
{
    public static TheoryData<string> Providers => ["LiteDb", "MongoDb"];

    [Theory]
    [MemberData(nameof(Providers))]
    public void Collections_become_models_with_embedded_ones(string name)
    {
        using var store = Store.Create(name);
        store.Fill();

        var tables = DatabaseSchemaReader.Tables(store.Provider, store.ConnectionString);
        Assert.Equal(["shop_counters", "shop_orders"], tables.Select(t => t.Name));
        Assert.Equal(11, tables.Single(t => t.Name == "shop_orders").Columns);

        var read = DatabaseSchemaReader.Models(store.Provider, store.ConnectionString, [new(null, "shop_orders"), new(null, "shop_counters")], ["Note"]);
        foreach (var warning in read.Warnings)
            output.WriteLine(warning);
        Assert.Equal(["ShopOrder", "ShopOrderShipTo", "ShopOrderLine", "ShopCounter"], read.Models.Select(m => m.Name));
        var order = read.Models[0];
        Assert.Equal(("shop_orders", false), (order.StoredName, order.Embedded));

        // The key: an ObjectId held as text, made on insert.
        var key = order.Properties[0];
        Assert.Equal(("ShopOrderId", "_id", PropertyType.String, "objectId", 0, KeyGenerated.Database, false),
            (key.Name, key.StoredName, key.Type, key.StoreType, key.Key, key.Generated, key.Nullable));
        PropertyModel Of(RecordModel model, string stored) => model.Properties.Single(p => p.StoredName == stored);
        // Whole numbers widen to the largest met; every field is optional, since documents promise none.
        Assert.Equal((PropertyType.Long, true), (Of(order, "order_no").Type, Of(order, "order_no").Nullable));
        Assert.Equal(PropertyType.Decimal, Of(order, "total").Type);
        Assert.Equal(PropertyType.DateTime, Of(order, "placed").Type);
        Assert.Equal(PropertyType.Bool, Of(order, "paid").Type);
        Assert.Equal(PropertyType.Long, Of(order, "big").Type);
        Assert.Equal(("Customer", true), (Of(order, "customer").Name, Of(order, "customer").Indexed));
        // A list of values is an Array property; a field of mixed types is left out, with a warning.
        Assert.Equal((PropertyType.String, true, false), (Of(order, "tags").Type, Of(order, "tags").Array, Of(order, "tags").Nullable));
        Assert.DoesNotContain(order.Properties, p => p.StoredName == "mixed");
        Assert.Contains(read.Warnings, w => w.Contains("mixed holds int and string"));

        // A nested object embeds one model; an array of objects, a list of one, gathering every element's fields.
        var shipTo = order.Relations.Single(r => r.StoredName == "ship_to");
        Assert.Equal(("ShipTo", RelationKind.EmbedsOne, "ShopOrderShipTo"), (shipTo.Name, shipTo.Kind, shipTo.Target));
        var lines = order.Relations.Single(r => r.StoredName == "lines");
        Assert.Equal(("Lines", RelationKind.EmbedsMany, "ShopOrderLine"), (lines.Name, lines.Kind, lines.Target));
        var address = read.Models[1];
        Assert.True(address.Embedded);
        Assert.Null(address.StoredName);
        Assert.Equal(["street", "city", "zip"], address.Properties.Select(p => p.StoredName));
        Assert.DoesNotContain(address.Properties, p => p.Key is not null);
        Assert.True(Of(address, "city").Indexed);
        Assert.Equal(["sku", "qty", "note"], read.Models[2].Properties.Select(p => p.StoredName));

        // A whole-number _id is the application's on MongoDB; LiteDB numbers one itself.
        var counter = read.Models[3].Properties[0];
        Assert.Equal((PropertyType.Int, store.Provider == DataSourceProvider.LiteDb ? KeyGenerated.Database : KeyGenerated.None), (counter.Type, counter.Generated));

        // The generated code: embedded models are plain classes, saved inside the document under its fields.
        foreach (var model in read.Models)
            model.Source = "Shop Database";
        var source = new DataSourceOptions("Shop Database", null, DataSourceKind.Database, null, null, null, Models: [.. read.Models],
            Database: new DatabaseConnection { Provider = store.Provider, ReadOnly = false, Secret = "ShopDatabase.ConnectionString" });
        var code = CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [source]), new CodeGenerationOptions { IncludeProject = false, IncludeScaffolds = false })
            .GetValueOrThrow();
        string File(string file) => code.Sources.Single(f => f.Path == $"{file}.g.cs").Content;
        var orderCode = File("ShopOrder");
        output.WriteLine(orderCode);
        output.WriteLine(File("ShopOrderShipTo"));
        Assert.Contains("[DbColumn(\"_id\", TypeName = \"objectId\")]", orderCode);
        Assert.Contains("[DbOwnsOne(InverseRelation = DbRelationType.SingleSided)]", orderCode);
        Assert.Contains("[DbColumn(\"ship_to\")]", orderCode);
        Assert.Contains("public List<ShopOrderLine> Lines { get; set; } = [];", orderCode);
        Assert.Contains("public List<string> Tags { get; set; } = [];", orderCode);
        Assert.DoesNotContain("StoreAsCollection", orderCode);
        // Store types are for people, apart from the ObjectId.
        Assert.DoesNotContain("TypeName = \"long\"", orderCode);
        var shipToCode = File("ShopOrderShipTo");
        Assert.Contains("public partial class ShopOrderShipTo", shipToCode);
        Assert.DoesNotContain("ExternalRecord", shipToCode);
        Assert.Contains("[DbColumn(\"city\")]", shipToCode);
        Assert.Contains($"services.Use{store.Provider}DataSource(typeof(IShopDatabase), shopDatabase);", DatabaseCode.Registration("Shop", [source]));

        // Saved, its models check: embedded models are named by the models that embed them.
        var document = new ModelDocument { Models = [.. read.Models], DataSources = [ToModel(source)] };
        Assert.Empty(Issues(document));
        document.Models[1].Embedded = false;
        Assert.Contains(Issues(document), i => i.Message.Contains("has documents of its own, so ShopOrder relates to it rather than embedding it"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Check_again_finds_new_and_gone_fields_in_embedded_models_too(string name)
    {
        using var store = Store.Create(name);
        store.Fill();
        var models = DatabaseSchemaReader.Models(store.Provider, store.ConnectionString, [new(null, "shop_orders")]).Models.ToList();
        foreach (var model in models)
            model.Source = "Shop Database";
        var unchanged = DatabaseSchemaReader.Check(store.Provider, store.ConnectionString, models);
        Assert.Empty(unchanged.Changes);

        // The other application adds fields (one embedding a new part), and drops one.
        store.Change();
        var check = DatabaseSchemaReader.Check(store.Provider, store.ConnectionString, models);
        foreach (var change in check.Changes)
            output.WriteLine($"{change.Risk} {change.Target}: {change.Description}");
        var changes = check.Changes.ToDictionary(c => c.Target, c => c.Risk);
        Assert.Equal(ChangeRisk.Safe, changes["ShopOrder.Status"]);
        Assert.Equal(ChangeRisk.Safe, changes["ShopOrderShipTo.Country"]);
        Assert.Equal(ChangeRisk.Safe, changes["ShopOrder.GiftWrap"]);
        Assert.Equal(ChangeRisk.Risky, changes["ShopOrder.Placed"]);
        Assert.Equal(4, check.Changes.Count);
        Assert.True(check.Models[0].Properties.Single(p => p.StoredName == "placed").Missing);
        // The new part is added after the models, named apart from them, from the same source.
        var gift = check.Models.Single(m => m.Name == "ShopOrderGiftWrap");
        Assert.Equal((true, "Shop Database", "color"), (gift.Embedded, gift.Source, gift.Properties.Single().StoredName));
        Assert.Equal("ShopOrderGiftWrap", check.Models[0].Relations.Single(r => r.StoredName == "gift_wrap").Target);
    }

    private static List<ModelIssue> Issues(ModelDocument document)
    {
        List<ModelIssue> issues = [];
        ExternalDataSources.Validate(document, [], issues);
        return issues;
    }

    private static DataSourceModel ToModel(DataSourceOptions source)
        => new() { Name = source.Name, Kind = source.Kind, Database = source.Database };

    /// <summary>A document database of the test's own: a LiteDB file, or a MongoDB database dropped after.</summary>
    private abstract class Store : IDisposable
    {
        public abstract DataSourceProvider Provider { get; }
        public abstract string ConnectionString { get; }

        public static Store Create(string name) => name == "LiteDb" ? new LiteStore() : MongoStore.Create();

        /// <summary>Orders as another application wrote them: varying shapes, nested parts, an index on a nested field.</summary>
        public abstract void Fill();

        /// <summary>A new field (and one in the address), a new nested part, and <c>placed</c> dropped from every order.</summary>
        public abstract void Change();

        public abstract void Dispose();
    }

    private sealed class LiteStore : Store
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), "gears-tests", $"shop-{Guid.NewGuid():N}.db");
        public override DataSourceProvider Provider => DataSourceProvider.LiteDb;
        public override string ConnectionString => $"Filename={path}";

        private Lite.LiteDatabase Open()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new Lite.LiteDatabase(new Lite.ConnectionString(ConnectionString) { Connection = Lite.ConnectionType.Shared });
        }

        public override void Fill()
        {
            using var db = Open();
            var orders = db.GetCollection("shop_orders");
            foreach (var json in Orders)
                orders.Insert(Lite.JsonSerializer.Deserialize(json).AsDocument);
            orders.EnsureIndex("customer", "$.customer");
            orders.EnsureIndex("city", "$.ship_to.city");
            db.GetCollection("shop_counters").Insert(new Lite.BsonDocument { ["_id"] = 1, ["label"] = "first" });
        }

        public override void Change()
        {
            using var db = Open();
            var orders = db.GetCollection("shop_orders");
            foreach (var order in orders.FindAll().ToList())
            {
                order.Remove("placed");
                orders.Update(order);
            }
            orders.Insert(Lite.JsonSerializer.Deserialize(Added).AsDocument);
        }

        public override void Dispose()
        {
            foreach (var file in new[] { path, path.Replace(".db", "-log.db") })
                try { File.Delete(file); } catch (IOException) { }
        }
    }

    private sealed class MongoStore(string server, string database) : Store
    {
        public static Store Create()
        {
            var server = Environment.GetEnvironmentVariable("TERNARY_MONGODB");
            Assert.SkipWhen(string.IsNullOrEmpty(server), "Set TERNARY_MONGODB to a MongoDB server login that can create databases.");
            return new MongoStore(server!, $"gears_docs_{Guid.NewGuid():N}"[..24]);
        }

        public override DataSourceProvider Provider => DataSourceProvider.MongoDb;

        public override string ConnectionString
        {
            get
            {
                var url = new MongoDriver.MongoUrlBuilder(server) { DatabaseName = database };
                if (url.Username is not null && url.AuthenticationSource is null)
                    url.AuthenticationSource = "admin";
                return url.ToString();
            }
        }

        private MongoDriver.IMongoDatabase Database() => new MongoDriver.MongoClient(ConnectionString).GetDatabase(database);

        public override void Fill()
        {
            var orders = Database().GetCollection<Mongo.BsonDocument>("shop_orders");
            orders.InsertMany(Orders.Select(Mongo.BsonDocument.Parse));
            orders.Indexes.CreateOne(new MongoDriver.CreateIndexModel<Mongo.BsonDocument>(new Mongo.BsonDocument("customer", 1)));
            orders.Indexes.CreateOne(new MongoDriver.CreateIndexModel<Mongo.BsonDocument>(new Mongo.BsonDocument("ship_to.city", 1)));
            Database().GetCollection<Mongo.BsonDocument>("shop_counters").InsertOne(new Mongo.BsonDocument { ["_id"] = 1, ["label"] = "first" });
        }

        public override void Change()
        {
            var orders = Database().GetCollection<Mongo.BsonDocument>("shop_orders");
            orders.UpdateMany(new Mongo.BsonDocument(), new Mongo.BsonDocument("$unset", new Mongo.BsonDocument("placed", "")));
            orders.InsertOne(Mongo.BsonDocument.Parse(Added));
        }

        public override void Dispose() => new MongoDriver.MongoClient(server).DropDatabase(database);
    }

    // Extended JSON both read: $oid, $numberDecimal, $numberLong, $date.
    private static readonly string[] Orders =
    [
        """{ "_id": {"$oid":"65a1b2c3d4e5f60718293a41"}, "order_no": 1, "customer": "Ada", "total": {"$numberDecimal":"12.50"}, "placed": {"$date":"2026-11-01T10:00:00Z"}, "paid": true, "ship_to": { "street": "1 Analytical Way", "city": "London" }, "lines": [ { "sku": "ENG-1", "qty": 2 } ], "tags": ["rush"], "mixed": "a" }""",
        """{ "_id": {"$oid":"65a1b2c3d4e5f60718293a42"}, "order_no": 2, "customer": null, "total": {"$numberDecimal":"7"}, "ship_to": { "street": "2 Compiler Rd", "city": "Arlington", "zip": "22201" }, "lines": [ { "sku": "COBOL", "qty": 1, "note": "gift" } ], "tags": [], "mixed": 5, "big": 1 }""",
        """{ "_id": {"$oid":"65a1b2c3d4e5f60718293a43"}, "order_no": {"$numberLong":"3"}, "total": {"$numberDecimal":"3"}, "lines": [], "tags": ["gift"], "big": {"$numberLong":"5000000000"} }"""
    ];

    private const string Added = """{ "_id": {"$oid":"65a1b2c3d4e5f60718293a44"}, "order_no": 4, "total": {"$numberDecimal":"1"}, "status": "open", "ship_to": { "city": "Paris", "country": "FR" }, "gift_wrap": { "color": "red" }, "lines": [], "tags": [] }""";
}
