#if (service)
using System.Net;
#endif
using System.Text.Json.Nodes;
#if (service)
using Microsoft.Extensions.DependencyInjection;
using MyConnector.Authentication;
using MyConnector.Functions;
#endif
#if (nodes)
using MyConnector.Nodes;
#endif
using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Testing;
using Ternary.Gears.Pipelines;

namespace MyConnector.Tests;

/// <summary>
/// MyConnector as Gears finds and runs it, against a fake service: the test kit's
/// <see cref="FakeHttpHandler"/> answers each request and records it, and
/// <see cref="ConnectorTestKit"/> gives the services Gears would.
/// </summary>
public class ConnectorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
#if (service)

    private static ServiceCredentials Credentials => new()
    {
#if (auth == "apikey")
        BaseUrl = "https://api.example.test/", ApiKey = "key-1"
#elif (auth == "basic")
        BaseUrl = "https://api.example.test/", User = "ann", Password = "pw"
#elif (auth == "bearer")
        BaseUrl = "https://api.example.test/", Token = "token-1"
#else
        BaseUrl = "https://api.example.test/", ApiKey = "key-1"
#endif
    };

    // The services a node, storage or picker gets: a Vault with the credential "acme", and the fake service.
    private static ServiceProvider Services(FakeHttpHandler service)
        => ConnectorTestKit.Services(new MemorySecrets().SetCredential("acme", Credentials), s => s.AddSingleton<HttpMessageHandler>(service));

    private static ConnectorRegistry Registry => ConnectorRegistry.FromAssemblies(typeof(ServiceClient).Assembly);

    [Fact]
    public void Gears_finds_the_connector_and_its_parts()
    {
        var connector = Registry.Find("my-connector");

        Assert.NotNull(connector);
        Assert.Equal(["my-connector"], connector.Credentials);
#if (nodes)
        Assert.Contains("my-connector.get", connector.NodeTypes);
#endif
#if (useStorage)
        Assert.Equal(["my-connector"], connector.Storages);
#endif
#if (useOptions)
        Assert.Contains("my-connector.folders", connector.Options);
#endif
    }

    [Fact]
    public async Task Requests_are_signed_in()
    {
        var service = new FakeHttpHandler();
        using var client = new ServiceClient(Credentials, inner: service);

        await client.PingAsync(Token);

        var headers = Assert.Single(service.Requests).Headers;
#if (auth == "apikey")
        Assert.Equal("key-1", headers["X-Api-Key"]);
#elif (auth == "basic")
        Assert.Equal("Basic YW5uOnB3", headers["Authorization"]);
#elif (auth == "bearer")
        Assert.Equal("Bearer token-1", headers["Authorization"]);
#else
        Assert.Equal("Bearer key-1", headers["Authorization"]);
#endif
    }

    [Fact]
    public async Task The_credential_test_says_when_the_service_refuses_it()
    {
        using var services = Services(new FakeHttpHandler().Answer(HttpStatusCode.Unauthorized));

        var result = await Registry.TestAsync("my-connector", "acme", services, Token);

        Assert.False(result.Succeeded);
        Assert.Contains("refused", result.Message);
    }
#if (nodes)

    [Fact]
    public async Task The_get_node_puts_the_response_into_the_item()
    {
        var service = new FakeHttpHandler().Answer(HttpStatusCode.OK, """{ "id": 42, "name": "Ann" }""");
        using var services = Services(service);

        var run = await ConnectorTestKit.RunNodeAsync<GetResourceNode>(services,
            new GetResourceSettings { Credential = "acme", Path = "items/42", Into = "item" }, token: Token);

        Assert.True(run.Result.Outcome == NodeOutcome.Success, run.Result.Message);
        Assert.Equal("Ann", run.State.Values["item"]?["name"]?.GetValue<string>());
        Assert.Equal("https://api.example.test/items/42", Assert.Single(service.Requests).Uri?.ToString());
    }
#endif
#if (useStorage)

    [Fact]
    public async Task A_storage_lists_its_folder()
    {
        var service = new FakeHttpHandler().Answer(HttpStatusCode.OK, """
            { "items": [ { "id": "f1", "name": "report.pdf", "folder": "inbox", "isFolder": false, "size": 1024 } ], "next": null }
            """);
        using var services = Services(service);
        var storage = Registry.CreateStorage("my-connector", new JsonObject { ["folder"] = "inbox" }, "acme", services);
        using var owned = storage as IDisposable;

        var page = await storage.ListAsync(token: Token);

        var file = Assert.Single(page.Entries);
        Assert.Equal(("f1", "report.pdf", 1024L), (file.Id, file.Name, file.Size));
        Assert.Contains("folder=inbox", Assert.Single(service.Requests).Uri?.Query);
    }
#endif
#if (useOptions)

    [Fact]
    public async Task The_folder_picker_lists_only_folders()
    {
        using var services = Services(new FakeHttpHandler().Answer(HttpStatusCode.OK, """
            { "items": [ { "id": "d1", "name": "Inbox", "isFolder": true }, { "id": "f1", "name": "a.txt", "isFolder": false } ], "next": null }
            """));

        var page = await Registry.OptionsAsync("my-connector.folders", new OptionsRequest(new JsonObject { ["credential"] = "acme" }), services, Token);

        Assert.Equal(["d1"], page.Items.Select(i => i.Value));
    }
#endif
#else

    [Fact]
    public async Task The_greeting_node_greets_the_name()
    {
        using var services = ConnectorTestKit.Services(new MemorySecrets());

        var run = await ConnectorTestKit.RunNodeAsync<GreetingNode>(services, new GreetingSettings(), WorkState.Of(new JsonObject { ["name"] = "Ann" }), Token);

        Assert.True(run.Result.Outcome == NodeOutcome.Success, run.Result.Message);
        Assert.Equal("Hello, Ann!", run.State.Values["greeting"]?.ToString());
    }
#endif
}
