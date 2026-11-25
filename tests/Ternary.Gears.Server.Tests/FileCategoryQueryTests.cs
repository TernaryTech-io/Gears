using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 4c: queries read only the files the caller may see. Files as the
/// main source are filtered; joined to a record, a hidden file just isn't joined (the join's own
/// condition), so the record stays. Real builds and an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileCategoryQueryTests
{
    [Fact]
    public async Task Queries_read_only_the_files_the_caller_may_see()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Queried files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveFileCategoriesAsync(owner, id, "HR", "Legal");
        static object Fields() => new object[] { new { name = "Note", type = "String", maxLength = 100, nullable = true } };
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "ProjectRecord", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = Fields() },
                new { name = "Review", fileType = true, fileCategory = "HR", properties = Fields() }
            }
        });
        var finance = await MemberAsync(app, owner, id, "finance@example.com", "Editor");
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
        var env = $"/api/projects/{id}/environments/development";
        var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"{env}/groups/{group}/members/{members["finance@example.com"]}", null));

        // Three projects, through the app.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
        Dictionary<string, string> projects = [];
        foreach (var number in new[] { "1042", "2001", "3003" })
            projects[number] = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/apps/{id}/development/api/queried-files/project-record", new { number }, Json)))
                .GetProperty("id").ToString();

        // A lease (Legal), a review (HR) and a memo (Unclassified). 1042 has all three; 3003 only the review.
        var files = $"{env}/files";
        async Task<string> UploadAsync(string name, string? type, params string[] linkedTo)
        {
            var file = (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}", new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("id").GetString()!;
            if (type is not null)
                await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{file}/type", new { type }, Json));
            foreach (var number in linkedTo)
                await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{file}/links", new { model = "ProjectRecord", record = projects[number] }, Json));
            return file;
        }
        await UploadAsync("lease.pdf", "Contract", "1042");
        await UploadAsync("review.pdf", "Review", "1042", "3003");
        await UploadAsync("memo.txt", null, "1042");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/HR", new
        {
            grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = false, move = false, delete = false, manageHolds = false } } }
        }, Json));

        static async Task<List<string>> RowsAsync(HttpClient client, string id, object query)
            => [.. (await Ok<JsonElement>(await client.PostAsJsonAsync($"/api/projects/{id}/query/run", query, Json))).GetProperty("result").GetProperty("rows").EnumerateArray()
                .Select(r => string.Join("|", r.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? "" : v.ToString())))];
        object FilesQuery() => new { source = "Files", columns = new[] { "FileName" }, sort = new[] { new { field = "FileName", descending = false } } };
        object ProjectsQuery() => new
        {
            source = "ProjectRecord",
            joins = new[] { new { name = "Files", relation = "Files", kind = "Left" } },
            columns = new[] { "Number", "Files.FileName" },
            sort = new[] { new { field = "Number", descending = false }, new { field = "Files.FileName", descending = false } }
        };

        // Files as the main source: HR's review is Finance's only.
        Assert.Equal(["lease.pdf", "memo.txt", "review.pdf"], await RowsAsync(finance, id, FilesQuery()));
        Assert.Equal(["lease.pdf", "memo.txt"], await RowsAsync(editor, id, FilesQuery()));
        // Joined to the projects: the review isn't joined for the editor, and 3003 stays, without a file.
        Assert.Equal(["1042|lease.pdf", "1042|memo.txt", "1042|review.pdf", "2001|", "3003|review.pdf"], await RowsAsync(finance, id, ProjectsQuery()));
        // (A record's files go through their links: the hidden review's link is still joined, so 1042 has a row without a file.)
        Assert.Equal(["1042|", "1042|lease.pdf", "1042|memo.txt", "2001|", "3003|"], await RowsAsync(editor, id, ProjectsQuery()));
        // Builders see every file.
        Assert.Equal(["lease.pdf", "memo.txt", "review.pdf"], await RowsAsync(owner, id, FilesQuery()));

        // A model limited to a group (S6a step 4) is refused through a join along a relation too, which names no source until it's worked out.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model-access", new
        {
            models = new Dictionary<string, object> { ["Contract"] = new Dictionary<string, object> { ["Finance"] = new { read = true } } }
        }, Json));
        object WithContracts() => new
        {
            source = "Files",
            joins = new[] { new { name = "Terms", relation = "Contract", kind = "Left" } },
            columns = new[] { "FileName", "Terms.Note" }
        };
        await Problem(await editor.PostAsJsonAsync($"/api/projects/{id}/query/run", WithContracts(), Json), 403, "forbidden");
        Assert.Equal(3, (await RowsAsync(finance, id, WithContracts())).Count);
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model-access", new { models = new Dictionary<string, object>() }, Json));

        // Pages' data, likewise: a page reading the files.
        var saved = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "All files", shared = true, mode = "Builder", definition = JsonSerializer.Serialize(FilesQuery(), Json)
        }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Drive", new
        {
            page = new
            {
                name = "Drive",
                data = new[] { new { id = "d-files", name = "files", query = saved, filters = Array.Empty<object>() } },
                components = new object[]
                {
                    new { id = "t", type = "table", name = "fileTable", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { data = new { item = "files", pageSize = 25 } } }
                }
            }
        }, Json));
        var data = $"{env}/page-data";
        Assert.Equal(3, (await Ok<JsonElement>(await finance.PostAsJsonAsync(data, new { page = "Drive", item = "files", skip = 0, take = 25 }, Json))).GetProperty("total").GetInt32());
        Assert.Equal(2, (await Ok<JsonElement>(await editor.PostAsJsonAsync(data, new { page = "Drive", item = "files", skip = 0, take = 25 }, Json))).GetProperty("total").GetInt32());
    }
}
