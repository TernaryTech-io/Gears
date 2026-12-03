using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Sharing;

/// <summary>A whole project, or pieces of one.</summary>
public enum ExportKind { Project, Piece }

/// <summary>
/// A project's design as one JSON document (Project-Export-Plan): what another project, or another
/// Gears, can import. It holds the model as the Model Builder edits it (not the generated code, so
/// it builds on any provider), the other <c>.gears</c> files as JSON, the logo and page files as
/// base64, the shared saved queries, and what it needs that never travels: credentials, secrets,
/// storages' locations, groups, mail and node packages, by name.
/// </summary>
public sealed class GearsExport
{
    /// <summary>The format and its version: what an import checks first.</summary>
    public const string CurrentFormat = "gears-export/1";

    /// <summary>The options it's written and read with: camelCase, enums as names, indented.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary><see cref="CurrentFormat"/>.</summary>
    public string Format { get; set; } = CurrentFormat;

    /// <summary>A whole project, or pieces of one.</summary>
    public ExportKind Kind { get; set; } = ExportKind.Project;

    /// <summary>The project's name (or the piece's), which an import offers as the new project's.</summary>
    public string Name { get; set; } = "";

    /// <summary>When it was made, in UTC.</summary>
    public DateTime ExportedAt { get; set; }

    /// <summary>The Gears that made it.</summary>
    public string? GearsVersion { get; set; }

    /// <summary>The database provider it was designed on (the Project Database's).</summary>
    public string? Provider { get; set; }

    /// <summary>The model as the Model Builder edits it (models, datasets, data sources, shapes, their form settings); none when it isn't in a piece.</summary>
    public ModelDocument? Model { get; set; }

    /// <summary>The other <c>.gears</c> files, by their path from the repository's root, each as JSON.</summary>
    public SortedDictionary<string, JsonNode?> Files { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The logo and the page files, by their path, as base64.</summary>
    public SortedDictionary<string, string> Assets { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The shared saved queries made in the Query Builder: what pages' data items can read, by their id.</summary>
    public List<ExportedQuery> SavedQueries { get; set; } = [];

    /// <summary>What it needs that doesn't travel: an import asks for each.</summary>
    public ExportNeeds Needs { get; set; } = new();

    /// <summary>The document as JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>A shared saved query: its id (which pages' data items name), name and definition (the Query Builder's JSON).</summary>
public sealed record ExportedQuery(string Id, string Name, string Definition);

/// <summary>What an export needs that never travels, each by name, with what uses it.</summary>
public sealed class ExportNeeds
{
    /// <summary>Vault credentials: a storage's, a node's.</summary>
    public List<NeededCredential> Credentials { get; set; } = [];

    /// <summary>Vault secrets: a database data source's connection string, a node's secret.</summary>
    public List<NeededSecret> Secrets { get; set; } = [];

    /// <summary>Storages, whose location (a bucket, a folder) each environment sets.</summary>
    public List<NeededStorage> Storages { get; set; } = [];

    /// <summary>Whether a workflow sends email, so the environment needs a mail server.</summary>
    public bool Mail { get; set; }

    /// <summary>User Groups it names (pages limited to them), which each environment has its own of.</summary>
    public List<string> Groups { get; set; } = [];

    /// <summary>Node packages, by id and version, to fetch from a feed.</summary>
    public List<NeededPackage> NodePackages { get; set; } = [];
}

/// <summary>A Vault credential: its name, its shape (an S3 access key's <c>s3</c>) when known, and what uses it.</summary>
public sealed record NeededCredential(string Name, string? Shape, IReadOnlyList<string> UsedBy);

/// <summary>A Vault secret: its name, and what uses it.</summary>
public sealed record NeededSecret(string Name, IReadOnlyList<string> UsedBy);

/// <summary>A storage: its name, kind, and the settings its location has (a bucket, a folder in it).</summary>
public sealed record NeededStorage(string Name, string Kind, IReadOnlyList<string> Settings);

/// <summary>A node package: its id, version, and the feed it comes from (none until feeds are recorded).</summary>
public sealed record NeededPackage(string Id, string Version, string? Feed);
