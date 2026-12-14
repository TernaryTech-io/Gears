using System.Data.Common;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Azure.Cosmos;

namespace Ternary.Gears.Data;

/// <summary>
/// An Azure Cosmos DB connection string as Gears keeps one for a Database Data Source: the
/// account's own (<c>AccountEndpoint=…;AccountKey=…</c>) with the database added
/// (<c>Database=crm</c>), as a MongoDB connection string names its database. The Cosmos DB
/// client ignores the <c>Database</c> key; the app's <c>ModelLibrary.DatabaseSettings</c> takes
/// its <c>DatabaseName</c> from it.
/// </summary>
/// <param name="Account">The account's connection string, without <c>Database</c>.</param>
/// <param name="Database">The database's name.</param>
public sealed partial record CosmosConnection(string Account, string Database)
{
    /// <summary>The key naming the database.</summary>
    public const string DatabaseKey = "Database";

    /// <summary>An example, for messages.</summary>
    public const string Example = "AccountEndpoint=https://crm.documents.azure.com:443/;AccountKey=…;Database=crm";

    /// <summary>Reads a connection string.</summary>
    /// <exception cref="GearsException">It can't be read, or has no account endpoint or database.</exception>
    public static CosmosConnection Parse(string connectionString)
    {
        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = connectionString;
        }
        catch (ArgumentException e)
        {
            throw new GearsException(GearsError.Validation, $"Azure Cosmos DB: the connection string can't be read ({e.Message}). It looks like {Example}.", e);
        }
        if (!builder.TryGetValue("AccountEndpoint", out var endpoint) || string.IsNullOrWhiteSpace(endpoint?.ToString()))
            throw new GearsException(GearsError.Validation, $"Azure Cosmos DB: the connection string has no AccountEndpoint. It looks like {Example}.");
        if (!builder.TryGetValue(DatabaseKey, out var database) || string.IsNullOrWhiteSpace(database?.ToString()))
            throw new GearsException(GearsError.Validation, $"Azure Cosmos DB: the connection string doesn't name a database. Add Database=… to the account's: {Example}.");
        // The rest is kept as written, so the client reads it as it would the account's own.
        var account = DatabasePair().Replace(connectionString, "").Trim().Trim(';');
        return new CosmosConnection(account, database.ToString()!.Trim());
    }

    /// <summary>
    /// A client for the account. Gateway mode: HTTPS only, which reaches the account through
    /// firewalls, and the emulator. Close it when done.
    /// </summary>
    public CosmosClient Open(TimeSpan? timeout = null)
        => new(Account, new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,
            RequestTimeout = timeout ?? TimeSpan.FromSeconds(30),
            ApplicationName = "Ternary.Gears"
        });

    /// <summary>The database, on <paramref name="client"/>.</summary>
    public Microsoft.Azure.Cosmos.Database DatabaseOn(CosmosClient client) => client.GetDatabase(Database);

    /// <summary>
    /// What a query returns, as JSON, page by page: documents, or the values of a <c>SELECT VALUE</c>.
    /// Across partitions, as the SDK runs them.
    /// </summary>
    /// <exception cref="CosmosException">The query failed.</exception>
    public static async IAsyncEnumerable<JsonElement> QueryAsync(Container container, QueryDefinition query, int? pageSize = null,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        using var iterator = container.GetItemQueryStreamIterator(query, requestOptions: new QueryRequestOptions { MaxItemCount = pageSize ?? 1000 });
        while (iterator.HasMoreResults)
        {
            using var response = await iterator.ReadNextAsync(token);
            response.EnsureSuccessStatusCode();
            using var page = await JsonDocument.ParseAsync(response.Content, cancellationToken: token);
            if (!page.RootElement.TryGetProperty("Documents", out var documents))
                continue;
            foreach (var document in documents.EnumerateArray())
                yield return document.Clone();
        }
    }

    /// <summary><see cref="QueryAsync"/>, waited for, a page at a time.</summary>
    /// <exception cref="CosmosException">The query failed.</exception>
    public static IEnumerable<JsonElement> Query(Container container, QueryDefinition query)
    {
        using var iterator = container.GetItemQueryStreamIterator(query, requestOptions: new QueryRequestOptions { MaxItemCount = 1000 });
        while (iterator.HasMoreResults)
        {
            using var response = Wait(iterator.ReadNextAsync());
            response.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(response.Content);
            if (!page.RootElement.TryGetProperty("Documents", out var documents))
                continue;
            foreach (var document in documents.EnumerateArray())
                yield return document.Clone();
        }
    }

    /// <summary>The SDK's task, waited for: its exception, not an <see cref="AggregateException"/>.</summary>
    public static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>A document's field, as Cosmos DB's SQL reaches it: <c>c.name</c>, or <c>c["first name"]</c>.</summary>
    public static string Path(string field, string alias = "c")
        => SimpleName().IsMatch(field) ? $"{alias}.{field}" : $"{alias}[{JsonSerializer.Serialize(field)}]";

    /// <summary>An error from Cosmos DB as people read it: what went wrong, without the SDK's diagnostics.</summary>
    public static string Describe(CosmosException e) => e.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"the account refused the key or the request ({(int)e.StatusCode}). Check the AccountKey, and the account's network rules.",
        HttpStatusCode.NotFound => "the database or container isn't in the account. Check the connection string's Database.",
        HttpStatusCode.TooManyRequests => "the account is busy (too many request units used). Try again shortly.",
        _ => FirstLine(e.ResponseBody) ?? FirstLine(e.Message) ?? e.StatusCode.ToString()
    };

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        // A response body is JSON: { "code": …, "message": "Message: {…}\r\nActivityId: …" }.
        try
        {
            using var body = JsonDocument.Parse(text);
            if (body.RootElement.TryGetProperty("message", out var message) && message.GetString() is { } found)
                text = found;
        }
        catch (JsonException)
        {
        }
        var line = text.Split('\n')[0].Trim();
        return line.StartsWith("Message: ", StringComparison.Ordinal) ? line["Message: ".Length..] : line;
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex SimpleName();

    [GeneratedRegex(@"(?<=^|;)\s*Database\s*=\s*(""[^""]*""|'[^']*'|[^;]*);?", RegexOptions.IgnoreCase)]
    private static partial Regex DatabasePair();
}
