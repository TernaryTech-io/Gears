using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Automation;

/// <summary>
/// Test data for a trigger (Trigger-Models-Plan step 3): records of a model, a file type or a shape,
/// made by rules from each property's type, name and limits. A name looks like a name, an email
/// like an email; numbers, dates and text keep within their limits; a dataset's key is one of its
/// values (as the Import node and the run check read it). A has-one other than a dataset is left
/// empty. The same seed makes the same records. Values are written as a record's JSON is: by the
/// C# property names, with its <c>Id</c> (a shape and a data source's row have none).
/// </summary>
public sealed class TestRecords(ModelDocument document, int seed = 1)
{
    /// <summary>The most records one ask makes.</summary>
    public const int MaxCount = 50;

    private static readonly string[] FirstNames = ["Ada", "Ben", "Chloe", "Dev", "Elena", "Felix", "Grace", "Hiro", "Iris", "Jonah", "Kara", "Leo", "Maya", "Noor", "Owen", "Priya"];
    private static readonly string[] LastNames = ["Lovelace", "Okafor", "Martin", "Patel", "Rossi", "Schmidt", "Tanaka", "Nguyen", "Garcia", "Kowalski", "Haddad", "Larsen"];
    private static readonly string[] Companies = ["Northwind Traders", "Contoso Ltd", "Fabrikam Inc", "Tailspin Toys", "Adventure Works", "Wide World Importers", "Proseware", "Litware"];
    private static readonly string[] Cities = ["Lisbon", "Denver", "Osaka", "Toronto", "Nairobi", "Oslo", "Austin", "Melbourne", "Lyon", "Pune"];
    private static readonly string[] Countries = ["Portugal", "United States", "Japan", "Canada", "Kenya", "Norway", "Australia", "France", "India"];
    private static readonly string[] Streets = ["Maple Street", "Harbor Road", "Station Avenue", "Mill Lane", "Park Drive", "King Street"];
    private static readonly string[] Words = ["quarterly", "review", "invoice", "travel", "supplies", "project", "renewal", "audit", "training", "meeting", "shipment", "repair"];
    private static readonly string[] Colors = ["Red", "Blue", "Green", "Amber", "Teal", "Violet"];
    private static readonly string[] PersonModels = ["person", "people", "customer", "contact", "employee", "user", "member", "owner", "author", "student", "patient", "client", "staff"];

    /// <summary>Records of <paramref name="model"/>, numbered from 1.</summary>
    public List<JsonObject> Make(RecordModel model, int count)
    {
        count = Math.Clamp(count, 1, MaxCount);
        return [.. Enumerable.Range(1, count).Select(n => Make(model, n, new Random(Stable(seed, model.Name, n))))];
    }

    /// <summary>A seed from the seed, the model and the record's number that's the same in every process (HashCode's isn't).</summary>
    private static int Stable(int seed, string model, int number)
    {
        unchecked
        {
            var hash = (uint)2166136261;
            foreach (var c in $"{seed}:{model.ToLowerInvariant()}:{number}")
                hash = (hash ^ c) * 16777619;
            return (int)(hash & int.MaxValue);
        }
    }

    private JsonObject Make(RecordModel model, int number, Random random)
    {
        var record = new JsonObject();
        // A stored model's records have their key; a file type's is its file's id.
        if (!model.Shape && model.Source is null)
            record["Id"] = Id(random);
        var keys = ModelMapper.ForeignKeysOf(document, model).ToDictionary(k => k.Name, k => k, StringComparer.Ordinal);
        var person = PersonModels.Any(p => model.Name.Contains(p, StringComparison.OrdinalIgnoreCase));
        foreach (var property in model.Properties.Where(p => p.Key is null && p.Name != "Id"))
        {
            if (keys.TryGetValue(property.Name, out var key))
            {
                // A dataset's key: one of its values, which reads as its record's key. Another model's: empty.
                var dataset = document.Datasets.FirstOrDefault(d => d.Name == key.Target);
                record[property.Name] = dataset is { Values.Count: > 0 } ? dataset.Values[random.Next(dataset.Values.Count)].Value : null;
                continue;
            }
            record[property.Name] = property.Array
                ? new JsonArray(Value(property, number, random, person), Value(property, number, random, person))
                : Value(property, number, random, person);
        }
        // A has-one's key the properties don't list (a convention key): a dataset's value too.
        foreach (var key in keys.Values.Where(k => !record.ContainsKey(k.Name)))
        {
            var dataset = document.Datasets.FirstOrDefault(d => d.Name == key.Target);
            record[key.Name] = dataset is { Values.Count: > 0 } ? dataset.Values[random.Next(dataset.Values.Count)].Value : null;
        }
        return record;
    }

    private static string Id(Random random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes).ToString("N");
    }

    private static JsonNode? Value(PropertyModel property, int number, Random random, bool person) => property.Type switch
    {
        PropertyType.String => property.File ? Id(random) : Text(property, number, random, person),
        PropertyType.Int => JsonValue.Create((int)Number(property, random, 1, 1000, 0)),
        PropertyType.Long => JsonValue.Create((long)Number(property, random, 1, 100_000, 0)),
        PropertyType.Decimal => JsonValue.Create(Number(property, random, 1, 5000, Math.Min(property.Scale ?? 2, 4))),
        PropertyType.Double => JsonValue.Create((double)Number(property, random, 0, 1000, 3)),
        PropertyType.Bool => JsonValue.Create(number % 2 == 1),
        PropertyType.DateTime => JsonValue.Create(When(property, random).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
        PropertyType.Date => JsonValue.Create(DateOnly.FromDateTime(When(property, random)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        PropertyType.Time => JsonValue.Create(new TimeOnly(8 + random.Next(10), random.Next(4) * 15).ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
        PropertyType.Guid => JsonValue.Create(Guid.Parse(Id(random)).ToString()),
        _ => null
    };

    /// <summary>A number within the property's range (else the given one), with so many decimals.</summary>
    private static decimal Number(PropertyModel property, Random random, decimal low, decimal high, int decimals)
    {
        if (decimal.TryParse(property.Minimum, NumberStyles.Number, CultureInfo.InvariantCulture, out var min)) low = min;
        if (decimal.TryParse(property.Maximum, NumberStyles.Number, CultureInfo.InvariantCulture, out var max)) high = max;
        if (high < low) high = low;
        var value = low + (decimal)random.NextDouble() * (high - low);
        return Math.Clamp(Math.Round(value, decimals, MidpointRounding.ToZero), low, high);
    }

    /// <summary>A time in the last 90 days, within the property's range.</summary>
    private static DateTime When(PropertyModel property, Random random)
    {
        var anchor = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);
        var low = DateTime.TryParse(property.Minimum, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var min) ? min : anchor.AddDays(-90);
        var high = DateTime.TryParse(property.Maximum, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var max) ? max : anchor;
        if (high < low) high = low;
        var minutes = (high - low).TotalMinutes;
        return low.AddMinutes(Math.Floor(random.NextDouble() * minutes / 15) * 15);
    }

    private static string Text(PropertyModel property, int number, Random random, bool person)
    {
        string Pick(string[] list) => list[random.Next(list.Length)];
        var name = property.Name.ToLowerInvariant();
        var first = Pick(FirstNames);
        var last = Pick(LastNames);
        var text = property.Check switch
        {
            TextCheck.Email => $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}@example.com",
            TextCheck.Phone => $"+1 555 01{random.Next(10, 99)}",
            TextCheck.Url => $"https://example.com/{Pick(Words)}/{number}",
            _ => null
        } ?? (name switch
        {
            _ when name.Contains("email") => $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}@example.com",
            _ when name.Contains("phone") || name.Contains("mobile") => $"+1 555 01{random.Next(10, 99)}",
            _ when name.Contains("url") || name.Contains("website") || name.Contains("link") => $"https://example.com/{Pick(Words)}/{number}",
            _ when name.Contains("firstname") || name == "first" || name == "givenname" => first,
            _ when name.Contains("lastname") || name == "last" || name.Contains("surname") || name == "familyname" => last,
            _ when name.Contains("company") || name.Contains("organization") || name.Contains("vendor") || name.Contains("supplier") => Pick(Companies),
            _ when name.Contains("city") || name.Contains("town") => Pick(Cities),
            _ when name.Contains("country") => Pick(Countries),
            _ when name.Contains("street") || name.Contains("address") => $"{random.Next(1, 400)} {Pick(Streets)}",
            _ when name.Contains("zip") || name.Contains("postal") || name.Contains("postcode") => random.Next(10000, 99999).ToString(CultureInfo.InvariantCulture),
            _ when name.Contains("color") || name.Contains("colour") => Pick(Colors),
            _ when name.Contains("code") || name.Contains("number") || name.Contains("sku") || name.Contains("reference") || name.EndsWith("no", StringComparison.Ordinal)
                => $"{char.ToUpperInvariant(property.Name[0])}{char.ToUpperInvariant(property.Name[^1])}-{number:0000}",
            _ when name.Contains("description") || name.Contains("note") || name.Contains("comment") || name.Contains("summary") || name.Contains("body")
                || property.TextFormat is not null
                => $"{Capital(Pick(Words))} {Pick(Words)} for {Pick(Companies)}, item {number}.",
            _ when name.Contains("name") || name == "title" || name.Contains("label") => person ? $"{first} {last}" : $"{Capital(Pick(Words))} {Pick(Words)} {number}",
            _ => $"{Capital(Pick(Words))} {number}"
        });
        // Within its limits.
        if (property.MaxLength is { } most && text.Length > most) text = text[..Math.Max(most, 0)];
        if (property.MinLength is { } least && text.Length < least) text = text.PadRight(least, 'x');
        return text;
    }

    private static string Capital(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];
}
