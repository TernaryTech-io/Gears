using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ternary.Data;

namespace Ternary.Gears.Files;

/// <summary>
/// What a storage's scans take in (File-Storage-Plan S4): its <c>scan</c> in
/// <c>.gears/storage.json</c>. The Scan storage node gives it to the catalog's scan as
/// <see cref="ScanOptions.Include"/>, so what it leaves out is never recorded; a file already
/// recorded that's gone is still marked Missing, whatever the filters say.
/// </summary>
/// <example>
/// <code>
/// "scan": { "folders": ["/Projects"], "include": ["*.pdf", "*.docx"], "exclude": ["*.bak", "node_modules"],
///           "skipHidden": true, "skipTemporary": true }
/// </code>
/// </example>
public sealed class StorageScanFilters
{
    /// <summary>Only what's in these folders (paths from the storage's root, <c>/Projects</c>); everything when empty.</summary>
    public List<string> Folders { get; set; } = [];

    /// <summary>Only files whose names match one of these (<c>*.pdf</c>; <c>*</c> and <c>?</c>, case aside); every file when empty. Folders aren't filtered by it.</summary>
    public List<string> Include { get; set; } = [];

    /// <summary>Files and folders whose names match one of these are left out, and a folder's contents with it.</summary>
    public List<string> Exclude { get; set; } = [];

    /// <summary>Leave out hidden files and folders: the storage says so (a Path file's attribute), or the name starts with a dot.</summary>
    public bool SkipHidden { get; set; } = true;

    /// <summary>Leave out temporary files (<c>~$report.docx</c>, <c>*.tmp</c>, partial downloads) and the system's own (<c>Thumbs.db</c>, <c>.DS_Store</c>).</summary>
    public bool SkipTemporary { get; set; } = true;

    /// <summary>The names of temporary and system files <see cref="SkipTemporary"/> leaves out.</summary>
    public static readonly IReadOnlyList<string> TemporaryNames =
    [
        "~$*", "~*.tmp", "*.tmp", "*.temp", ".~lock.*#", "*.crdownload", "*.part", "*.partial", "*.download", "*.swp",
        "Thumbs.db", "desktop.ini", ".DS_Store", "._*", "$RECYCLE.BIN", "System Volume Information"
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A storage's filters from its <c>scan</c>; the defaults when it has none.</summary>
    /// <exception cref="GearsException">The filters aren't readable (<see cref="GearsError.Validation"/>).</exception>
    public static StorageScanFilters Read(JsonObject? scan)
    {
        if (scan is null)
            return new StorageScanFilters();
        try
        {
            return scan.Deserialize<StorageScanFilters>(Json) ?? new StorageScanFilters();
        }
        catch (JsonException e)
        {
            throw new GearsException(GearsError.Validation, $"The storage's scan filters can't be read: {e.Message}");
        }
    }

    /// <summary>Whether everything is taken in, so a scan needs no filter.</summary>
    public bool TakesEverything => Folders.Count == 0 && Include.Count == 0 && Exclude.Count == 0 && !SkipHidden && !SkipTemporary;

    /// <summary>
    /// The filter for <see cref="ScanOptions.Include"/>. An ancestor of a folder in
    /// <see cref="Folders"/> is taken in (so the folders in it are), but not the files in it.
    /// </summary>
    public Func<StorageEntry, bool> Filter()
    {
        var folders = Folders.Select(f => "/" + f.Trim().Trim('/')).Where(f => f.Length > 1).ToList();
        var include = Include.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Pattern).ToList();
        var exclude = Exclude.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Pattern).ToList();
        var temporary = SkipTemporary ? TemporaryPatterns : new List<Regex>();
        return entry =>
        {
            if (folders.Count > 0 && !folders.Any(f => Within(entry, f)))
                return false;
            if (SkipHidden && (entry.Name.StartsWith('.') || (entry.Properties.TryGetValue(PathStorageProvider.HiddenProperty, out var hidden)
                    && string.Equals(hidden, "true", StringComparison.OrdinalIgnoreCase))))
                return false;
            if (temporary.Any(p => p.IsMatch(entry.Name)) || exclude.Any(p => p.IsMatch(entry.Name)))
                return false;
            return entry.IsFolder || include.Count == 0 || include.Any(p => p.IsMatch(entry.Name));
        };
    }

    /// <summary>In <paramref name="folder"/> (or it), or a folder on the way to it.</summary>
    private static bool Within(StorageEntry entry, string folder)
    {
        var path = "/" + entry.Path.Trim('/');
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
            return true;
        return entry.IsFolder && folder.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly List<Regex> TemporaryPatterns = [.. TemporaryNames.Select(Pattern)];

    /// <summary>A name pattern (<c>*</c> any run of characters, <c>?</c> one) as a whole-name match, case aside.</summary>
    private static Regex Pattern(string pattern)
        => new("^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
