using System.Text.Json.Nodes;
using Gears.Connectors;

namespace Gears.Connectors.Tests;

/// <summary>
/// The search engine checks against a real cluster (Search-Plan SR4, SR5, SR6), the same for
/// OpenSearch and Elasticsearch: indexes, aliases, bulk writes, each clause the search writes, typos,
/// facets and highlights, and a rebuild's switch, on indexes of its own (removed after).
/// </summary>
public static class SearchEngineClusterChecks
{
    public static async Task RunAsync(RestSearchEngine engine, CancellationToken token)
    {
        var prefix = $"gears-test-{Guid.NewGuid():N}"[..24];
        var alias = $"{prefix}-files";
        var index = $"{alias}-1";
        try
        {
            await engine.EnsureIndexAsync(index, Gears.Search.SearchDocuments.FilesMapping, token);
            await engine.SwitchAliasAsync(alias, index, token);
            Assert.Equal([index], await engine.AliasTargetsAsync(alias, token));
            static SearchDocument File(string id, string name, string? type, string[] tags, long size, JsonObject metadata, string uploadedAt = "2025-11-01T10:00:00.0000000Z") => new(id, new JsonObject
            {
                ["kind"] = "file", ["id"] = id, ["title"] = name, ["text"] = $"{name} {string.Join(' ', tags)}", ["name"] = name, ["path"] = "invoices/2026",
                ["fileType"] = type, ["tags"] = new JsonArray([.. tags.Select(t => (JsonNode?)t)]), ["size"] = size, ["metadata"] = metadata,
                ["uploadedAt"] = uploadedAt
            });
            var bulk = await engine.BulkAsync(alias,
            [
                File("a", "acme-contract.pdf", "Contract", ["contract"], 1200, new JsonObject { ["gears.dataSource"] = "Invoices", ["region"] = "North" }, "2026-03-01T10:00:00.0000000Z"),
                File("b", "invoice-1.pdf", null, ["invoice", "Paid"], 300, new JsonObject()),
                File("c", "memo.txt", null, [], 20, new JsonObject { ["region"] = "South" })
            ], [], token);
            Assert.Empty(bulk.Failed);
            // New documents are searchable once the index refreshes (each second).
            for (var i = 0; i < 30 && await engine.CountAsync(alias, token) < 3; i++)
                await Task.Delay(200, token);
            Assert.Equal(3, await engine.CountAsync(alias, token));

            async Task<List<string>> Ids(SearchClause clause)
                => [.. (await engine.SearchAsync(alias, new SearchEngineQuery(clause, 0, 10, [new SearchSort("id", false)]), token)).Hits.Select(h => h.Id)];
            Assert.Equal(["a"], await Ids(new MatchClause("acm", ["text"])));
            Assert.Equal(["b"], await Ids(new MatchClause("invoice pa", ["text"])));
            Assert.Equal(["b"], await Ids(new TermsClause("tags", ["INVOICE"], CaseInsensitive: true)));
            Assert.Equal(["a", "b"], await Ids(new RangeClause("size", Gte: "300")));
            Assert.Equal(["a"], await Ids(new RangeClause("uploadedAt", Gt: "2026-01-01")));
            Assert.Equal(["a", "b"], await Ids(new PatternClause("name.keyword", "*.pdf")));
            Assert.Equal(["a"], await Ids(new ExistsClause("fileType")));
            Assert.Equal(["b", "c"], await Ids(new BoolClause(MustNot: [new ExistsClause("fileType")])));
            // Metadata, by key: a key with dots of its own too.
            Assert.Equal(["a"], await Ids(new TermsClause("metadata.region", ["North"])));
            Assert.Equal(["a"], await Ids(new TermsClause("metadata.gears.dataSource", ["Invoices"])));
            // What the search form's Contains, Starts with and Is not empty write for metadata: a pattern only
            // where the engine takes one there, case aside (Elasticsearch doesn't: the database answers those).
            if (engine.PatternsInFlattened)
            {
                Assert.Equal(["a"], await Ids(new PatternClause("metadata.region", "*ort*")));
                Assert.Equal(["a"], await Ids(new PatternClause("metadata.region", "*ORT*")));
            }
            else
                await Assert.ThrowsAsync<SearchEngineException>(() => Ids(new PatternClause("metadata.region", "*ort*")));
            Assert.Equal(["a", "c"], await Ids(new ExistsClause("metadata.region")));
            Assert.Equal(["c"], await Ids(new BoolClause(Should: [new TermsClause("metadata.region", ["South"]), new TermsClause("id", ["none"])])));

            // SR5: a misspelled word still finds it (the last word too), the facets are counted, and the match is marked.
            Assert.Equal(["a"], await Ids(new MatchClause("acne", ["text"], Fuzzy: true)));
            Assert.Equal(["b"], await Ids(new MatchClause("invoce", ["text"], Fuzzy: true)));
            Assert.Empty(await Ids(new MatchClause("invoce", ["text"])));
            var counted = await engine.SearchAsync(alias, new SearchEngineQuery(new BoolClause(Should: [new MatchClause("contract", ["text"], Fuzzy: true), new MatchClause("invoice", ["text"], Fuzzy: true)]), 0, 10, null,
                [new SearchFacetRequest("FileType", "fileType"), new SearchFacetRequest("Tags", "tags")], ["text"]), token);
            Assert.Equal([new SearchFacetBucket("Contract", 1)], counted.Facets!["FileType"]);
            Assert.Equal(["Paid", "contract", "invoice"], counted.Facets["Tags"].Select(b => b.Value).Order(StringComparer.Ordinal));
            Assert.All(counted.Hits, h => Assert.Contains(SearchHighlights.Start, h.Highlights![0]));

            // A rebuild: a new index, the alias switched to it, the old one deleted.
            await engine.EnsureIndexAsync($"{alias}-2", Gears.Search.SearchDocuments.FilesMapping, token);
            await engine.SwitchAliasAsync(alias, $"{alias}-2", token);
            await engine.DeleteIndexAsync(index, token);
            Assert.Equal([$"{alias}-2"], await engine.AliasTargetsAsync(alias, token));
            Assert.Equal([$"{alias}-2"], await engine.IndexesAsync(prefix, token));
        }
        finally
        {
            foreach (var left in await engine.IndexesAsync(prefix, CancellationToken.None))
                await engine.DeleteIndexAsync(left, CancellationToken.None);
        }
    }
}
