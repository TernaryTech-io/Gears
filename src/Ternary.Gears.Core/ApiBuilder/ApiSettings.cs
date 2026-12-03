using System.Text.Json.Serialization;
using Ternary.Gears.Modeling;
using Ternary.Gears.Views;

namespace Ternary.Gears.ApiBuilder;

/// <summary>What a model in the API Builder is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ApiModelKind>))]
public enum ApiModelKind
{
    /// <summary>A model of the Project Database.</summary>
    Model,
    /// <summary>A dataset: a model of the Project Database holding a list of values.</summary>
    Dataset,
    /// <summary>A model of an External Data Source (a file). Read only.</summary>
    External,
    /// <summary>
    /// A model of a Database Data Source: another application's database, which the app reaches
    /// through its generated code. Read only on a read-only connection; on a read-write one, keys
    /// may write too once the Builder turns writes on.
    /// </summary>
    Database
}

/// <summary>A model's API settings as <c>.gears/api.json</c> keeps them.</summary>
public sealed class ApiModelSettings
{
    /// <summary>Whether service and user keys reach the model at all.</summary>
    public bool Include { get; set; }

    /// <summary>Whether keys may add records.</summary>
    public bool Create { get; set; }

    /// <summary>Whether keys may read records (fetch, list, query, related).</summary>
    public bool Read { get; set; }

    /// <summary>Whether keys may change records.</summary>
    public bool Update { get; set; }

    /// <summary>Whether keys may delete records.</summary>
    public bool Delete { get; set; }

    internal bool SameAs(ApiModelSettings other)
        => Include == other.Include && Create == other.Create && Read == other.Read && Update == other.Update && Delete == other.Delete;
}

/// <summary>The API documentation's settings in <c>.gears/api.json</c>.</summary>
public sealed class ApiDocumentationSettings
{
    /// <summary>
    /// Whether the environment's API documentation is published: anyone with its address
    /// (<c>/docs/{environment}/{stub}</c>) reads it, signed in or not. Members read it either way.
    /// </summary>
    public bool Enabled { get; set; }
}

/// <summary>
/// <c>.gears/api.json</c>: the models whose API settings aren't the defaults, by name, and whether
/// the API documentation is published.
/// </summary>
public sealed class ApiSettingsFile
{
    /// <summary>The settings by model name.</summary>
    public SortedDictionary<string, ApiModelSettings> Models { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The API documentation's settings; <see langword="null"/> while it isn't published.</summary>
    public ApiDocumentationSettings? Documentation { get; set; }

    /// <summary>Whether the API documentation is published.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool DocumentationEnabled => Documentation is { Enabled: true };
}

/// <summary>A model as the API Builder lists it: what it is, and what keys may do with it.</summary>
/// <param name="Model">The model's (or dataset's) name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Source">The External Data Source it reads, for an external model.</param>
/// <param name="Include">Whether it's in the API for service and user keys.</param>
/// <param name="Create">Whether keys may add records.</param>
/// <param name="Read">Whether keys may read records.</param>
/// <param name="Update">Whether keys may change records.</param>
/// <param name="Delete">Whether keys may delete records.</param>
/// <param name="Changed">Whether it differs from the defaults.</param>
/// <param name="Writable">For a Database Data Source's model: its connection is read-write, so keys may be allowed to write.</param>
public sealed record ApiEndpoint(string Model, ApiModelKind Kind, string? Source, bool Include, bool Create, bool Read, bool Update, bool Delete, bool Changed,
    bool Writable = false);

/// <summary>One model's settings, as the API Builder saves them.</summary>
public sealed record ApiEndpointSetting(string Model, bool Include, bool Create, bool Read, bool Update, bool Delete);

/// <summary>
/// The API Builder's settings (<c>.gears/api.json</c>): which models the environment's app API
/// exposes to service and user keys, and what those may do with each (see Gears-Plan.md, "API
/// Builder"). The app's own pages aren't limited by them. Only models that differ from the
/// defaults are kept, so new models take the defaults: the Project Database's models and datasets
/// are included with every operation; External Data Sources' models are left out, and can only
/// ever be read, but a read-write Database Data Source's can be written once the Builder allows it.
/// </summary>
public static class ApiSettings
{
    /// <summary>The settings file, beside the pages.</summary>
    public const string Path = ".gears/api.json";

    /// <summary>A model's settings when the file has none for it.</summary>
    public static ApiModelSettings Default(ApiModelKind kind) => kind is ApiModelKind.External or ApiModelKind.Database
        ? new() { Include = false, Read = true }
        : new() { Include = true, Create = true, Read = true, Update = true, Delete = true };

    /// <summary>The file's settings; the defaults when it's missing.</summary>
    /// <exception cref="GearsException">It isn't valid JSON (<see cref="GearsError.Validation"/>).</exception>
    public static ApiSettingsFile Parse(string? json) => AppBuilderRules.Parse<ApiSettingsFile>(json, Path);

    /// <summary>The file in a working copy.</summary>
    public static ApiSettingsFile Read(string root)
    {
        var file = System.IO.Path.Combine(root, Path);
        return Parse(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>
    /// The file in a working copy and a stamp of it (when it was written, its length; "none" when
    /// it's missing), so a reader can keep what it read until the file changes. On Development the
    /// working copy is the latest save: the API's access and its documentation follow it there as
    /// soon as it's saved, as the app's pages do (the user's decision, 2026-11-22).
    /// </summary>
    public static (ApiSettingsFile Settings, string Stamp) ReadSaved(string root)
    {
        var file = System.IO.Path.Combine(root, Path);
        var info = new FileInfo(file);
        if (!info.Exists)
            return (Parse(null), "none");
        return (Parse(File.ReadAllText(file)), $"{info.LastWriteTimeUtc.Ticks}:{info.Length}");
    }

    /// <summary>Writes the file to a working copy; with nothing left in it (no models, the documentation not published), removes it.</summary>
    public static void Write(string root, ApiSettingsFile settings)
    {
        var file = System.IO.Path.Combine(root, Path);
        if (!settings.DocumentationEnabled)
            settings.Documentation = null;
        if (settings.Models.Count == 0 && settings.Documentation is null)
        {
            if (File.Exists(file))
                File.Delete(file);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AppBuilderRules.Serialize(settings));
    }

    /// <summary>
    /// Every model of <paramref name="document"/> with its settings: the Project Database's models,
    /// then its datasets, then the External Data Sources' models, each by name.
    /// </summary>
    public static List<ApiEndpoint> Endpoints(ModelDocument document, ApiSettingsFile settings)
    {
        var listed = document.Models.Where(m => m.Source is null && m.Name.Length > 0).OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => (m.Name, ApiModelKind.Model, (string?)null))
            .Concat(document.Datasets.Where(d => d.Name.Length > 0).OrderBy(d => d.Name, StringComparer.Ordinal).Select(d => (d.Name, ApiModelKind.Dataset, (string?)null)))
            .Concat(document.Models.Where(m => m.Source is not null && m.Name.Length > 0 && !m.Embedded).OrderBy(m => m.Source, StringComparer.Ordinal).ThenBy(m => m.Name, StringComparer.Ordinal)
                .Select(m => (m.Name, IsDatabase(document, m.Source) ? ApiModelKind.Database : ApiModelKind.External, m.Source)));
        return [.. listed.Select(m =>
        {
            var fallback = Default(m.Item2);
            var set = settings.Models.TryGetValue(m.Name, out var saved) ? Allowed(saved, m.Item2, Writable(document, m.Item3)) : fallback;
            return new ApiEndpoint(m.Name, m.Item2, m.Item3, set.Include, set.Create, set.Read, set.Update, set.Delete, !set.SameAs(fallback),
                m.Item2 == ApiModelKind.Database && Writable(document, m.Item3));
        })];
    }

    /// <summary>
    /// The file for <paramref name="changes"/> on top of <paramref name="current"/>: each model
    /// named is set as given (an external one can only be read), and kept only when it differs
    /// from the defaults. Models the document no longer has are dropped.
    /// </summary>
    /// <exception cref="GearsException">A model isn't one of the document's, or an external model is given writes (<see cref="GearsError.Validation"/>).</exception>
    public static ApiSettingsFile Apply(ModelDocument document, ApiSettingsFile current, IEnumerable<ApiEndpointSetting> changes)
    {
        var endpoints = Endpoints(document, new());
        var kinds = endpoints.ToDictionary(e => e.Model, e => e.Kind, StringComparer.Ordinal);
        var sources = endpoints.ToDictionary(e => e.Model, e => e.Source, StringComparer.Ordinal);
        var next = new ApiSettingsFile { Documentation = current.Documentation };
        foreach (var (name, saved) in current.Models)
            if (kinds.ContainsKey(name))
                next.Models[name] = saved;
        List<string> problems = [];
        foreach (var change in changes)
        {
            if (!kinds.TryGetValue(change.Model, out var kind))
            {
                problems.Add($"There's no model {change.Model}.");
                continue;
            }
            if (kind == ApiModelKind.External && (change.Create || change.Update || change.Delete))
            {
                problems.Add($"{change.Model} is an External Data Source's model: it can only be read.");
                continue;
            }
            if (kind == ApiModelKind.Database && !Writable(document, sources[change.Model]) && (change.Create || change.Update || change.Delete))
            {
                problems.Add($"{change.Model} reads {sources[change.Model]}, a read-only connection: it can only be read.");
                continue;
            }
            var set = new ApiModelSettings { Include = change.Include, Create = change.Create, Read = change.Read, Update = change.Update, Delete = change.Delete };
            if (set.SameAs(Default(kind)))
                next.Models.Remove(change.Model);
            else
                next.Models[change.Model] = set;
        }
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join(" ", problems));
        return next;
    }

    /// <summary>
    /// Moves renamed models' settings to their new names, in a working copy (a model save).
    /// Returns whether the file changed.
    /// </summary>
    /// <param name="root">The working copy.</param>
    /// <param name="renames">Each renamed model's new name, and the name it had.</param>
    public static bool Rename(string root, IReadOnlyDictionary<string, string>? renames)
    {
        if (renames is null || renames.Count == 0)
            return false;
        var settings = Read(root);
        var changed = false;
        foreach (var (name, was) in renames)
            if (settings.Models.Remove(was, out var saved))
            {
                settings.Models[name] = saved;
                changed = true;
            }
        if (changed)
            Write(root, settings);
        return changed;
    }

    /// <summary>What a change did, for the commit message ("Product: Delete off").</summary>
    public static List<string> Describe(IReadOnlyList<ApiEndpoint> before, IReadOnlyList<ApiEndpoint> after)
    {
        List<string> lines = [];
        foreach (var now in after)
        {
            if (before.FirstOrDefault(b => b.Model == now.Model) is not { } was)
                continue;
            if (was.Include != now.Include)
            {
                lines.Add($"{now.Model}: {(now.Include ? "included in the API" : "left out of the API")}");
                continue;
            }
            List<string> ops = [];
            if (was.Create != now.Create) ops.Add($"Create {(now.Create ? "on" : "off")}");
            if (was.Read != now.Read) ops.Add($"Read {(now.Read ? "on" : "off")}");
            if (was.Update != now.Update) ops.Add($"Update {(now.Update ? "on" : "off")}");
            if (was.Delete != now.Delete) ops.Add($"Delete {(now.Delete ? "on" : "off")}");
            if (ops.Count > 0)
                lines.Add($"{now.Model}: {string.Join(", ", ops)}");
        }
        return lines;
    }

    /// <summary>A saved setting as it's allowed: a file's model, or a read-only connection's, can only be read.</summary>
    private static ApiModelSettings Allowed(ApiModelSettings saved, ApiModelKind kind, bool writable)
        => kind == ApiModelKind.External || kind == ApiModelKind.Database && !writable ? new() { Include = saved.Include, Read = saved.Read } : saved;

    /// <summary>Whether the External Data Source named <paramref name="source"/> is a database.</summary>
    private static bool IsDatabase(ModelDocument document, string? source)
        => document.DataSources.Any(s => s.Name == source && s.Kind == DataSourceKind.Database);

    /// <summary>Whether <paramref name="source"/> is a database on a read-write connection, so its models can be written.</summary>
    public static bool Writable(ModelDocument document, string? source)
        => document.DataSources.Any(s => s.Name == source && s is { Kind: DataSourceKind.Database, Database.ReadOnly: false });
}
