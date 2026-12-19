using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU11 step 3: a form people who only view may submit. They create its
/// model's records, on a page they may open, and upload into its file inputs; nothing else. The
/// app isn't started: a call the proxy lets through gets 503. Needs the local package feed, for
/// the model save's build.
/// </summary>
[Trait("Category", "Integration")]
public class AppSubmitTests
{
    private static object Form(string id, bool viewers) => new
    {
        id, type = "form", name = $"form{id}", layout = new { x = 0, y = 0, w = 12, h = 40 },
        props = new { data = new { item = "ticket" }, mode = "create", viewersCanSubmit = viewers },
        slots = new Dictionary<string, object[]>
        {
            ["body"] =
            [
                new { id = $"{id}-subject", type = "textInput", name = $"subject{id}", layout = new { x = 0, y = 0, w = 6, h = 8 }, props = new { field = "Subject" } },
                new { id = $"{id}-scan", type = "fileInput", name = $"scan{id}", layout = new { x = 6, y = 0, w = 6, h = 8 }, props = new { field = "Scan" } }
            ]
        }
    };

    private static object Page(string name) => new
    {
        page = new
        {
            name,
            data = new[] { new { id = "d-ticket", name = "ticket", kind = "record", model = "Ticket" } },
            components = new[] { Form("open", true), Form("shut", false) }
        }
    };

    private static async Task Says(HttpResponseMessage response, int status, string error, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Contains(says, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFormViewersCanSubmit_CreatesItsModelsRecords_AndTakesItsFileInputsUploads()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Community);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Help desk", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Ticket", properties = new object[] { new { name = "Subject", type = "String", maxLength = 200 }, new { name = "Internal", type = "String", maxLength = 200 },
                    new { name = "Scan", type = "String", nullable = true, file = true } } },
                new { name = "Note", properties = new object[] { new { name = "Text", type = "String", maxLength = 200 } } }
            }
        });
        foreach (var name in new[] { "Contact", "Inside" })
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/{name}", Page(name), Json));
        await GroupAsync(owner, "Staff");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/app-builder/navigation",
            new { signedIn = new[] { "Contact" }, access = new Dictionary<string, string[]> { ["Inside"] = ["Staff"] } }, Json));

        var cy = await MemberAsync(app, owner, null, "cy@example.com", null);
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var tickets = $"/apps/{id}/development/api/help-desk/ticket";
        async Task<HttpResponseMessage> Create(HttpClient client, string url, string? form, HttpMethod? method = null)
        {
            var request = new HttpRequestMessage(method ?? HttpMethod.Post, url) { Content = JsonContent.Create(new { subject = "Help", internal_ = "x" }) };
            if (form is not null)
                request.Headers.Add("X-Gears-Form", form);
            return await client.SendAsync(request);
        }

        // Anyone signed in, on the page open to everyone, with the form that lets them: on to the app.
        await Problem(await Create(cy, tickets, null), 404, "not_found");
        await Says(await Create(cy, tickets, "page=Contact&component=open"), 503, "unavailable", "isn't running");
        // Not the form that doesn't, nor on a page they can't open, nor another model, nor anything but a create.
        await Says(await Create(cy, tickets, "page=Contact&component=shut"), 403, "forbidden", "Editors and up only");
        await Problem(await Create(cy, tickets, "page=Inside&component=open"), 404, "not_found");
        await Problem(await Create(cy, tickets, "page=Contact&component=nope"), 404, "not_found");
        await Says(await Create(cy, $"/apps/{id}/development/api/help-desk/note", "page=Contact&component=open"), 403, "forbidden", "creates Ticket records");
        await Says(await Create(cy, $"{tickets}/1", "page=Contact&component=open", HttpMethod.Put), 403, "forbidden", "creates a record");
        // A project Viewer likewise: refused without the form, on with it, on a page they open.
        await Problem(await Create(viewer, tickets, null), 403, "forbidden");
        await Says(await Create(viewer, tickets, "page=Contact&component=open"), 503, "unavailable", "isn't running");
        await Problem(await Create(viewer, tickets, "page=Inside&component=open"), 404, "not_found");

        // Its file inputs' uploads: tagged as the input is, nowhere else.
        var files = $"/api/projects/{id}/environments/development/files";
        HttpContent Pdf() => new ByteArrayContent("%PDF-1.4 a scan"u8.ToArray());
        var stored = await Ok<JsonElement>(await cy.PostAsync($"{files}?fileName=scan.pdf&tags=Scan&page=Contact&component=open", Pdf()));
        Assert.Equal("scan.pdf", stored.GetProperty("fileName").GetString());
        await Says(await cy.PostAsync($"{files}?fileName=scan.pdf&tags=Other&page=Contact&component=open", Pdf()), 403, "forbidden", "no such file input");
        await Says(await cy.PostAsync($"{files}?fileName=scan.pdf&tags=Scan&page=Contact&component=open&folder=x", Pdf()), 403, "forbidden", "no such file input");
        await Says(await cy.PostAsync($"{files}?fileName=scan.pdf&tags=Scan&page=Contact&component=shut", Pdf()), 403, "forbidden", "Editors and up only");
        await Problem(await cy.PostAsync($"{files}?fileName=scan.pdf&tags=Scan", Pdf()), 404, "not_found");
        await Problem(await viewer.PostAsync($"{files}?fileName=scan.pdf&tags=Scan", Pdf()), 403, "forbidden");
        await Ok<JsonElement>(await viewer.PostAsync($"{files}?fileName=scan.pdf&tags=Scan&page=Contact&component=open", Pdf()));
        // Uploaded, it isn't theirs to read: anyone signed in sees no files.
        await Problem(await cy.GetAsync($"{files}/{stored.GetProperty("id").GetString()}/content"), 404, "not_found");
    }
}
