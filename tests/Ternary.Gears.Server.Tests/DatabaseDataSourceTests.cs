using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A Database Data Source end to end on SQLite (Gears-Plan.md, Database Data Sources, steps 2 to
/// 5): the wizard's connection test, typed or from the Vault; the connection string kept in the
/// environment's Vault; the data source saved with its provider, access and secret's name, never
/// the connection string; its tables read into models and checked again; the Query Builder and
/// pages reading it live; and its generated code, through which the app's API reads it and, on a
/// read-write connection, writes it (step 6). Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class DatabaseDataSourceTests
{
    [Fact]
    public async Task A_database_is_tested_kept_in_the_vault_and_saved_with_its_secrets_name()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Crm Link", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var note = new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } };
        await SaveModelAsync(owner, id, new { models = new[] { note } });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");

        // The other database: a SQLite file of a CRM's own, outside the project.
        var crm = Path.Combine(app.DataPath, "crm.db");
        var connection = $"Data Source={crm}";
        using (var create = new SqliteConnection(connection))
        {
            create.Open();
            using var command = create.CreateCommand();
            command.CommandText = "CREATE TABLE crm_accounts (account_id INTEGER PRIMARY KEY, full_name TEXT NOT NULL); "
                + "CREATE TABLE crm_contacts (contact_id INTEGER PRIMARY KEY, account_id INTEGER NULL REFERENCES crm_accounts (account_id), email VARCHAR(200) NOT NULL); "
                // A text key, given by the application.
                + "CREATE TABLE crm_regions (code VARCHAR(5) NOT NULL PRIMARY KEY, name TEXT NOT NULL)";
            command.ExecuteNonQuery();
        }
        var test = $"/api/projects/{id}/environments/development/data-sources/test-connection";

        // The wizard's test, of the string typed: Builders only.
        var tested = await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", connectionString = connection }, Json));
        Assert.False(string.IsNullOrEmpty(tested.GetProperty("serverVersion").GetString()));
        await Problem(await editor.PostAsJsonAsync(test, new { provider = "SqlLite", connectionString = connection }, Json), 403, "forbidden");
        // A missing file fails rather than being made; a MongoDB string must name its database (refused before connecting).
        var missing = Path.Combine(app.DataPath, "missing.db");
        await Problem(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", connectionString = $"Data Source={missing}" }, Json), 400, "validation");
        Assert.False(File.Exists(missing));
        await Problem(await owner.PostAsJsonAsync(test, new { provider = "MongoDb", connectionString = "mongodb://localhost:1" }, Json), 400, "validation");
        // From the Vault: before the secret has a value, then after.
        await Problem(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json), 404, "not_found");
        var vault = $"/api/projects/{id}/environments/development/vault";
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{vault}/CrmDatabase.ConnectionString", new { description = "The CRM", value = connection }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json));

        // Its tables, read live with the Vault's connection string; then models for two of them (Builders).
        var schema = $"/api/projects/{id}/environments/development/data-sources/schema";
        var listed = await Ok<JsonElement>(await owner.PostAsJsonAsync(schema, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json));
        Assert.Equal(["crm_accounts", "crm_contacts", "crm_regions"], listed.EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        await Problem(await editor.PostAsJsonAsync(schema, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json), 403, "forbidden");
        var parsed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{schema}/models", new
        {
            provider = "SqlLite", secret = "CrmDatabase.ConnectionString", tables = new[] { new { name = "crm_accounts" }, new { name = "crm_contacts" }, new { name = "crm_regions" } },
            taken = new[] { "Note" }
        }, Json));
        var tableModels = parsed.GetProperty("models").EnumerateArray().Select(m => System.Text.Json.Nodes.JsonNode.Parse(m.GetRawText())!).ToList();
        Assert.Equal(["CrmAccount", "CrmContact", "CrmRegion"], tableModels.Select(m => (string?)m["name"]));
        Assert.Equal("CrmAccount", (string?)tableModels[1]["relations"]![0]!["target"]);
        foreach (var model in tableModels)
            model["source"] = "CRM Database";

        // Saved with the models: the provider, the access and the secret's name.
        var source = new { name = "CRM Database", kind = "Database", database = new { provider = "SqlLite", readOnly = true, secret = "CrmDatabase.ConnectionString" } };
        var baseCommit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("baseCommit").GetString();
        List<System.Text.Json.Nodes.JsonNode> models = [JsonSerializer.SerializeToNode(note, Json)!, .. tableModels];
        var saved = await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document = new { baseCommit, models, dataSources = new[] { source } }, confirmed = true }, Json);
        var started = await Ok<JsonElement>(saved);
        if (started.TryGetProperty("run", out var run) && run.ValueKind == JsonValueKind.Object)
            await RunSucceedsAsync(owner, id, started);

        var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
        var read = document.GetProperty("dataSources").EnumerateArray().Single();
        Assert.Equal("Database", read.GetProperty("kind").GetString());
        var database = read.GetProperty("database");
        Assert.Equal(("SqlLite", true, "CrmDatabase.ConnectionString"),
            (database.GetProperty("provider").GetString(), database.GetProperty("readOnly").GetBoolean(), database.GetProperty("secret").GetString()));
        // Its models, read back with their tables' and columns' names and the foreign key.
        var contact = document.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "CrmContact");
        Assert.Equal(("CRM Database", "crm_contacts"), (contact.GetProperty("source").GetString(), contact.GetProperty("storedName").GetString()));
        Assert.Equal("AccountId", contact.GetProperty("relations")[0].GetProperty("foreignKey").GetString());
        Assert.Equal(0, contact.GetProperty("properties")[0].GetProperty("key").GetInt32());
        // The Project Database's code doesn't have them: theirs is generated beside it (step 6).
        Assert.DoesNotContain("class CrmContact", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/code"))).GetRawText());
        var repository = Directory.EnumerateDirectories(Path.Combine(app.DataPath, "repos")).Single(d => !d.Contains(".deleted"));
        var generated = Path.Combine(repository, "src", "CrmLink.Models", "Data", "Generated");
        var contactCode = await File.ReadAllTextAsync(Path.Combine(generated, "CrmContact.g.cs"));
        Assert.Contains("[DbTable(\"crm_contacts\")]", contactCode);
        Assert.Contains("public partial class CrmContact : ExternalRecord, ICRMDatabase", contactCode);
        Assert.Contains("ForeignKey = \"AccountId\"", contactCode);
        Assert.Contains("[DatabaseDataSource(\"CRM Database\")]", await File.ReadAllTextAsync(Path.Combine(generated, "ICRMDatabase.g.cs")));
        Assert.Contains("[ReadOnlyAccess]", await File.ReadAllTextAsync(Path.Combine(generated, "CRMDatabaseDb.g.cs")));
        Assert.Contains("services.UseSqlLiteDataSource(typeof(ICRMDatabase), crmDatabase);",
            await File.ReadAllTextAsync(Path.Combine(repository, "src", "CrmLink.Api", "GearsDatabases.cs")));

        // The options file in git names the secret; the connection string is only in the Vault.
        var options = Directory.EnumerateFiles(app.DataPath, "datasources.json", SearchOption.AllDirectories)
            .Single(f => !f.Contains(".deleted") && Path.GetFileName(Path.GetDirectoryName(f)) == ".gears");
        var text = await File.ReadAllTextAsync(options);
        Assert.Contains("CrmDatabase.ConnectionString", text);
        Assert.Contains("crm_contacts", text);
        Assert.DoesNotContain(crm.Replace("\\", "\\\\"), text);
        Assert.DoesNotContain("Data Source", text);

        // Check again: the CRM adds a column; the saved models are compared with the live schema.
        using (var alter = new SqliteConnection(connection))
        {
            alter.Open();
            using var command = alter.CreateCommand();
            command.CommandText = "ALTER TABLE crm_contacts ADD COLUMN phone VARCHAR(30) NULL";
            command.ExecuteNonQuery();
        }
        var sourceModels = document.GetProperty("models").EnumerateArray().Where(m => m.TryGetProperty("source", out var s) && s.GetString() == "CRM Database").ToList();
        var check = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{schema}/check", new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString", models = sourceModels }, Json));
        var change = check.GetProperty("changes").EnumerateArray().Single();
        Assert.Equal(("Safe", "CrmContact.Phone"), (change.GetProperty("risk").GetString(), change.GetProperty("target").GetString()));
        Assert.Contains(check.GetProperty("models")[1].GetProperty("properties").EnumerateArray(), p => p.GetProperty("storedName").GetString() == "phone");
        await Problem(await editor.PostAsJsonAsync($"{schema}/check", new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString", models = sourceModels }, Json), 403, "forbidden");

        // Step 5: read live. The CRM has rows of its own.
        using (var fill = new SqliteConnection(connection))
        {
            fill.Open();
            using var command = fill.CreateCommand();
            command.CommandText = "INSERT INTO crm_accounts VALUES (1, 'Acme Ltd'), (2, 'Birch Co'); "
                + "INSERT INTO crm_contacts (contact_id, account_id, email) VALUES (10, 1, 'ann@acme.test'), (11, 2, 'bob@birch.test'), (12, NULL, 'cy@solo.test')";
            command.ExecuteNonQuery();
        }
        object Has(string field, string value) => new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field, @operator = "Contains", value } } };
        static List<string?> Column(JsonElement result, string name)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ToString())];
        }
        var onCrm = $"environment=development&dataSource={Uri.EscapeDataString("CRM Database")}";

        // The Query Builder: the database's models, by their own names; the Project Database's no longer lists them.
        var crmSchema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema?{onCrm}"));
        Assert.Equal(["CrmAccount", "CrmContact", "CrmRegion"], crmSchema.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(("Sqlite", false, true), (crmSchema.GetProperty("dialect").GetString(), crmSchema.GetProperty("canWrite").GetBoolean(), crmSchema.GetProperty("canRaw").GetBoolean()));
        var projectSchema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema?environment=development"));
        Assert.Equal(["Note", "Files"], projectSchema.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        // Any member runs builder queries, on the table's and columns' own names.
        var ran = await Ok<JsonElement>(await editor.PostAsJsonAsync($"/api/projects/{id}/query/run?{onCrm}", new
        {
            source = "CrmContact", columns = new[] { "Email" }, filter = Has("Email", "acme"), sort = new[] { new { field = "Email", descending = false } }, skip = 0, take = 25
        }, Json));
        Assert.Contains("\"crm_contacts\"", ran.GetProperty("query").GetProperty("text").GetString());
        Assert.Equal(["ann@acme.test"], Column(ran.GetProperty("result"), "Email"));
        // Queries written by hand: Builders, and only reading.
        var raw = $"/api/projects/{id}/query/raw";
        await Problem(await editor.PostAsJsonAsync(raw, new { text = "SELECT COUNT(*) AS n FROM crm_contacts", allowWrites = false, dataSource = "CRM Database" }, Json), 403, "forbidden");
        var counted = await Ok<JsonElement>(await owner.PostAsJsonAsync(raw, new { text = "SELECT COUNT(*) AS n FROM crm_contacts", allowWrites = false, dataSource = "CRM Database" }, Json));
        Assert.Equal("3", counted.GetProperty("rows")[0][0].ToString());
        await Problem(await owner.PostAsJsonAsync(raw, new { text = "DELETE FROM crm_contacts", allowWrites = true, dataSource = "CRM Database" }, Json), 403, "forbidden");
        var refused = await owner.PostAsJsonAsync(raw, new { text = "DELETE FROM crm_contacts", allowWrites = false, dataSource = "CRM Database" }, Json);
        Assert.Contains("Gears only reads CRM Database", await refused.Content.ReadAsStringAsync());
        await Problem(refused, 403, "forbidden");

        // Pages: a data item on the database, with the names of the accounts its contacts point to.
        var pageData = $"/api/projects/{id}/environments/development/page-data";
        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync(pageData, new
        {
            definition = new { id = "i1", name = "contacts", source = "CRM Database", model = "CrmContact" },
            sort = new[] { new { field = "Email", descending = false } }, related = new[] { "AccountId" }, skip = 0, take = 25
        }, Json));
        Assert.Equal(["ann@acme.test", "bob@birch.test", "cy@solo.test"], Column(rows, "Email"));
        Assert.Equal(3, rows.GetProperty("total").GetInt64());
        var accounts = rows.GetProperty("related").GetProperty("AccountId");
        Assert.Equal(("Acme Ltd", "Birch Co"), (accounts.GetProperty("1").GetString(), accounts.GetProperty("2").GetString()));
        var pageSchema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/page-builder/data"));
        var crmSource = pageSchema.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "CRM Database");
        var accountField = crmSource.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "CrmContact")
            .GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "AccountId");
        Assert.Equal(("CrmAccount", "FullName"), (accountField.GetProperty("relation").GetProperty("target").GetString(), accountField.GetProperty("relation").GetProperty("display").GetString()));
        // Its foreign key's relation is a has-one a Model item can include: each contact's account, whole, by its key.
        var include = crmSource.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "CrmContact")
            .GetProperty("related").EnumerateArray().Single();
        Assert.Equal(("CrmAccount", "AccountId", false), (include.GetProperty("target").GetString(), include.GetProperty("key").GetString(), include.GetProperty("many").GetBoolean()));
        var withAccounts = await Ok<JsonElement>(await owner.PostAsJsonAsync(pageData, new
        {
            definition = new { id = "i1", name = "contacts", source = "CRM Database", model = "CrmContact", include = new[] { include.GetProperty("name").GetString() } },
            skip = 0, take = 25
        }, Json));
        var included = withAccounts.GetProperty("included").GetProperty(include.GetProperty("name").GetString()!).GetProperty("values");
        Assert.Equal(["1", "2"], included.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("Birch Co", included.GetProperty("2").GetProperty("FullName").GetString());
        // From the account: its contacts, the other side of that foreign key, named by the table and key that point here
        // (as the Project Database's are). A child item of an account's Record item reads them, by the account's key (sent as $parent).
        var accountRelated = crmSource.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "CrmAccount")
            .GetProperty("related").EnumerateArray().Select(i => $"{i.GetProperty("name").GetString()}:{i.GetProperty("target").GetString()}:{i.GetProperty("many").GetBoolean()}");
        Assert.Equal(["CrmContact.Account:CrmContact:True"], accountRelated);
        async Task<List<string?>> ContactsOfAsync(string account) => Column(await Ok<JsonElement>(await owner.PostAsJsonAsync(pageData, new
        {
            definition = new { id = "i3", name = "contacts", source = "CRM Database", model = "CrmContact", parent = "i2", relation = "CrmContact.Account" },
            parentDefinition = new { id = "i2", name = "account", kind = "record", source = "CRM Database", model = "CrmAccount", recordId = "{{ page.params.id }}" },
            values = new Dictionary<string, object> { ["$parent"] = account }, skip = 0, take = 25
        }, Json)), "Email");
        Assert.Equal(["ann@acme.test"], await ContactsOfAsync("1"));
        Assert.Equal(["bob@birch.test"], await ContactsOfAsync("2"));

        // Step 6: the app's API answers it through its generated code, on the Vault's connection
        // string. Its own pages read it (keys only once it's included); a read-only connection isn't written.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        // Its address is /apps/{environment}/{stub}/, the stub the project's name in kebab case.
        var hosted = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"));
        Assert.Equal(("/apps/development/crm-link/", "crm-link"), (hosted.GetProperty("address").GetString(), hosted.GetProperty("stub").GetString()));
        Assert.Equal(2, (await Ok<JsonElement>(await owner.GetAsync("/apps/development/crm-link/api/crm-database/crm-contact?take=2"))).GetArrayLength());
        // One from before stubs, /apps/{project id}/{environment}/, is sent there, keeping the method (308).
        var redirected = await owner.GetAsync($"/apps/{id}/development/api/crm-database/crm-contact?take=2");
        Assert.Equal(System.Net.HttpStatusCode.OK, redirected.StatusCode);
        Assert.Equal("/apps/development/crm-link/api/crm-database/crm-contact", redirected.RequestMessage!.RequestUri!.AbsolutePath);
        // Owners rename it; a name that isn't one is refused.
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/app-stub", new { stub = "CRM Link" }, Json), 400, "validation");
        var renamed = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/app-stub", new { stub = "crm" }, Json));
        Assert.Equal(("crm", false, "crm-link"), (renamed.GetProperty("stub").GetString(), renamed.GetProperty("isDefault").GetBoolean(), renamed.GetProperty("default").GetString()));
        Assert.Equal(2, (await Ok<JsonElement>(await owner.GetAsync("/apps/development/crm/api/crm-database/crm-contact?take=2"))).GetArrayLength());
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await owner.GetAsync("/apps/development/crm-link/api/crm-database/crm-contact")).StatusCode);
        await Problem(await editor.PutAsJsonAsync($"/api/projects/{id}/app-stub", new { stub = "mine" }, Json), 403, "forbidden");
        // Development's releases: each model save brought its database to a commit.
        var releases = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/releases"));
        var numbers = releases.EnumerateArray().Select(r => r.GetProperty("number").GetInt32()).ToList();
        Assert.Equal(Enumerable.Range(1, numbers.Count).Reverse(), numbers);
        Assert.True(numbers.Count >= 2);
        Assert.False(string.IsNullOrEmpty(releases[0].GetProperty("by").GetString()));
        Assert.False(string.IsNullOrEmpty(releases[numbers.Count - 1].GetProperty("what").GetString()));
        var contacts = $"/apps/{id}/development/api/crm-database/crm-contact";
        Assert.Equal(2, (await Ok<JsonElement>(await owner.GetAsync($"{contacts}?take=2"))).GetArrayLength());
        var queried = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{contacts}/query", new { filter = Has("Email", "birch"), take = 10 }, Json));
        var bob = queried.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(("bob@birch.test", 11, 2), (bob.GetProperty("email").GetString(), bob.GetProperty("contactId").GetInt32(), bob.GetProperty("accountId").GetInt32()));
        // The record's key is its own column: fetched by it, its id that key as text (as routes
        // take it), and no Version or TimeStamp of Gears'.
        var fetched = await Ok<JsonElement>(await owner.GetAsync($"{contacts}/10"));
        Assert.Equal(("ann@acme.test", "10"), (fetched.GetProperty("email").GetString(), fetched.GetProperty("id").GetString()));
        Assert.False(fetched.TryGetProperty("version", out _) || fetched.TryGetProperty("timeStamp", out _));
        await Problem(await owner.PostAsJsonAsync(contacts, new { email = "dee@new.test" }, Json), 403, "forbidden");
        await Problem(await owner.DeleteAsync($"{contacts}/10"), 403, "forbidden");

        // 6b: forms and Editable tables save a read-write database's records, not a read-only one's.
        var pages = $"/api/projects/{id}/pages";
        object Page(object[] columns) => new
        {
            page = new
            {
                name = "Contacts",
                data = new[] { new { id = "d-contacts", name = "contacts", source = "CRM Database", model = "CrmContact" } },
                components = new object[]
                {
                    new { id = "t", type = "editableTable", name = "contactTable", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { data = new { item = "contacts", pageSize = 25 }, columns } }
                }
            }
        };
        var refusedPage = await owner.PutAsJsonAsync($"{pages}/Contacts", Page([new { field = "Email", editable = true }]), Json);
        Assert.Contains("a database on a read-only connection", await refusedPage.Content.ReadAsStringAsync());
        await Problem(refusedPage, 400, "validation");

        // Read and write: the Builder changes the connection, and (6c) gives two of its columns
        // Converters for the values written to them; the app restarts on the new code.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/converters", new
        {
            converters = new object[]
            {
                new { name = "Contact email", output = "String", casing = "LowerCase" },
                new { name = "Hash number", output = "Long", replace = new[] { new { find = "#" } } }
            }
        }, Json));
        // Saving Converters commits without restarting the running app (Project-Build-Plan step 2);
        // the model save below builds, and restarts it on the head.
        var current = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var draft = System.Text.Json.Nodes.JsonNode.Parse(current.GetProperty("document").GetRawText())!;
        draft["dataSources"]![0]!["database"]!["readOnly"] = false;
        var contactProperties = draft["models"]!.AsArray().Single(m => (string?)m!["name"] == "CrmContact")!["properties"]!.AsArray();
        contactProperties.Single(p => (string?)p!["name"] == "Email")!["conversions"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["converter"] = "Contact email" });
        contactProperties.Single(p => (string?)p!["name"] == "AccountId")!["conversions"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["converter"] = "Hash number" });
        await SaveModelAsync(owner, id, JsonDocument.Parse(draft.ToJsonString()).RootElement);
        Assert.DoesNotContain("[ReadOnlyAccess]", await File.ReadAllTextAsync(Path.Combine(generated, "CRMDatabaseDb.g.cs")));
        Assert.Contains("[JsonConverter(typeof(CrmContactEmailJson))]", await File.ReadAllTextAsync(Path.Combine(generated, "CrmContact.g.cs")));
        Assert.Contains("public static readonly GearsConverter HashNumber", await File.ReadAllTextAsync(Path.Combine(generated, "GearsConversions.g.cs")));
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await WaitForAsync(async () =>
        {
            var hosted = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"));
            return hosted.GetProperty("status").GetString() == "Running" && hosted.GetProperty("commit").GetString() == head;
        });
        // The page saves now, editing its columns but not the key the database makes.
        var generatedKey = await owner.PutAsJsonAsync($"{pages}/Contacts", Page([new { field = "ContactId", editable = true }]), Json);
        Assert.Contains("which the database makes", await generatedKey.Content.ReadAsStringAsync());
        await Problem(generatedKey, 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Contacts", Page([new { field = "Email", editable = true }, new { field = "AccountId", editable = true }]), Json));
        // Its rows carry their Id, the key as the app's routes take it, and the runtime lists the
        // model at its route in the app, where the table saves.
        var keyed = await Ok<JsonElement>(await owner.PostAsJsonAsync(pageData, new
        {
            definition = new { id = "i1", name = "contacts", source = "CRM Database", model = "CrmContact", sort = new { field = "Email", descending = false } }, skip = 0, take = 25
        }, Json));
        Assert.Equal(["10", "11", "12"], Column(keyed, "Id"));
        var runtime = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        var runtimeContact = runtime.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "CrmContact");
        var route = runtimeContact.GetProperty("route").GetString();
        Assert.Equal("api/crm-database/crm-contact", route);
        // What an Editable table's save sends: the records read again by their ids, then updated whole.
        var many = await Ok<JsonElement>(await owner.GetAsync($"/apps/{id}/development/{route}?id=10&id=11"));
        var edited = System.Text.Json.Nodes.JsonNode.Parse(many.GetRawText())!.AsArray();
        edited[0]!["email"] = "ann@acme.example";
        Assert.Equal(2, (await Ok<JsonElement>(await owner.PutAsJsonAsync($"/apps/{id}/development/{route}", edited, Json))).GetArrayLength());
        Assert.Equal("ann@acme.example", (await Ok<JsonElement>(await owner.GetAsync($"{contacts}/10"))).GetProperty("email").GetString());

        // A new contact gets the database's key; it's changed and deleted by that key. Its values
        // go through their Converters (6c): the email lower-cased and trimmed, the account read from "#1".
        var unread = await owner.PostAsJsonAsync(contacts, new { email = "x@new.test", accountId = "one" }, Json);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, unread.StatusCode);
        Assert.Contains("Hash number", await unread.Content.ReadAsStringAsync());
        var added = await owner.PostAsJsonAsync(contacts, new { email = "  DEE@New.Test ", accountId = "#1" }, Json);
        Assert.True(added.StatusCode == System.Net.HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        var dee = await added.Content.ReadFromJsonAsync<JsonElement>(Json);
        var deeId = dee.GetProperty("contactId").GetInt32();
        Assert.Equal(("dee@new.test", 1), (dee.GetProperty("email").GetString(), dee.GetProperty("accountId").GetInt32()));
        Assert.True(deeId > 12);
        Assert.EndsWith($"/crm-contact/{deeId}", added.Headers.Location!.ToString());
        var changed = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{contacts}/{deeId}", new { email = "dee@acme.test", accountId = 1 }, Json));
        Assert.Equal(deeId, changed.GetProperty("contactId").GetInt32());
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{contacts}/{deeId}", new { contactId = 10, email = "x@x.test" }, Json)).StatusCode);
        using (var look = new SqliteConnection(connection))
        {
            look.Open();
            using var command = look.CreateCommand();
            command.CommandText = $"SELECT email FROM crm_contacts WHERE contact_id = {deeId}";
            Assert.Equal("dee@acme.test", command.ExecuteScalar());
        }
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await owner.DeleteAsync($"{contacts}/{deeId}")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await owner.GetAsync($"{contacts}/{deeId}")).StatusCode);
        // A text key the application gives.
        var regions = $"/apps/{id}/development/api/crm-database/crm-region";
        Assert.Equal(System.Net.HttpStatusCode.Created, (await owner.PostAsJsonAsync(regions, new { code = "NZ", name = "New Zealand" }, Json)).StatusCode);
        Assert.Equal("New Zealand", (await Ok<JsonElement>(await owner.GetAsync($"{regions}/NZ"))).GetProperty("name").GetString());
        // Keys reach it once the API Builder includes it and turns writes on, which a read-write connection allows.
        var endpoints = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/api-builder"));
        var region = endpoints.GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("model").GetString() == "CrmRegion");
        Assert.Equal(("Database", true, false, false), (region.GetProperty("kind").GetString(), region.GetProperty("writable").GetBoolean(),
            region.GetProperty("include").GetBoolean(), region.GetProperty("create").GetBoolean()));

        // A secret's name is checked on save.
        var bad = new { source.name, source.kind, database = new { provider = "SqlLite", readOnly = false, secret = "1 bad" } };
        baseCommit = document.GetProperty("baseCommit").GetString();
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document = new { baseCommit, models = new[] { note }, dataSources = new[] { bad } }, confirmed = true }, Json), 400, "invalid_model");

        using (var own = new SqliteConnection(connection))
            SqliteConnection.ClearPool(own);
    }
}
