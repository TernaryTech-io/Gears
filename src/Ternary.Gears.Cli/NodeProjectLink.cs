using System.Text.Json;

namespace Ternary.Gears.Cli;

/// <summary>
/// A node project's <c>gears-node.json</c>: the server and project it's pushed to. It holds no
/// token (those stay in <see cref="CliConfig"/>), so it can be committed with the project.
/// </summary>
public sealed record NodeProjectLink(string Server, string Project)
{
    public const string FileName = "gears-node.json";

    private static readonly JsonSerializerOptions Indented = new(GearsClient.Json) { WriteIndented = true };

    /// <summary>The link in <paramref name="directory"/> or the nearest folder above it, and that folder.</summary>
    public static (string Folder, NodeProjectLink Link)? Find(string directory)
    {
        for (var folder = new DirectoryInfo(Path.GetFullPath(directory)); folder is not null; folder = folder.Parent)
        {
            var file = Path.Combine(folder.FullName, FileName);
            if (!File.Exists(file))
                continue;
            try
            {
                var link = JsonSerializer.Deserialize<NodeProjectLink>(File.ReadAllText(file), GearsClient.Json);
                if (link is { Server.Length: > 0, Project.Length: > 0 })
                    return (folder.FullName, link with { Server = CliConfig.Normalize(link.Server) });
            }
            catch (JsonException)
            {
            }
            throw new CliException($"{file} can't be read: it needs a server and a project.");
        }
        return null;
    }

    public void Save(string folder) => File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, Indented) + Environment.NewLine);
}
