using System.Text.RegularExpressions;
using Ternary.Data;

namespace Ternary.Gears.Workspaces;

/// <summary>
/// A project's Worker (<c>src/{Namespace}.Worker</c>): the host that runs its pipelines. A project
/// has one only once it's added; new projects start without it. Gears owns its
/// <c>GearsWorker.cs</c>, <c>GearsWork.cs</c> and <c>GearsWork.Data.cs</c>; the rest (its
/// <c>Program.cs</c> and the node types) is the developer's.
/// </summary>
public static partial class WorkerProject
{
    /// <summary>The Worker's folder in the template.</summary>
    public const string TemplateFolder = "src/GearsApp.Worker/";

    /// <summary>Its files Gears keeps current, as template paths.</summary>
    public static readonly IReadOnlyList<string> OwnedFiles = ["src/GearsApp.Worker/GearsWorker.cs", "src/GearsApp.Worker/GearsWork.cs", "src/GearsApp.Worker/Directory.Build.targets"];

    /// <summary>The work tables' data source and provider, written for the project's provider.</summary>
    public const string DataFile = "GearsWork.Data.cs";

    /// <summary>Where the pipelines are kept, from the repository's root.</summary>
    public const string PipelinesFolder = ".gears/pipelines";

    /// <summary>The Worker's folder.</summary>
    public static string Folder(string root, string rootNamespace) => Path.Combine(root, "src", $"{rootNamespace}.Worker");

    /// <summary>Whether the project has a Worker.</summary>
    public static bool Exists(string root, string rootNamespace)
        => File.Exists(Path.Combine(Folder(root, rootNamespace), $"{rootNamespace}.Worker.csproj"));

    /// <summary>
    /// Adds the Worker: its files from the template, its data source for the project's provider,
    /// its line in the solution, and its packages in <c>Directory.Packages.props</c> (older
    /// projects' don't have them). Does nothing to a project that has one.
    /// </summary>
    /// <param name="templatesPath">The folder with the <c>gears-solution</c> template.</param>
    /// <param name="root">The repository (or checkout).</param>
    /// <param name="rootNamespace">The project's namespace.</param>
    /// <param name="provider">The project's provider.</param>
    /// <param name="ternaryDataVersion">The Ternary.Data version, which the runtime package shares.</param>
    /// <returns>Whether anything changed.</returns>
    public static bool Add(string templatesPath, string root, string rootNamespace, DataSourceProvider provider, string ternaryDataVersion)
    {
        if (Exists(root, rootNamespace))
            return false;
        TemplateEngine.Instantiate(Path.Combine(templatesPath, "gears-solution"), root, rootNamespace,
            new Dictionary<string, string> { ["provider"] = provider.ToString() },
            path => path.StartsWith(TemplateFolder, StringComparison.Ordinal));
        WriteData(root, rootNamespace, provider);
        AddToSolution(root, rootNamespace);
        AddPackages(root, ternaryDataVersion);
        return true;
    }

    /// <summary>Brings the Worker's Gears-owned files up to the current template. Returns whether anything changed.</summary>
    public static bool Refresh(string templatesPath, string root, string rootNamespace, DataSourceProvider provider)
    {
        if (!Exists(root, rootNamespace))
            return false;
        string Local(string path) => Path.Combine(root, path.Replace("GearsApp", rootNamespace).Replace('/', Path.DirectorySeparatorChar));
        string? Read(string file) => File.Exists(file) ? File.ReadAllText(file) : null;
        var before = OwnedFiles.Select(f => Read(Local(f))).ToList();
        TemplateEngine.Instantiate(Path.Combine(templatesPath, "gears-solution"), root, rootNamespace,
            new Dictionary<string, string> { ["provider"] = provider.ToString() }, path => OwnedFiles.Contains(path));
        var data = WriteData(root, rootNamespace, provider);
        return MoveOffRuntime(root, rootNamespace) | data || !OwnedFiles.Select(f => Read(Local(f))).SequenceEqual(before);
    }

    /// <summary>
    /// A Worker from before the engine moved into Ternary.Gears.Core references its old package
    /// (Ternary.Gears.Runtime): it references Core's now, in its project and the package versions.
    /// </summary>
    internal static bool MoveOffRuntime(string root, string rootNamespace)
    {
        var changed = false;
        foreach (var file in new[] { Path.Combine(Folder(root, rootNamespace), $"{rootNamespace}.Worker.csproj"), Path.Combine(root, "Directory.Packages.props") })
        {
            if (!File.Exists(file))
                continue;
            var text = File.ReadAllText(file);
            var moved = text.Replace("\"Ternary.Gears.Runtime\"", "\"Ternary.Gears.Core\"", StringComparison.Ordinal);
            if (moved == text)
                continue;
            File.WriteAllText(file, moved);
            changed = true;
        }
        return changed;
    }

    /// <summary>The Worker's registration of the Database Data Sources (<see cref="Modeling.DatabaseCode.WorkerRegistration"/>).</summary>
    public const string DatabasesFile = "GearsWorkDatabases.cs";

    /// <summary>Writes <see cref="DatabasesFile"/> for <paramref name="sources"/> when the project has a Worker. Returns whether it changed.</summary>
    public static bool WriteDatabases(string root, string rootNamespace, IReadOnlyList<Modeling.DataSourceOptions> sources)
    {
        if (!Exists(root, rootNamespace))
            return false;
        var path = Path.Combine(Folder(root, rootNamespace), DatabasesFile);
        var text = Modeling.DatabaseCode.WorkerRegistration(rootNamespace, sources);
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return false;
        File.WriteAllText(path, text);
        return true;
    }

    /// <summary>Whether <see cref="DatabasesFile"/> is what <paramref name="sources"/> make (or there's no Worker).</summary>
    public static bool DatabasesAreCurrent(string root, string rootNamespace, IReadOnlyList<Modeling.DataSourceOptions> sources)
    {
        if (!Exists(root, rootNamespace))
            return true;
        var path = Path.Combine(Folder(root, rootNamespace), DatabasesFile);
        return File.Exists(path) && File.ReadAllText(path) == Modeling.DatabaseCode.WorkerRegistration(rootNamespace, sources);
    }

    /// <summary>The text of <see cref="DataFile"/>.</summary>
    public static string DataClasses(string rootNamespace, DataSourceProvider provider)
        => ProviderDataFile.Text($"{rootNamespace}.Worker", provider, "GearsWorkDb", "GearsWorkProvider", "IGearsWorkRecord", "work tables'", "GearsWork.cs");

    private static bool WriteData(string root, string rootNamespace, DataSourceProvider provider)
        => ProviderDataFile.Write(Path.Combine(Folder(root, rootNamespace), DataFile), DataClasses(rootNamespace, provider));

    /// <summary>
    /// Takes the Worker out of the repository: its folder and its line in the solution (decision
    /// 30; Gears generates the Worker outside it). Its package versions stay, which is harmless.
    /// </summary>
    public static void Remove(string root, string rootNamespace)
    {
        var folder = Folder(root, rootNamespace);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        var solution = Path.Combine(root, $"{rootNamespace}.slnx");
        if (!File.Exists(solution))
            return;
        var path = $"src/{rootNamespace}.Worker/{rootNamespace}.Worker.csproj";
        var lines = File.ReadAllText(solution).Split('\n');
        var kept = lines.Where(l => !l.Contains($"\"{path}\"", StringComparison.Ordinal)).ToArray();
        if (kept.Length != lines.Length)
            File.WriteAllText(solution, string.Join('\n', kept));
    }

    private static void AddToSolution(string root, string rootNamespace)
    {
        var solution = Path.Combine(root, $"{rootNamespace}.slnx");
        if (!File.Exists(solution))
            return;
        var text = File.ReadAllText(solution);
        var line = $"src/{rootNamespace}.Worker/{rootNamespace}.Worker.csproj";
        if (text.Contains(line, StringComparison.Ordinal))
            return;
        var api = $"    <Project Path=\"src/{rootNamespace}.Api/{rootNamespace}.Api.csproj\" />";
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        text = text.Contains(api, StringComparison.Ordinal)
            ? text.Replace(api, $"{api}{newline}    <Project Path=\"{line}\" />")
            : text.Replace("</Solution>", $"  <Project Path=\"{line}\" />{newline}</Solution>");
        File.WriteAllText(solution, text);
    }

    private static void AddPackages(string root, string ternaryDataVersion)
    {
        var file = Path.Combine(root, "Directory.Packages.props");
        if (!File.Exists(file))
            return;
        var text = File.ReadAllText(file);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        List<string> lines = [];
        if (!text.Contains("\"Ternary.Gears.Core\"", StringComparison.Ordinal))
            lines.Add($"    <PackageVersion Include=\"Ternary.Gears.Core\" Version=\"{ternaryDataVersion}\" />");
        if (!text.Contains("\"Microsoft.Extensions.Hosting\"", StringComparison.Ordinal))
            lines.Add("    <PackageVersion Include=\"Microsoft.Extensions.Hosting\" Version=\"10.0.12\" />");
        if (lines.Count == 0)
            return;
        var end = LastItemGroupEnd().Match(text);
        if (!end.Success)
            return;
        text = text.Insert(end.Index, string.Join(newline, lines) + newline);
        File.WriteAllText(file, text);
    }

    [GeneratedRegex(@"[ \t]*</ItemGroup>", RegexOptions.RightToLeft)]
    private static partial Regex LastItemGroupEnd();
}
