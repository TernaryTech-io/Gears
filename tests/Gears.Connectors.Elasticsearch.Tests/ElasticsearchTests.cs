using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Gears.Connectors;
using Gears.Connectors.Elasticsearch;

namespace Gears.Connectors.Elasticsearch.Tests;

/// <summary>
/// Search-Plan SR6: the Elasticsearch engine's requests, as a fake cluster sees them (sign-in, the
/// mapping's <c>flattened</c>), the Elastic Cloud id, and the Test's reading of the root.
/// </summary>
public class ElasticsearchRequestTests
{
    /// <summary>A cluster that answers from a list, as Elasticsearch does (with its product header), and keeps what it was sent.</summary>
    private sealed class FakeCluster(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        private int _next;

        public List<(HttpMethod Method, string Path, string? Body, string? Authorization)> Sent { get; } = [];

        public string? Product { get; init; } = "Elasticsearch";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Sent.Add((request.Method, request.RequestUri!.PathAndQuery, request.Content is null ? null : await request.Content.ReadAsStringAsync(token),
                request.Headers.Authorization?.ToString()));
            var (status, body) = _next < answers.Length ? answers[_next++] : (HttpStatusCode.OK, "{}");
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (Product is not null)
                response.Headers.Add("X-Elastic-Product", Product);
            return response;
        }
    }

    private static readonly IServiceProvider Services = new ServiceCollection().BuildServiceProvider();

    private static ElasticsearchEngine Engine(FakeCluster cluster, ElasticsearchCredentials? credentials = null)
        => ElasticsearchEngine.For(credentials ?? new ElasticsearchCredentials { Url = "http://localhost:9200" }, Services, cluster);

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Metadata_is_flattened_and_the_rest_is_mapped_as_OpenSearch_does()
    {
        var cluster = new FakeCluster((HttpStatusCode.NotFound, ""), (HttpStatusCode.OK, "{\"acknowledged\":true}"));
        await Engine(cluster).EnsureIndexAsync("gears-shop-development-files-1", new SearchMapping(new Dictionary<string, SearchFieldKind>
        {
            ["title"] = SearchFieldKind.Text, ["metadata"] = SearchFieldKind.Flattened, ["size"] = SearchFieldKind.Integer
        }, "v1"), TestContext.Current.CancellationToken);

        var properties = JsonNode.Parse(cluster.Sent[1].Body!)!["mappings"]!["properties"]!;
        Assert.Equal("flattened", properties["metadata"]!["type"]!.ToString());
        Assert.Equal("keyword", properties["title"]!["fields"]!["keyword"]!["type"]!.ToString());
        Assert.Equal("long", properties["size"]!["type"]!.ToString());
        Assert.Null(cluster.Sent[0].Authorization);
    }

    [Fact]
    public async Task An_API_key_is_sent_as_given_or_encoded_from_id_and_key_and_a_user_signs_in_with_basic()
    {
        var token = TestContext.Current.CancellationToken;
        var encoded = new FakeCluster();
        // Not keys: made up, built here, so they read as nothing a secret scanner knows.
        var pairText = string.Join(':', "test-key-id", "not-a-real-key");
        var encodedKey = Base64(pairText);
        await Engine(encoded, new ElasticsearchCredentials { Url = "http://localhost:9200", ApiKey = encodedKey, Username = "ignored" })
            .CountAsync("x", token);
        Assert.Equal($"ApiKey {encodedKey}", encoded.Sent.Single().Authorization);

        var pair = new FakeCluster();
        await Engine(pair, new ElasticsearchCredentials { Url = "http://localhost:9200", ApiKey = pairText }).CountAsync("x", token);
        Assert.Equal($"ApiKey {encodedKey}", pair.Sent.Single().Authorization);

        var user = new FakeCluster();
        await Engine(user, new ElasticsearchCredentials { Url = "http://localhost:9200", Username = "elastic", Password = "secret" }).CountAsync("x", token);
        Assert.Equal($"Basic {Base64("elastic:secret")}", user.Sent.Single().Authorization);
    }

    [Theory]
    [InlineData("us-central1.gcp.cloud.es.io$abc123$def456", "https://abc123.us-central1.gcp.cloud.es.io/")]
    [InlineData("eu-west-1.aws.found.io:9243$abc123$def456", "https://abc123.eu-west-1.aws.found.io:9243/")]
    [InlineData("eu-west-1.aws.found.io$abc123:9443$def456", "https://abc123.eu-west-1.aws.found.io:9443/")]
    public void A_Cloud_id_names_the_deployment(string decoded, string address)
    {
        Assert.Equal(address, ElasticsearchConnector.CloudAddress($"my-deployment:{Base64(decoded)}").ToString());
        // Without its name, and without its padding, too.
        Assert.Equal(address, ElasticsearchConnector.CloudAddress(Base64(decoded).TrimEnd('=')).ToString());
    }

    [Fact]
    public async Task A_Cloud_id_is_used_in_place_of_the_address_and_a_bad_one_or_none_is_refused()
    {
        var cluster = new FakeCluster();
        await Engine(cluster, new ElasticsearchCredentials { CloudId = $"prod:{Base64("cloud.es.io$abc$def")}", ApiKey = "k" })
            .CountAsync("x", TestContext.Current.CancellationToken);
        Assert.Equal("ApiKey k", cluster.Sent.Single().Authorization);

        Assert.Contains("Elastic Cloud id", Assert.Throws<GearsException>(() => ElasticsearchConnector.CloudAddress("prod:not base64!")).Message);
        Assert.Contains("Elastic Cloud id", Assert.Throws<GearsException>(() => ElasticsearchConnector.CloudAddress($"prod:{Base64("only-a-host")}")).Message);
        Assert.Contains("its address, or an Elastic Cloud id", Assert.Throws<GearsException>(() => Engine(new FakeCluster(), new ElasticsearchCredentials())).Message);
        Assert.Contains("plain HTTP", Assert.Throws<GearsException>(() => Engine(new FakeCluster(), new ElasticsearchCredentials { Url = "http://search.example.com:9200" })).Message);
    }

    [Fact]
    public async Task The_root_says_Elasticsearch_by_its_product_header()
    {
        var root = await Engine(new FakeCluster((HttpStatusCode.OK, """{"version":{"number":"9.6.0","build_flavor":"default"},"tagline":"You Know, for Search"}""")))
            .RootAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new SearchEngineRoot(null, new Version(9, 6, 0), "Elasticsearch", "default"), root);
        Assert.Null(ElasticsearchCredentialTest.Checked(root, "localhost"));
    }

    [Theory]
    [InlineData("opensearch", "3.10.1", null, null, "is OpenSearch 3.10.1, not Elasticsearch")]
    [InlineData(null, "9.6.0", null, "default", "not as Elasticsearch does")]
    [InlineData(null, "8.11.0", "Elasticsearch", "serverless", "Elasticsearch Serverless")]
    [InlineData(null, "8.19.27", "Elasticsearch", "default", "Gears works with 9.x")]
    public void The_Test_refuses_what_Gears_does_not_work_with(string? distribution, string version, string? product, string? flavor, string why)
    {
        var refused = ElasticsearchCredentialTest.Checked(new SearchEngineRoot(distribution, Version.Parse(version), product, flavor), "localhost");
        Assert.NotNull(refused);
        Assert.False(refused.Succeeded);
        Assert.Contains(why, refused.Message);
    }

    [Fact]
    public async Task The_Test_signs_in_and_lists_the_indexes()
    {
        var cluster = new FakeCluster((HttpStatusCode.OK, """{"version":{"number":"9.6.0","build_flavor":"default"}}"""), (HttpStatusCode.OK, "[]"));
        var credentials = new ElasticsearchCredentials { Url = "http://localhost:9200", ApiKey = "k" };
        var engine = Engine(cluster, credentials);
        var root = await engine.RootAsync(TestContext.Current.CancellationToken);
        Assert.Null(ElasticsearchCredentialTest.Checked(root, credentials.Url));
        await engine.IndexesAsync("gears", TestContext.Current.CancellationToken);
        Assert.Equal(["/", "/_cat/indices/gears*?format=json&h=index"], cluster.Sent.Select(s => s.Path));
    }

    [Fact]
    public void The_connector_ships_an_engine_kind_with_its_credential()
    {
        var registry = ConnectorRegistry.FromAssemblies(typeof(ElasticsearchConnector).Assembly);
        var kind = registry.SearchEngineKind(ElasticsearchConnector.EngineKind);
        Assert.NotNull(kind);
        Assert.Equal(("Elasticsearch", ElasticsearchConnector.Credential, ElasticsearchConnector.Key), (kind.Name, kind.Credentials, kind.Connector));
        Assert.True(registry.HasTest(ElasticsearchConnector.Credential));
        var described = ConnectorCatalog.Describe(registry).Single(c => c.Key == ElasticsearchConnector.Key);
        Assert.Equal([new SearchEngineKindInfo("Elasticsearch", "Elasticsearch", kind.Description, "elasticsearch")], described.SearchEngines);
    }
}

/// <summary>
/// Search-Plan SR6 against a real Elasticsearch cluster: set <c>GEARS_SEARCH_ELASTICSEARCH</c> to
/// its address (<c>http://localhost:9201</c>, from <c>docker/docker-compose.yaml</c>'s elasticsearch
/// profile) to run it, with <c>GEARS_SEARCH_ELASTICSEARCH_API_KEY</c> or <c>_USER</c> and
/// <c>_PASSWORD</c> when it has security. The checks are OpenSearch's
/// (<see cref="Gears.Connectors.Tests.SearchEngineClusterChecks"/>).
/// </summary>
public class ElasticsearchClusterTests
{
    private static readonly string? Address = Environment.GetEnvironmentVariable("GEARS_SEARCH_ELASTICSEARCH");

    [Fact]
    public async Task The_search_works_against_a_cluster()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(Address), "Set GEARS_SEARCH_ELASTICSEARCH to an Elasticsearch address (docker/docker-compose.yaml, profile elasticsearch) to run this.");
        var token = TestContext.Current.CancellationToken;
        var engine = ElasticsearchEngine.For(new ElasticsearchCredentials
        {
            Url = Address!, ApiKey = Environment.GetEnvironmentVariable("GEARS_SEARCH_ELASTICSEARCH_API_KEY") ?? "",
            Username = Environment.GetEnvironmentVariable("GEARS_SEARCH_ELASTICSEARCH_USER") ?? "",
            Password = Environment.GetEnvironmentVariable("GEARS_SEARCH_ELASTICSEARCH_PASSWORD") ?? ""
        }, new ServiceCollection().BuildServiceProvider());
        var root = await engine.RootAsync(token);
        Assert.Null(ElasticsearchCredentialTest.Checked(root, Address!));

        await Gears.Connectors.Tests.SearchEngineClusterChecks.RunAsync(engine, token);
    }
}
