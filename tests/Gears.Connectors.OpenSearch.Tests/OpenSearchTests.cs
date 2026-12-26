using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Gears.Connectors;
using Gears.Connectors.OpenSearch;

namespace Gears.Connectors.OpenSearch.Tests;

/// <summary>
/// Search-Plan SR4: the OpenSearch engine's requests, as a fake cluster sees them (the mappings,
/// the query DSL, bulk writes, errors), and the addresses a credential may name.
/// </summary>
public class OpenSearchRequestTests
{
    /// <summary>A cluster that answers from a list, and keeps what it was sent.</summary>
    private sealed class FakeCluster(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        private int _next;

        public List<(HttpMethod Method, string Path, string? Body, string? Authorization)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Sent.Add((request.Method, request.RequestUri!.PathAndQuery, request.Content is null ? null : await request.Content.ReadAsStringAsync(token),
                request.Headers.Authorization?.ToString()));
            var (status, body) = _next < answers.Length ? answers[_next++] : (HttpStatusCode.OK, "{}");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static OpenSearchEngine Engine(FakeCluster cluster, string user = "")
        => OpenSearchEngine.For(new OpenSearchCredentials { Url = "http://localhost:9200", Username = user, Password = "secret" },
            new ServiceCollection().BuildServiceProvider(), cluster);

    [Fact]
    public async Task An_index_is_made_with_its_mapping_once()
    {
        var cluster = new FakeCluster((HttpStatusCode.NotFound, ""), (HttpStatusCode.OK, "{\"acknowledged\":true}"), (HttpStatusCode.OK, ""));
        var engine = Engine(cluster, "admin");
        var mapping = new SearchMapping(new Dictionary<string, SearchFieldKind>
        {
            ["title"] = SearchFieldKind.Text, ["metadata"] = SearchFieldKind.Flattened, ["values.Invoice.Amount"] = SearchFieldKind.Decimal
        }, "abc123");
        await engine.EnsureIndexAsync("gears-shop-development-records-1", mapping, TestContext.Current.CancellationToken);
        await engine.EnsureIndexAsync("gears-shop-development-records-1", mapping, TestContext.Current.CancellationToken);

        Assert.Equal([HttpMethod.Head, HttpMethod.Put, HttpMethod.Head], cluster.Sent.Select(s => s.Method));
        Assert.StartsWith("Basic ", cluster.Sent[0].Authorization);
        var body = JsonNode.Parse(cluster.Sent[1].Body!)!;
        Assert.Equal("abc123", body["mappings"]!["_meta"]!["gearsMapping"]!.ToString());
        var properties = body["mappings"]!["properties"]!;
        Assert.Equal("text", properties["title"]!["type"]!.ToString());
        Assert.Equal("keyword", properties["title"]!["fields"]!["keyword"]!["type"]!.ToString());
        Assert.Equal("flat_object", properties["metadata"]!["type"]!.ToString());
        Assert.Equal("double", properties["values"]!["properties"]!["Invoice"]!["properties"]!["Amount"]!["type"]!.ToString());
    }

    [Fact]
    public async Task Clauses_are_written_as_the_query_DSL()
    {
        var cluster = new FakeCluster((HttpStatusCode.OK, """
            {"hits":{"total":{"value":7,"relation":"eq"},"hits":[{"_id":"Invoice:1","_score":2.5,"_source":{"title":"INV-1"}}]}}
            """));
        var engine = Engine(cluster);
        var found = await engine.SearchAsync("gears-shop-development-records", new SearchEngineQuery(new BoolClause(
            Must:
            [
                new MatchClause("acme co", ["text"]),
                new TermsClause("values.Invoice.Status.keyword", ["paid"], CaseInsensitive: true),
                new RangeClause("values.Invoice.Amount", Gte: "100"),
                new PatternClause("values.Invoice.Vendor.keyword", "*acme*")
            ],
            MustNot: [new ExistsClause("fileType")]), 25, 25, [new SearchSort("title.keyword", true)]), TestContext.Current.CancellationToken);

        Assert.Equal(7, found.Total);
        Assert.Equal(("Invoice:1", 2.5), (found.Hits[0].Id, found.Hits[0].Score));
        var (method, path, text, _) = cluster.Sent.Single();
        Assert.Equal((HttpMethod.Post, "/gears-shop-development-records/_search"), (method, path));
        var body = JsonNode.Parse(text!)!;
        Assert.Equal(25, body["from"]!.GetValue<int>());
        Assert.True(body["track_total_hits"]!.GetValue<bool>());
        var must = body["query"]!["bool"]!["must"]!.AsArray();
        Assert.Equal("and", must[0]!["match_bool_prefix"]!["text"]!["operator"]!.ToString());
        Assert.True(must[1]!["term"]!["values.Invoice.Status.keyword"]!["case_insensitive"]!.GetValue<bool>());
        Assert.Equal("100", must[2]!["range"]!["values.Invoice.Amount"]!["gte"]!.ToString());
        Assert.Equal("*acme*", must[3]!["wildcard"]!["values.Invoice.Vendor.keyword"]!["value"]!.ToString());
        Assert.Equal("fileType", body["query"]!["bool"]!["must_not"]![0]!["exists"]!["field"]!.ToString());
        Assert.Equal("desc", body["sort"]![0]!["title.keyword"]!["order"]!.ToString());
        // Several fields: each word in one of them.
        Assert.Equal("bool_prefix", engine.Clause(new MatchClause("acme", ["name", "path"]))["multi_match"]!["type"]!.ToString());
    }

    [Fact]
    public async Task Typos_facets_and_highlights_are_asked_for_and_read_back()
    {
        var cluster = new FakeCluster((HttpStatusCode.OK, """
            {"hits":{"total":{"value":2},"hits":[{"_id":"Customer:1","_score":3.1,"_source":{},"highlight":{"text":["\u0002Acme\u0003 Corp"]}}]},
             "aggregations":{"Status":{"buckets":[{"key":"Paid","doc_count":2},{"key":"Open","doc_count":1}]},
               "Active":{"buckets":[{"key":1,"key_as_string":"true","doc_count":2}]}}}
            """));
        var engine = Engine(cluster);
        var found = await engine.SearchAsync("records", new SearchEngineQuery(new MatchClause("acme", ["text"], Fuzzy: true), 0, 10, null,
            [new SearchFacetRequest("Status", "values.Customer.Status.keyword"), new SearchFacetRequest("Active", "values.Customer.Active", 5)], ["text"]),
            TestContext.Current.CancellationToken);

        var body = JsonNode.Parse(cluster.Sent.Single().Body!)!;
        // As typed (boosted), or with each word a letter or two off: the last one too, which a prefix isn't.
        var should = body["query"]!["bool"]!["should"]!.AsArray();
        Assert.Equal(2, should[0]!["bool"]!["boost"]!.GetValue<int>());
        Assert.NotNull(should[0]!["bool"]!["must"]!["match_bool_prefix"]);
        Assert.Equal("AUTO", should[1]!["match"]!["text"]!["fuzziness"]!.ToString());
        Assert.Equal(1, body["query"]!["bool"]!["minimum_should_match"]!.GetValue<int>());
        Assert.Equal(("values.Customer.Status.keyword", 5), (body["aggs"]!["Status"]!["terms"]!["field"]!.ToString(), body["aggs"]!["Active"]!["terms"]!["size"]!.GetValue<int>()));
        Assert.Equal(SearchHighlights.Start, body["highlight"]!["pre_tags"]![0]!.ToString());
        Assert.NotNull(body["highlight"]!["fields"]!["text"]);

        Assert.Equal([$"{SearchHighlights.Start}Acme{SearchHighlights.End} Corp"], found.Hits[0].Highlights);
        Assert.Equal([new SearchFacetBucket("Paid", 2), new SearchFacetBucket("Open", 1)], found.Facets!["Status"]);
        Assert.Equal([new SearchFacetBucket("true", 2)], found.Facets["Active"]);
        Assert.Equal("multi_match", engine.Clause(new MatchClause("acme", ["name", "path"], Fuzzy: true))["bool"]!["should"]![1]!.AsObject().Single().Key);
    }

    [Fact]
    public async Task Bulk_writes_are_NDJSON_and_a_missing_delete_is_not_a_failure()
    {
        var cluster = new FakeCluster((HttpStatusCode.OK, """
            {"errors":true,"items":[
              {"index":{"_id":"a","status":400,"error":{"type":"mapper_parsing_exception","reason":"failed to parse field [size]"}}},
              {"delete":{"_id":"gone","status":404,"error":{"type":"not_found"}}}]}
            """));
        var result = await Engine(cluster).BulkAsync("files-1", [new SearchDocument("a", new JsonObject { ["size"] = "big" })], ["gone"],
            TestContext.Current.CancellationToken);

        var lines = cluster.Sent.Single().Body!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal("a", JsonNode.Parse(lines[0])!["index"]!["_id"]!.ToString());
        Assert.Equal("gone", JsonNode.Parse(lines[2])!["delete"]!["_id"]!.ToString());
        Assert.Equal(["a"], result.Failed.Keys);
    }

    [Fact]
    public async Task An_error_carries_its_type_and_reason()
    {
        var cluster = new FakeCluster((HttpStatusCode.BadRequest, """{"error":{"type":"search_phase_execution_exception","reason":"all shards failed"},"status":400}"""));
        var e = await Assert.ThrowsAsync<SearchEngineException>(() => Engine(cluster).SearchAsync("x", new SearchEngineQuery(null, 0, 10),
            TestContext.Current.CancellationToken));
        Assert.Equal(("search_phase_execution_exception", HttpStatusCode.BadRequest), (e.Type, e.Status));
        Assert.Contains("all shards failed", e.Message);
    }

    [Theory]
    [InlineData("https://search.example.com:9200", true)]
    [InlineData("http://localhost:9200", true)]
    [InlineData("http://127.0.0.1:9200", true)]
    [InlineData("http://host.docker.internal:9200", true)]
    [InlineData("http://search.example.com:9200", false)]
    [InlineData("ftp://localhost", false)]
    public void Plain_HTTP_is_only_for_this_machine(string address, bool allowed)
        => Assert.Equal(allowed, OpenSearchConnector.Allowed(new Uri(address), out _));

    [Fact]
    public async Task The_root_tells_OpenSearch_from_Elasticsearch()
    {
        var opensearch = await Engine(new FakeCluster((HttpStatusCode.OK, """{"version":{"distribution":"opensearch","number":"3.1.0"}}""")))
            .AboutAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("opensearch", new Version(3, 1, 0)), opensearch);
        var elastic = await Engine(new FakeCluster((HttpStatusCode.OK, """{"version":{"number":"9.1.0","build_flavor":"default"}}""")))
            .AboutAsync(TestContext.Current.CancellationToken);
        Assert.Equal((null, new Version(9, 1, 0)), elastic);
    }
}

/// <summary>
/// Search-Plan SR4 against a real OpenSearch cluster: set <c>GEARS_SEARCH_OPENSEARCH</c> to its
/// address (<c>http://localhost:9200</c>, from <c>docker/docker-compose.yaml</c>) to run it.
/// The checks are <see cref="Gears.Connectors.Tests.SearchEngineClusterChecks"/>, which Elasticsearch's run too.
/// </summary>
public class OpenSearchClusterTests
{
    private static readonly string? Address = Environment.GetEnvironmentVariable("GEARS_SEARCH_OPENSEARCH");

    [Fact]
    public async Task The_search_works_against_a_cluster()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(Address), "Set GEARS_SEARCH_OPENSEARCH to an OpenSearch address (docker/docker-compose.yaml) to run this.");
        var token = TestContext.Current.CancellationToken;
        var engine = OpenSearchEngine.For(new OpenSearchCredentials { Url = Address!, Username = Environment.GetEnvironmentVariable("GEARS_SEARCH_OPENSEARCH_USER") ?? "",
            Password = Environment.GetEnvironmentVariable("GEARS_SEARCH_OPENSEARCH_PASSWORD") ?? "" }, new ServiceCollection().BuildServiceProvider());
        var (distribution, version) = await engine.AboutAsync(token);
        Assert.Equal("opensearch", distribution);
        Assert.True(version >= OpenSearchConnector.Oldest);

        await Gears.Connectors.Tests.SearchEngineClusterChecks.RunAsync(engine, token);
    }
}
