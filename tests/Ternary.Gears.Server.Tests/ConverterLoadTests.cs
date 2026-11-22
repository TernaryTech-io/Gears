using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Converters step 4: an External Data Source's file read through its properties' Converters. A CSV
/// with European numbers and dates in odd forms, read by a builder's load (with the draft's
/// Converters) and through the API's external route (with the saved ones), which reads again when a
/// Converter changes. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class ConverterLoadTests
{
    private const string Csv = "Name;Total;Delivered\n"
        + "Ada Lovelace;1.234,50 €;Delivered 31.12.2026 23:59 sharp\n"
        + "Alan Turing;-12,5;2026-01-02T03:04:05\n"
        + "Grace Hopper;n/a;soon\n";

    [Fact]
    public async Task A_files_values_go_through_their_properties_converters()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        var source = new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" };
        object Customer(object? total = null, object? delivered = null) => new
        {
            name = "Customer", source = "Customer List",
            properties = new object[]
            {
                new { name = "Name", type = "String", maxLength = 255, column = 0 },
                new { name = "Total", type = "Decimal", column = 1, conversions = total },
                new { name = "Delivered", type = "DateTime", column = 2, conversions = delivered }
            }
        };
        await SaveModelAsync(owner, id, new { dataSources = new[] { source }, models = new[] { Customer() } });

        // Read plainly, the European values don't convert.
        var customers = $"/apps/{id}/development/api/customer-list/customer";
        var plain = (await Ok<JsonElement>(await owner.GetAsync(customers))).EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, plain[0].GetProperty("total").ValueKind);

        var converters = new object[]
        {
            new
            {
                name = "EU Money", output = "Decimal", culture = "de-DE", replace = new[] { new { find = "€" } },
                numberStyles = new[] { "AllowLeadingWhite", "AllowTrailingWhite", "AllowLeadingSign", "AllowThousands", "AllowDecimalPoint" }
            },
            new { name = "Delivery stamp", output = "DateTime", datePattern = "dd.MM.yyyy HH:mm" },
            new { name = "ISO stamp", output = "DateTime", dateFormats = new[] { "yyyy-MM-ddTHH:mm:ss" } }
        };
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/converters", new { converters }, Json));
        object[] total = [new { converter = "EU Money" }];
        // ISO stamp is the source's own, so it's tried first.
        object[] delivered = [new { converter = "Delivery stamp" }, new { converter = "ISO stamp", source = "Customer List" }];

        // A builder's load uses the draft's Converters.
        var loads = $"/api/projects/{id}/environments/development/data-source-loads";
        var load = (await Ok<JsonElement>(await owner.PostAsJsonAsync(loads, new { source, models = new[] { Customer(total, delivered) } }, Json))).EnumerateArray().Single();
        var properties = load.GetProperty("properties").EnumerateArray().ToList();
        Assert.Equal(["ISO stamp", "Delivery stamp"], properties[2].GetProperty("converters").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(2, load.GetProperty("problemCount").GetInt32());
        var problems = load.GetProperty("problems").EnumerateArray().ToList();
        Assert.Equal(("Total", "n/a"), (problems[0].GetProperty("property").GetString(), problems[0].GetProperty("value").GetString()));
        Assert.StartsWith("EU Money couldn't read it:", problems[0].GetProperty("message").GetString());
        Assert.StartsWith("None of its Converters could read it. ISO stamp:", problems[1].GetProperty("message").GetString());
        var rows = (await Ok<JsonElement>(await owner.GetAsync($"{loads}/{Uri.EscapeDataString("Customer List")}/rows"))).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(1234.50m, rows[0][1].GetDecimal());
        Assert.Equal(-12.5m, rows[1][1].GetDecimal());
        Assert.StartsWith("2026-12-31T23:59:00", rows[0][2].GetString());
        Assert.StartsWith("2026-01-02T03:04:05", rows[1][2].GetString());
        Assert.Equal(JsonValueKind.Null, rows[2][2].ValueKind);

        // Saved with the model, the API's external route reads with them: the load is read again.
        var document = JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!;
        var saved = document["models"]!.AsArray().Single(m => m!["name"]!.GetValue<string>() == "Customer")!["properties"]!.AsArray();
        saved.Single(p => p!["name"]!.GetValue<string>() == "Total")!["conversions"] = JsonSerializer.SerializeToNode(total, Json);
        saved.Single(p => p!["name"]!.GetValue<string>() == "Delivered")!["conversions"] = JsonSerializer.SerializeToNode(delivered, Json);
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = true }, Json)));
        var read = (await Ok<JsonElement>(await owner.GetAsync(customers))).EnumerateArray().ToList();
        Assert.Equal(1234.50m, read[0].GetProperty("total").GetDecimal());
        Assert.StartsWith("2026-12-31T23:59:00", read[0].GetProperty("delivered").GetString());
        Assert.Equal(JsonValueKind.Null, read[2].GetProperty("total").ValueKind);

        // A changed Converter is read with at once: without removing €, Ada's total no longer reads.
        var state = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/converters"));
        var edited = JsonNode.Parse(state.GetProperty("converters").GetRawText())!.AsArray();
        foreach (var c in edited)
            c!["originalName"] = c["name"]!.GetValue<string>();
        edited.Single(c => c!["name"]!.GetValue<string>() == "EU Money")!["replace"] = new JsonArray();
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/converters", new { converters = edited }, Json));
        read = [.. (await Ok<JsonElement>(await owner.GetAsync(customers))).EnumerateArray()];
        Assert.Equal(JsonValueKind.Null, read[0].GetProperty("total").ValueKind);
        Assert.Equal(-12.5m, read[1].GetProperty("total").GetDecimal());
    }
}
