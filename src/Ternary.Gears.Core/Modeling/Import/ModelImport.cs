using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Ternary.Code.Core;
using Ternary.Data.Spreadsheet;

namespace Ternary.Gears.Modeling.Import;

/// <summary>Models read from a file, for the Model Builder's review before they're added to the draft.</summary>
/// <param name="Models">The models found, each with its properties (and, from nested data, relations).</param>
/// <param name="Warnings">What was changed or left out on the way (a reserved name, an empty sheet).</param>
/// <param name="Error">Why the file couldn't be read, if it couldn't.</param>
/// <param name="Datasets">Datasets found (a DBML Enum), which the models' dataset fields point to.</param>
public sealed record ModelParseResult(IReadOnlyList<RecordModel> Models, IReadOnlyList<string> Warnings, string? Error = null,
    IReadOnlyList<DatasetModel>? Datasets = null);

/// <summary>
/// Makes models from files: a CSV file's columns (read as External Data Sources read them,
/// <see cref="CsvPreview"/>), or each sheet of a workbook. Each column becomes a property whose type
/// is inferred from up to <see cref="SampleRows"/> rows (<see cref="Infer"/>). Nothing is saved:
/// the models go to the Model Builder's draft.
/// </summary>
public static partial class ModelImport
{
    /// <summary>How many rows are read to infer the columns' types.</summary>
    public const int SampleRows = 1000;

    /// <summary>Lengths a text property's max length is rounded up to; past the last it's long text.</summary>
    private static readonly int[] Lengths = [50, 100, 255, 500, 1000, 2000, 4000];

    /// <summary>Names every record has (ModelMapper's), which a column can't take.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "Id", "Version", "TimeStamp" };

    // ---- CSV ----

    /// <summary>
    /// A model from CSV text: named after <paramref name="fileName"/>, a property per column.
    /// <paramref name="separator"/> null works it out from the first line (comma, semicolon, tab or pipe).
    /// </summary>
    public static ModelParseResult FromCsv(string text, string fileName, string? separator = null, bool header = true)
    {
        text = text.TrimStart('﻿');
        if (string.IsNullOrWhiteSpace(text))
            return new([], [], "The file is empty.");
        var settings = new CsvSettings
        {
            Separator = string.IsNullOrEmpty(separator) ? SeparatorOf(text) : separator,
            HeaderMode = header ? CsvHeaderMode.HeaderPresent : CsvHeaderMode.HeaderAbsent,
            TrimData = true,
            ReturnEmptyForMissingColumn = true,
            AllowNewLineInEnclosedFieldValues = true
        };
        var read = CsvPreview.Read(text, settings, take: SampleRows);
        if (read.Error is { } error)
            return new([], [], error);
        if (read.Columns.Count == 0)
            return new([], [], "No columns were found.");
        List<string> warnings = [];
        var columns = header ? read.Columns : [.. read.Columns.Select((_, i) => $"Column {i + 1}")];
        var model = Model(ModelName(Path.GetFileNameWithoutExtension(fileName), "Imported"), columns,
            [.. read.Rows.Select(r => (IReadOnlyList<string?>)r)], warnings);
        return new([model], warnings);
    }

    /// <summary>The separator the first line uses most: comma, semicolon, tab or pipe.</summary>
    public static string SeparatorOf(string text)
    {
        var line = text.Split('\n', 2)[0];
        return new[] { ",", ";", "\t", "|" }.OrderByDescending(s => line.Count(c => c == s[0])).First();
    }

    // ---- XLSX ----

    /// <summary>A model per sheet of a workbook (its Excel Table's name, or the sheet's), its headers on <paramref name="headerRow"/>.</summary>
    public static ModelParseResult FromXlsx(Stream stream, int headerRow = 1)
    {
        List<string> warnings = [];
        List<RecordModel> models = [];
        try
        {
            using var workbook = WorkbookSheet.Open(stream);
            foreach (var worksheet in workbook.Worksheets)
            {
                var sheet = XlsxPreview.Locate(worksheet, new XlsxSettings { HeaderRow = Math.Max(headerRow, 1) });
                var columns = XlsxPreview.Columns(sheet);
                if (columns.Count == 0)
                {
                    warnings.Add($"{worksheet.Name} has no columns; it's left out.");
                    continue;
                }
                var rows = sheet.DataRows().Take(SampleRows)
                    .Select(row => (IReadOnlyList<string?>)[.. columns.Select((_, i) => Text(sheet.Value(row, i)))]).ToList();
                models.Add(Model(ModelName(sheet.Table?.Name ?? sheet.Name, "Sheet"), columns, rows, warnings));
            }
        }
        catch (SpreadsheetException e)
        {
            return new([], [], e.Message);
        }
        return models.Count == 0 ? new([], warnings, "No sheet has columns.") : new(models, warnings);
    }

    /// <summary>A cell as text inference reads: numbers and dates in invariant form, nothing for blanks and errors.</summary>
    private static string? Text(XLCellValue value)
    {
        if (value.IsBlank || value.IsError)
            return null;
        if (value.IsBoolean)
            return value.GetBoolean() ? "true" : "false";
        if (value.IsNumber)
            return value.GetNumber().ToString("R", CultureInfo.InvariantCulture);
        if (value.IsDateTime)
        {
            var moment = value.GetDateTime();
            return moment.TimeOfDay == TimeSpan.Zero ? moment.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : moment.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (value.IsTimeSpan)
            return value.GetTimeSpan().ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        return value.GetText();
    }

    // ---- Models and properties ----

    /// <summary>A model named <paramref name="name"/>: a property per column, its type inferred from the rows.</summary>
    internal static RecordModel Model(string name, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string?>> rows, List<string> warnings)
    {
        HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);
        List<PropertyModel> properties = [];
        for (var i = 0; i < columns.Count; i++)
        {
            var header = columns[i].Trim();
            var property = Infer(PropertyName(header, i, name, taken, warnings), rows.Select(r => i < r.Count ? r[i] : null));
            property.Position = i;
            property.Label = Label(header, property.Name);
            properties.Add(property);
        }
        return new RecordModel { Name = name, Properties = properties };
    }

    /// <summary>A column's property name: its header as a C# name, not one every record has, and not taken.</summary>
    private static string PropertyName(string header, int index, string model, HashSet<string> taken, List<string> warnings)
    {
        var name = IdentifierName(header) ?? $"Column{index + 1}";
        if (Reserved.Contains(name) || name == model)
        {
            var renamed = $"Source{name}";
            warnings.Add($"{model}: {name} is built in to every record, so the file's {header} is {renamed}.");
            name = renamed;
        }
        var unique = name;
        for (var n = 2; !taken.Add(unique); n++)
            unique = $"{name}{n}";
        return unique;
    }

    /// <summary>Short words kept lower case inside a title: Date of Birth, Terms and Conditions.</summary>
    private static readonly HashSet<string> MinorWords = new(StringComparer.OrdinalIgnoreCase)
        { "a", "an", "and", "as", "at", "but", "by", "for", "from", "in", "into", "nor", "of", "on", "or", "per", "the", "to", "via", "vs", "with" };

    /// <summary>Common acronyms, written as such in any case: customer_id → Customer ID.</summary>
    private static readonly Dictionary<string, string> Acronyms = new(StringComparer.OrdinalIgnoreCase)
        { ["id"] = "ID", ["url"] = "URL", ["uri"] = "URI", ["api"] = "API", ["uuid"] = "UUID", ["guid"] = "GUID", ["ip"] = "IP", ["sku"] = "SKU", ["utc"] = "UTC" };

    /// <summary>
    /// A property's label from a file's column or field name, in Title Case:
    /// <c>first_name</c>, <c>first-name</c>, <c>firstName</c> and <c>FIRST NAME</c> → First Name;
    /// <c>date_of_birth</c> → Date of Birth; <c>customer_ID</c> → Customer ID. A name with spaces in
    /// mixed case was written by a person (<c>Price (USD)</c>, <c>e-Mail</c>), so it's kept as it is.
    /// Null when it would only repeat the property's name (<c>email</c> as Email).
    /// </summary>
    public static string? Label(string text, string property)
    {
        var label = Title(text.Trim());
        if (label.Length > 200)
            label = label[..200].TrimEnd();
        return label.Length == 0 || label == property ? null : label;
    }

    /// <summary>Text in Title Case (see <see cref="Label"/>); a person's mixed-case wording is kept.</summary>
    public static string Title(string text)
    {
        var spaced = text.Contains(' ');
        var mixed = text.Any(char.IsUpper) && text.Any(char.IsLower);
        if (spaced && mixed)
            return Regex.Replace(text, @"\s+", " ");
        var words = Regex.Replace(text, @"[_\-.\s]+", " ");
        // camelCase and PascalCase: firstName → first Name, HTTPStatus → HTTP Status, line2 stays.
        words = Regex.Replace(words, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        var parts = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // A word that's all capitals among mixed ones is an acronym (customer_ID), as is a short one on
        // its own (SKU); in all-capital text (FIRST_NAME) it's not.
        var shouting = !text.Any(char.IsLower) && !(parts.Length == 1 && parts[0].Length <= 4);
        for (var i = 0; i < parts.Length; i++)
        {
            var word = parts[i];
            if (Acronyms.TryGetValue(word, out var acronym))
            {
                parts[i] = acronym;
                continue;
            }
            if (!shouting && word.Length > 1 && word.All(c => !char.IsLetter(c) || char.IsUpper(c)))
                continue;
            parts[i] = i > 0 && i < parts.Length - 1 && MinorWords.Contains(word)
                ? word.ToLowerInvariant()
                : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
        }
        return string.Join(' ', parts);
    }

    /// <summary>
    /// A name as a PascalCase C# name (IdentifierRules): a leading digit gets a word in front
    /// (<c>2nd</c> → <c>Column2nd</c>), and an escaped keyword a word after (<c>@event</c> → <c>EventValue</c>).
    /// </summary>
    public static string? IdentifierName(string text)
    {
        if (!IdentifierRules.TryToPascalCase(text, out var name))
            return null;
        if (name.StartsWith('@'))
            name = name[1..] + "Value";
        if (name.StartsWith('_'))
            name = "Column" + name.TrimStart('_');
        return name.Length > 0 && char.IsLetter(name[0]) ? name : null;
    }

    /// <summary>
    /// A model's name from a file's or sheet's: PascalCase and singular (<c>order lines.csv</c> →
    /// <c>OrderLine</c>), or <paramref name="fallback"/> when it has no letters.
    /// </summary>
    public static string ModelName(string text, string fallback)
    {
        var name = IdentifierName(text) ?? fallback;
        return Singular(name);
    }

    /// <summary>The last word of a PascalCase name made singular: Categories → Category, Boxes → Box, Orders → Order.</summary>
    public static string Singular(string name)
    {
        if (name.EndsWith("ies", StringComparison.Ordinal) && name.Length > 4)
            return name[..^3] + "y";
        if (Regex.IsMatch(name, "(ss|x|ch|sh)es$") && name.Length > 4)
            return name[..^2];
        if (name.EndsWith('s') && !name.EndsWith("ss", StringComparison.Ordinal) && !name.EndsWith("us", StringComparison.Ordinal) && name.Length > 3)
            return name[..^1];
        return name;
    }

    /// <summary>
    /// A property from a column's values: the narrowest type every value fits (yes/no; whole
    /// numbers, then long ones; decimals with their scale; a GUID; a date, a date and time, a time;
    /// otherwise text with a max length rounded up, or long text past 4,000, checked as an email
    /// address or URL when every value is one). Optional when a value is blank (or there are none).
    /// </summary>
    public static PropertyModel Infer(string name, IEnumerable<string?> values)
    {
        List<string> given = [];
        var blank = false;
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                blank = true;
            else
                given.Add(value.Trim());
        }
        var property = new PropertyModel { Name = name, Nullable = blank || given.Count == 0 };
        var type = given.Count == 0 ? (PropertyType?)null
            : new[] { PropertyType.Bool, PropertyType.Int, PropertyType.Long, PropertyType.Decimal, PropertyType.Guid, PropertyType.Date, PropertyType.DateTime, PropertyType.Time }
                .Cast<PropertyType?>().FirstOrDefault(t => given.All(v => Fits(t!.Value, v)));
        if (type is { } found)
        {
            property.Type = found;
            if (found == PropertyType.Decimal)
            {
                var scale = given.Max(v => v.Contains('.') ? v.Length - v.IndexOf('.') - 1 : 0);
                var digits = given.Max(v => Digits(v.Split('.')[0]));
                property.Scale = Math.Clamp(Math.Max(scale, 2), 0, 10);
                property.Precision = Math.Clamp(Math.Max(18, digits + property.Scale.Value), 1, 38);
            }
            return property;
        }
        property.Type = PropertyType.String;
        // Every value an email address, or a web address: the Form tab's check.
        if (given.Count > 0 && given.All(v => Email().IsMatch(v)))
            property.Check = TextCheck.Email;
        else if (given.Count > 0 && given.All(v => Web().IsMatch(v)))
            property.Check = TextCheck.Url;
        var longest = given.Count == 0 ? 0 : given.Max(v => v.Length);
        if (longest > Lengths[^1])
            property.TextFormat = TextFormat.Plain;
        else
            property.MaxLength = Lengths.First(l => l >= longest);
        return property;
    }

    private static int Digits(string text) => text.Count(char.IsDigit);

    /// <summary>Whether a (non-blank, trimmed) value is one of <paramref name="type"/>.</summary>
    internal static bool Fits(PropertyType type, string value) => type switch
    {
        PropertyType.Bool => value.ToLowerInvariant() is "true" or "false" or "yes" or "no",
        // Leading zeros (a zip or a code) keep it text.
        PropertyType.Int => Whole().IsMatch(value) && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        PropertyType.Long => Whole().IsMatch(value) && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        PropertyType.Decimal => Number().IsMatch(value) && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
        PropertyType.Guid => Guid.TryParseExact(value, "D", out _) || Guid.TryParseExact(value, "B", out _),
        PropertyType.Date => DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        PropertyType.DateTime => Fits(PropertyType.Date, value)
            || (Moment().IsMatch(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
            || DateTime.TryParseExact(value, MomentFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out _),
        PropertyType.Time => Clock().IsMatch(value),
        _ => false
    };

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy/MM/dd", "M/d/yyyy", "MM/dd/yyyy", "d MMM yyyy", "MMM d, yyyy"];
    private static readonly string[] MomentFormats = ["M/d/yyyy H:mm", "M/d/yyyy H:mm:ss", "M/d/yyyy h:mm tt", "M/d/yyyy h:mm:ss tt"];

    [GeneratedRegex(@"^[+-]?(0|[1-9]\d{0,18})$")]
    private static partial Regex Whole();

    [GeneratedRegex(@"^[+-]?([1-9]\d{0,2}(,\d{3})+|0|[1-9]\d*)(\.\d+)?$")]
    private static partial Regex Number();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex Email();

    [GeneratedRegex(@"^https?://\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex Web();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}")]
    private static partial Regex Moment();

    [GeneratedRegex(@"^([01]?\d|2[0-3]):[0-5]\d(:[0-5]\d)?(\s?[AaPp][Mm])?$")]
    private static partial Regex Clock();
}
