using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 7, the exit test: File Categories and their grants in two
/// environments, each by its own groups and grants. HR's files are Finance's; Legal's are every
/// Editor's to see and add, but not to delete. Through Gears' file routes (the Studio's and
/// pages' uploads, typed as Fixed and Ask send them), pages' data, the app's own API, and a
/// folder rule in a Worker's scan. Real builds, two app processes and a Worker; needs the package
/// feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class FileCategoriesExitTests
{
    [Fact]
    public async Task Categories_and_their_grants_hold_in_each_environment_everywhere_files_go()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        var share = Path.Combine(Path.GetTempPath(), $"gears-categories-exit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(share, "Reviews"));
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Filed Office", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            await AddEnvironmentsAsync(owner, id, "Testing");
            await SaveFileCategoriesAsync(owner, id, "HR", "Legal");
            await SaveModelAsync(owner, id, new
            {
                models = new object[]
                {
                    new { name = "Review", fileType = true, fileCategory = "HR", properties = new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } } },
                    new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = false } } }
                }
            });
            // A connected storage whose /Reviews folder holds Reviews.
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Share", new { name = "Share", kind = "Path", rules = new[] { new { path = "/Reviews", fileType = "Review" } } }, Json));
            var alice = await MemberAsync(app, owner, id, "alice@example.com", "Editor");
            var bob = await MemberAsync(app, owner, id, "bob@example.com", "Editor");
            var carol = await MemberAsync(app, owner, id, "carol@example.com", "Editor");
            var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
                .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);

            // A page reading the files, through a shared query.
            var saved = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
            {
                name = "All files", shared = true, mode = "Builder", definition = JsonSerializer.Serialize(new { source = "Files", columns = new[] { "FileName" } }, Json)
            }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Drive", new
            {
                page = new
                {
                    name = "Drive",
                    data = new[] { new { id = "d-files", name = "files", query = saved, filters = Array.Empty<object>() } },
                    components = new object[] { new { id = "t", type = "table", name = "fileTable", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { data = new { item = "files", pageSize = 25 } } } }
                }
            }, Json));
            // Testing gets the same commit; each environment has its own Finance and grants.
            var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
            object Grant(string grantee, string kind, bool see = true, bool add = false, bool change = false, bool delete = false)
                => new { grantee, kind, permissions = new { see, add, change, move = false, delete, manageHolds = false } };
            async Task SetUpAsync(string env, string financeMember, params (string Category, object[] Grants)[] grants)
            {
                var groups = $"/api/projects/{id}/environments/{env}/groups";
                var finance = (await Ok<JsonElement>(await owner.PostAsJsonAsync(groups, new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
                await Ok<JsonElement>(await owner.PutAsync($"{groups}/{finance}/members/{members[financeMember]}", null));
                foreach (var (category, list) in grants)
                    await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/{env}/file-grants/{category}", new { grants = list }, Json));
            }
            // Development: HR is Finance's (Alice); Legal is every Editor's to see and add, not to delete.
            await SetUpAsync("development", "alice@example.com",
                ("HR", [Grant("Finance", "Group", add: true, change: true)]), ("Legal", [Grant("Editor", "Role", add: true)]));
            // Testing: HR is Finance's (Bob) to see only; Legal has no grants, so roles decide.
            await SetUpAsync("testing", "bob@example.com", ("HR", [Grant("Finance", "Group")]));

            HttpContent Body(string text) => new ByteArrayContent(Encoding.UTF8.GetBytes(text));
            string Files(string env) => $"/api/projects/{id}/environments/{env}/files";
            // As a page's File input sends them: Fixed (the type, its defaults) and Ask (the type and the fields filled in).
            string Typed(string env, string name, string type, object values)
                => $"{Files(env)}?fileName={name}&fileType={type}&values={Uri.EscapeDataString(JsonSerializer.Serialize(values, Json))}";
            async Task<string> UploadAsync(HttpClient client, string env, string name, string type, object values)
                => (await Ok<JsonElement>(await client.PostAsync(Typed(env, name, type, values), Body(name)))).GetProperty("id").GetString()!;
            static async Task<string?[]> ListedAsync(HttpClient client, string files)
                => [.. (await Ok<JsonElement>(await client.GetAsync(files))).EnumerateArray().Select(f => f.GetProperty("fileName").GetString()).Order()];

            // ---- Development ----
            var review = await UploadAsync(alice, "development", "review.pdf", "Review", new { });
            var lease = await UploadAsync(carol, "development", "lease.pdf", "Contract", new { counterparty = "Acme" });
            await Problem(await carol.PostAsync(Typed("development", "mine.pdf", "Review", new { }), Body("mine")), 403, "forbidden");
            Assert.Equal(["lease.pdf", "review.pdf"], await ListedAsync(alice, Files("development")));
            Assert.Equal(["lease.pdf"], await ListedAsync(carol, Files("development")));
            await Problem(await carol.GetAsync($"{Files("development")}/{review}/content"), 404, "not_found");
            await Problem(await carol.DeleteAsync($"{Files("development")}/{lease}"), 403, "forbidden");
            // Alice classifies out of HR into Legal (Change in HR, Add in Legal by the role's grant); now every Editor sees it.
            await Ok<JsonElement>(await alice.PutAsJsonAsync($"{Files("development")}/{review}/type", new { type = "Contract", values = new { counterparty = "Own" } }, Json));
            Assert.Equal(["lease.pdf", "review.pdf"], await ListedAsync(carol, Files("development")));
            // Taking it out of Legal needs Change there, which nobody below Builder was given; the owner moves it back.
            await Problem(await carol.PutAsJsonAsync($"{Files("development")}/{review}/type", new { type = "Review" }, Json), 403, "forbidden");
            await Problem(await alice.PutAsJsonAsync($"{Files("development")}/{review}/type", new { type = "Review" }, Json), 403, "forbidden");
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Files("development")}/{review}/type", new { type = "Review" }, Json));

            // Pages' data: the page (saved before the promotion) counts what each sees.
            async Task<int> PageCountAsync(HttpClient client, string env)
                => (await Ok<JsonElement>(await client.PostAsJsonAsync($"/api/projects/{id}/environments/{env}/page-data", new { page = "Drive", item = "files", skip = 0, take = 25 }, Json)))
                    .GetProperty("total").GetInt32();
            Assert.Equal(2, await PageCountAsync(alice, "development"));
            Assert.Equal(1, await PageCountAsync(carol, "development"));

            // The app's own API, through the proxy.
            var document = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
            var name = document.GetProperty("document").GetProperty("interface").GetString()!;
            name = name.StartsWith('I') ? name[1..] : name;
            var segment = string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
            string AppFiles(string env) => $"/apps/{id}/{env}/api/{segment}/files";
            foreach (var env in new[] { "development", "testing" })
                await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/{env}/app/start", null)));
            Assert.Equal("review.pdf", await alice.GetStringAsync($"{AppFiles("development")}/{review}"));
            Assert.Equal(HttpStatusCode.NotFound, (await carol.GetAsync($"{AppFiles("development")}/{review}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await carol.DeleteAsync($"{AppFiles("development")}/{lease}")).StatusCode);

            // A folder rule in a scan: a file put in /Reviews is a Review, Finance's.
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/storages/Share/location", new { settings = new { root = share } }, Json));
            File.WriteAllText(Path.Combine(share, "Reviews", "annual.pdf"), "annual");
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
            await WaitForAsync(async () =>
            {
                var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
                return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
            });
            var runId = (await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/storages/Share/scan", null))).GetProperty("runId").GetString();
            await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"))).GetProperty("status").GetString() == "Completed");
            Assert.Contains("annual.pdf", await ListedAsync(alice, Files("development")));
            Assert.DoesNotContain("annual.pdf", await ListedAsync(carol, Files("development")));

            // ---- Testing: its own Finance (Bob) and grants ----
            var testReview = await UploadAsync(owner, "testing", "test-review.pdf", "Review", new { });
            var testLease = await UploadAsync(carol, "testing", "test-lease.pdf", "Contract", new { counterparty = "Bold" });
            Assert.Equal(["test-lease.pdf", "test-review.pdf"], await ListedAsync(bob, Files("testing")));
            Assert.Equal(["test-lease.pdf"], await ListedAsync(alice, Files("testing")));
            // Bob only sees HR there; Alice, Finance in Development, isn't in Testing's.
            await Problem(await bob.PostAsync(Typed("testing", "bob.pdf", "Review", new { }), Body("bob")), 403, "forbidden");
            Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"{AppFiles("testing")}/{testReview}")).StatusCode);
            Assert.Equal("test-review.pdf", await bob.GetStringAsync($"{AppFiles("testing")}/{testReview}"));
            Assert.Equal(1, await PageCountAsync(alice, "testing"));
            // Legal has no grants in Testing: an Editor deletes as the role lets them.
            Assert.Equal(HttpStatusCode.OK, (await carol.DeleteAsync($"{Files("testing")}/{testLease}")).StatusCode);
            // Builders and the owner aren't limited anywhere.
            Assert.Equal(["test-review.pdf"], await ListedAsync(owner, Files("testing")));
        }
        finally
        {
            try { Directory.Delete(share, true); } catch (IOException) { }
        }
    }
}
