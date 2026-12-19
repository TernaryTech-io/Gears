// Checks the package feed generated projects restore Ternary.* from: every package
// build/package-feed.txt lists is there at the version, and so is every Ternary.* dependency of
// every package in it. Generated projects take Ternary.* from this
// feed only, so a gap fails their restore with NU1101 (on a machine whose NuGet cache doesn't
// happen to hold the package already).
//
//   dotnet run build/check-feed.cs -- <feed folder> <package-feed.txt> <version>
using System.IO.Compression;
using System.Xml.Linq;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: check-feed <feed folder> <package-feed.txt> <version>");
    return 2;
}
var (feed, listFile, version) = (args[0], args[1], args[2]);

// What the feed holds: id → versions.
var held = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
var dependencies = new List<(string Package, string Id, string Range)>();
foreach (var file in Directory.EnumerateFiles(feed, "*.nupkg"))
{
    using var zip = ZipFile.OpenRead(file);
    var entry = zip.Entries.First(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains('/'));
    using var stream = entry.Open();
    var nuspec = XDocument.Load(stream);
    var metadata = nuspec.Root!.Elements().First(e => e.Name.LocalName == "metadata");
    var id = metadata.Elements().First(e => e.Name.LocalName == "id").Value;
    var packageVersion = metadata.Elements().First(e => e.Name.LocalName == "version").Value;
    (held.TryGetValue(id, out var versions) ? versions : held[id] = new(StringComparer.OrdinalIgnoreCase)).Add(packageVersion);
    foreach (var dependency in metadata.Descendants().Where(e => e.Name.LocalName == "dependency"))
    {
        var dependencyId = dependency.Attribute("id")?.Value ?? string.Empty;
        if (dependencyId.StartsWith("Ternary.", StringComparison.OrdinalIgnoreCase))
            dependencies.Add(($"{id} {packageVersion}", dependencyId, dependency.Attribute("version")?.Value ?? string.Empty));
    }
}

var problems = new List<string>();
foreach (var line in File.ReadLines(listFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
{
    var id = line.Split(' ', 2, StringSplitOptions.TrimEntries)[1];
    if (!held.TryGetValue(id, out var versions) || !versions.Contains(version))
        problems.Add($"{id} {version} is listed in {Path.GetFileName(listFile)} but isn't in the feed.");
}
foreach (var (package, id, range) in dependencies)
{
    // Ternary.* dependencies are exact or minimum versions of the same release: the lowest it allows must be there.
    var lowest = range.Trim('[', ']', '(', ')').Split(',')[0].Trim();
    if (!held.TryGetValue(id, out var versions) || (lowest.Length > 0 && !versions.Contains(lowest)))
        problems.Add($"{package} depends on {id} {range}, which isn't in the feed. Add it to {Path.GetFileName(listFile)}.");
}

foreach (var problem in problems.Distinct())
    Console.Error.WriteLine(problem);
if (problems.Count > 0)
    return 1;
Console.WriteLine($"The feed has all {held.Count} Ternary.* packages it needs, with their Ternary.* dependencies.");
return 0;
