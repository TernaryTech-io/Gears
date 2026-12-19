using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Cli;

/// <summary>
/// Signed-in servers and their tokens, in <c>~/.gears/credentials.json</c> (or
/// <c>GEARS_CONFIG_DIR</c>). Like other CLIs' token files it's plain text, readable only by
/// your account's permissions; revoke a token from the Studio's Account page if it leaks.
/// </summary>
public sealed class CliConfig
{
    public Dictionary<string, ServerCredential> Servers { get; set; } = [];

    /// <summary>The server used when a command doesn't name one: the last signed in to.</summary>
    public string? DefaultServer { get; set; }

    public static string Folder => Environment.GetEnvironmentVariable("GEARS_CONFIG_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gears");

    private static string FilePath => Path.Combine(Folder, "credentials.json");

    /// <summary>Where <see cref="Save"/> writes: the credentials file, or another file (tests).</summary>
    [JsonIgnore]
    public string? Location { get; set; }

    public static CliConfig Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<CliConfig>(File.ReadAllText(FilePath), GearsClient.Json) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        var path = Location ?? FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions(GearsClient.Json) { WriteIndented = true }));
    }

    /// <summary>"http://host:5180/" → "http://host:5180".</summary>
    public static string Normalize(string server) => server.Trim().TrimEnd('/');
}

public sealed record ServerCredential(string Token, string Email);
