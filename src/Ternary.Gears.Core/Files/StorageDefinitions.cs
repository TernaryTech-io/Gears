using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Gears.Integrations;
using Ternary.Gears.Views;

namespace Ternary.Gears.Files;

/// <summary>
/// A storage as <c>.gears/storage.json</c> keeps it: a drive the project uses beside App files
/// (the Project Database's own File Storage). Where it is in each environment (its folder, its
/// bucket) isn't here: that's the environment's Vault secret <see cref="StorageDefinitions.LocationSecret"/>.
/// </summary>
public sealed class StorageDefinition
{
    /// <summary>Its name: the drive's, and the catalog's <c>Storage</c> for its files. It can't be changed once added.</summary>
    public string Name { get; set; } = "";

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }

    /// <summary>Its storage kind (<c>Path</c>, <c>S3</c>, or an integration's).</summary>
    public string Kind { get; set; } = "";

    /// <summary>Whether the app manages it (only Gears and the app write it; Gears can make it), or it's connected (managed elsewhere).</summary>
    public bool Managed { get; set; }

    /// <summary>Whether Gears only reads it. Only a connected storage can be.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>The largest file uploaded to it, in MB; null for no limit of its own.</summary>
    public int? MaxUploadMb { get; set; }

    /// <summary>The Vault name of the credential it signs in with, the same in every environment; null for a kind that doesn't sign in.</summary>
    public string? Credential { get; set; }

    /// <summary>Its scan's schedule and filters (File-Storage-Plan S4), kept as written.</summary>
    public JsonObject? Scan { get; set; }

    /// <summary>Its folder rules (File-Storage-Plan S6), kept as written.</summary>
    public JsonArray? Rules { get; set; }
}

/// <summary>The storage file.</summary>
public sealed class StorageFile
{
    /// <summary>The storages, in the order the Studio lists them.</summary>
    public List<StorageDefinition> Storages { get; set; } = [];
}

/// <summary>
/// The project's storages (<c>.gears/storage.json</c>, File-Storage-Plan S3): committed and
/// promoted with the rest of <c>.gears/</c>. Each environment's location for a storage is a Vault
/// secret holding the kind's settings as JSON, marked with <see cref="KindProperty"/>, as a
/// credential is marked with its shape (S3 decision 1).
/// </summary>
public static partial class StorageDefinitions
{
    /// <summary>The file.</summary>
    public const string Path = ".gears/storage.json";

    /// <summary>The longest name a storage has.</summary>
    public const int MaxName = 50;

    /// <summary>The JSON property of a location's value naming its kind.</summary>
    public const string KindProperty = "$storage";

    /// <summary>What the Project Database's own File Storage is called as a drive.</summary>
    public const string AppFiles = "App files";

    /// <summary>The Vault secret holding a storage's location in an environment: <c>Storage.{name}</c>.</summary>
    public static string LocationSecret(string name) => $"Storage.{name}";

    /// <summary>The file's storages; none when it's missing.</summary>
    public static StorageFile Parse(string? json) => AppBuilderRules.Parse<StorageFile>(json, Path);

    /// <summary>The file in a working copy.</summary>
    public static StorageFile Read(string root)
    {
        var file = System.IO.Path.Combine(root, Path);
        return Parse(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>Writes the file to a working copy (removed when there are no storages).</summary>
    public static void Write(string root, StorageFile storages)
    {
        var file = System.IO.Path.Combine(root, Path);
        if (storages.Storages.Count == 0)
        {
            if (File.Exists(file))
                File.Delete(file);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AppBuilderRules.Serialize(storages));
    }

    /// <summary>Whether <paramref name="name"/> can be a storage's name: 1 to 50 letters, digits, dashes and underscores, starting with a letter.</summary>
    public static bool IsName(string? name) => name is { Length: > 0 and <= MaxName } && NameRule().IsMatch(name);

    /// <summary>The storage with the name (in any case), or null.</summary>
    public static StorageDefinition? Find(StorageFile file, string name)
        => file.Storages.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What's wrong with a storage as it's to be saved: its name, its kind (it must be one the
    /// environment knows), its credential (needed when the kind signs in), and its settings
    /// together. Empty when it's fine.
    /// </summary>
    /// <param name="storage">The storage, trimmed.</param>
    /// <param name="kind">Its kind, as the environment knows it; null when it doesn't.</param>
    public static IEnumerable<string> Problems(StorageDefinition storage, StorageKindInfo? kind)
    {
        if (!IsName(storage.Name))
            yield return $"A storage's name has 1 to {MaxName} letters, digits, dashes and underscores, starting with a letter.";
        if (kind is null)
            yield return storage.Kind.Length == 0 ? "Pick the storage's kind." : $"Gears has no storage kind {storage.Kind}: is its integration added and built?";
        else if (kind.Credentials is not null && string.IsNullOrWhiteSpace(storage.Credential))
            yield return $"{kind.Name} storages sign in: pick a credential.";
        else if (storage.Credential is { Length: > 0 } credential && !CredentialName().IsMatch(credential))
            yield return "A credential's name has letters, digits, dots, dashes, underscores and colons.";
        if (storage.Managed && storage.ReadOnly)
            yield return "A storage the app manages is written by it, so it can't be read-only.";
        if (storage.MaxUploadMb is <= 0)
            yield return "The largest upload is at least 1 MB (or no limit).";
        if (storage.Description is { Length: > 500 })
            yield return "A storage's description is at most 500 characters.";
    }

    /// <summary>The lines of a commit message for a storage saved (or added).</summary>
    public static IReadOnlyList<string> Describe(StorageDefinition? before, StorageDefinition after)
    {
        if (before is null)
            return [$"add the {(after.Managed ? "managed" : "connected")} {after.Kind} storage {after.Name}"];
        List<string> lines = [];
        if (!string.Equals(before.Kind, after.Kind, StringComparison.OrdinalIgnoreCase))
            lines.Add($"{after.Name} is a {after.Kind} storage");
        if (before.Managed != after.Managed)
            lines.Add($"{after.Name} is {(after.Managed ? "managed by the app" : "connected")}");
        if (before.ReadOnly != after.ReadOnly)
            lines.Add($"{after.Name} is {(after.ReadOnly ? "read-only" : "writable")}");
        if (before.MaxUploadMb != after.MaxUploadMb)
            lines.Add(after.MaxUploadMb is { } mb ? $"{after.Name} takes uploads up to {mb} MB" : $"{after.Name} has no upload limit of its own");
        if (!string.Equals(before.Credential, after.Credential, StringComparison.Ordinal))
            lines.Add(after.Credential is null ? $"{after.Name} signs in with no credential" : $"{after.Name} signs in with {after.Credential}");
        if (!string.Equals(before.Description ?? "", after.Description ?? "", StringComparison.Ordinal))
            lines.Add($"{after.Name}'s description");
        if (!JsonNode.DeepEquals(before.Scan, after.Scan))
            lines.Add($"{after.Name}'s scan filters");
        if (!JsonNode.DeepEquals(before.Rules, after.Rules))
            lines.Add($"{after.Name}'s folder rules");
        return lines;
    }

    /// <summary>A location's Vault value: the kind's settings, marked with the kind.</summary>
    public static string WriteLocation(string kind, JsonObject settings)
    {
        var json = new JsonObject { [KindProperty] = kind };
        foreach (var (name, value) in settings)
            if (name != KindProperty)
                json[name] = value?.DeepClone();
        return json.ToJsonString();
    }

    /// <summary>A location's kind and settings from its Vault value; null when the value isn't a location.</summary>
    public static (string Kind, JsonObject Settings)? ReadLocation(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart()[0] != '{')
            return null;
        try
        {
            if (JsonNode.Parse(value) is not JsonObject json || json[KindProperty] is not JsonValue kind || !kind.TryGetValue<string>(out var key))
                return null;
            json.Remove(KindProperty);
            return (key, json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The kind a Vault value is a location of; null when it isn't one.</summary>
    public static string? KindIn(string? value) => ReadLocation(value)?.Kind;

    /// <summary>
    /// A location's settings checked against its kind's fields: only the kind's own, each required
    /// one set, a boolean a boolean, a number a number; the defaults filled in. Returns the
    /// settings as they're stored.
    /// </summary>
    /// <exception cref="GearsException">A setting isn't the kind's, a required one is empty, or one has the wrong type (<see cref="GearsError.Validation"/>).</exception>
    public static JsonObject CheckLocation(StorageKindInfo kind, JsonObject settings)
    {
        var unknown = settings.Select(s => s.Key).Where(k => k != KindProperty && !kind.Settings.Any(f => f.Name == k)).ToList();
        if (unknown.Count > 0)
            throw new GearsException(GearsError.Validation, $"{kind.Name} locations have no {string.Join(", ", unknown)}.");
        var stored = new JsonObject();
        foreach (var field in kind.Settings)
        {
            var value = settings[field.Name]?.DeepClone() ?? field.Default?.DeepClone();
            var empty = value is null || (value is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().Trim().Length == 0);
            if (field.Required && empty)
                throw new GearsException(GearsError.Validation, $"{kind.Name} locations need {field.Label}.");
            if (value is null)
                continue;
            var type = value.GetValueKind();
            var fits = field.Type switch
            {
                "boolean" => type is JsonValueKind.True or JsonValueKind.False,
                "number" => type == JsonValueKind.Number,
                "text" or "choice" or "date" => type == JsonValueKind.String,
                _ => true
            };
            if (!fits)
                throw new GearsException(GearsError.Validation, $"{kind.Name} locations' {field.Label} is {Article(field.Type)}.");
            if (field.Type == "choice" && field.Options is { Count: > 0 } options && !options.Contains(value.GetValue<string>(), StringComparer.OrdinalIgnoreCase))
                throw new GearsException(GearsError.Validation, $"{kind.Name} locations' {field.Label} is one of {string.Join(", ", options)}.");
            stored[field.Name] = type == JsonValueKind.String ? JsonValue.Create(value.GetValue<string>().Trim()) : value;
        }
        return stored;
    }

    private static string Article(string type) => type switch { "boolean" => "yes or no", "number" => "a number", _ => "text" };

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex NameRule();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]+$")]
    private static partial Regex CredentialName();
}
