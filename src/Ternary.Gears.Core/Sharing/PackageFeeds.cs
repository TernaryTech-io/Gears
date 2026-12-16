using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Sharing;

/// <summary>A feed as Administration shows it: never its password, only whether it has one.</summary>
public sealed record PackageFeedView(string Name, string Source, string? UserName, bool HasPassword);

/// <summary>A feed to keep: a password of null keeps the one it has (by its name), and <c>ClearPassword</c> takes it off.</summary>
public sealed record PackageFeedInput(string Name, string Source, string? UserName, string? Password, bool ClearPassword = false);

/// <summary>A node package fetched from a feed: its file, what it is, and the feed that gave it.</summary>
public sealed record FetchedPackage(byte[] Bytes, NodePackage Package, string Feed);

/// <summary>
/// The install's NuGet feeds (Project-Export-Plan step 6): nuget.org unless others are set, each
/// a v3 service index or a folder of <c>.nupkg</c> files, a private one with a user name and a
/// password or token (protected at rest). Fetches a node package by id (and version, or the
/// newest stable one) from a named feed, or the first that has it; what it fetches is checked as
/// a pushed package is (<see cref="NodePackageFile.Read"/>).
/// </summary>
public sealed class PackageFeeds(IDataSourceProvider<IGearsRecord, Key> db, ISecretProtector protector, IHttpClientFactory http)
{
    /// <summary>The HTTP client's name.</summary>
    public const string ClientName = "gears-package-feeds";

    /// <summary>The feed there is until others are set.</summary>
    public static readonly GearsPackageFeed NuGetOrg = new() { Name = "nuget.org", Source = "https://api.nuget.org/v3/index.json" };

    private List<GearsPackageFeed> Stored() => [.. db.Find<GearsPackageFeed>(q => q.ToList()).OrderBy(f => f.Order).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The feeds, in the order they're tried.</summary>
    public IReadOnlyList<GearsPackageFeed> Feeds() => Stored() is { Count: > 0 } stored ? stored : [NuGetOrg];

    /// <summary>The feeds as Administration shows them.</summary>
    public IReadOnlyList<PackageFeedView> List()
        => [.. Feeds().Select(f => new PackageFeedView(f.Name, f.Source, f.UserName, !string.IsNullOrEmpty(f.Password)))];

    /// <summary>Keeps <paramref name="feeds"/>, in their order, in place of the feeds there were.</summary>
    /// <exception cref="GearsException">A feed has no name, two have one name, or one's source isn't an http(s) address or a folder's full path.</exception>
    public IReadOnlyList<PackageFeedView> Save(IReadOnlyList<PackageFeedInput> feeds)
    {
        List<string> problems = [];
        if (feeds.Count == 0)
            problems.Add("Keep at least one feed (nuget.org, say).");
        foreach (var feed in feeds)
        {
            if (string.IsNullOrWhiteSpace(feed.Name))
                problems.Add("Name each feed.");
            if (!IsSource(feed.Source))
                problems.Add($"{feed.Name}'s source must be an http(s) address (a v3 index.json) or a folder's full path.");
        }
        foreach (var twice in feeds.GroupBy(f => f.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            problems.Add($"Two feeds are named {twice.Key}.");
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join('\n', problems.Distinct()));

        var before = Stored();
        foreach (var old in before)
            db.Delete(old);
        var order = 0;
        foreach (var feed in feeds)
        {
            var kept = before.FirstOrDefault(b => string.Equals(b.Name, feed.Name.Trim(), StringComparison.OrdinalIgnoreCase))?.Password;
            db.Insert(new GearsPackageFeed
            {
                Name = feed.Name.Trim(), Source = feed.Source.Trim(), UserName = string.IsNullOrWhiteSpace(feed.UserName) ? null : feed.UserName.Trim(),
                Password = feed.ClearPassword ? null : !string.IsNullOrEmpty(feed.Password) ? protector.Protect(feed.Password) : kept,
                Order = order++
            });
        }
        return List();
    }

    /// <summary>A feed's password or token, unprotected, for a <c>nuget.config</c> Gears writes and deletes (installing a connector); null for none.</summary>
    public string? Password(GearsPackageFeed feed) => feed.Password is null ? null : protector.Unprotect(feed.Password);

    private static bool IsSource(string? source)
        => !string.IsNullOrWhiteSpace(source)
            && (Uri.TryCreate(source.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) || Path.IsPathFullyQualified(source.Trim()));

    /// <summary>
    /// The node package <paramref name="id"/> at <paramref name="version"/> (the newest stable one
    /// when none's given), from <paramref name="feed"/> when it's one of the feeds, else from the
    /// first feed that has it; checked as a pushed one is.
    /// </summary>
    /// <exception cref="GearsException">No feed has it, or it isn't a node package this project can take.</exception>
    public async Task<FetchedPackage> FetchAsync(string id, string? version, string? feed, string rootNamespace, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new GearsException(GearsError.Validation, "Name the package.");
        id = id.Trim();
        version = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        var feeds = Feeds();
        var named = feed is null ? null : feeds.FirstOrDefault(f => string.Equals(f.Name, feed, StringComparison.OrdinalIgnoreCase));
        List<string> tried = [];
        foreach (var source in named is not null ? [named, .. feeds.Where(f => f != named)] : feeds)
        {
            byte[]? bytes;
            try
            {
                bytes = await DownloadAsync(source, id, version, token);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !token.IsCancellationRequested)
            {
                tried.Add($"{source.Name} ({e.Message})");
                continue;
            }
            if (bytes is null)
            {
                tried.Add(source.Name);
                continue;
            }
            var package = NodePackageFile.Read(bytes, rootNamespace);
            if (!string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase))
                throw new GearsException(GearsError.Validation, $"{source.Name} gave {package.Id} for {id}.");
            return new FetchedPackage(bytes, package, source.Name);
        }
        throw new GearsException(GearsError.NotFound, $"{id}{(version is null ? "" : $" {version}")} isn't on {string.Join(", ", tried)}.");
    }

    /// <summary>The package's file from one feed; null when it hasn't it.</summary>
    private async Task<byte[]?> DownloadAsync(GearsPackageFeed feed, string id, string? version, CancellationToken token)
    {
        if (Path.IsPathFullyQualified(feed.Source))
            return await FromFolderAsync(feed.Source, id, version, token);

        using var client = http.CreateClient(ClientName);
        if (feed.UserName is not null || feed.Password is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{feed.UserName}:{(feed.Password is null ? "" : protector.Unprotect(feed.Password))}")));
        var index = JsonNode.Parse(await client.GetStringAsync(feed.Source, token));
        var baseAddress = (index?["resources"] as JsonArray ?? [])
            .FirstOrDefault(r => r?["@type"]?.GetValue<string>() is { } type && type.StartsWith("PackageBaseAddress/3.0.0", StringComparison.Ordinal))?["@id"]?.GetValue<string>()
            ?? throw new HttpRequestException("its index has no package base address");
        if (!baseAddress.EndsWith('/'))
            baseAddress += "/";
        var lower = id.ToLowerInvariant();
        if (version is null)
        {
            using var versions = await client.GetAsync($"{baseAddress}{lower}/index.json", token);
            if (versions.StatusCode == HttpStatusCode.NotFound)
                return null;
            versions.EnsureSuccessStatusCode();
            var listed = (JsonNode.Parse(await versions.Content.ReadAsStringAsync(token))?["versions"] as JsonArray ?? []).Select(v => v?.GetValue<string>()).OfType<string>().ToList();
            version = Newest(listed);
            if (version is null)
                return null;
        }
        var at = version.ToLowerInvariant();
        using var response = await client.GetAsync($"{baseAddress}{lower}/{at}/{lower}.{at}.nupkg", HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > NodePackageFile.MaxBytes)
            throw new GearsException(GearsError.Validation, $"{id} {version} is over {NodePackageFile.MaxBytes / 1024 / 1024} MB.");
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        return bytes.Length > NodePackageFile.MaxBytes
            ? throw new GearsException(GearsError.Validation, $"{id} {version} is over {NodePackageFile.MaxBytes / 1024 / 1024} MB.")
            : bytes;
    }

    /// <summary>A folder feed: <c>{id}.{version}.nupkg</c> in it, or under <c>{id}/{version}/</c> (as a local NuGet feed keeps them).</summary>
    private static async Task<byte[]?> FromFolderAsync(string folder, string id, string? version, CancellationToken token)
    {
        if (!Directory.Exists(folder))
            throw new IOException($"there's no folder {folder}");
        var prefix = id + ".";
        var found = Directory.EnumerateFiles(folder, "*.nupkg", SearchOption.AllDirectories)
            .Select(f => (File: f, Name: Path.GetFileNameWithoutExtension(f)))
            .Where(f => f.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && char.IsDigit(f.Name[prefix.Length..].FirstOrDefault()))
            .Select(f => (f.File, Version: f.Name[prefix.Length..]))
            .ToList();
        version ??= Newest([.. found.Select(f => f.Version)]);
        var file = found.FirstOrDefault(f => string.Equals(f.Version, version, StringComparison.OrdinalIgnoreCase)).File;
        return file is null ? null : await File.ReadAllBytesAsync(file, token);
    }

    /// <summary>The newest stable version (the newest prerelease when there's no stable one); null for none.</summary>
    public static string? Newest(IReadOnlyCollection<string> versions)
    {
        static (int[] Numbers, string? Pre) Parse(string v)
        {
            var dash = v.IndexOf('-');
            var core = (dash < 0 ? v : v[..dash]).Split('+')[0];
            return ([.. core.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0)], dash < 0 ? null : v[(dash + 1)..]);
        }
        static int Compare(string a, string b)
        {
            var (x, xp) = Parse(a);
            var (y, yp) = Parse(b);
            for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
                if (c != 0)
                    return c;
            }
            return xp is null ? (yp is null ? 0 : 1) : yp is null ? -1 : string.CompareOrdinal(xp, yp);
        }
        var stable = versions.Where(v => !v.Contains('-')).ToList();
        var pool = stable.Count > 0 ? stable : [.. versions];
        return pool.Count == 0 ? null : pool.Aggregate((a, b) => Compare(a, b) >= 0 ? a : b);
    }
}
