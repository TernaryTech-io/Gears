using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ternary.Gears.Records;
using Ternary.Gears.Sharing;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Connectors;

/// <summary>A connector package an administrator installed for the whole install (Connectors C5).</summary>
/// <param name="Id">The package id.</param>
/// <param name="Version">Its version: several of one package can be installed side by side.</param>
/// <param name="Feed">The feed it came from.</param>
/// <param name="Authors">Its authors, as its <c>.nuspec</c> says.</param>
/// <param name="Description">Its description, as its <c>.nuspec</c> says.</param>
/// <param name="Sha256">The package file's hash: a project's copy is this one when its hash is the same.</param>
/// <param name="Assembly">The assembly that's the connector.</param>
/// <param name="Key">The connector's key.</param>
/// <param name="Name">The connector's name.</param>
/// <param name="Installed">When it was installed.</param>
/// <param name="InstalledBy">Who installed it.</param>
public sealed record InstalledConnector(string Id, string Version, string Feed, string? Authors, string? Description, string Sha256,
    string Assembly, string Key, string Name, DateTime Installed, string InstalledBy);

/// <summary>An installed connector as Administration shows it: the package, what it provides, and why it couldn't be loaded.</summary>
/// <param name="Package">The package.</param>
/// <param name="Connector">What it provides; null when it couldn't be loaded.</param>
/// <param name="Problem">Why it couldn't be loaded.</param>
/// <param name="Projects">The projects that use it (any environment), by slug.</param>
public sealed record InstalledConnectorView(InstalledConnector Package, ConnectorInfo? Connector, string? Problem, IReadOnlyList<string> Projects);

/// <summary><c>installed.json</c> in the connectors folder: what's installed.</summary>
public sealed class InstalledConnectorsFile
{
    /// <summary>The packages, by id and version.</summary>
    public List<InstalledConnector> Connectors { get; set; } = [];
}

/// <summary>
/// The connectors an administrator installed for the install (Connectors C5, decision 2): a
/// package from a feed, published with its dependencies into the connectors folder
/// (<see cref="WorkspaceOptions.ConnectorsPath"/>) and loaded into a load context of its own
/// when the server first needs it. A project uses one by keeping the same package in
/// <c>.gears/nodes</c> (<see cref="ServerConnectors"/>): its Worker and app reference it as any
/// kept package, and the server runs its storage, database kinds, credential tests and pickers
/// itself, as it does S3's.
/// </summary>
public sealed class InstalledConnectors(IOptions<WorkspaceOptions> options, PackageFeeds feeds, ProjectWorkspace workspace, ILogger<InstalledConnectors> log)
{
    /// <summary>The project the server publishes a package with, in its folder.</summary>
    private const string HostName = "GearsConnectorHost";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _installing = new(1, 1);
    private readonly ConcurrentDictionary<string, Lazy<Assembly>> _loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The connectors folder.</summary>
    public string Root => Path.GetFullPath(options.Value.ConnectorsPath);

    private string IndexFile => Path.Combine(Root, "installed.json");

    /// <summary>A version's folder: its package and its assemblies.</summary>
    public string Folder(string id, string version) => Path.Combine(Root, id.ToLowerInvariant(), version.ToLowerInvariant());

    /// <summary>A version's package file.</summary>
    public string PackageFile(string id, string version) => Path.Combine(Folder(id, version), "package", $"{id.ToLowerInvariant()}.{version.ToLowerInvariant()}.nupkg");

    /// <summary>What's installed, by id, then version.</summary>
    public IReadOnlyList<InstalledConnector> List()
    {
        lock (_gate)
            return [.. Read().Connectors.OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Version, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>One installed version; null when it isn't installed.</summary>
    public InstalledConnector? Find(string id, string version)
        => List().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase) && string.Equals(c.Version, version, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The connector's assembly, loaded (once) into its own load context. What the server has
    /// itself (Ternary.Gears.Core, the framework, the shipped connectors' packages) comes from the
    /// server, so the connector's types are Gears' own; the rest from the version's folder.
    /// </summary>
    /// <exception cref="GearsException">Its files are gone or it can't be loaded.</exception>
    public Assembly Load(InstalledConnector connector)
    {
        var lazy = _loaded.GetOrAdd($"{connector.Id}/{connector.Version}", _ => new Lazy<Assembly>(() => LoadNow(connector)));
        try
        {
            return lazy.Value;
        }
        catch (GearsException)
        {
            // A failed load isn't kept: the files may be put back, or the server's admin may fix them.
            _loaded.TryRemove(new KeyValuePair<string, Lazy<Assembly>>($"{connector.Id}/{connector.Version}", lazy));
            throw;
        }
    }

    private Assembly LoadNow(InstalledConnector connector)
    {
        var lib = Path.Combine(Folder(connector.Id, connector.Version), "lib");
        var file = Path.Combine(lib, connector.Assembly + ".dll");
        if (!File.Exists(file))
            throw new GearsException(GearsError.Conflict, $"{connector.Id} {connector.Version}'s files are gone ({file}): install it again.");
        try
        {
            return new ConnectorLoadContext($"{connector.Id} {connector.Version}", lib).LoadFromAssemblyPath(file);
        }
        catch (Exception e) when (e is BadImageFormatException or FileLoadException or IOException)
        {
            throw new GearsException(GearsError.Conflict, $"{connector.Id} {connector.Version} can't be loaded: {e.Message}");
        }
    }

    /// <summary>Each installed version with what it provides (loading it), and the projects using it.</summary>
    public IReadOnlyList<InstalledConnectorView> Describe(Func<InstalledConnector, IReadOnlyList<string>> projects)
    {
        List<InstalledConnectorView> views = [];
        foreach (var connector in List())
        {
            try
            {
                var registry = ConnectorRegistry.FromAssemblies(Load(connector));
                var info = ConnectorCatalog.Describe(registry).FirstOrDefault(i => string.Equals(i.Key, connector.Key, StringComparison.OrdinalIgnoreCase));
                views.Add(new InstalledConnectorView(connector, info is null ? null : info with { Installed = true }, null, projects(connector)));
            }
            catch (Exception e) when (e is GearsException || IsLoadFailure(e))
            {
                views.Add(new InstalledConnectorView(connector, null, e.Message, projects(connector)));
            }
        }
        return views;
    }

    /// <summary>
    /// Installs package <paramref name="id"/> (at <paramref name="version"/>, or the newest stable)
    /// from <paramref name="feed"/> (or the first feed that has it): it must be a connector built
    /// against this Gears' Ternary.Gears.Core or an older one. It's published with its
    /// dependencies, loaded and checked: its keys mustn't be another connector's. Installing a
    /// version that's there with the same file does nothing.
    /// </summary>
    /// <exception cref="GearsException">No feed has it, it isn't a connector, it needs a newer Gears, it doesn't publish or load, or its keys are taken.</exception>
    public async Task<InstalledConnector> InstallAsync(GearsUser user, string id, string? version, string? feed, CancellationToken token = default)
    {
        var fetched = await feeds.FetchAsync(id, version, feed, "", token);
        var package = fetched.Package;
        var assembly = package.Connector
            ?? throw new GearsException(GearsError.Validation, $"{package.Id} {package.Version} isn't a connector: none of its assemblies has [assembly: GearsConnector].");
        var core = workspace.CoreVersion();
        if (LowerBound(package.CoreVersion) is { } needs && System.Version.TryParse(Numeric(core), out var have) && needs > have)
            throw new GearsException(GearsError.Validation,
                $"{package.Id} {package.Version} was built against Ternary.Gears.Core {package.CoreVersion}, newer than this Gears' {core}: update Gears, or install an older version.");
        var hash = Convert.ToHexString(SHA256.HashData(fetched.Bytes));

        await _installing.WaitAsync(token);
        try
        {
            if (Find(package.Id, package.Version) is { } there)
                return there.Sha256 == hash ? there
                    : throw new GearsException(GearsError.Conflict,
                        $"{package.Id} {package.Version} is installed already, from a different file than {fetched.Feed} has. Remove it first to install this one.");

            var folder = Folder(package.Id, package.Version);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            try
            {
                var file = PackageFile(package.Id, package.Version);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, fetched.Bytes, token);
                await PublishAsync(folder, package, core, token);

                Assembly loaded;
                ConnectorRegistry registry;
                try
                {
                    loaded = new ConnectorLoadContext($"{package.Id} {package.Version}", Path.Combine(folder, "lib"))
                        .LoadFromAssemblyPath(Path.Combine(folder, "lib", assembly + ".dll"));
                    registry = ConnectorRegistry.FromAssemblies(loaded);
                }
                catch (Exception e) when (IsLoadFailure(e))
                {
                    throw new GearsException(GearsError.Validation, $"{package.Id} {package.Version} can't be loaded by this Gears: {e.Message}");
                }
                var descriptor = registry.Connectors.FirstOrDefault(c => c.Assembly == loaded)
                    ?? throw new GearsException(GearsError.Validation, $"{package.Id} {package.Version}'s {assembly} has no connector the server can read.");
                CheckKeys(package.Id, loaded);

                var installed = new InstalledConnector(package.Id, package.Version, fetched.Feed, Meta(fetched.Bytes, "authors"), Meta(fetched.Bytes, "description"),
                    hash, assembly, descriptor.Key, descriptor.Name, DateTime.UtcNow, user.Name.Length > 0 ? user.Name : user.Email);
                _loaded[$"{installed.Id}/{installed.Version}"] = new Lazy<Assembly>(loaded);
                lock (_gate)
                {
                    var index = Read();
                    index.Connectors.Add(installed);
                    Write(index);
                }
                log.LogInformation("{User} installed the connector {Id} {Version} from {Feed}.", installed.InstalledBy, installed.Id, installed.Version, installed.Feed);
                return installed;
            }
            catch
            {
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
        finally
        {
            _installing.Release();
        }
    }

    /// <summary>
    /// Takes an installed version off: no project can add it any more, and the server stops running
    /// it. Its assemblies stay loaded until the server restarts; its files go when nothing holds them.
    /// </summary>
    /// <exception cref="GearsException">It isn't installed.</exception>
    public void Remove(string id, string version)
    {
        var connector = Find(id, version) ?? throw new GearsException(GearsError.NotFound, $"{id} {version} isn't installed.");
        lock (_gate)
        {
            var index = Read();
            index.Connectors.RemoveAll(c => string.Equals(c.Id, connector.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.Version, connector.Version, StringComparison.OrdinalIgnoreCase));
            Write(index);
        }
        _loaded.TryRemove($"{connector.Id}/{connector.Version}", out _);
        try { Directory.Delete(Folder(connector.Id, connector.Version), recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("{Id} {Version}'s files couldn't be deleted yet ({Reason}); delete {Folder} once the server has stopped.", connector.Id, connector.Version,
                e.Message, Folder(connector.Id, connector.Version));
        }
        log.LogInformation("The connector {Id} {Version} was removed.", connector.Id, connector.Version);
    }

    /// <summary>What reading a connector's assembly throws when it doesn't fit this Gears: a missing dependency, a type it doesn't have, two keys alike.</summary>
    internal static bool IsLoadFailure(Exception e)
        => e is ArgumentException or FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException
            or ReflectionTypeLoadException or MissingMemberException;

    /// <summary>A connector's keys (its own, its shapes', storages', database kinds' and pickers') mustn't be the shipped ones' or another package's.</summary>
    private void CheckKeys(string id, Assembly assembly)
    {
        List<Assembly> others = [.. ShippedConnectors.Assemblies];
        foreach (var other in List().Where(c => !string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()))
        {
            try { others.Add(Load(other)); }
            catch (GearsException) { }
        }
        foreach (var other in others)
            try { _ = ConnectorRegistry.FromAssemblies([other, assembly]); }
            catch (ArgumentException e)
            {
                throw new GearsException(GearsError.Conflict, $"{id} can't be installed beside {other.GetName().Name}: {e.Message}");
            }
    }

    /// <summary>
    /// Publishes the package with its dependencies, for the server's runtime, into the folder's
    /// <c>lib</c>, through a project of its own (nothing above it applies): from the version's
    /// package, Gears' package feed (Ternary.*) and the install's feeds. What the server has
    /// itself is left out: its own copy is the one loaded.
    /// </summary>
    private async Task PublishAsync(string folder, NodePackage package, string core, CancellationToken token)
    {
        var host = Path.Combine(folder, "host");
        Directory.CreateDirectory(host);
        await File.WriteAllTextAsync(Path.Combine(host, "Directory.Build.props"), "<Project />\n", token);
        await File.WriteAllTextAsync(Path.Combine(host, "Directory.Build.targets"), "<Project />\n", token);
        await File.WriteAllTextAsync(Path.Combine(host, "Directory.Packages.props"),
            "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>\n", token);
        await File.WriteAllTextAsync(Path.Combine(host, $"{HostName}.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- Written by Gears to publish an installed connector with its dependencies. -->
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableDefaultItems>false</EnableDefaultItems>
                <ImplicitUsings>disable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="{Escape(package.Id)}" Version="[{Escape(package.Version)}]" />
                <PackageReference Include="{NodePackageFile.CorePackage}" Version="{Escape(core)}" />
              </ItemGroup>
            </Project>

            """, token);
        var config = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n")
            .Append("    <add key=\"installing\" value=\"").Append(Escape(Path.GetDirectoryName(PackageFile(package.Id, package.Version))!)).Append("\" />\n")
            .Append("    <add key=\"gears\" value=\"").Append(Escape(workspace.PackageFeed())).Append("\" />\n");
        var all = feeds.Feeds();
        for (var i = 0; i < all.Count; i++)
            config.Append("    <add key=\"feed").Append(i).Append("\" value=\"").Append(Escape(all[i].Source)).Append("\" />\n");
        config.Append("  </packageSources>\n");
        // A folder feed takes no sign-in. NuGet refuses one with an empty user name, and a feed with
        // only a token (Gitea, GitHub, Azure DevOps) takes any, so it gets "token".
        var credentials = all.Select((f, i) => (Feed: f, Key: $"feed{i}"))
            .Where(f => (f.Feed.UserName is not null || f.Feed.Password is not null)
                && Uri.TryCreate(f.Feed.Source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            .ToList();
        if (credentials.Count > 0)
        {
            config.Append("  <packageSourceCredentials>\n");
            foreach (var (source, key) in credentials)
                config.Append("    <").Append(key).Append(">\n")
                    .Append("      <add key=\"Username\" value=\"").Append(Escape(source.UserName ?? "token")).Append("\" />\n")
                    .Append("      <add key=\"ClearTextPassword\" value=\"").Append(Escape(feeds.Password(source) ?? "")).Append("\" />\n")
                    .Append("    </").Append(key).Append(">\n");
            config.Append("  </packageSourceCredentials>\n");
        }
        config.Append("</configuration>\n");
        await File.WriteAllTextAsync(Path.Combine(host, "nuget.config"), config.ToString(), token);

        var lib = Path.Combine(folder, "lib");
        ProcessResult result;
        try
        {
            result = await workspace.PublishAsync(host, lib, PortableRuntime(), null, token);
        }
        finally
        {
            // Its nuget.config has the feeds' passwords.
            try { Directory.Delete(host, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (!result.Succeeded)
        {
            var errors = result.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Distinct().Take(5).ToList();
            throw new GearsException(GearsError.Validation,
                $"{package.Id} {package.Version} couldn't be restored with its dependencies: {(errors.Count > 0 ? string.Join(" ", errors) : result.Output.Trim())}");
        }
        foreach (var file in Directory.EnumerateFiles(lib))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (Path.GetFileName(file).StartsWith(HostName + ".", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(file).Equals(".dll", StringComparison.OrdinalIgnoreCase) && ConnectorLoadContext.IsShared(name))
                File.Delete(file);
        }
    }

    /// <summary>
    /// The server's runtime as a portable identifier (<c>linux-x64</c>, <c>win-arm64</c>): a .NET
    /// built by a Linux distribution can name the distribution, which a restore doesn't know.
    /// </summary>
    internal static string PortableRuntime()
    {
        var reported = RuntimeInformation.RuntimeIdentifier;
        if (reported.StartsWith("linux-", StringComparison.Ordinal) || reported.StartsWith("win-", StringComparison.Ordinal)
            || reported.StartsWith("osx-", StringComparison.Ordinal))
            return reported;
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : reported.Contains("musl", StringComparison.Ordinal) ? "linux-musl" : "linux";
        return $"{os}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
    }

    /// <summary>A <c>.nuspec</c> metadata value of the package.</summary>
    private static string? Meta(byte[] bytes, string name)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes), System.IO.Compression.ZipArchiveMode.Read);
        var nuspec = zip.Entries.FirstOrDefault(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        if (nuspec is null)
            return null;
        using var stream = nuspec.Open();
        var metadata = System.Xml.Linq.XDocument.Load(stream).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
        return metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } value ? value : null;
    }

    /// <summary>A version range's lower bound (<c>10.0.5</c>, <c>[10.0.5, )</c>); null when it has none.</summary>
    internal static System.Version? LowerBound(string range)
        => System.Version.TryParse(Numeric(range.Trim().TrimStart('[', '(').Split(',')[0].Trim()), out var version) ? version : null;

    /// <summary>A version's numbers, without a prerelease or build label.</summary>
    private static string Numeric(string version) => version.Split('-', '+')[0];

    private InstalledConnectorsFile Read()
    {
        if (!File.Exists(IndexFile))
            return new();
        try
        {
            return JsonSerializer.Deserialize<InstalledConnectorsFile>(File.ReadAllText(IndexFile), Json) ?? new();
        }
        catch (JsonException e)
        {
            log.LogError(e, "{File} can't be read: no connectors are installed until it's fixed.", IndexFile);
            return new();
        }
    }

    private void Write(InstalledConnectorsFile index)
    {
        Directory.CreateDirectory(Root);
        var temporary = IndexFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(index, Json) + "\n");
        File.Move(temporary, IndexFile, overwrite: true);
    }

    private static string Escape(string value) => System.Security.SecurityElement.Escape(value)!;
}

/// <summary>
/// An installed connector's load context: its own dependencies from its folder, and everything the
/// server has itself from the server, so its types are Gears' own and a connector can't replace
/// one of the server's assemblies.
/// </summary>
internal sealed class ConnectorLoadContext(string name, string folder) : AssemblyLoadContext(name, isCollectible: false)
{
    private static readonly Lazy<HashSet<string>> HostAssemblies = new(() =>
        [.. ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(Path.GetFileNameWithoutExtension).OfType<string>()]);

    /// <summary>Whether the server has an assembly of that name itself: then its copy is the one used.</summary>
    public static bool IsShared(string name)
        => HostAssemblies.Value.Contains(name, StringComparer.OrdinalIgnoreCase)
            || Default.Assemblies.Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is null)
            return null;
        // The server's copy by its name, whatever its version: a connector built against Core
        // 10.0.6 uses the server's Core, which may say 1.0.0 (a build without a version) or later.
        if (IsShared(assemblyName.Name))
            return Default.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                ?? Default.LoadFromAssemblyName(new AssemblyName(assemblyName.Name));
        var file = Path.Combine(folder, assemblyName.Name + ".dll");
        return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        foreach (var candidate in new[] { unmanagedDllName, $"{unmanagedDllName}.dll", $"lib{unmanagedDllName}.so", $"{unmanagedDllName}.so", $"lib{unmanagedDllName}.dylib" })
        {
            var file = Path.Combine(folder, candidate);
            if (File.Exists(file))
                return LoadUnmanagedDllFromPath(file);
        }
        return IntPtr.Zero;
    }
}

/// <summary>
/// What the server runs itself for a project's environment (Connectors C5): the built-ins, the
/// shipped connectors, and each installed connector the environment keeps in
/// <c>.gears/nodes</c> (Development's working copy, another environment's checkout), when the
/// kept file is the installed one (the same hash). Any other kept package is the project's own,
/// run in its Worker.
/// </summary>
public sealed class ServerConnectors(InstalledConnectors installed, ProjectWorkspace workspace, ILogger<ServerConnectors> log)
{
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written, string Hash)> _hashes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConnectorRegistry> _registries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<ConnectorRegistry> Shipped = new(ShippedConnectors.Registry);

    /// <summary>The installed connectors the environment uses: the ones it keeps the same package of.</summary>
    public IReadOnlyList<InstalledConnector> InUse(GearsProject project, EnvironmentSlug slug)
        => InUse(slug.IsDevelopment ? workspace.Root(project) : workspace.DeploymentFolder(project, slug));

    /// <summary>The installed connectors a checkout (<paramref name="root"/>) keeps the same package of.</summary>
    public IReadOnlyList<InstalledConnector> InUse(string root)
    {
        var all = installed.List();
        if (all.Count == 0)
            return [];
        var folder = Path.Combine(root, NodePackageFile.Folder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(folder))
            return [];
        var hashes = Directory.EnumerateFiles(folder, "*.nupkg").Select(Hash).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. all.Where(c => hashes.Contains(c.Sha256))];
    }

    /// <summary>The registry of what the server runs for the environment.</summary>
    public ConnectorRegistry Registry(GearsProject project, EnvironmentSlug slug)
    {
        var used = InUse(project, slug);
        if (used.Count == 0)
            return Shipped.Value;
        var key = string.Join('|', used.Select(c => $"{c.Id}/{c.Version}").Order(StringComparer.OrdinalIgnoreCase));
        if (_registries.TryGetValue(key, out var kept))
            return kept;
        List<Assembly> assemblies = [.. ShippedConnectors.Assemblies];
        foreach (var connector in used)
        {
            try { assemblies.Add(installed.Load(connector)); }
            catch (GearsException e) { log.LogWarning("{Id} {Version} isn't run on the server: {Reason}", connector.Id, connector.Version, e.Message); }
        }
        ConnectorRegistry registry;
        try { registry = ConnectorRegistry.FromAssemblies(assemblies); }
        catch (Exception e) when (InstalledConnectors.IsLoadFailure(e))
        {
            // Two of the project's installed connectors clash, or one no longer fits this Gears: only the shipped ones run here.
            log.LogWarning("{Project}'s installed connectors can't run together on the server: {Reason}", project.Name, e.Message);
            return Shipped.Value;
        }
        return _registries.GetOrAdd(key, registry);
    }

    /// <summary>The projects whose repository or environment checkouts keep the installed connector, by slug.</summary>
    public IReadOnlyList<string> UsedBy(InstalledConnector connector, IEnumerable<GearsProject> projects)
    {
        List<string> slugs = [];
        foreach (var project in projects)
        {
            // The repository (Development), and each other environment's checkout.
            var deployments = Path.GetDirectoryName(workspace.DeploymentFolder(project, EnvironmentSlug.Development))!;
            var roots = new[] { workspace.Root(project) }
                .Concat(Directory.Exists(deployments) ? Directory.EnumerateDirectories(deployments) : []);
            if (roots.Any(root => InUse(root).Any(c => c.Sha256 == connector.Sha256)))
                slugs.Add(project.Slug);
        }
        return slugs;
    }

    /// <summary>A package file's hash, kept while the file is unchanged.</summary>
    private string? Hash(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (_hashes.TryGetValue(file, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc)
                return known.Hash;
            using var stream = File.OpenRead(file);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            _hashes[file] = (info.Length, info.LastWriteTimeUtc, hash);
            return hash;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
