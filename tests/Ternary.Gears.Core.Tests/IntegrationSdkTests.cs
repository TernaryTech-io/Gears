using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Core.Tests.Sample;
using Ternary.Gears.Integrations;
using Ternary.Gears.Integrations.Testing;
using Ternary.Gears.Pipelines;

[assembly: GearsIntegration("Sample Service", Description = "A service for the SDK's tests.", Icon = "cloud", DocsUrl = "https://example.test/docs")]

namespace Ternary.Gears.Core.Tests.Sample
{
    public enum SampleRegion { East, West }

    /// <summary>The sample service's credentials: an account and its secret.</summary>
    [CredentialShape("sample", "Sample account", Description = "An account on the sample service.")]
    public sealed class SampleCredentials
    {
        [Required, Display(Name = "Account")]
        public string Account { get; set; } = "";

        [Required, CredentialField(Secret = true, Help = "From the service's settings page.")]
        public string Secret { get; set; } = "";

        public SampleRegion Region { get; set; } = SampleRegion.East;
    }

    /// <summary>Signs a request in with the account and its secret.</summary>
    public sealed class SampleAuthentication : ICredentialAuthentication<SampleCredentials>
    {
        public ValueTask ApplyAsync(HttpRequestMessage request, SampleCredentials credentials, CancellationToken token)
        {
            request.Headers.TryAddWithoutValidation("X-Sample", $"{credentials.Account}:{credentials.Secret}");
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The integration's functions: every call to the service.</summary>
    public sealed class SampleClient(HttpClient http)
    {
        public async Task<string[]> FoldersAsync(CancellationToken token)
            => JsonSerializer.Deserialize<string[]>(await http.GetStringAsync("folders", token)) ?? [];
    }

    public sealed class SampleStorageSettings
    {
        [Required, Display(Name = "Folder")]
        public string Root { get; set; } = "";
    }

    /// <summary>A storage kind of the integration's: a folder, signed in for the test's sake.</summary>
    public sealed class SampleStorageCapability : StorageCapability<SampleStorageSettings, SampleCredentials>
    {
        public static SampleCredentials? LastCredentials { get; private set; }

        public override string Kind => "Sample";
        public override string Name => "Sample drive";

        public override IStorageProvider Create(SampleStorageSettings settings, SampleCredentials credentials, IServiceProvider services)
        {
            LastCredentials = credentials;
            return new PathStorageProvider(settings.Root);
        }
    }

    /// <summary>The service's folders, for pickers.</summary>
    public sealed class SampleFolders : IIntegrationOptions
    {
        public string Key => "sample-service.folders";

        public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
        {
            var credentials = services.GetRequiredService<IIntegrationCredentials>().Get<SampleCredentials>(request.Settings["credential"]!.GetValue<string>());
            using var http = IntegrationHttp.Create(new SampleAuthentication(), credentials,
                new IntegrationHttpOptions { BaseAddress = new Uri("https://sample.test/") }, inner: services.GetRequiredService<FakeHttpHandler>());
            var folders = await new SampleClient(http).FoldersAsync(token);
            return new OptionsPage([.. folders.Where(f => request.Filter is null || f.Contains(request.Filter, StringComparison.OrdinalIgnoreCase))
                .Select(f => new OptionItem(f, f))]);
        }
    }

    /// <summary>The sample's credential test: it signs in when the secret is "right".</summary>
    public sealed class SampleCredentialTest : ICredentialTest<SampleCredentials>
    {
        public Task<CredentialTestResult> TestAsync(SampleCredentials credentials, IServiceProvider services, CancellationToken token)
            => Task.FromResult(credentials.Secret == "right"
                ? CredentialTestResult.Success($"Signed in as {credentials.Account}.")
                : CredentialTestResult.Failure("The secret was refused."));
    }

    public sealed class SampleListSettings
    {
        [Required, Picks(SettingPicks.Credential, Kinds = "sample")]
        public string Credential { get; set; } = "";

        [Picks(SettingPicks.Option, Source = "sample-service.folders")]
        public string Folder { get; set; } = "";
    }

    [NodeType("Sample: list a folder", Key = "SampleListFolder", Category = "Sample")]
    public sealed class SampleListFolderNode : Node<SampleListSettings>
    {
        public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
    }
}

namespace Ternary.Gears.Core.Tests
{
    public class IntegrationSdkTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static IntegrationRegistry Registry => IntegrationRegistry.FromAssemblies(typeof(SampleCredentials).Assembly);

        [Fact]
        public void TheRegistry_FindsTheIntegration_AndWhatItHas()
        {
            var integration = Registry.Find("sample-service");

            Assert.NotNull(integration);
            Assert.Equal("Sample Service", integration!.Name);
            Assert.Equal("cloud", integration.Icon);
            Assert.Equal("https://example.test/docs", integration.DocsUrl);
            Assert.Equal(["sample"], integration.Credentials);
            Assert.Equal(["Sample"], integration.Storages);
            Assert.Equal(["sample-service.folders"], integration.Options);
            Assert.Contains("SampleListFolder", integration.NodeTypes);

            var node = NodeTypeRegistry.FromAssemblies(typeof(SampleCredentials).Assembly).Find("SampleListFolder")!;
            Assert.Equal("sample-service", node.Integration);
            Assert.Equal("credential", node.Settings.Single(f => f.Name == "credential").Picks);
            Assert.Equal("sample", node.Settings.Single(f => f.Name == "credential").Kinds);
            Assert.Equal("sample-service.folders", node.Settings.Single(f => f.Name == "folder").Source);
            Assert.Null(Ternary.Gears.Automation.NodeHost.Standard.Types.First().Integration);
        }

        [Fact]
        public void TheBuiltIns_AreAlwaysThere()
        {
            var registry = IntegrationRegistry.BuiltIn;

            Assert.Empty(registry.Integrations);
            Assert.Equal(["apiKey", "basic", "bearer"], registry.CredentialShapes.Select(s => s.Key).Order());
            Assert.True(registry.Shape("basic")!.Fields.Single(f => f.Name == "password").Secret);
            Assert.False(registry.Shape("basic")!.Fields.Single(f => f.Name == "user").Secret);
            var path = registry.StorageKind("Path")!;
            Assert.Null(path.Credentials);
            Assert.Null(path.Integration);
            Assert.True(path.Settings.Single(f => f.Name == "root").Required);
            Assert.Contains(Registry.StorageKinds, k => k.Kind == "Path");
        }

        [Fact]
        public void AShape_DescribesItsFields_ForTheForm()
        {
            var shape = Registry.Shape("sample")!;

            Assert.Equal("sample-service", shape.Integration);
            Assert.Equal(CredentialKind.Custom, shape.Kind);
            Assert.Equal(["account", "secret", "region"], shape.Fields.Select(f => f.Name));
            var secret = shape.Fields.Single(f => f.Name == "secret");
            Assert.True(secret.Secret);
            Assert.True(secret.Required);
            Assert.Equal("From the service's settings page.", secret.Help);
            var region = shape.Fields.Single(f => f.Name == "region");
            Assert.Equal("choice", region.Type);
            Assert.Equal(["east", "west"], region.Options);
            Assert.Equal("east", region.Default!.GetValue<string>());
            Assert.Equal("Account", shape.Fields[0].Label);
        }

        [Fact]
        public void Credentials_AreOneVaultSecret_OfJson()
        {
            var json = CredentialJson.Write(new SampleCredentials { Account = "acme", Secret = "s3cr3t", Region = SampleRegion.West });
            var secrets = new MemorySecrets().Set("acme", json);

            var read = new VaultCredentials(secrets).Get<SampleCredentials>("acme");

            Assert.StartsWith("{\"$shape\":\"sample\"", json);
            Assert.Contains("\"region\":\"west\"", json);
            Assert.Equal("sample", CredentialJson.ShapeIn(json));
            Assert.Null(CredentialJson.ShapeIn("just a password"));
            Assert.Equal("acme", read.Account);
            Assert.Equal("s3cr3t", read.Secret);
            Assert.Equal(SampleRegion.West, read.Region);
        }

        [Fact]
        public void Credentials_ThatArentTheShape_OrAreIncomplete_AreRefused()
        {
            var secrets = new MemorySecrets()
                .SetCredential("key", new BearerCredentials { Token = "t" })
                .Set("plain", "a password")
                .Set("empty", null)
                .Set("half", "{\"$shape\":\"sample\",\"account\":\"acme\"}");
            var credentials = new VaultCredentials(secrets);

            Assert.Contains("bearer", Assert.Throws<GearsException>(() => credentials.Get<SampleCredentials>("key")).Message);
            Assert.Contains("isn't a credential", Assert.Throws<GearsException>(() => credentials.Get<SampleCredentials>("plain")).Message);
            Assert.Contains("no value", Assert.Throws<GearsException>(() => credentials.Get<SampleCredentials>("empty")).Message);
            Assert.Contains("secret", Assert.Throws<GearsException>(() => credentials.Get<SampleCredentials>("half")).Message);
            Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => credentials.Get<SampleCredentials>("missing")).Error);
            Assert.Throws<GearsException>(() => credentials.Get<SampleCredentials>(""));
        }

        [Fact]
        public async Task Storages_AreMadeFromALocation_AndACredential()
        {
            var root = Path.Combine(Path.GetTempPath(), "ternary-sdk-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var secrets = new MemorySecrets().SetCredential("acme", new SampleCredentials { Account = "acme", Secret = "x" });
                using var services = IntegrationTestKit.Services(secrets);
                var registry = Registry;

                var folder = registry.CreateStorage("path", new JsonObject { ["root"] = root }, null, services);
                var entry = await folder.WriteAsync(null, "hello.txt", new MemoryStream("hi"u8.ToArray()), null, Token);
                var sample = registry.CreateStorage("Sample", new JsonObject { ["root"] = root }, "acme", services);

                Assert.Equal("/hello.txt", entry.Id);
                Assert.NotNull(await sample.GetAsync("/hello.txt", Token));
                Assert.Equal("acme", SampleStorageCapability.LastCredentials!.Account);
                Assert.Contains("Folder", Assert.Throws<GearsException>(() => registry.CreateStorage("Path", new JsonObject(), null, services)).Message);
                Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => registry.CreateStorage("Nowhere", new JsonObject(), null, services)).Error);
                Assert.Throws<GearsException>(() => registry.CreateStorage("Sample", new JsonObject { ["root"] = root }, null, services));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public async Task Options_AreReadFromTheService_WithTheCredential()
        {
            var http = new FakeHttpHandler().Answer(HttpStatusCode.OK, "[\"Invoices\",\"Contracts\",\"Archive\"]");
            var secrets = new MemorySecrets().SetCredential("acme", new SampleCredentials { Account = "acme", Secret = "x" });
            using var services = IntegrationTestKit.Services(secrets, s => s.AddSingleton(http));

            var page = await Registry.OptionsAsync("sample-service.folders", new OptionsRequest(new JsonObject { ["credential"] = "acme" }, "c"), services, Token);

            Assert.Equal(["Invoices", "Contracts", "Archive"], page.Items.Select(i => i.Value));
            var request = Assert.Single(http.Requests);
            Assert.Equal("https://sample.test/folders", request.Uri!.ToString());
            Assert.Equal("acme:x", request.Headers["X-Sample"]);
            await Assert.ThrowsAsync<GearsException>(() => Registry.OptionsAsync("nope", new OptionsRequest(new JsonObject()), services, Token));
        }

        private static readonly IntegrationHttpOptions Quick = new() { BaseAddress = new Uri("https://api.test/"), RetryDelay = TimeSpan.FromMilliseconds(1) };

        [Fact]
        public async Task Http_SignsInEachTry_Once_AndHonorsRetryAfter()
        {
            var http = new FakeHttpHandler().Answer(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.Zero).Answer(HttpStatusCode.OK, "{}");
            using var client = IntegrationHttp.Create(BuiltInAuthentication.Instance, new ApiKeyCredentials { Key = "k1", Name = "X-Key" }, Quick, inner: http);

            using var response = await client.GetAsync("things", Token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, http.Requests.Count);
            Assert.All(http.Requests, r => Assert.Equal("k1", r.Headers["X-Key"]));
        }

        [Fact]
        public async Task Http_PutsAQueryKey_InOnce_OnEachTry()
        {
            var http = new FakeHttpHandler().Answer(HttpStatusCode.BadGateway).Answer(HttpStatusCode.OK);
            using var client = IntegrationHttp.Create(BuiltInAuthentication.Instance,
                new ApiKeyCredentials { Key = "k 2", In = ApiKeyPlacement.Query, Name = "api_key" }, Quick, inner: http);

            await client.GetAsync("things?page=2", Token);

            Assert.Equal(2, http.Requests.Count);
            Assert.All(http.Requests, r => Assert.Equal("https://api.test/things?page=2&api_key=k%202", r.Uri!.AbsoluteUri));
        }

        [Fact]
        public async Task Http_RetriesAPost_OnlyWhenTheServiceDidntTakeIt()
        {
            var http = new FakeHttpHandler()
                .Answer(HttpStatusCode.InternalServerError)
                .Answer(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.Zero).Answer(HttpStatusCode.Created);
            using var client = IntegrationHttp.Create(authenticate: null, Quick, inner: http);

            using var failed = await client.PostAsync("orders", new StringContent("{\"n\":1}"), Token);
            using var made = await client.PostAsync("orders", new StringContent("{\"n\":2}"), Token);

            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
            Assert.Equal(["{\"n\":1}", "{\"n\":2}", "{\"n\":2}"], http.Requests.Select(r => r.Body));
            Assert.Equal("text/plain; charset=utf-8", http.Requests[2].Headers["Content-Type"]);
        }

        [Fact]
        public async Task Http_GivesUp_AfterItsTries()
        {
            var http = new FakeHttpHandler { Otherwise = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) };
            using var client = IntegrationHttp.Create(authenticate: null, Quick with { MaxAttempts = 3 }, inner: http);

            using var response = await client.GetAsync("busy", Token);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(3, http.Requests.Count);
        }

        [Fact]
        public async Task Http_RetriesAFailedConnection_ForAGet_NotAPost()
        {
            var http = new FakeHttpHandler().Fail().Answer(HttpStatusCode.OK).Fail();
            using var client = IntegrationHttp.Create(authenticate: null, Quick, inner: http);

            using var got = await client.GetAsync("things", Token);
            await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("things", new StringContent("x"), Token));

            Assert.Equal(HttpStatusCode.OK, got.StatusCode);
            Assert.Equal(3, http.Requests.Count);
        }

        [Fact]
        public async Task Http_KeepsToItsRate()
        {
            var http = new FakeHttpHandler();
            using var client = IntegrationHttp.Create(authenticate: null, Quick with { RequestsPerSecond = 20 }, inner: http);
            var sw = System.Diagnostics.Stopwatch.StartNew();

            for (var i = 0; i < 4; i++)
                (await client.GetAsync("things", Token)).Dispose();

            Assert.True(sw.ElapsedMilliseconds >= 140, $"Four requests at 20 a second took {sw.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public async Task Http_Logs_WithoutTheQuery_OrTheCredentials()
        {
            var log = new ListLogger();
            var http = new FakeHttpHandler().Answer(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.Zero).Answer(HttpStatusCode.OK);
            using var client = IntegrationHttp.Create(BuiltInAuthentication.Instance,
                new ApiKeyCredentials { Key = "top-secret", In = ApiKeyPlacement.Query, Name = "key" }, Quick, log, http);

            await client.GetAsync("things?customer=42", Token);

            Assert.Equal(2, log.Messages.Count);
            Assert.All(log.Messages, m => Assert.StartsWith("GET https://api.test/things answered", m));
            Assert.DoesNotContain(log.Messages, m => m.Contains("top-secret") || m.Contains("customer"));
        }

        [Fact]
        public async Task BuiltInAuthentication_SignsBasicAndBearer()
        {
            var http = new FakeHttpHandler();
            using (var basic = IntegrationHttp.Create(BuiltInAuthentication.Instance, new BasicCredentials { User = "ann", Password = "pw" }, Quick, inner: http))
                await basic.GetAsync("a", Token);
            using (var bearer = IntegrationHttp.Create((r, t) => BuiltInAuthentication.Instance.ApplyAsync(r, (object)new BearerCredentials { Token = "tok" }, t), Quick, inner: http))
                await bearer.GetAsync("b", Token);

            Assert.Equal("Basic " + Convert.ToBase64String("ann:pw"u8.ToArray()), http.Requests[0].Headers["Authorization"]);
            Assert.Equal("Bearer tok", http.Requests[1].Headers["Authorization"]);
        }

        [Fact]
        public void IntegrationKeys_AreMadeFromNames()
        {
            Assert.Equal("microsoft-365", GearsIntegrationAttribute.KeyOf("Microsoft 365"));
            Assert.Equal("box", GearsIntegrationAttribute.KeyOf(" Box! "));
            Assert.Equal("google-drive", new GearsIntegrationAttribute("Google Drive").Key);
            Assert.Equal("gdrive", new GearsIntegrationAttribute("Google Drive") { Key = "gdrive" }.Key);
        }

        [Fact]
        public async Task CredentialTests_AreFound_AndRunWithAVaultCredential()
        {
            var secrets = new MemorySecrets()
                .SetCredential("good", new SampleCredentials { Account = "acme", Secret = "right" })
                .SetCredential("bad", new SampleCredentials { Account = "acme", Secret = "wrong" })
                .SetCredential("plain", new BasicCredentials { User = "u", Password = "p" });
            using var services = IntegrationTestKit.Services(secrets);

            Assert.True(Registry.HasTest("sample"));
            Assert.False(Registry.HasTest("basic"));
            Assert.Equal(new CredentialTestResult(true, "Signed in as acme."), await Registry.TestAsync("sample", "good", services, Token));
            Assert.False((await Registry.TestAsync("sample", "bad", services, Token)).Succeeded);
            await Assert.ThrowsAsync<GearsException>(() => Registry.TestAsync("basic", "plain", services, Token));
            await Assert.ThrowsAsync<GearsException>(() => Registry.TestAsync("sample", "plain", services, Token));
        }

        [Fact]
        public async Task TheWorkersCommands_TestCredentials_AndListOptions()
        {
            var http = new FakeHttpHandler().Answer(HttpStatusCode.OK, "[\"Invoices\",\"Archive\"]");
            var secrets = new MemorySecrets().SetCredential("acme", new SampleCredentials { Account = "acme", Secret = "right" });
            using var services = IntegrationTestKit.Services(secrets, s => s.AddSingleton(http));

            var tested = await IntegrationCommands.RunAsync("test-credential", ["gears-work", "test-credential", "sample", "acme"], Registry, services, Token);
            var options = await IntegrationCommands.RunAsync("options",
                ["gears-work", "options", "sample-service.folders", "--settings", "{\"credential\":\"acme\"}", "--filter", "arch"], Registry, services, Token);
            var missing = await IntegrationCommands.RunAsync("options", ["gears-work", "options", "nope"], Registry, services, Token);
            var short_ = await IntegrationCommands.RunAsync("test-credential", ["gears-work", "test-credential"], Registry, services, Token);

            Assert.True(tested["succeeded"]!.GetValue<bool>());
            Assert.Equal("Signed in as acme.", tested["message"]!.GetValue<string>());
            Assert.Equal(["Archive"], options["items"]!.AsArray().Select(i => i!["value"]!.GetValue<string>()));
            Assert.Contains("no options source nope", missing["error"]!.GetValue<string>());
            Assert.NotNull(short_["error"]);
            Assert.True(IntegrationCommands.Handles("options"));
            Assert.False(IntegrationCommands.Handles("drain"));
        }

        [Fact]
        public void WhatAWorkerDescribes_TheCatalogReadsBack()
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
            var types = NodeTypeRegistry.FromAssemblies(typeof(SampleCredentials).Assembly);
            var described = new JsonObject
            {
                ["nodeTypes"] = new JsonArray([.. types.Types.Select(t => (JsonNode)new JsonObject
                {
                    ["key"] = t.Key, ["name"] = t.Name, ["gather"] = t.Gather.ToString(), ["changesShape"] = false,
                    ["outputs"] = new JsonArray(), ["settings"] = JsonSerializer.SerializeToNode(t.Settings, json), ["integration"] = t.Integration
                })]),
                ["integrations"] = JsonSerializer.SerializeToNode(IntegrationCatalog.Describe(Registry), json)
            };

            var catalog = Ternary.Gears.Hosting.NodeCatalogs.Read("abc", described.ToJsonString());

            Assert.Equal("sample-service", catalog.NodeTypes.Single(t => t.Key == "SampleListFolder").Integration);
            var integration = Assert.Single(catalog.Integrations);
            Assert.Equal("sample-service", integration.Key);
            Assert.False(integration.Shipped);
            var shape = Assert.Single(integration.Credentials);
            Assert.True(shape.Testable);
            Assert.True(shape.Fields.Single(f => f.Name == "secret").Secret);
            Assert.Equal("Folder", Assert.Single(integration.Storages).Settings.Single(f => f.Name == "root").Label);
            Assert.Equal(["sample-service.folders"], integration.Options);
            Assert.Contains(IntegrationCatalog.BuiltInShapes, s => s.Key == "apiKey" && !s.Testable);
            Assert.Contains(IntegrationCatalog.BuiltInStorages, s => s.Kind == "Path");
        }

        [Fact]
        public void TheWorkersVault_DecryptsWithTheEnvironmentsKey()
        {
            var key = Ternary.Gears.Vault.VaultCipher.NewKey();
            List<Ternary.Gears.Vault.StoredSecret> rows =
            [
                new("Stripe.ApiKey", Ternary.Gears.Vault.VaultCipher.Encrypt(key, "Stripe.ApiKey", "sk_live")),
                new("Empty", null)
            ];

            var secrets = new Ternary.Gears.Vault.StoredSecrets(() => rows, Convert.ToBase64String(key));

            Assert.Equal("sk_live", secrets.Reveal("stripe.apikey"));
            Assert.Null(secrets.Reveal("Empty"));
            Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => secrets.Reveal("Nope")).Error);
            Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => new Ternary.Gears.Vault.StoredSecrets(() => rows, null).Reveal("Stripe.ApiKey")).Error);
            var other = Convert.ToBase64String(Ternary.Gears.Vault.VaultCipher.NewKey());
            Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => new Ternary.Gears.Vault.StoredSecrets(() => rows, other).Reveal("Stripe.ApiKey")).Error);
        }

        private sealed class ListLogger : ILogger
        {
            public List<string> Messages { get; } = [];
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Messages.Add(formatter(state, exception));
        }
    }
}
