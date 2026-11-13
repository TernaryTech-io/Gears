using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Adding a Database Data Source end to end on SQLite (Gears-Plan.md, Database Data Sources,
/// step 2): the wizard's connection test, typed or from the Vault; the connection string kept in
/// the environment's Vault; and the data source saved with its provider, access and secret's
/// name, never the connection string. Real builds; needs the local package feed.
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
                + "CREATE TABLE crm_contacts (contact_id INTEGER PRIMARY KEY, account_id INTEGER NULL REFERENCES crm_accounts (account_id), email VARCHAR(200) NOT NULL)";
            command.ExecuteNonQuery();
        }
        var test = $"/api/projects/{id}/environments/development/data-sources/test-connection";

        // The wizard's test, of the string typed: Builders only.
        var tested = await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", connectionString = connection }, Json));
        Assert.False(string.IsNullOrEmpty(tested.GetProperty("serverVersion").GetString()));
        await Problem(await editor.PostAsJsonAsync(test, new { provider = "SqlLite", connectionString = connection }, Json), 403, "forbidden");
        // A missing file fails rather than being made; MongoDB isn't connected to yet.
        var missing = Path.Combine(app.DataPath, "missing.db");
        await Problem(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", connectionString = $"Data Source={missing}" }, Json), 400, "validation");
        Assert.False(File.Exists(missing));
        await Problem(await owner.PostAsJsonAsync(test, new { provider = "MongoDb", connectionString = "mongodb://localhost/crm" }, Json), 400, "validation");
        // From the Vault: before the secret has a value, then after.
        await Problem(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json), 404, "not_found");
        var vault = $"/api/projects/{id}/environments/development/vault";
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{vault}/CrmDatabase.ConnectionString", new { description = "The CRM", value = connection }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json));

        // Its tables, read live with the Vault's connection string; then models for two of them (Builders).
        var schema = $"/api/projects/{id}/environments/development/data-sources/schema";
        var listed = await Ok<JsonElement>(await owner.PostAsJsonAsync(schema, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json));
        Assert.Equal(["crm_accounts", "crm_contacts"], listed.EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        await Problem(await editor.PostAsJsonAsync(schema, new { provider = "SqlLite", secret = "CrmDatabase.ConnectionString" }, Json), 403, "forbidden");
        var parsed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{schema}/models", new
        {
            provider = "SqlLite", secret = "CrmDatabase.ConnectionString", tables = new[] { new { name = "crm_accounts" }, new { name = "crm_contacts" } }, taken = new[] { "Note" }
        }, Json));
        var tableModels = parsed.GetProperty("models").EnumerateArray().Select(m => System.Text.Json.Nodes.JsonNode.Parse(m.GetRawText())!).ToList();
        Assert.Equal(["CrmAccount", "CrmContact"], tableModels.Select(m => (string?)m["name"]));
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
        // The Project Database's code doesn't have them: theirs comes with the generated code (step 6).
        Assert.DoesNotContain("class CrmContact", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/code"))).GetRawText());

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

        // A secret's name is checked on save.
        var bad = new { source.name, source.kind, database = new { provider = "SqlLite", readOnly = false, secret = "1 bad" } };
        baseCommit = document.GetProperty("baseCommit").GetString();
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document = new { baseCommit, models = new[] { note }, dataSources = new[] { bad } }, confirmed = true }, Json), 400, "invalid_model");

        using (var own = new SqliteConnection(connection))
            SqliteConnection.ClearPool(own);
    }
}
