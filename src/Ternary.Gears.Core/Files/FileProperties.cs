using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Ternary.Data;
using UglyToad.PdfPig;

namespace Ternary.Gears.Files;

/// <summary>What <see cref="FileProperties.ReadAsync"/> reads.</summary>
public sealed record FilePropertyOptions
{
    /// <summary>A SHA-256 of the content.</summary>
    public bool Hash { get; init; } = true;

    /// <summary>An image's EXIF: camera, when it was taken, exposure, size, where.</summary>
    public bool Exif { get; init; } = true;

    /// <summary>A PDF's document information: title, author, pages, dates.</summary>
    public bool Pdf { get; init; } = true;

    /// <summary>A Word, Excel or PowerPoint file's properties: title, author, dates, pages.</summary>
    public bool Office { get; init; } = true;

    /// <summary>The largest file whose EXIF, PDF or Office properties are read, in bytes; larger ones get only their hash.</summary>
    public long MaxBytes { get; init; } = 200L * 1024 * 1024;
}

/// <summary>What was read from a file: its properties (without the <c>source.</c> prefix the catalog adds), its hash, and what couldn't be read.</summary>
public sealed record FilePropertiesRead(IReadOnlyDictionary<string, string> Properties, StorageHash? Hash, IReadOnlyList<string> Problems);

/// <summary>
/// Reads a file's own properties from its content, for a scan's Read properties node
/// (File-Storage-Plan S4): EXIF (MetadataExtractor), PDF document information (PdfPig), and
/// Office core and app properties (read from the file's zip), each under its own prefix
/// (<c>exif.</c>, <c>image.</c>, <c>gps.</c>, <c>pdf.</c>, <c>office.</c>), and a SHA-256. The
/// content is read once: to a temporary file when there are properties to parse, as they need to seek.
/// </summary>
public static class FileProperties
{
    /// <summary>The longest value kept; longer ones are cut.</summary>
    public const int MaxValue = 1000;

    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jpe", ".tif", ".tiff", ".png", ".heic", ".heif", ".webp", ".gif", ".bmp", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".psd" };

    private static readonly HashSet<string> OfficeFiles = new(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm" };

    /// <summary>Which of its properties a file of this name has: exif, pdf, office, or none.</summary>
    public static string? KindOf(string name)
    {
        var extension = Path.GetExtension(name);
        return Images.Contains(extension) ? "exif" : string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase) ? "pdf"
            : OfficeFiles.Contains(extension) ? "office" : null;
    }

    /// <summary>Whether reading a file of this name and size would read anything.</summary>
    public static bool WouldRead(string name, long? size, FilePropertyOptions options)
        => options.Hash || Parses(name, size, options);

    private static bool Parses(string name, long? size, FilePropertyOptions options)
        => (size is null || size <= options.MaxBytes) && KindOf(name) switch
        {
            "exif" => options.Exif,
            "pdf" => options.Pdf,
            "office" => options.Office,
            _ => false
        };

    /// <summary>Reads the content (once, from its start) for what <paramref name="options"/> asks. The caller disposes <paramref name="content"/>.</summary>
    /// <param name="content">The file's content.</param>
    /// <param name="name">Its name: what its extension says it is.</param>
    /// <param name="size">Its size, when the storage says.</param>
    /// <param name="options">What to read.</param>
    /// <param name="token">A token to cancel it.</param>
    public static async Task<FilePropertiesRead> ReadAsync(Stream content, string name, long? size, FilePropertyOptions options, CancellationToken token = default)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal);
        List<string> problems = [];
        using var hash = options.Hash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        if (!Parses(name, size, options))
        {
            if (hash is not null)
                await HashAsync(content, hash, null, token);
            return new(properties, Done(hash), problems);
        }

        var temp = Path.Combine(Path.GetTempPath(), $"gears-read-{Guid.NewGuid():N}{Path.GetExtension(name)}");
        await using var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        var length = await HashAsync(content, hash, copy, token);
        if (length > options.MaxBytes)
            return new(properties, Done(hash), problems);
        copy.Position = 0;
        var kind = KindOf(name)!;
        try
        {
            switch (kind)
            {
                case "exif":
                    ReadExif(copy, properties);
                    break;
                case "pdf":
                    ReadPdf(copy, properties);
                    break;
                case "office":
                    ReadOffice(copy, properties);
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            problems.Add($"{name}'s {(kind == "exif" ? "EXIF" : kind == "pdf" ? "PDF" : "Office")} properties can't be read: {e.Message}");
        }
        return new(properties, Done(hash), problems);
    }

    /// <summary>Reads <paramref name="content"/> to its end into the hash (and <paramref name="copy"/>); returns how many bytes it had.</summary>
    private static async Task<long> HashAsync(Stream content, IncrementalHash? hash, Stream? copy, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await content.ReadAsync(buffer, token)) > 0)
        {
            hash?.AppendData(buffer, 0, read);
            if (copy is not null)
                await copy.WriteAsync(buffer.AsMemory(0, read), token);
            total += read;
        }
        return total;
    }

    private static StorageHash? Done(IncrementalHash? hash)
        => hash is null ? null : new StorageHash(StorageHash.Sha256, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());

    private static void Set(Dictionary<string, string> properties, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var trimmed = value.Trim().Replace("\0", "");
        if (trimmed.Length == 0)
            return;
        properties[key] = trimmed.Length > MaxValue ? trimmed[..MaxValue] : trimmed;
    }

    private static string Iso(DateTime value) => value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static string Iso(DateTimeOffset value) => value.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    #region EXIF
    private static void ReadExif(Stream content, Dictionary<string, string> properties)
    {
        var directories = ImageMetadataReader.ReadMetadata(content);
        if (directories.OfType<ExifIfd0Directory>().FirstOrDefault() is { } ifd0)
        {
            Set(properties, "exif.make", ifd0.GetDescription(ExifDirectoryBase.TagMake));
            Set(properties, "exif.model", ifd0.GetDescription(ExifDirectoryBase.TagModel));
            Set(properties, "exif.orientation", ifd0.GetDescription(ExifDirectoryBase.TagOrientation));
            Set(properties, "exif.software", ifd0.GetDescription(ExifDirectoryBase.TagSoftware));
            Set(properties, "exif.artist", ifd0.GetDescription(ExifDirectoryBase.TagArtist));
            Set(properties, "exif.copyright", ifd0.GetDescription(ExifDirectoryBase.TagCopyright));
            Set(properties, "exif.description", ifd0.GetDescription(ExifDirectoryBase.TagImageDescription));
        }
        if (directories.OfType<ExifSubIfdDirectory>().FirstOrDefault() is { } sub)
        {
            if (sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var taken))
                Set(properties, "exif.takenAt", Iso(taken));
            Set(properties, "exif.exposure", sub.GetDescription(ExifDirectoryBase.TagExposureTime));
            Set(properties, "exif.fNumber", sub.GetDescription(ExifDirectoryBase.TagFNumber));
            Set(properties, "exif.iso", sub.GetDescription(ExifDirectoryBase.TagIsoEquivalent));
            Set(properties, "exif.focalLength", sub.GetDescription(ExifDirectoryBase.TagFocalLength));
            Set(properties, "exif.lens", sub.GetDescription(ExifDirectoryBase.TagLensModel));
            if (sub.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out var width) && sub.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out var height))
            {
                Set(properties, "image.width", width.ToString(CultureInfo.InvariantCulture));
                Set(properties, "image.height", height.ToString(CultureInfo.InvariantCulture));
            }
        }
        // The size from the image's own header when EXIF doesn't say (a PNG, a GIF).
        if (!properties.ContainsKey("image.width"))
            foreach (var directory in directories)
            {
                var widthTag = directory.Tags.FirstOrDefault(t => t.Name == "Image Width");
                var heightTag = directory.Tags.FirstOrDefault(t => t.Name == "Image Height");
                if (widthTag is null || heightTag is null || !directory.TryGetInt32(widthTag.Type, out var w) || !directory.TryGetInt32(heightTag.Type, out var h))
                    continue;
                Set(properties, "image.width", w.ToString(CultureInfo.InvariantCulture));
                Set(properties, "image.height", h.ToString(CultureInfo.InvariantCulture));
                break;
            }
        if (directories.OfType<GpsDirectory>().FirstOrDefault() is { } gps)
        {
            if (gps.TryGetGeoLocation(out var location) && !location.IsZero)
            {
                Set(properties, "gps.latitude", Number(location.Latitude));
                Set(properties, "gps.longitude", Number(location.Longitude));
            }
            if (gps.TryGetRational(GpsDirectory.TagAltitude, out var altitude))
                Set(properties, "gps.altitude", Number(gps.TryGetByte(GpsDirectory.TagAltitudeRef, out var below) && below == 1 ? -altitude.ToDouble() : altitude.ToDouble()));
        }
    }
    #endregion

    #region PDF
    private static void ReadPdf(Stream content, Dictionary<string, string> properties)
    {
        using var document = PdfDocument.Open(content, new ParsingOptions { UseLenientParsing = true });
        var info = document.Information;
        Set(properties, "pdf.title", info.Title);
        Set(properties, "pdf.author", info.Author);
        Set(properties, "pdf.subject", info.Subject);
        Set(properties, "pdf.keywords", info.Keywords);
        Set(properties, "pdf.creator", info.Creator);
        Set(properties, "pdf.producer", info.Producer);
        if (info.GetCreatedDateTimeOffset() is { } created)
            Set(properties, "pdf.createdAt", Iso(created));
        if (info.GetModifiedDateTimeOffset() is { } modified)
            Set(properties, "pdf.modifiedAt", Iso(modified));
        Set(properties, "pdf.pages", document.NumberOfPages.ToString(CultureInfo.InvariantCulture));
        Set(properties, "pdf.version", document.Version.ToString("0.0", CultureInfo.InvariantCulture));
        if (document.IsEncrypted)
            Set(properties, "pdf.encrypted", "true");
    }
    #endregion

    #region Office
    /// <summary>The largest property part read from an Office file's zip.</summary>
    private const long MaxPart = 1024 * 1024;

    private static void ReadOffice(Stream content, Dictionary<string, string> properties)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        if (Part(zip, "docProps/core.xml") is { } core)
        {
            foreach (var (element, key) in new[]
            {
                ("title", "title"), ("subject", "subject"), ("creator", "creator"), ("keywords", "keywords"), ("description", "description"),
                ("lastModifiedBy", "lastModifiedBy"), ("revision", "revision"), ("category", "category")
            })
                Set(properties, $"office.{key}", Value(core, element));
            foreach (var (element, key) in new[] { ("created", "createdAt"), ("modified", "modifiedAt") })
                if (Value(core, element) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                    Set(properties, $"office.{key}", Iso(when.ToUniversalTime().UtcDateTime) + "Z");
        }
        if (Part(zip, "docProps/app.xml") is { } app)
            foreach (var (element, key) in new[] { ("Application", "application"), ("Company", "company"), ("Pages", "pages"), ("Words", "words"), ("Slides", "slides") })
                Set(properties, $"office.{key}", Value(app, element));
    }

    private static XDocument? Part(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null || entry.Length > MaxPart)
            return null;
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPart });
        return XDocument.Load(reader);
    }

    private static string? Value(XDocument document, string localName)
        => document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;
    #endregion
}
