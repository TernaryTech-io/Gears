
namespace Ternary.Gears.ApiBuilder;

/// <summary>An operation of the app's API, as the API Builder allows it.</summary>
[Flags]
public enum ApiOperation
{
    /// <summary>Nothing the settings decide (the app's file store).</summary>
    None = 0,
    /// <summary>Adding records.</summary>
    Create = 1,
    /// <summary>Fetching, listing, querying and related records.</summary>
    Read = 2,
    /// <summary>Changing records, and setting a relation's records.</summary>
    Update = 4,
    /// <summary>Deleting records.</summary>
    Delete = 8
}

/// <summary>
/// A call to the app's API, as the API Builder sees it: the model named in the route, what it does
/// to it, and the related model it reads, if any.
/// </summary>
/// <param name="Model">The route's model name (<c>order-line</c>), as Ternary.Data.Api matches it.</param>
/// <param name="Operation">What the call does to it.</param>
/// <param name="Relation">The relation whose records it reads or sets, if any.</param>
public sealed record ApiCall(string Model, ApiOperation Operation, string? Relation = null)
{
    /// <summary>
    /// The call <paramref name="method"/> on <paramref name="segments"/> makes (the path after
    /// <c>/apps/{project}/{environment}/</c>), following Ternary.Data.Api's DynamicController:
    /// <list type="bullet">
    /// <item><c>api/{category}/files…</c> and <c>api/{category}/storage…</c> (a file explorer's,
    /// File-Storage-Plan S7 step 4): <see cref="ApiOperation.None"/>, the file catalog keeps its own rules;</item>
    /// <item>reading: <c>GET {model}</c>, <c>GET {model}/{key}</c>, <c>POST {model}/query</c>,
    /// <c>GET {model}/{key}/{relation}</c> and <c>POST {model}/related/{relation}</c>;</item>
    /// <item><c>POST {model}</c> creates, <c>PUT {model}</c> and <c>PUT {model}/{key}</c> update,
    /// <c>POST {model}/upsert</c> does both, <c>PUT {model}/{key}/{relation}</c> updates the model
    /// and reads the relation's, and <c>DELETE</c> deletes.</item>
    /// </list>
    /// <see langword="null"/> for anything else: outside <c>api/</c>, or a shape the API doesn't have.
    /// </summary>
    public static ApiCall? Of(string method, IReadOnlyList<string> segments)
    {
        if (segments.Count < 3 || !segments[0].Equals("api", StringComparison.OrdinalIgnoreCase))
            return null;
        var model = segments[2];
        if (model.Equals("files", StringComparison.OrdinalIgnoreCase) || model.Equals("storage", StringComparison.OrdinalIgnoreCase))
            return new ApiCall(model, ApiOperation.None);
        var reads = HttpMethodIs(method, "GET") || HttpMethodIs(method, "HEAD") || HttpMethodIs(method, "OPTIONS");
        return segments.Count switch
        {
            3 when reads => new(model, ApiOperation.Read),
            3 when HttpMethodIs(method, "POST") => new(model, ApiOperation.Create),
            3 when HttpMethodIs(method, "PUT") => new(model, ApiOperation.Update),
            3 when HttpMethodIs(method, "DELETE") => new(model, ApiOperation.Delete),
            4 when HttpMethodIs(method, "POST") && Is(segments[3], "query") => new(model, ApiOperation.Read),
            4 when HttpMethodIs(method, "POST") && Is(segments[3], "upsert") => new(model, ApiOperation.Create | ApiOperation.Update),
            4 when reads => new(model, ApiOperation.Read),
            4 when HttpMethodIs(method, "PUT") => new(model, ApiOperation.Update),
            4 when HttpMethodIs(method, "DELETE") => new(model, ApiOperation.Delete),
            5 when HttpMethodIs(method, "POST") && Is(segments[3], "related") => new(model, ApiOperation.Read, segments[4]),
            5 when reads => new(model, ApiOperation.Read, segments[4]),
            5 when HttpMethodIs(method, "PUT") => new(model, ApiOperation.Update, segments[4]),
            _ => null
        };
    }

    private static bool HttpMethodIs(string method, string name) => method.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool Is(string segment, string name) => segment.Equals(name, StringComparison.OrdinalIgnoreCase);
}

