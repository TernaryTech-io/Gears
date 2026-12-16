using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Sharing;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Project-Export-Plan step 6: the install's NuGet feeds (nuget.org until others are set, a
/// private one's password protected), fetching a node package by id from a folder feed or a v3
/// feed, and the project's record of where each package came from.
/// </summary>
public class PackageFeedsTests
{
    private static byte[] Nupkg(string id = "Acme.Nodes", string version = "1.2.0")
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), Encoding.UTF8);
                writer.Write(text);
            }
            Add($"{id}.nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata><id>{id}</id><version>{version}</version><dependencies><group targetFramework="net10.0"><dependency id="Ternary.Gears.Core" version="1.0.0-dev.1" /></group></dependencies></metadata>
                </package>
                """);
            Add($"lib/net10.0/{id}.dll", "assembly");
        }
        return stream.ToArray();
    }

    /// <summary>A v3 feed in memory: its index, each package's versions, and the packages; with the requests' Authorization headers.</summary>
    private sealed class FakeFeed(Dictionary<string, byte[]> packages) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string?> Auth { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Auth.Add(request.Headers.Authorization?.ToString());
            var path = request.RequestUri!.AbsolutePath;
            HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
            if (path == "/v3/index.json")
                return Task.FromResult(Json(new Dictionary<string, object> { ["resources"] = new[] { new Dictionary<string, string> { ["@id"] = "https://feed.example/flat", ["@type"] = "PackageBaseAddress/3.0.0" } } }));
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts is ["flat", var id, "index.json"])
            {
                var versions = packages.Keys.Where(k => k.StartsWith(id + "/", StringComparison.Ordinal)).Select(k => k[(id.Length + 1)..]).ToArray();
                return Task.FromResult(versions.Length == 0 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(new { versions }));
            }
            if (parts is ["flat", var pid, var version, _] && packages.TryGetValue($"{pid}/{version}", out var bytes))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static PackageFeeds Feeds(GearsHost host, IHttpClientFactory? http = null)
        => new(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(),
            http ?? host.Services.GetRequiredService<IHttpClientFactory>());

    [Fact]
    public void Feeds_are_nuget_org_until_others_are_kept_and_a_password_never_comes_back()
    {
        using var host = new GearsHost();
        var feeds = Feeds(host);
        Assert.Equal([new PackageFeedView("nuget.org", "https://api.nuget.org/v3/index.json", null, false)], feeds.List());

        feeds.Save([new("Ours", "https://feed.example/v3/index.json", "ci", "token-1"), new("nuget.org", "https://api.nuget.org/v3/index.json", null, null)]);
        Assert.Equal(["Ours", "nuget.org"], feeds.List().Select(f => f.Name));
        Assert.True(feeds.List()[0].HasPassword);
        var stored = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsPackageFeed>(q => q.ToList()).Single(f => f.Name == "Ours");
        Assert.NotEqual("token-1", stored.Password);

        // Saved again without one, the password stays; cleared, it goes.
        feeds.Save([new("Ours", "https://feed.example/v3/index.json", "ci", null)]);
        Assert.True(feeds.List().Single().HasPassword);
        feeds.Save([new("Ours", "https://feed.example/v3/index.json", "ci", null, ClearPassword: true)]);
        Assert.False(feeds.List().Single().HasPassword);

        Assert.Contains("Two feeds are named", Assert.Throws<GearsException>(() => feeds.Save([new("A", "C:\\feed", null, null), new("a", "C:\\feed", null, null)])).Message);
        Assert.Contains("source must be", Assert.Throws<GearsException>(() => feeds.Save([new("A", "ftp://x", null, null)])).Message);
        Assert.Contains("at least one", Assert.Throws<GearsException>(() => feeds.Save([])).Message);
    }

    [Fact]
    public async Task A_package_comes_from_a_folder_feed_newest_stable_unless_a_version_is_given()
    {
        using var host = new GearsHost();
        var folder = Directory.CreateTempSubdirectory("gears-feed-").FullName;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "Acme.Nodes.1.2.0.nupkg"), Nupkg(version: "1.2.0"));
            Directory.CreateDirectory(Path.Combine(folder, "acme.nodes", "1.10.0"));
            await File.WriteAllBytesAsync(Path.Combine(folder, "acme.nodes", "1.10.0", "acme.nodes.1.10.0.nupkg"), Nupkg(version: "1.10.0"));
            await File.WriteAllBytesAsync(Path.Combine(folder, "Acme.Nodes.2.0.0-beta.nupkg"), Nupkg(version: "2.0.0-beta"));
            var feeds = Feeds(host);
            feeds.Save([new("Local", folder, null, null)]);

            var newest = await feeds.FetchAsync("acme.nodes", null, null, "Shop");
            Assert.Equal(("Acme.Nodes", "1.10.0", "Local"), (newest.Package.Id, newest.Package.Version, newest.Feed));
            Assert.Equal("1.2.0", (await feeds.FetchAsync("Acme.Nodes", "1.2.0", "Local", "Shop")).Package.Version);

            var missing = await Assert.ThrowsAsync<GearsException>(() => feeds.FetchAsync("Acme.Other", null, null, "Shop"));
            Assert.Equal((GearsError.NotFound, "Acme.Other isn't on Local."), (missing.Error, missing.Message));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_package_comes_from_a_v3_feed_signed_in_to_a_private_one_first()
    {
        using var host = new GearsHost();
        var fake = new FakeFeed(new() { ["acme.nodes/1.2.0"] = Nupkg(version: "1.2.0"), ["acme.nodes/1.3.0"] = Nupkg(version: "1.3.0") });
        var feeds = Feeds(host, fake);
        feeds.Save([new("Ours", "https://feed.example/v3/index.json", "ci", "token-1")]);

        var fetched = await feeds.FetchAsync("Acme.Nodes", null, "Ours", "Shop");

        Assert.Equal(("1.3.0", "Ours"), (fetched.Package.Version, fetched.Feed));
        Assert.All(fake.Auth, a => Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ci:token-1")), a));
        Assert.Equal(GearsError.NotFound, (await Assert.ThrowsAsync<GearsException>(() => feeds.FetchAsync("Acme.Nodes", "9.0.0", null, "Shop"))).Error);
    }

    [Fact]
    public void A_fetched_package_is_kept_with_its_record_of_where_it_came_from()
    {
        var root = Directory.CreateTempSubdirectory("gears-repo-").FullName;
        try
        {
            var bytes = Nupkg();
            NodePackageSources.Write(root, new FetchedPackage(bytes, NodePackageFile.Read(bytes, "Shop"), "Ours"));
            NodePackageSources.Write(root, new FetchedPackage(bytes, NodePackageFile.Read(bytes, "Shop"), "nuget.org"));

            Assert.True(File.Exists(Path.Combine(root, ".gears", "nodes", "Acme.Nodes.1.2.0.nupkg")));
            var record = NodePackageSources.Parse(File.ReadAllBytes(Path.Combine(root, ".gears", "nodes", "packages.json")));
            Assert.Equal([new NodePackageSource("Acme.Nodes", "1.2.0", "nuget.org")], record.Packages);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(new[] { "1.2.0", "1.10.0", "1.9.9" }, "1.10.0")]
    [InlineData(new[] { "1.0.0", "2.0.0-beta" }, "1.0.0")]
    [InlineData(new[] { "2.0.0-alpha", "2.0.0-beta" }, "2.0.0-beta")]
    [InlineData(new string[0], null)]
    public void The_newest_is_the_newest_stable(string[] versions, string? newest)
        => Assert.Equal(newest, PackageFeeds.Newest(versions));
}
