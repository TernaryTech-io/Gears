using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Files kept with the pages, and File Storage files found by name, as pages show them:
/// - a Builder saves images and PDFs (known by their content, renamed to match it), replaces and
///   deletes them; empty, oversized, unknown and unsafe (scripted SVG) files are refused;
/// - Viewers list and read them but can't change them; they're served as their type, never
///   sniffed, an SVG sandboxed;
/// - another environment reads them at the commit it runs: none before it's promoted, then the
///   promoted ones;
/// - File Storage's newest file by a name, not a deleted one, shown in place (an image) or
///   downloaded (anything else).
/// Real builds; needs the local package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class PageFileTests
{
    [Fact]
    public async Task Page_files_are_kept_with_the_pages_and_promoted()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Brochure", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");
        var files = $"/api/projects/{id}/page-files";

        // Before the first model save there's no repository to keep them in.
        await Problem(await owner.PutAsync($"{files}/logo.png", Bytes(Png)), 409, "conflict");
        await SaveModelAsync(owner, id, new
        {
            models = new object[] { new { name = "Note", relations = Array.Empty<object>(), properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } }
        });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // Images and PDFs, known by their content: a JPEG named .png is kept as .jpg; names are cleaned.
        var saved = await Ok<JsonElement>(await owner.PutAsync($"{files}/Team%20photo.png", Bytes(Jpeg)));
        Assert.Equal(("Team photo.jpg", "image/jpeg"), (saved.GetProperty("name").GetString(), saved.GetProperty("contentType").GetString()));
        await Ok<JsonElement>(await owner.PutAsync($"{files}/hero.png", Bytes(Png)));
        await Ok<JsonElement>(await owner.PutAsync($"{files}/spinner.gif", Bytes(Encoding.ASCII.GetBytes("GIF89a\x01\0\x01\0"))));
        await Ok<JsonElement>(await owner.PutAsync($"{files}/Handbook.pdf", Bytes(Encoding.ASCII.GetBytes("%PDF-1.7\n%…\n"))));
        await Ok<JsonElement>(await owner.PutAsync($"{files}/mark.svg", Bytes(Encoding.UTF8.GetBytes(Svg))));
        var cleaned = await Ok<JsonElement>(await owner.PutAsync($"{files}/{Uri.EscapeDataString("Q3 <report>!.png")}", Bytes(Png)));
        Assert.Equal("Q3 -report.png", cleaned.GetProperty("name").GetString());

        // Refused: empty, not an image or PDF, a scripted SVG, too large; and by a Viewer.
        await ProblemSays(await owner.PutAsync($"{files}/empty.png", Bytes([])), "is empty");
        await ProblemSays(await owner.PutAsync($"{files}/page.html", Bytes(Encoding.UTF8.GetBytes("<html><body>Hi</body></html>"))), "PNG, JPEG, WebP, GIF and SVG");
        await ProblemSays(await owner.PutAsync($"{files}/bad.svg", Bytes(Encoding.UTF8.GetBytes(Svg.Replace("<circle", "<script>alert(1)</script><circle")))), "scripts");
        await ProblemSays(await owner.PutAsync($"{files}/bad2.svg", Bytes(Encoding.UTF8.GetBytes(Svg.Replace("<circle", "<circle onload=\"alert(1)\"")))), "event handlers");
        await ProblemSays(await owner.PutAsync($"{files}/huge.pdf", Bytes([.. "%PDF-"u8.ToArray(), .. new byte[10 * 1024 * 1024]])), "at most 10 MB");
        await Problem(await viewer.PutAsync($"{files}/viewer.png", Bytes(Png)), 403, "forbidden");

        // Listed for anyone, by name.
        var listed = (await Ok<JsonElement>(await viewer.GetAsync(files))).EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToList();
        Assert.Equal(["Handbook.pdf", "hero.png", "mark.svg", "Q3 -report.png", "spinner.gif", "Team photo.jpg"], listed);

        // Read as Development has them: their own type, never sniffed; an SVG sandboxed.
        var dev = $"/api/projects/{id}/environments/development/page-files";
        var hero = await viewer.GetAsync($"{dev}/hero.png");
        Assert.Equal(HttpStatusCode.OK, hero.StatusCode);
        Assert.Equal("image/png", hero.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", hero.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Png, await hero.Content.ReadAsByteArrayAsync());
        var mark = await viewer.GetAsync($"{dev}/mark.svg");
        Assert.Contains("sandbox", mark.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{dev}/missing.png")).StatusCode);

        // Replaced and deleted by a Builder.
        await Ok<JsonElement>(await owner.PutAsync($"{files}/hero.png", Bytes(Png2)));
        Assert.Equal(Png2, await (await viewer.GetAsync($"{dev}/hero.png")).Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{files}/spinner.gif")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{dev}/spinner.gif")).StatusCode);
        await Problem(await owner.DeleteAsync($"{files}/spinner.gif"), 404, "not_found");
        await Problem(await viewer.DeleteAsync($"{files}/hero.png"), 403, "forbidden");

        // Testing has none until it's promoted; then the promoted ones, at its commit.
        var testing = $"/api/projects/{id}/environments/testing/page-files";
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{testing}/hero.png")).StatusCode);
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/app-builder"))).GetProperty("commit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        Assert.Equal(Png2, await (await viewer.GetAsync($"{testing}/hero.png")).Content.ReadAsByteArrayAsync());
        // A change in Development stays there until it's promoted again.
        await Ok<JsonElement>(await owner.PutAsync($"{files}/hero.png", Bytes(Png)));
        Assert.Equal(Png2, await (await viewer.GetAsync($"{testing}/hero.png")).Content.ReadAsByteArrayAsync());
        Assert.Equal(Png, await (await viewer.GetAsync($"{dev}/hero.png")).Content.ReadAsByteArrayAsync());

        // File Storage by name: the newest file by that name, shown in place when it's an image, downloaded otherwise.
        var storage = $"/api/projects/{id}/environments/development/files";
        await Ok<JsonElement>(await owner.PostAsync($"{storage}?fileName=banner.png", Bytes(Png)));
        await Ok<JsonElement>(await owner.PostAsync($"{storage}?fileName=banner.png", Bytes(Png2)));
        await Ok<JsonElement>(await owner.PostAsync($"{storage}?fileName=notes.txt", Bytes(Encoding.UTF8.GetBytes("hello"))));
        var banner = await viewer.GetAsync($"{storage}/named/BANNER.png");
        Assert.Equal(HttpStatusCode.OK, banner.StatusCode);
        Assert.Equal(Png2, await banner.Content.ReadAsByteArrayAsync());
        Assert.Null(banner.Content.Headers.ContentDisposition);
        var notes = await viewer.GetAsync($"{storage}/named/notes.txt");
        Assert.Equal("attachment", notes.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{storage}/named/missing.png")).StatusCode);
    }

    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><circle cx=\"5\" cy=\"5\" r=\"4\" fill=\"#066fd1\"/></svg>";

    /// <summary>The start of a PNG and a JPEG: enough for what they are to be read.</summary>
    private static readonly byte[] Png = Header(32, 32);
    private static readonly byte[] Png2 = Header(64, 48);
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
        0xFF, 0xC0, 0, 11, 8, 0, 40, 0, 60, 1, 1, 0x11, 0, 0xFF, 0xD9];

    private static byte[] Header(int width, int height) =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
        (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width,
        (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height, 8, 6, 0, 0, 0, 0, 0, 0, 0
    ];

    private static ByteArrayContent Bytes(byte[] bytes) => new(bytes);

    /// <summary>Asserts a validation problem whose message says <paramref name="says"/>.</summary>
    private static async Task ProblemSays(HttpResponseMessage response, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400, got {(int)response.StatusCode}: {body}");
        Assert.Contains(says, body, StringComparison.Ordinal);
    }
}
