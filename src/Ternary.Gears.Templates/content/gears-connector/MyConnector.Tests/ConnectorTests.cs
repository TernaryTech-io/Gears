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
#elif (auth == "oauth2-client")
        BaseUrl = "https://api.example.test/", ClientId = "client-1", ClientSecret = "secret-1", TokenUrl = "https://auth.example.test/token"
#elif (auth == "oauth2-code")
        BaseUrl = "https://api.example.test/", ClientId = "client-1",
        // What Connect keeps: the Gears server refreshes it before it expires.
        Token = new OAuth2Token("token-1", "Bearer", DateTimeOffset.UtcNow.AddHours(1), "refresh-1", "read", DateTimeOffset.UtcNow)
#else
        BaseUrl = "https://api.example.test/", ApiKey = "key-1"
#endif
    };

#if (auth == "oauth2-client")
    // The fake answers the token request first (each client gets its own token), then the service's.
    private static FakeHttpHandler Fake()
        => new FakeHttpHandler().Answer(HttpStatusCode.OK, """{ "access_token": "token-1", "token_type": "Bearer", "expires_in": 3600 }""");
#else
    private static FakeHttpHandler Fake() => new();
#endif

    // The requests that went to the service (a token request goes to the provider).
    private static List<RecordedRequest> ToService(FakeHttpHandler fake) => [.. fake.Requests.Where(r => r.Uri?.Host == "api.example.test")];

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
#if (useDatabase)
        Assert.Equal(["my-connector"], connector.Databases);
#endif
    }

    [Fact]
    public async Task Requests_are_signed_in()
    {
        var service = Fake();
        using var client = new ServiceClient(Credentials, inner: service);

        await client.PingAsync(Token);

        var headers = Assert.Single(ToService(service)).Headers;
#if (auth == "apikey")
        Assert.Equal("key-1", headers["X-Api-Key"]);
#elif (auth == "basic")
        Assert.Equal("Basic YW5uOnB3", headers["Authorization"]);
#elif (auth == "bearer" || auth == "oauth2-client" || auth == "oauth2-code")
        Assert.Equal("Bearer token-1", headers["Authorization"]);
#else
        Assert.Equal("Bearer key-1", headers["Authorization"]);
#endif
    }

    [Fact]
    public async Task The_credential_test_says_when_the_service_refuses_it()
    {
        using var services = Services(Fake().Answer(HttpStatusCode.Unauthorized));

        var result = await Registry.TestAsync("my-connector", "acme", services, Token);

        Assert.False(result.Succeeded);
        Assert.Contains("refused", result.Message);
    }
#if (nodes)

    [Fact]
    public async Task The_get_node_puts_the_response_into_the_item()
    {
        var service = Fake().Answer(HttpStatusCode.OK, """{ "id": 42, "name": "Ann" }""");
        using var services = Services(service);

        var run = await ConnectorTestKit.RunNodeAsync<GetResourceNode>(services,
            new GetResourceSettings { Credential = "acme", Path = "items/42", Into = "item" }, token: Token);

        Assert.True(run.Result.Outcome == NodeOutcome.Success, run.Result.Message);
        Assert.Equal("Ann", run.State.Values["item"]?["name"]?.GetValue<string>());
        Assert.Equal("https://api.example.test/items/42", Assert.Single(ToService(service)).Uri?.ToString());
    }
#endif
#if (useStorage)

    [Fact]
    public async Task A_storage_lists_its_folder()
    {
        var service = Fake().Answer(HttpStatusCode.OK, """
            { "items": [ { "id": "f1", "name": "report.pdf", "folder": "inbox", "isFolder": false, "size": 1024 } ], "next": null }
            """);
        using var services = Services(service);
        var storage = Registry.CreateStorage("my-connector", new JsonObject { ["folder"] = "inbox" }, "acme", services);
        using var owned = storage as IDisposable;

        var page = await storage.ListAsync(token: Token);

        var file = Assert.Single(page.Entries);
        Assert.Equal(("f1", "report.pdf", 1024L), (file.Id, file.Name, file.Size));
        Assert.Contains("folder=inbox", Assert.Single(ToService(service)).Uri?.Query);
    }
#endif
#if (useDatabase)

    [Fact]
    public async Task A_database_resolves_to_the_login_the_service_gives()
    {
        var service = Fake().Answer(HttpStatusCode.OK, """
            { "host": "db.example.test", "port": 5432, "database": "reports", "user": "ann", "password": "p;w", "expiresAt": "2030-01-01T00:00:00Z" }
            """);
        using var services = Services(service);

        var resolved = await Registry.ResolveDatabaseAsync("my-connector", new JsonObject { ["database"] = "reports" }, "acme", services, Token);

        Assert.Contains("host=db.example.test", resolved.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("password=\"p;w\"", resolved.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), resolved.ExpiresAt);
        Assert.Equal("https://api.example.test/databases/reports/login", Assert.Single(ToService(service)).Uri?.ToString());
    }
#endif
#if (useOptions)

    [Fact]
    public async Task The_folder_picker_lists_only_folders()
    {
        using var services = Services(Fake().Answer(HttpStatusCode.OK, """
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
