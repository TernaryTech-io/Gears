using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;
using Lite = LiteDB;
using Mongo = MongoDB.Bson;
using MongoDriver = MongoDB.Driver;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A document database as a Database Data Source, end to end (Gears-Plan.md, Database Data
/// Sources, step 7): the connection test; its collections sampled into models, with embedded ones
/// for nested objects; the Query Builder and pages reading it live; and the app's API reading and
/// writing its documents through the generated code, keeping what the models don't map. On a
/// LiteDB file, and on MongoDB when <c>TERNARY_MONGODB</c> is a server login that can create
/// databases (skipped without it). Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class DocumentDataSourceTests
{
    private const string Ada = "65a1b2c3d4e5f60718293a41";
    private const string Grace = "65a1b2c3d4e5f60718293a42";

    public static TheoryData<string> Providers => ["LiteDb", "MongoDb"];

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task A_document_database_is_read_into_embedded_models_and_written_through_the_app(string provider)
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        using var store = provider == "LiteDb" ? new LiteStore(Path.Combine(app.DataPath, "shop.db")) : MongoStore.Create();
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop Link", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var note = new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } };
        await SaveModelAsync(owner, id, new { models = new[] { note } });

        // The other application's database, with documents of its own.
        store.Insert("shop_orders", $$"""
            { "_id": {"$oid":"{{Ada}}"}, "order_no": 1, "customer": "Ada", "total": {"$numberDecimal":"12.50"},
              "ship_to": { "street": "1 Analytical Way", "city": "London", "zip": "N1" }, "lines": [ { "sku": "ENG-1", "qty": 2 } ],
              "tags": ["rush"], "legacy": "keep me" }
            """);
        store.Insert("shop_orders", $$"""
            { "_id": {"$oid":"{{Grace}}"}, "order_no": 2, "customer": "Grace", "total": {"$numberDecimal":"99.95"},
              "ship_to": { "city": "Arlington" }, "lines": [], "tags": [] }
            """);
        store.Insert("shop_counters", """{ "_id": 1, "label": "first" }""");

        // The connection test; LiteDB's opens the file read-only, so a missing one fails and isn't made.
        var test = $"/api/projects/{id}/environments/development/data-sources/test-connection";
        var tested = await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider, connectionString = store.ConnectionString }, Json));
        Assert.StartsWith(provider == "LiteDb" ? "LiteDB" : "MongoDB", tested.GetProperty("serverVersion").GetString());
        if (store is LiteStore)
        {
            var missing = Path.Combine(app.DataPath, "missing.db");
            await Problem(await owner.PostAsJsonAsync(test, new { provider, connectionString = $"Filename={missing}" }, Json), 400, "validation");
            Assert.False(File.Exists(missing));
        }
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/ShopDatabase.ConnectionString",
            new { description = "The shop", value = store.ConnectionString }, Json));

        // Its collections, sampled into models: nested objects embed models of their own.
        var schema = $"/api/projects/{id}/environments/development/data-sources/schema";
        var listed = await Ok<JsonElement>(await owner.PostAsJsonAsync(schema, new { provider, secret = "ShopDatabase.ConnectionString" }, Json));
        Assert.Equal(["shop_counters", "shop_orders"], listed.EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        var parsed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{schema}/models", new
        {
            provider, secret = "ShopDatabase.ConnectionString", tables = new[] { new { name = "shop_orders" }, new { name = "shop_counters" } }, taken = new[] { "Note" }
        }, Json));
        var read = parsed.GetProperty("models").EnumerateArray().Select(m => JsonNode.Parse(m.GetRawText())!).ToList();
        Assert.Equal(["ShopOrder", "ShopOrderShipTo", "ShopOrderLine", "ShopCounter"], read.Select(m => (string?)m["name"]));
        Assert.Equal(["EmbedsOne", "EmbedsMany"], read[0]["relations"]!.AsArray().Select(r => (string?)r!["kind"]));
        foreach (var model in read)
            model["source"] = "Shop Database";

        // Saved read and write: the app's code gets a class per collection and per embedded part.
        var source = new { name = "Shop Database", kind = "Database", database = new { provider, readOnly = false, secret = "ShopDatabase.ConnectionString" } };
        var baseCommit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("baseCommit").GetString();
        List<JsonNode> models = [JsonSerializer.SerializeToNode(note, Json)!, .. read];
        var started = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document = new { baseCommit, models, dataSources = new[] { source } }, confirmed = true }, Json));
        if (started.TryGetProperty("run", out var run) && run.ValueKind == JsonValueKind.Object)
            await RunSucceedsAsync(owner, id, started);
        var repository = Directory.EnumerateDirectories(Path.Combine(app.DataPath, "repos")).Single(d => !d.Contains(".deleted"));
        var generated = Path.Combine(repository, "src", "ShopLink.Models", "Data", "Generated");
        var orderCode = await File.ReadAllTextAsync(Path.Combine(generated, "ShopOrder.g.cs"));
        Assert.Contains("[DbColumn(\"_id\", TypeName = \"objectId\")]", orderCode);
        Assert.Contains("[DbColumn(\"ship_to\")]", orderCode);
        Assert.Contains("public List<ShopOrderLine> Lines { get; set; } = [];", orderCode);
        Assert.Contains("public partial class ShopOrderShipTo", await File.ReadAllTextAsync(Path.Combine(generated, "ShopOrderShipTo.g.cs")));
        Assert.Contains($"services.Use{provider}DataSource(typeof(IShopDatabase), shopDatabase);",
            await File.ReadAllTextAsync(Path.Combine(repository, "src", "ShopLink.Api", "GearsDatabases.cs")));

        // The Query Builder lists its collections, not the embedded parts, and reads them live.
        var onShop = $"environment=development&dataSource={Uri.EscapeDataString("Shop Database")}";
        var shopSchema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema?{onShop}"));
        Assert.Equal(["ShopOrder", "ShopCounter"], shopSchema.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        object Has(string field, string value) => new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field, @operator = "Contains", value } } };
        static List<string?> Column(JsonElement result, string name)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ToString())];
        }
        var ran = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run?{onShop}", new
        {
            source = "ShopOrder", columns = new[] { "ShopOrderId", "Customer" }, filter = Has("Customer", "gra"), skip = 0, take = 25
        }, Json));
        Assert.Equal(["Grace"], Column(ran.GetProperty("result"), "Customer"));
        Assert.Equal([Grace], Column(ran.GetProperty("result"), "ShopOrderId"));
        // Pages: its rows carry their Id, the ObjectId as text.
        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data", new
        {
            definition = new { id = "i1", name = "orders", source = "Shop Database", model = "ShopOrder", sort = new { field = "Customer", descending = false } }, skip = 0, take = 25
        }, Json));
        Assert.Equal([Ada, Grace], Column(rows, "Id"));

        // The app's API, through its generated code: a document fetched by its ObjectId, embedded parts and all.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        var orders = $"/apps/{id}/development/api/shop-database/shop-order";
        var ada = await Ok<JsonElement>(await owner.GetAsync($"{orders}/{Ada}"));
        Assert.Equal((Ada, Ada, "London", "ENG-1", "rush"), (ada.GetProperty("id").GetString(), ada.GetProperty("shopOrderId").GetString(),
            ada.GetProperty("shipTo").GetProperty("city").GetString(), ada.GetProperty("lines")[0].GetProperty("sku").GetString(), ada.GetProperty("tags")[0].GetString()));
        // Updated whole, it keeps a field the models don't map; LiteDB keeps one of its address too
        // (EF's MongoDB provider writes a changed embedded document whole).
        var edited = JsonNode.Parse(ada.GetRawText())!;
        edited["customer"] = "Ada L.";
        edited["shipTo"]!["city"] = "Cambridge";
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{orders}/{Ada}", edited, Json));
        var stored = store.Read("shop_orders", $$"""{"$oid":"{{Ada}}"}""");
        Assert.Equal(("String:Ada L.", "String:Cambridge", "String:keep me"), (stored["customer"], stored["ship_to.city"], stored["legacy"]));
        if (store is LiteStore)
            Assert.Equal("String:N1", stored["ship_to.zip"]);
        // A new order is given an ObjectId; it's deleted by it.
        var added = await owner.PostAsJsonAsync(orders, new { orderNo = 3, customer = "Alan", total = 5m, shipTo = new { city = "Bletchley" }, lines = new[] { new { sku = "BOMBE", qty = 1 } }, tags = new[] { "war" } }, Json);
        Assert.True(added.StatusCode == HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        var alan = (await added.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetString()!;
        Assert.Matches("^[0-9a-f]{24}$", alan);
        Assert.EndsWith($"/shop-order/{alan}", added.Headers.Location!.ToString());
        stored = store.Read("shop_orders", $$"""{"$oid":"{{alan}}"}""");
        Assert.Equal(($"ObjectId:{alan}", "String:Bletchley", "String:BOMBE"), (stored["_id"], stored["ship_to.city"], stored["lines.0.sku"]));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{orders}/{alan}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{orders}/{alan}")).StatusCode);
        // A whole-number _id (given here: MongoDB makes no numbers).
        var counters = $"/apps/{id}/development/api/shop-database/shop-counter";
        var counted = await owner.PostAsJsonAsync(counters, new { shopCounterId = 2, label = "second" }, Json);
        Assert.True(counted.StatusCode == HttpStatusCode.Created, await counted.Content.ReadAsStringAsync());
        Assert.Equal("second", (await Ok<JsonElement>(await owner.GetAsync($"{counters}/2"))).GetProperty("label").GetString());

        // Check again: the other application adds a field.
        store.Set("shop_orders", Grace, "status", "open");
        var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
        var sourceModels = document.GetProperty("models").EnumerateArray().Where(m => m.TryGetProperty("source", out var s) && s.GetString() == "Shop Database").ToList();
        var check = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{schema}/check", new { provider, secret = "ShopDatabase.ConnectionString", models = sourceModels }, Json));
        var change = check.GetProperty("changes").EnumerateArray().Single();
        Assert.Equal(("Safe", "ShopOrder.Status"), (change.GetProperty("risk").GetString(), change.GetProperty("target").GetString()));
    }

    /// <summary>The other application's database, written and read below Gears.</summary>
    private abstract class Store : IDisposable
    {
        public abstract string ConnectionString { get; }
        /// <summary>Writes a document given as extended JSON.</summary>
        public abstract void Insert(string collection, string json);
        /// <summary>A document by its <c>_id</c> (as JSON): each value by its path, as <c>Type:value</c>.</summary>
        public abstract IReadOnlyDictionary<string, string> Read(string collection, string idJson);
        /// <summary>Sets a text field of the document with the ObjectId <paramref name="id"/>.</summary>
        public abstract void Set(string collection, string id, string field, string value);
        public virtual void Dispose() { }
    }

    private sealed class LiteStore(string path) : Store
    {
        public override string ConnectionString => $"Filename={path}";

        private Lite.LiteDatabase Open() => new(new Lite.ConnectionString(ConnectionString) { Connection = Lite.ConnectionType.Shared });

        public override void Insert(string collection, string json)
        {
            using var db = Open();
            db.GetCollection(collection).Insert(Lite.JsonSerializer.Deserialize(json).AsDocument);
        }

        public override IReadOnlyDictionary<string, string> Read(string collection, string idJson)
        {
            using var db = Open();
            Dictionary<string, string> values = [];
            Flatten(db.GetCollection(collection).FindById(Lite.JsonSerializer.Deserialize(idJson)), "", values);
            return values;
        }

        public override void Set(string collection, string id, string field, string value)
        {
            using var db = Open();
            var documents = db.GetCollection(collection);
            var document = documents.FindById(new Lite.ObjectId(id));
            document[field] = value;
            documents.Update(document);
        }

        private static void Flatten(Lite.BsonValue value, string path, Dictionary<string, string> values)
        {
            if (value.IsDocument)
                foreach (var element in value.AsDocument)
                    Flatten(element.Value, path.Length == 0 ? element.Key : $"{path}.{element.Key}", values);
            else if (value.IsArray)
                for (var i = 0; i < value.AsArray.Count; i++)
                    Flatten(value.AsArray[i], $"{path}.{i}", values);
            else
                values[path] = $"{value.Type}:{Convert.ToString(value.RawValue, CultureInfo.InvariantCulture)}";
        }
    }

    private sealed class MongoStore(string server, string database) : Store
    {
        public static Store Create()
        {
            var server = Environment.GetEnvironmentVariable("TERNARY_MONGODB");
            Assert.SkipWhen(string.IsNullOrEmpty(server), "Set TERNARY_MONGODB to a MongoDB server login that can create databases.");
            return new MongoStore(server!, $"gears_shop_{Guid.NewGuid():N}"[..24]);
        }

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

        private MongoDriver.IMongoCollection<Mongo.BsonDocument> Collection(string name)
            => new MongoDriver.MongoClient(ConnectionString).GetDatabase(database).GetCollection<Mongo.BsonDocument>(name);

        public override void Insert(string collection, string json) => Collection(collection).InsertOne(Mongo.BsonDocument.Parse(json));

        public override IReadOnlyDictionary<string, string> Read(string collection, string idJson)
        {
            Dictionary<string, string> values = [];
            Flatten(MongoDriver.IFindFluentExtensions.First(MongoDriver.IMongoCollectionExtensions.Find(Collection(collection), Mongo.BsonDocument.Parse($"{{\"_id\": {idJson}}}"))), "", values);
            return values;
        }

        public override void Set(string collection, string id, string field, string value)
            => Collection(collection).UpdateOne(new Mongo.BsonDocument("_id", new Mongo.ObjectId(id)), new Mongo.BsonDocument("$set", new Mongo.BsonDocument(field, value)));

        private static void Flatten(Mongo.BsonValue value, string path, Dictionary<string, string> values)
        {
            if (value is Mongo.BsonDocument document)
                foreach (var element in document)
                    Flatten(element.Value, path.Length == 0 ? element.Name : $"{path}.{element.Name}", values);
            else if (value is Mongo.BsonArray array)
                for (var i = 0; i < array.Count; i++)
                    Flatten(array[i], $"{path}.{i}", values);
            else
                values[path] = $"{value.BsonType}:{(value.IsBsonNull ? "" : Convert.ToString(Mongo.BsonTypeMapper.MapToDotNetValue(value), CultureInfo.InvariantCulture))}";
        }

        public override void Dispose() => new MongoDriver.MongoClient(server).DropDatabase(database);
    }
}
