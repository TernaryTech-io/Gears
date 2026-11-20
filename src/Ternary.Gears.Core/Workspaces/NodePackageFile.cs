using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Ternary.Gears.Workspaces;

/// <summary>A package the node package depends on, as its <c>.nuspec</c> gives it (a version or a range).</summary>
public sealed record NodePackageDependency(string Id, string Version);

/// <summary>
/// A node package (<c>.nupkg</c>), as read from its <c>.nuspec</c> and file list: what the server
/// checks before keeping it in <c>.gears/nodes</c>. Nothing in it is loaded or run here.
/// </summary>
/// <param name="Id">The package id.</param>
/// <param name="Version">Its version.</param>
/// <param name="Framework">The <c>lib/</c> folder the Worker uses (<c>net10.0</c>).</param>
/// <param name="Assemblies">The assemblies there, by file name.</param>
/// <param name="Dependencies">Its dependencies for that framework, besides the Ternary packages the Worker has.</param>
/// <param name="CoreVersion">The Ternary.Gears.Core version it was built against.</param>
public sealed record NodePackage(string Id, string Version, string Framework, IReadOnlyList<string> Assemblies,
    IReadOnlyList<NodePackageDependency> Dependencies, string CoreVersion)
{
    /// <summary>Its assemblies' names, without <c>.dll</c>: what a node type's <c>Assembly</c> says.</summary>
    public IEnumerable<string> AssemblyNames => Assemblies.Select(Path.GetFileNameWithoutExtension)!;
}

/// <summary>Reads and checks node packages, and takes their assemblies out for a Worker's build.</summary>
public static partial class NodePackageFile
{
    /// <summary>Where the packages are kept, from the repository's root: one <c>{Id}.nupkg</c> per package.</summary>
    public const string Folder = ".gears/nodes";

    /// <summary>The largest package the server keeps.</summary>
    public const int MaxBytes = 25 * 1024 * 1024;

    /// <summary>The most a package's files may take once unpacked, so a crafted one can't fill the disk.</summary>
    private const long MaxUnpacked = 200L * 1024 * 1024;

    private const int MaxEntries = 5000;

    /// <summary>The frameworks the Worker (net10.0) can use, best first.</summary>
    private static readonly string[] Frameworks = ["net10.0", "net9.0", "net8.0", "netstandard2.1", "netstandard2.0"];

    /// <summary>The engine's package: a node package must use it, and the Worker supplies it.</summary>
    public const string CorePackage = "Ternary.Gears.Core";

    /// <summary>The file a package is kept in.</summary>
    public static string FileName(string id) => $"{id}.nupkg";

    /// <summary>Reads and checks a package.</summary>
    /// <param name="bytes">The <c>.nupkg</c>.</param>
    /// <param name="rootNamespace">The project's namespace: its own assemblies' names aren't a package's to take.</param>
    /// <exception cref="GearsException">It isn't a node package the Worker can use; the message says why.</exception>
    public static NodePackage Read(byte[] bytes, string rootNamespace)
    {
        if (bytes.Length == 0)
            throw Invalid("The package is empty.");
        if (bytes.Length > MaxBytes)
            throw Invalid($"The package is {bytes.Length / 1024 / 1024} MB; the most the server keeps is {MaxBytes / 1024 / 1024} MB.");
        ZipArchive zip;
        try { zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw Invalid("That isn't a NuGet package (.nupkg)."); }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries)
                throw Invalid($"The package has {zip.Entries.Count} files; the most is {MaxEntries}.");
            if (zip.Entries.Sum(e => e.Length) > MaxUnpacked)
                throw Invalid($"The package unpacks to more than {MaxUnpacked / 1024 / 1024} MB.");
            var nuspecs = zip.Entries.Where(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).ToList();
            if (nuspecs.Count != 1)
                throw Invalid("That isn't a NuGet package: it has no .nuspec. Make it with dotnet pack (gears nodes push does).");
            XDocument nuspec;
            try
            {
                using var stream = nuspecs[0].Open();
                nuspec = XDocument.Load(stream);
            }
            catch (System.Xml.XmlException ex) { throw Invalid($"Its .nuspec can't be read: {ex.Message}"); }
            var metadata = nuspec.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata")
                ?? throw Invalid("Its .nuspec has no metadata.");
            string? Meta(string name) => metadata.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
            var id = Meta("id") ?? "";
            var version = Meta("version") ?? "";
            if (!PackageId().IsMatch(id))
                throw Invalid($"\"{id}\" isn't a package id the server takes: letters, digits, dots, dashes and underscores, up to 100.");
            if (!PackageVersion().IsMatch(version))
                throw Invalid($"\"{version}\" isn't a package version (such as 1.2.0 or 1.2.0-beta.1).");
            if (Reserved(id, rootNamespace))
                throw Invalid($"{id} is a name Gears uses for its own packages or the project's. Give the package another PackageId.");

            var lib = zip.Entries.Where(e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && e.Name.Length > 0).ToList();
            var framework = Frameworks.FirstOrDefault(f => lib.Any(e => Segment(e.FullName, 1).Equals(f, StringComparison.OrdinalIgnoreCase)))
                ?? throw Invalid(lib.Count == 0
                    ? $"{id} has no assemblies (lib/). Is it a class library?"
                    : $"{id} has no assemblies for net10.0 (its lib/ has {string.Join(", ", lib.Select(e => Segment(e.FullName, 1)).Distinct())}).");
            var assemblies = lib.Where(e => Segment(e.FullName, 1).Equals(framework, StringComparison.OrdinalIgnoreCase)
                    && e.FullName.Count(c => c == '/') == 2 && e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (assemblies.Count == 0)
                throw Invalid($"{id} has no assemblies in lib/{framework}.");
            if (assemblies.FirstOrDefault(a => Reserved(Path.GetFileNameWithoutExtension(a), rootNamespace)) is { } taken)
                throw Invalid($"{id} has {taken}, which is the name of one of Gears' assemblies or the project's.");

            var dependencies = Dependencies(metadata, framework);
            var core = dependencies.FirstOrDefault(d => d.Id.Equals(CorePackage, StringComparison.OrdinalIgnoreCase))
                ?? throw Invalid($"{id} doesn't use {CorePackage}, so it has no node types. Reference {CorePackage} in its project.");
            return new NodePackage(id, version, framework, assemblies,
                [.. dependencies.Where(d => !IsTernary(d.Id))], core.Version);
        }
    }

    /// <summary>
    /// Writes the package's assemblies for its framework (and their <c>.pdb</c> and <c>.xml</c>)
    /// into <paramref name="folder"/>, by file name only, replacing what was there.
    /// </summary>
    public static void Extract(byte[] bytes, NodePackage package, string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0 || entry.FullName.Count(c => c == '/') != 2
                || !entry.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)
                || !Segment(entry.FullName, 1).Equals(package.Framework, StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(entry.Name).ToLowerInvariant() is not (".dll" or ".pdb" or ".xml"))
                continue;
            // Only the entry's file name: nothing in a package chooses where it's written.
            entry.ExtractToFile(Path.Combine(folder, Path.GetFileName(entry.Name)), overwrite: true);
        }
    }

    /// <summary>Whether a package id or assembly name is Gears' own or the project's.</summary>
    private static bool Reserved(string name, string rootNamespace)
        => IsTernary(name)
            || name.Equals($"{rootNamespace}.Models", StringComparison.OrdinalIgnoreCase)
            || name.Equals($"{rootNamespace}.Worker", StringComparison.OrdinalIgnoreCase)
            || name.Equals($"{rootNamespace}.Api", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gears' packages and the Ternary libraries it ships, which the Worker supplies at its own version.</summary>
    private static bool IsTernary(string id)
        => id.StartsWith("Ternary.Gears.", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Ternary.Data.", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Ternary.Code.", StringComparison.OrdinalIgnoreCase);

    /// <summary>The dependencies for <paramref name="framework"/>: its group, or the ungrouped list.</summary>
    private static List<NodePackageDependency> Dependencies(XElement metadata, string framework)
    {
        var dependencies = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "dependencies");
        if (dependencies is null)
            return [];
        var groups = dependencies.Elements().Where(e => e.Name.LocalName == "group").ToList();
        IEnumerable<XElement> items = dependencies.Elements().Where(e => e.Name.LocalName == "dependency");
        if (groups.Count > 0)
        {
            // dotnet pack writes the framework as its moniker (net10.0) or its long name (.NETCoreApp10.0).
            var group = groups.FirstOrDefault(g => Moniker((string?)g.Attribute("targetFramework")).Equals(framework, StringComparison.OrdinalIgnoreCase))
                ?? groups.FirstOrDefault(g => g.Attribute("targetFramework") is null);
            items = group?.Elements().Where(e => e.Name.LocalName == "dependency") ?? [];
        }
        return [.. items.Select(d => new NodePackageDependency((string?)d.Attribute("id") ?? "", (string?)d.Attribute("version") ?? ""))
            .Where(d => d.Id.Length > 0)];
    }

    /// <summary><c>.NETCoreApp10.0</c> → <c>net10.0</c>, <c>.NETStandard2.0</c> → <c>netstandard2.0</c>; a moniker stays.</summary>
    private static string Moniker(string? framework)
    {
        if (string.IsNullOrWhiteSpace(framework))
            return "";
        if (framework.StartsWith(".NETCoreApp", StringComparison.OrdinalIgnoreCase))
            return "net" + framework[".NETCoreApp".Length..].TrimStart(',', 'v', 'V').Replace("Version=", "", StringComparison.OrdinalIgnoreCase).TrimStart('v');
        if (framework.StartsWith(".NETStandard", StringComparison.OrdinalIgnoreCase))
            return "netstandard" + framework[".NETStandard".Length..].TrimStart(',', 'v', 'V').Replace("Version=", "", StringComparison.OrdinalIgnoreCase).TrimStart('v');
        return framework;
    }

    private static string Segment(string path, int index) => path.Split('/') is var parts && parts.Length > index ? Uri.UnescapeDataString(parts[index]) : "";

    private static GearsException Invalid(string message) => new(GearsError.Validation, message);

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]{0,99}$")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"^\d+(\.\d+){1,3}(-[0-9A-Za-z\-.]+)?(\+[0-9A-Za-z\-.]+)?$")]
    private static partial Regex PackageVersion();
}
