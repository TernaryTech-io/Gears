using Gears.ApiBuilder;

namespace Gears.Core.Tests;

/// <summary>How the app proxy reads a call to the app's API (Gears.Data.Api's routes) for the API Builder.</summary>
public class ApiCallTests
{
    private static ApiCall? Of(string method, string path) => ApiCall.Of(method, path.Split('/', StringSplitOptions.RemoveEmptyEntries));

    [Theory]
    [InlineData("GET", "api/shop/product", "product", ApiOperation.Read, null)]
    [InlineData("HEAD", "api/shop/product/1", "product", ApiOperation.Read, null)]
    [InlineData("POST", "api/shop/product/query", "product", ApiOperation.Read, null)]
    [InlineData("POST", "api/shop/product", "product", ApiOperation.Create, null)]
    [InlineData("PUT", "api/shop/product", "product", ApiOperation.Update, null)]
    [InlineData("PUT", "api/shop/product/1", "product", ApiOperation.Update, null)]
    [InlineData("POST", "api/shop/product/upsert", "product", ApiOperation.Create | ApiOperation.Update, null)]
    [InlineData("POST", "api/shop/product/search", "product", ApiOperation.Read | ApiOperation.Search, null)]
    [InlineData("DELETE", "api/shop/product", "product", ApiOperation.Delete, null)]
    [InlineData("DELETE", "api/shop/order-line/1", "order-line", ApiOperation.Delete, null)]
    [InlineData("GET", "api/shop/product/1/tags", "product", ApiOperation.Read, "tags")]
    [InlineData("POST", "api/shop/product/related/tags", "product", ApiOperation.Read, "tags")]
    [InlineData("PUT", "api/shop/product/1/tags", "product", ApiOperation.Update, "tags")]
    [InlineData("POST", "api/shop/files", "files", ApiOperation.None, null)]
    [InlineData("DELETE", "api/shop/files/1", "files", ApiOperation.None, null)]
    [InlineData("GET", "api/shop/storage/list", "storage", ApiOperation.None, null)]
    [InlineData("POST", "api/shop/storage/move", "storage", ApiOperation.None, null)]
    public void Calls_are_read_by_model_and_operation(string method, string path, string model, ApiOperation operation, string? relation)
        => Assert.Equal(new ApiCall(model, operation, relation), Of(method, path));

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "swagger/index.html")]
    [InlineData("GET", "api/shop")]
    [InlineData("POST", "api/shop/product/1")]
    [InlineData("DELETE", "api/shop/product/1/tags")]
    [InlineData("GET", "api/shop/product/1/tags/2")]
    public void Anything_else_isnt_the_api(string method, string path)
        => Assert.Null(Of(method, path));
}
