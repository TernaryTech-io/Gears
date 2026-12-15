using System.Text.RegularExpressions;
using Ternary.Data;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// The app's API project's storage files (File-Storage-Plan S3 step 3b): <c>GearsStorage.cs</c>
/// (from the template; the app's <see cref="IFileCatalog"/>) and <c>Directory.Build.targets</c>,
/// written here with a reference to each node project that's a connector (it has
/// <c>[assembly: GearsConnector]</c>) and each package kept in <c>.gears/nodes</c> that's one,
/// and their assemblies named in the app's metadata, so the app finds their storage kinds. Gears
/// owns both.
/// </summary>
public static partial class ApiProject
{
    /// <summary>The storage service, from the template.</summary>
    public const string StorageFile = "GearsStorage.cs";

    /// <summary>The API project's targets.</summary>
    public const string TargetsFile = "Directory.Build.targets";

    /// <summary>The targets' template path.</summary>
    public const string TargetsTemplate = "src/GearsApp.Api/Directory.Build.targets";

    /// <summary>The API project's folder.</summary>
    public static string Folder(string root, string rootNamespace) => Path.Combine(root, "src", $"{rootNamespace}.Api");

    /// <summary>The node projects in <c>nodes/</c> that are connectors, with their assembly names.</summary>
    public static IReadOnlyList<(WorkerProject.NodeProject Project, string Assembly)> Connectors(string root)
        => [.. WorkerProject.NodeProjects(root)
            .Select(p => (Project: p, File: Path.Combine(root, p.Path.Replace('/', Path.DirectorySeparatorChar))))
            .Where(p => IsConnector(Path.GetDirectoryName(p.File)!))
            .Select(p => (p.Project, AssemblyNameElement().Match(File.ReadAllText(p.File)) is { Success: true } name
                ? name.Groups[1].Value.Trim() : Path.GetFileNameWithoutExtension(p.File)))];

    /// <summary>Writes the targets into the API project, when it has one. Returns whether it changed.</summary>
    public static bool WriteTargets(string templatesPath, string root, string rootNamespace, DataSourceProvider provider)
    {
        var folder = Folder(root, rootNamespace);
        if (!Directory.Exists(folder))
            return false;
        var text = TemplateEngine.Render(Path.Combine(templatesPath, "gears-solution"), TargetsTemplate, rootNamespace,
            new Dictionary<string, string> { ["provider"] = provider.ToString() });
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var items = string.Concat(Connectors(root).Select(i =>
            $"    <ProjectReference Include=\"$(MSBuildThisFileDirectory)..\\..\\{Escape(i.Project.Path.Replace('/', '\\'))}\" />{newline}"
            + $"    <AssemblyAttribute Include=\"System.Reflection.AssemblyMetadataAttribute\">{newline}"
            + $"      <_Parameter1>GearsConnector</_Parameter1>{newline}"
            + $"      <_Parameter2>{Escape(i.Assembly)}</_Parameter2>{newline}"
            + $"    </AssemblyAttribute>{newline}"))
            // The packages kept in .gears/nodes that are connectors (an installed connector added to the project, say).
            + string.Concat(WorkerProject.KeptPackages(root, rootNamespace).Packages.Where(p => p.Connector is not null).Select(p =>
            $"    <PackageReference Include=\"{Escape(p.Id)}\" VersionOverride=\"{Escape(p.Version)}\" />{newline}"
            + $"    <AssemblyAttribute Include=\"System.Reflection.AssemblyMetadataAttribute\">{newline}"
            + $"      <_Parameter1>GearsConnector</_Parameter1>{newline}"
            + $"      <_Parameter2>{Escape(p.Connector!)}</_Parameter2>{newline}"
            + $"    </AssemblyAttribute>{newline}"));
        text = text.Replace($"    <!-- GEARS_CONNECTOR_REFERENCES -->{newline}", items, StringComparison.Ordinal);
        var path = Path.Combine(folder, TargetsFile);
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return false;
        File.WriteAllText(path, text);
        return true;
    }

    private static bool IsConnector(string folder)
        => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Any(f => ConnectorAttribute().IsMatch(File.ReadAllText(f)));

    private static string Escape(string value)
        => System.Security.SecurityElement.Escape(value.Replace("%", "%25").Replace("$", "%24").Replace("@", "%40").Replace(";", "%3B").Replace("'", "%27"))!;

    [GeneratedRegex(@"\[\s*assembly\s*:\s*(Ternary\.Gears\.Connectors\.)?GearsConnector(Attribute)?\s*\(")]
    private static partial Regex ConnectorAttribute();

    [GeneratedRegex(@"<AssemblyName>([^<]+)</AssemblyName>")]
    private static partial Regex AssemblyNameElement();
}
