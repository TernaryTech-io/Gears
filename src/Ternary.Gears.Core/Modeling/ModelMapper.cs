using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Data.Types;

namespace Ternary.Gears.Modeling;

/// <summary>A problem with a model document, at a path the Studio can point to (<c>models[1].properties[2].name</c>).</summary>
public sealed record ModelIssue(string Path, string Message);

/// <summary>
/// Reads a spec (<see cref="CodeAssembly"/>) into a <see cref="ModelDocument"/>, and merges a
/// saved document back into the spec.
/// </summary>
/// <remarks>
/// <para>
/// Merging edits the spec in place of regenerating it: everything the designer doesn't manage
/// (developers' attributes, methods, constructors, properties of types it can't show) is kept.
/// </para>
/// <para>
/// Renames keep their data on every provider by pinning the stored name: a renamed model gets
/// <c>[DbTable("OldName")]</c> and a renamed property <c>[DbColumn("OldName")]</c>, so the table,
/// column or document field never changes.
/// </para>
/// </remarks>
public static class ModelMapper
{
    /// <summary>The members <see cref="RecordBase"/> already declares.</summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase) { "Id", "Version", "TimeStamp" };

    private static readonly HashSet<string> DataSourceBases =
        ["SqlLiteDataSource", "MsSqlDataSource", "PgSqlDataSource", "MySqlDataSource", "MongoDbDataSource", "LiteDbDataSource",
         "SqlLiteProvider", "MsSqlDataSourceProvider", "PgSqlDataProvider", "MySqlDataSourceProvider", "MongoDbDataProvider", "LiteDbDataProvider"];

    #region Reading

    /// <summary>
    /// The base interface every model of a project implements: <c>I</c> plus the last segment of
    /// its root namespace ("OnlineShop" → <c>IOnlineShop</c>). It doesn't follow later renames of
    /// the project, so the data source and its tables stay put.
    /// </summary>
    public static string BaseInterfaceName(string rootNamespace)
        => RecordSpecExtensions.CategoryInterfaceName(rootNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? rootNamespace);

    /// <summary>
    /// The document for <paramref name="spec"/>, with every <c>OriginalName</c> set to the current
    /// name. Models are listed by name, whatever record interface they implement.
    /// </summary>
    public static ModelDocument Read(CodeAssembly spec, string? commit = null)
    {
        var interfaces = spec.Interfaces.Where(DataSourceSpecExtensions.IsCategory).ToList();
        var document = new ModelDocument { BaseCommit = commit, Interface = interfaces.Count == 1 ? interfaces[0].Name : null };
        document.Models.AddRange(interfaces
            .SelectMany(i => Records(spec, i).Select(record => ReadRecord(record, i.Name)))
            .OrderBy(m => m.Name, StringComparer.Ordinal));
        return document;
    }

    private static RecordModel ReadRecord(CodeClass record, string recordInterface)
    {
        var model = new RecordModel
        {
            Name = record.Name,
            OriginalName = record.Name,
            Description = record.Description,
            Interface = recordInterface,
            StoredName = Find(record.Attributes, "DbTable") is { } table ? Positional(table) : null,
            FileType = Find(record.Attributes, "DbFileType") is not null
        };
        // Positions follow the class's member order; developers' members and relation keys don't count.
        var position = 0;
        foreach (var property in record.Properties)
        {
            if (ArrayElementType(property) is { } element)
            {
                model.Properties.Add(ReadProperty(property, element, array: true, position++));
            }
            else if (RelationAttribute(property) is { } relation)
            {
                var target = property.Type.TypeArguments.FirstOrDefault()?.Name ?? property.Type.Name ?? string.Empty;
                model.Relations.Add(new RelationModel
                {
                    Name = property.Name,
                    OriginalName = property.Name,
                    Kind = IsAttribute(relation, "DbHasMany") ? RelationKind.HasMany : RelationKind.HasOne,
                    Target = target,
                    InverseProperty = Named(relation, nameof(DbRelationAttribute.InverseProperty)),
                    InverseRelation = Enum.TryParse<InverseKind>(LastSegment(Named(relation, nameof(DbRelationAttribute.InverseRelation))), out var inverse) ? inverse : null,
                    StoreAsCollection = Named(relation, nameof(DbHasManyAttribute.StoreAsCollection)) == "true",
                    Position = position++
                });
            }
            else if (TypeOf(property.Type) is { } type)
            {
                model.Properties.Add(ReadProperty(property, type, array: false, position++));
            }
        }
        return model;
    }

    private static PropertyModel ReadProperty(CodeProperty property, PropertyType type, bool array, int position)
    {
        var column = Find(property.Attributes, "DbColumn");
        var index = Find(property.Attributes, "DbIndex");
        var display = Find(property.Attributes, "Display");
        var format = Find(property.Attributes, "DbFormat");
        return new PropertyModel
        {
            Name = property.Name,
            OriginalName = property.Name,
            Type = type,
            Array = array,
            TextFormat = TextFormatOf(property),
            File = Find(property.Attributes, "DataType") is { } upload && LastSegment(Positional(upload)) == nameof(DataType.Upload),
            Position = position,
            Nullable = !array && property.Type.Nullable,
            Required = Find(property.Attributes, "Required") is not null,
            MaxLength = Find(property.Attributes, "MaxLength") is { } max && int.TryParse(Positional(max), out var length) ? length : null,
            MinLength = Find(property.Attributes, "MinLength") is { } min && int.TryParse(Positional(min), out var least) ? least : null,
            Check = CheckOf(property),
            Pattern = Find(property.Attributes, "RegularExpression") is { } regex ? Positional(regex) : null,
            PatternMessage = Find(property.Attributes, "RegularExpression") is { } said ? Named(said, nameof(ValidationAttribute.ErrorMessage)) : null,
            Minimum = RangeOf(property, type, 0),
            Maximum = RangeOf(property, type, 1),
            Precision = column is not null && int.TryParse(Named(column, nameof(DbColumnAttribute.Precision)), out var precision) ? precision : null,
            Scale = column is not null && int.TryParse(Named(column, nameof(DbColumnAttribute.Scale)), out var scale) ? scale : null,
            Default = Find(property.Attributes, "DbDefaultValue") is { } fallback ? Positional(fallback) : null,
            Label = display is null ? null : Named(display, nameof(DisplayAttribute.Name)),
            Description = property.Description,
            Format = format is not null && Enum.TryParse<DataTypeFormat>(LastSegment(Positional(format)), out var f) ? f : null,
            Indexed = index is not null,
            Unique = index is not null && Named(index, nameof(DbIndexAttribute.Unique)) == "true",
            IndexDescending = index is not null && Named(index, nameof(DbIndexAttribute.IsDecendng)) == "true",
            StoredName = column is null ? null : Positional(column)
        };
    }

    /// <summary>What short text must look like, by its DataAnnotations.</summary>
    private static TextCheck? CheckOf(CodeProperty property)
        => Find(property.Attributes, "EmailAddress") is not null ? TextCheck.Email
            : Find(property.Attributes, "Phone") is not null ? TextCheck.Phone
            : Find(property.Attributes, "Url") is not null ? TextCheck.Url
            : Find(property.Attributes, "RegularExpression") is not null ? TextCheck.Pattern
            : null;

    /// <summary>
    /// A <c>[Range]</c>'s least (<paramref name="end"/> 0) or most (1): its values after the type
    /// (<c>[Range(typeof(decimal), "0", "100")]</c>) or on their own (<c>[Range(0, 100)]</c>). The
    /// type's own extreme, written for an open end, reads as none.
    /// </summary>
    private static string? RangeOf(CodeProperty property, PropertyType type, int end)
    {
        if (Find(property.Attributes, "Range") is not { } range)
            return null;
        var values = range.Arguments.Where(a => a.ArgumentFormat == CodeArgumentFormat.ValueLiteral && a.Kind != CodeArgumentKind.TypeOf)
            .OrderBy(a => a.Order).Select(a => a.Value).ToList();
        return values.Count == 2 && values[end] is { } value && value != RangeEnds(type)[end] ? value : null;
    }

    /// <summary>The values a <c>[Range]</c> is written with for an open end: the type's least and most.</summary>
    private static string[] RangeEnds(PropertyType type) => type switch
    {
        PropertyType.Int => [int.MinValue.ToString(CultureInfo.InvariantCulture), int.MaxValue.ToString(CultureInfo.InvariantCulture)],
        PropertyType.Long => [long.MinValue.ToString(CultureInfo.InvariantCulture), long.MaxValue.ToString(CultureInfo.InvariantCulture)],
        PropertyType.Decimal => [decimal.MinValue.ToString(CultureInfo.InvariantCulture), decimal.MaxValue.ToString(CultureInfo.InvariantCulture)],
        PropertyType.Double => [double.MinValue.ToString("R", CultureInfo.InvariantCulture), double.MaxValue.ToString("R", CultureInfo.InvariantCulture)],
        PropertyType.Date => ["0001-01-01", "9999-12-31"],
        PropertyType.DateTime => ["0001-01-01T00:00:00", "9999-12-31T23:59:59"],
        PropertyType.Time => ["00:00:00", "23:59:59"],
        _ => ["", ""]
    };

    /// <summary>A range's value as something to compare, or null when it isn't one of <paramref name="type"/>.</summary>
    internal static IComparable? RangeValue(PropertyType type, string text) => type switch
    {
        PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double
            => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
        PropertyType.Date => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
        PropertyType.DateTime => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var moment) ? moment : null,
        PropertyType.Time => TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out var time) ? time : null,
        _ => null
    };

    /// <summary>The long-text format a <c>[DataType]</c> attribute names, if it's one the designer manages.</summary>
    private static TextFormat? TextFormatOf(CodeProperty property)
        => Find(property.Attributes, "DataType") is { } dataType ? TextFormatOf(LastSegment(Positional(dataType))) : null;

    private static TextFormat? TextFormatOf(string? dataType) => dataType switch
    {
        nameof(DataType.MultilineText) => TextFormat.Plain,
        nameof(TextFormat.Markdown) => TextFormat.Markdown,
        nameof(TextFormat.Code) => TextFormat.Code,
        nameof(TextFormat.Json) => TextFormat.Json,
        _ => null
    };

    #endregion

    #region Validation

    /// <summary>
    /// Everything wrong with <paramref name="document"/> for <paramref name="provider"/>; empty when
    /// it can be saved. Set the document's <see cref="ModelDocument.Interface"/> first. Relations to
    /// datasets are checked as <see cref="Datasets.Shape"/> makes them.
    /// </summary>
    public static List<ModelIssue> Validate(ModelDocument document, DataSourceProvider provider)
    {
        // External data sources' models are checked on their own rules; the rest as the Project Database's.
        if (document.DataSources.Count > 0 || document.Models.Any(m => m.Source is not null || m.Shape))
        {
            var (own, positions) = ExternalDataSources.Without(document);
            var found = ExternalDataSources.Remap(Validate(own, provider), positions);
            ExternalDataSources.Validate(document, [.. own.Models.Select(m => m.Name), .. document.Datasets.Select(d => d.Name)], found);
            Shapes.Validate(document, found);
            return found;
        }
        List<ModelIssue> issues = [];
        var modelNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var datasets = document.Datasets.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var allModels = document.Models.Select(m => m.Name).Concat(datasets.Keys).ToHashSet(StringComparer.Ordinal);
        // The names the base interface and its generated classes take (IOnlineShop, OnlineShopDb, OnlineShopProvider).
        var baseName = document.Interface is { Length: > 1 } i && i[0] == 'I' ? i[1..] : document.Interface;
        HashSet<string> generated = baseName is null ? [] : [document.Interface!, baseName, $"{baseName}Db", $"{baseName}Provider"];

        for (var m = 0; m < document.Models.Count; m++)
        {
            var model = document.Models[m];
            var modelPath = $"models[{m}]";
            if (!IsIdentifier(model.Name))
                issues.Add(new($"{modelPath}.name", "A model name must be a C# identifier: a letter first, then letters, digits or _."));
            else if (!modelNames.Add(model.Name))
                issues.Add(new($"{modelPath}.name", $"There's already a model named {model.Name}."));
            else if (generated.Contains(model.Name))
                issues.Add(new($"{modelPath}.name", $"{model.Name} is taken by the project's generated classes."));

            var members = new HashSet<string>(StringComparer.Ordinal);
            for (var p = 0; p < model.Properties.Count; p++)
                ValidateProperty(model.Properties[p], $"{modelPath}.properties[{p}]", model.Name, members, issues);
            for (var r = 0; r < model.Relations.Count; r++)
            {
                var relation = model.Relations[r];
                var relationPath = $"{modelPath}.relations[{r}]";
                ValidateMemberName(relation.Name, $"{relationPath}.name", model.Name, members, issues);
                if (datasets.TryGetValue(relation.Target, out var dataset))
                {
                    // A dataset's options decide the relation's shape; the dataset itself is checked below.
                    Datasets.Shape(relation, dataset);
                    if (ForeignKeyOf(relation) is { } datasetKey && model.Properties.Any(p => p.Name == datasetKey))
                        issues.Add(new($"{relationPath}.name", $"{datasetKey} holds the key of {relation.Name}, so a property can't use that name."));
                    continue;
                }
                if (!allModels.Contains(relation.Target))
                    issues.Add(new($"{relationPath}.target", $"There's no model or dataset named {relation.Target}."));
                if (!provider.SupportsReferences())
                    issues.Add(new($"{relationPath}.kind", $"{provider} can't store relations between records. Use separate lookups, or pick a relational database for the project."));
                else
                    ValidateRelation(document, model, relation, relationPath, provider, issues);
                if (ForeignKeyOf(relation) is { } key && model.Properties.Any(p => p.Name == key))
                    issues.Add(new($"{relationPath}.name", $"{key} holds the key of {relation.Name}, so a property can't use that name."));
            }
        }
        ValidateKeptKeys(document, issues);
        Datasets.Validate(document, provider, modelNames, issues);
        foreach (var (dataset, d) in document.Datasets.Select((x, i) => (x, i)))
            if (generated.Contains(dataset.Name))
                issues.Add(new($"datasets[{d}].name", $"{dataset.Name} is taken by the project's generated classes."));
        return issues;
    }

    /// <summary>
    /// The relation shapes Ternary.Data builds and its relationship tests cover: a single-sided has
    /// one or has many; one-to-many (a has many paired with a has one back); and many-to-many (a
    /// has many on each side). Both ends of a pair name each other.
    /// </summary>
    private static void ValidateRelation(ModelDocument document, RecordModel model, RelationModel relation, string path, DataSourceProvider provider, List<ModelIssue> issues)
    {
        if (relation.StoreAsCollection)
            issues.Add(new($"{path}.storeAsCollection", "A list of records can't be stored inline: that needs a JSON column. Store it as a relation."));
        if (relation.Kind == RelationKind.HasMany && !provider.SupportsNavigations() && provider != DataSourceProvider.LiteDb)
            issues.Add(new($"{path}.kind", $"{provider} can't store has-many relations."));

        if (string.IsNullOrWhiteSpace(relation.InverseProperty))
        {
            if (relation.InverseRelation is not (null or InverseKind.SingleSided))
                issues.Add(new($"{path}.inverseRelation", $"{relation.Name} has no other side, so it's single-sided."));
            return;
        }
        var target = document.Models.FirstOrDefault(m => m.Name == relation.Target);
        var inverse = target?.Relations.FirstOrDefault(r => r.Name == relation.InverseProperty);
        if (target is null)
            return;
        if (inverse is null || inverse.Target != model.Name)
        {
            issues.Add(new($"{path}.inverseProperty", $"{relation.Target} has no relation {relation.InverseProperty} back to {model.Name}."));
            return;
        }
        if (inverse.InverseProperty != relation.Name)
            issues.Add(new($"{path}.inverseProperty", $"{relation.Target}.{inverse.Name} must name {relation.Name} as its other side too."));
        if (relation.Kind == RelationKind.HasOne && inverse.Kind == RelationKind.HasOne)
            issues.Add(new($"{path}.inverseProperty", "One-to-one relations aren't supported yet. Make one side a has many, or leave the other side out."));
        if (relation.Kind == RelationKind.HasMany && inverse.Kind == RelationKind.HasMany && !provider.SupportsNavigations())
            issues.Add(new($"{path}.inverseProperty", $"{provider} can't store many-to-many relations."));
        var expected = inverse.Kind == RelationKind.HasMany ? InverseKind.ToMany : InverseKind.ToOne;
        if (relation.InverseRelation is { } kind && kind != expected)
            issues.Add(new($"{path}.inverseRelation", $"{relation.Target}.{inverse.Name} is a {(inverse.Kind == RelationKind.HasMany ? "has many" : "has one")}, so the inverse relation is {expected}."));
    }

    /// <summary>
    /// A single-sided has many keeps its key on its target (<see cref="KeptKeyOf"/>), so the target
    /// can't use that name for anything else: a property, a relation, a has-one's key, or a second
    /// single-sided has many from the same model.
    /// </summary>
    private static void ValidateKeptKeys(ModelDocument document, List<ModelIssue> issues)
    {
        foreach (var target in document.Models.Where(m => m.Source is null && m.Name.Length > 0))
        {
            foreach (var group in KeptOn(document, target.Name).GroupBy(k => k.Name))
            {
                var kept = group.ToList();
                var first = kept[0];
                foreach (var key in kept)
                {
                    var path = PathOf(document, key);
                    var relation = $"{key.Model}.{key.Relation.Name}";
                    if (key != first)
                        issues.Add(new($"{path}.inverseProperty", $"{first.Model}.{first.Relation.Name} already keeps its key on {target.Name} ({key.Name}). Give {relation} an other side on {target.Name}."));
                    else if (target.Properties.Any(p => p.Name == key.Name))
                        issues.Add(new($"{path}.target", $"{target.Name}.{key.Name} holds the key of {relation}, so {target.Name} can't have a property of that name."));
                    else if (target.Relations.FirstOrDefault(r => r.Name == key.Name || ForeignKeyOf(r) == key.Name) is { } taken)
                        issues.Add(new($"{path}.inverseProperty", taken.Name == key.Name
                            ? $"{target.Name}.{key.Name} holds the key of {relation}, so {target.Name} can't have a relation of that name."
                            : $"{target.Name}.{taken.Name} already holds {key.Name}. Make it the other side of {relation}, or rename one of them."));
                }
            }
        }
    }

    private static string PathOf(ModelDocument document, RecordKey key)
    {
        var m = document.Models.FindIndex(x => x.Name == key.Model);
        return $"models[{m}].relations[{document.Models[m].Relations.IndexOf(key.Relation)}]";
    }

    internal static void ValidateProperty(PropertyModel property, string path, string model, HashSet<string> members, List<ModelIssue> issues)
    {
        ValidateMemberName(property.Name, $"{path}.name", model, members, issues);
        if (property.Array)
        {
            // A list of values: each item has the type; the list itself takes no other settings.
            if (property.MaxLength is not null || property.Precision is not null || property.Scale is not null)
                issues.Add(new($"{path}.array", "An array's items take no max length, precision or scale yet."));
            if (!string.IsNullOrEmpty(property.Default))
                issues.Add(new($"{path}.default", "An array can't have a default value."));
            if (property.Required || property.Nullable)
                issues.Add(new($"{path}.required", "An array is never empty or missing: it starts as an empty list."));
            if (property.TextFormat is not null)
                issues.Add(new($"{path}.textFormat", "An array's items can't be long text."));
            // Files: a list of File Storage files, each kept as a File property's value is.
            if (property.File && property.Type != PropertyType.String)
                issues.Add(new($"{path}.file", "Files are kept as text: their items' type is String."));
            if (property.Unique || property.Indexed)
                issues.Add(new($"{path}.indexed", "An array can't be indexed."));
            ValidateFileForm(property, path, issues);
            return;
        }
        if (property.TextFormat is not null && property.Type != PropertyType.String)
            issues.Add(new($"{path}.textFormat", "Only text can be long text."));
        if (property.File && (property.Type != PropertyType.String || property.TextFormat is not null))
            issues.Add(new($"{path}.file", "A file is kept as text: its type is String, and it isn't long text."));
        ValidateFileForm(property, path, issues);
        if (property.TextFormat is not null && property.MaxLength is not null)
            issues.Add(new($"{path}.maxLength", "Long text has no max length."));
        if (property.MaxLength is { } max && (property.Type != PropertyType.String || max <= 0))
            issues.Add(new($"{path}.maxLength", "Max length applies to text, and must be above 0."));
        if (property.Precision is not null || property.Scale is not null)
        {
            if (property.Type != PropertyType.Decimal)
                issues.Add(new($"{path}.precision", "Precision and scale apply to decimals."));
            else if (property.Precision is not { } precision || precision is < 1 or > 38)
                issues.Add(new($"{path}.precision", "Precision is the total number of digits, 1 to 38."));
            else if (property.Scale is { } scale && (scale < 0 || scale > precision))
                issues.Add(new($"{path}.scale", "Scale is the digits after the point: 0 up to the precision."));
        }
        if (!string.IsNullOrEmpty(property.Default) && !TryConvertDefault(property.Type, property.Default))
            issues.Add(new($"{path}.default", $"'{property.Default}' isn't a valid {property.Type} value."));
        if (property.Required && property.Nullable)
            issues.Add(new($"{path}.required", "A property can't be both required and nullable."));
        ValidateRules(property, path, issues);
    }

    /// <summary>A File or Files property's Form tab: the largest file, the types it takes, and its storage.</summary>
    private static void ValidateFileForm(PropertyModel property, string path, List<ModelIssue> issues)
    {
        var storage = property.Form?.Storage;
        if (!string.IsNullOrWhiteSpace(storage) && !property.File)
            issues.Add(new($"{path}.form.storage", "Only a File or Files property has a storage."));
        else if (!string.IsNullOrWhiteSpace(storage) && !Files.StorageDefinitions.IsName(storage))
            issues.Add(new($"{path}.form.storage", $"'{storage}' isn't a storage's name."));
        // App files take 100 MB a file; a storage, up to its own limit (checked when a file arrives).
        if (string.IsNullOrWhiteSpace(storage) && property.Form?.MaxSize is <= 0 or > 100)
            issues.Add(new($"{path}.form.maxSize", "A file's largest size in App files is 1 to 100 MB: give the property a storage for larger files."));
        else if (property.Form?.MaxSize is <= 0)
            issues.Add(new($"{path}.form.maxSize", "A file's largest size is at least 1 MB."));
        if (property.Form?.Accept is { Length: > 500 })
            issues.Add(new($"{path}.form.accept", "The accepted file types are at most 500 characters."));
    }

    /// <summary>The Form tab's settings: its checks (DataAnnotations) and how forms show it.</summary>
    private static void ValidateRules(PropertyModel property, string path, List<ModelIssue> issues)
    {
        var shortText = property.Type == PropertyType.String && property.TextFormat is null && !property.File;
        if (property.MinLength is { } min)
        {
            if (!shortText || min < 0)
                issues.Add(new($"{path}.minLength", "A least length applies to short text, and is 0 or more."));
            else if (property.MaxLength is { } max && min > max)
                issues.Add(new($"{path}.minLength", $"The least length is more than the max length ({max})."));
        }
        if (property.Check is { } check)
        {
            if (!shortText)
                issues.Add(new($"{path}.check", "Email, phone, URL and pattern checks apply to short text."));
            else if (check == TextCheck.Pattern)
            {
                if (string.IsNullOrWhiteSpace(property.Pattern))
                    issues.Add(new($"{path}.pattern", "Type the pattern: a regular expression."));
                else if (property.Pattern.Length > 500)
                    issues.Add(new($"{path}.pattern", "A pattern is at most 500 characters."));
                else
                {
                    try
                    {
                        _ = new System.Text.RegularExpressions.Regex(property.Pattern);
                    }
                    catch (ArgumentException e)
                    {
                        issues.Add(new($"{path}.pattern", $"That isn't a regular expression: {e.Message}"));
                    }
                }
            }
        }
        if (property.PatternMessage is { Length: > 200 })
            issues.Add(new($"{path}.patternMessage", "The message is at most 200 characters."));
        var ranged = !property.Array && property.Type is PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double
            or PropertyType.Date or PropertyType.DateTime or PropertyType.Time;
        IComparable? least = null, most = null;
        foreach (var (value, key, what) in new[] { (property.Minimum, "minimum", "least"), (property.Maximum, "maximum", "most") })
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            if (!ranged)
            {
                issues.Add(new($"{path}.{key}", "A least and most apply to numbers, dates and times."));
                continue;
            }
            var read = RangeValue(property.Type, value.Trim());
            if (read is null)
                issues.Add(new($"{path}.{key}", $"The {what} isn't a {property.Type} value: '{value}'."));
            else if (key == "minimum")
                least = read;
            else
                most = read;
        }
        if (least is not null && most is not null && least.CompareTo(most) > 0)
            issues.Add(new($"{path}.minimum", "The least is more than the most."));

        if (property.Form is not { } form)
            return;
        var number = property.Type is PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double;
        if (form.Input is { Length: > 0 } input)
        {
            var fits = input switch
            {
                "textArea" => shortText,
                "stepper" => property.Type is PropertyType.Int or PropertyType.Long,
                "number" or "currency" or "percent" => number,
                _ => false
            };
            if (!fits)
                issues.Add(new($"{path}.form.input", $"A {input} input doesn't fit {property.Type}."));
        }
        if (form.Mask is { Length: > 0 } && !shortText)
            issues.Add(new($"{path}.form.mask", "A mask applies to short text."));
        if (form.Mask is { Length: > 200 } || form.Placeholder is { Length: > 200 })
            issues.Add(new($"{path}.form.placeholder", "A placeholder or mask is at most 200 characters."));
        if (form.Help is { Length: > 500 })
            issues.Add(new($"{path}.form.help", "Help text is at most 500 characters."));
        if (form.Decimals is { } places && (!number || places is < 0 or > 10))
            issues.Add(new($"{path}.form.decimals", "Decimals apply to numbers: 0 to 10."));
    }

    private static void ValidateMemberName(string name, string path, string model, HashSet<string> members, List<ModelIssue> issues)
    {
        if (!IsIdentifier(name))
            issues.Add(new(path, "A property name must be a C# identifier: a letter first, then letters, digits or _."));
        else if (ReservedNames.Contains(name))
            issues.Add(new(path, $"{name} is built in to every record."));
        else if (name == model)
            issues.Add(new(path, "A property can't have its model's name."));
        else if (!members.Add(name))
            issues.Add(new(path, $"{model} already has a property named {name}."));
    }

    #endregion

    #region Merging

    /// <summary>
    /// Merges <paramref name="document"/> into a copy of <paramref name="spec"/> and regenerates
    /// the base interface's data source for <paramref name="provider"/>. Validate the document
    /// first; its <see cref="ModelDocument.Interface"/> must be set.
    /// </summary>
    /// <remarks>
    /// The spec ends up with one record interface, the document's. A spec with exactly one under
    /// another name has it renamed. A spec from before categories were removed, with several, has
    /// its models moved onto the base interface and the others dropped.
    /// </remarks>
    public static CodeAssembly Merge(CodeAssembly spec, ModelDocument document, DataSourceProvider provider)
    {
        var name = document.Interface is { Length: > 0 } set ? set : throw new ArgumentException("The document has no base interface.", nameof(document));
        var result = CodeSpecJson.Deserialize(CodeSpecJson.Serialize(spec)).GetValueOrThrow();
        result.AsRecordLibrary();

        var existing = result.Interfaces.Where(DataSourceSpecExtensions.IsCategory).ToList();
        var interfaceNames = existing.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var baseInterface = existing.FirstOrDefault(i => i.Name == name);
        if (baseInterface is null && existing.Count == 1)
        {
            baseInterface = existing[0];
            foreach (var reference in result.Classes.SelectMany(c => c.BaseInterfaces).Where(i => i.Name == baseInterface.Name))
                reference.Name = name;
            baseInterface.Name = name;
        }
        baseInterface ??= result.HasCategory(name);
        result.Interfaces.RemoveAll(i => DataSourceSpecExtensions.IsCategory(i) && i != baseInterface);

        // Models: match by original name among record classes.
        var records = result.Classes.Where(IsRecord).ToList();
        RemoveKeptKeys(records);
        HashSet<CodeClass> keptRecords = [];
        foreach (var model in document.Models)
        {
            var record = model.OriginalName is { } original ? records.FirstOrDefault(r => r.Name == original) : null;
            if (record is null)
                record = result.HasRecord(baseInterface, model.Name);
            else
            {
                if (record.Name != model.Name)
                {
                    if (Find(record.Attributes, "DbTable") is null)
                        record.HasAttribute<DbTableAttribute>().HasPositionalArgument(record.Name);
                    record.Name = model.Name;
                }
                // Onto the base interface; developers' own interfaces stay.
                record.BaseInterfaces.RemoveAll(i => i.Name is { } n && (interfaceNames.Contains(n) || n == name));
                record.BaseInterfaces.Add(new CodeTypeRef(baseInterface.Name, baseInterface.Namespace));
            }
            record.Description = Blank(model.Description);
            // A file type's class says so (File-Storage-Plan S5).
            var fileType = Find(record.Attributes, "DbFileType");
            if (model.FileType && fileType is null)
                record.HasAttribute<DbFileTypeAttribute>();
            else if (!model.FileType && fileType is not null)
                record.Attributes.Remove(fileType);
            MergeProperties(record, model, provider);
            MergeRelations(record, model);
            Order(record, model, document);
            keptRecords.Add(record);
        }
        result.Classes.RemoveAll(c => IsRecord(c) && !keptRecords.Contains(c));

        RegenerateDataSources(result, provider);
        return result;
    }

    /// <summary>
    /// Replaces the data source and provider classes with fresh ones for the spec's record
    /// interface and <paramref name="provider"/>. They're not partial: they need no developer file.
    /// </summary>
    public static void RegenerateDataSources(CodeAssembly spec, DataSourceProvider provider)
    {
        spec.Classes.RemoveAll(c => c.BaseClass?.Name is { } baseName && DataSourceBases.Contains(baseName));
        spec.HasDataSources(provider);
        foreach (var generated in spec.Classes.Where(c => c.BaseClass?.Name is { } b && DataSourceBases.Contains(b)))
            generated.Modifiers = CodeClassModifiers.None;
        spec.Link();
    }

    private static void MergeProperties(CodeClass record, RecordModel model, DataSourceProvider provider)
    {
        // Only properties the designer can show are managed; the rest belong to developers.
        var managed = record.Properties.Where(p => ArrayElementType(p) is not null || RelationAttribute(p) is null && TypeOf(p.Type) is not null).ToList();
        HashSet<CodeProperty> kept = [];
        foreach (var property in model.Properties)
        {
            var existing = property.OriginalName is { } original ? managed.FirstOrDefault(p => p.Name == original) : null;
            if (existing is null)
            {
                existing = new CodeProperty { Name = property.Name };
                record.HasProperty(existing);
            }
            else if (existing.Name != property.Name)
            {
                var column = Find(existing.Attributes, "DbColumn") ?? existing.HasAttribute<DbColumnAttribute>();
                if (Positional(column) is null)
                    column.HasPositionalArgument(existing.Name);
                existing.Name = property.Name;
            }
            ApplyProperty(existing, property, provider);
            kept.Add(existing);
        }
        record.Properties.RemoveAll(p => managed.Contains(p) && !kept.Contains(p));
    }

    internal static void ApplyProperty(CodeProperty target, PropertyModel property, DataSourceProvider provider)
    {
        target.Description = Blank(property.Description);
        target.Attributes.RemoveAll(RelationAttribute);
        if (property.Array)
        {
            // A list of values stored with the record: Ternary.Data's inline collection.
            target.Type = CodeTypeRef.ListOf(TypeRef(property.Type, false));
            target.DefaultValue = "[]";
            var collection = target.HasAttribute<DbHasManyAttribute>();
            collection.HasNamedArgument(nameof(DbRelationAttribute.InverseRelation), DbRelationType.SingleSided);
            collection.HasNamedArgument(nameof(DbHasManyAttribute.StoreAsCollection), true);
        }
        else
        {
            target.Type = TypeRef(property.Type, property.Nullable);
            target.DefaultValue = property.Type == PropertyType.String && !property.Nullable ? "\"\"" : null;
        }

        // [DataType] for long text. Only the designer's own values are replaced: a developer's
        // [DataType(DataType.EmailAddress)] stays unless the property becomes long text.
        target.Attributes.RemoveAll(a => IsAttribute(a, "DataType") && (TextFormatOf(LastSegment(Positional(a))) is not null || LastSegment(Positional(a)) == nameof(DataType.Upload)));
        if (property.File && property.TextFormat is null)
        {
            target.Attributes.RemoveAll(a => IsAttribute(a, "DataType"));
            target.HasAttribute<DataTypeAttribute>().HasPositionalArgument(DataType.Upload);
        }
        if (property.TextFormat is { } format)
        {
            target.Attributes.RemoveAll(a => IsAttribute(a, "DataType"));
            var dataType = target.HasAttribute<DataTypeAttribute>();
            if (format == TextFormat.Plain)
                dataType.HasPositionalArgument(DataType.MultilineText);
            else
                dataType.HasPositionalArgument(format.ToString());
        }

        Set<RequiredAttribute>(target, property.Required);
        Set<MaxLengthAttribute>(target, property.MaxLength is not null, a => a.HasPositionalArgument(property.MaxLength!.Value));
        Set<MinLengthAttribute>(target, property.MinLength is not null, a => a.HasPositionalArgument(property.MinLength!.Value));
        Set<EmailAddressAttribute>(target, property.Check == TextCheck.Email);
        Set<PhoneAttribute>(target, property.Check == TextCheck.Phone);
        Set<UrlAttribute>(target, property.Check == TextCheck.Url);
        Set<RegularExpressionAttribute>(target, property.Check == TextCheck.Pattern && !string.IsNullOrEmpty(property.Pattern), a =>
        {
            a.HasPositionalArgument(property.Pattern);
            if (!string.IsNullOrWhiteSpace(property.PatternMessage))
                a.HasNamedArgument(nameof(ValidationAttribute.ErrorMessage), property.PatternMessage.Trim());
        });
        var ends = RangeEnds(property.Type);
        Set<RangeAttribute>(target, !property.Array && ends[0].Length > 0 && (!string.IsNullOrWhiteSpace(property.Minimum) || !string.IsNullOrWhiteSpace(property.Maximum)), a =>
        {
            a.HasPositionalArgument(ClrType(property.Type));
            a.HasPositionalArgument(string.IsNullOrWhiteSpace(property.Minimum) ? ends[0] : property.Minimum.Trim());
            a.HasPositionalArgument(string.IsNullOrWhiteSpace(property.Maximum) ? ends[1] : property.Maximum.Trim());
            // The limits are invariant text (1.5, 2026-01-31), whatever the server's culture.
            a.HasNamedArgument(nameof(RangeAttribute.ParseLimitsInInvariantCulture), true);
            a.HasNamedArgument(nameof(RangeAttribute.ConvertValueInInvariantCulture), true);
        });
        Set<DbDefaultValueAttribute>(target, !string.IsNullOrEmpty(property.Default), a => a.HasPositionalArgument(property.Default));
        Set<DbFormatAttribute>(target, property.Format is not null, a => a.HasPositionalArgument(property.Format!.Value));
        Set<DisplayAttribute>(target, !string.IsNullOrWhiteSpace(property.Label), a => a.HasNamedArgument(nameof(DisplayAttribute.Name), property.Label!.Trim()));
        Set<DbIndexAttribute>(target, property.Indexed || property.Unique, a =>
        {
            if (property.Unique) a.HasNamedArgument(nameof(DbIndexAttribute.Unique), true);
            if (property.IndexDescending) a.HasNamedArgument(nameof(DbIndexAttribute.IsDecendng), true);
        });

        // [DbColumn] carries the pinned stored name (positional), precision/scale and the column
        // type (named). The type is the database's JSON type for JSON text; a developer's own type
        // name stays otherwise.
        var column = Find(target.Attributes, "DbColumn");
        var stored = column is null ? null : Positional(column);
        var typeName = column is null ? null : Named(column, nameof(DbColumnAttribute.TypeName));
        if (typeName is not null && JsonColumnTypes.Contains(typeName))
            typeName = null;
        if (property.TextFormat == TextFormat.Json && JsonColumnType(provider) is { } json)
            typeName = json;
        target.Attributes.RemoveAll(a => IsAttribute(a, "DbColumn"));
        if (stored is not null || property.Precision is not null || typeName is not null)
        {
            var attribute = target.HasAttribute<DbColumnAttribute>();
            if (stored is not null)
                attribute.HasPositionalArgument(stored);
            if (typeName is not null)
                attribute.HasNamedArgument(nameof(DbColumnAttribute.TypeName), typeName);
            if (property.Precision is { } precision)
                attribute.HasNamedArgument(nameof(DbColumnAttribute.Precision), precision);
            if (property.Scale is { } scale && property.Precision is not null)
                attribute.HasNamedArgument(nameof(DbColumnAttribute.Scale), scale);
        }
    }

    private static void MergeRelations(CodeClass record, RecordModel model)
    {
        var managed = record.Properties.Where(p => RelationAttribute(p) is not null && ArrayElementType(p) is null).ToList();
        // The has-ones' foreign keys are written again below, next to their relations.
        var keys = managed.Where(p => IsAttribute(RelationAttribute(p)!, "DbHasOne")).Select(p => p.Name + "Id").ToHashSet(StringComparer.Ordinal);
        record.Properties.RemoveAll(p => keys.Contains(p.Name) && p.Type.Name == nameof(Key));
        HashSet<CodeProperty> kept = [];
        foreach (var relation in model.Relations)
        {
            var existing = relation.OriginalName is { } original ? managed.FirstOrDefault(p => p.Name == original) : null;
            if (existing is null)
            {
                existing = new CodeProperty { Name = relation.Name };
                record.HasProperty(existing);
            }
            existing.Name = relation.Name;
            existing.Attributes.RemoveAll(a => RelationAttribute(a));
            var target = new CodeTypeRef(relation.Target);
            CodeAttribute attribute;
            if (relation.Kind == RelationKind.HasMany)
            {
                existing.Type = CodeTypeRef.ListOf(target);
                existing.DefaultValue = "[]";
                attribute = existing.HasAttribute<DbHasManyAttribute>();
            }
            else
            {
                target.Nullable = true;
                existing.Type = target;
                existing.DefaultValue = null;
                attribute = existing.HasAttribute<DbHasOneAttribute>();
            }
            attribute.HasNamedArgument(nameof(DbRelationAttribute.InverseRelation), InverseOf(relation));
            if (!string.IsNullOrWhiteSpace(relation.InverseProperty))
                attribute.HasNamedArgument(nameof(DbRelationAttribute.InverseProperty), relation.InverseProperty);
            if (relation.Kind == RelationKind.HasMany && relation.StoreAsCollection)
                attribute.HasNamedArgument(nameof(DbHasManyAttribute.StoreAsCollection), true);
            kept.Add(existing);
        }
        record.Properties.RemoveAll(p => managed.Contains(p) && !kept.Contains(p));
    }

    /// <summary>
    /// Removes the keys the spec's single-sided has-manys keep on their targets
    /// (<see cref="KeptKeyOf"/>): <see cref="Order"/> writes them again from the document.
    /// </summary>
    private static void RemoveKeptKeys(List<CodeClass> records)
    {
        foreach (var owner in records)
            foreach (var property in owner.Properties)
            {
                if (RelationAttribute(property) is not { } relation || !IsAttribute(relation, "DbHasMany")
                    || Named(relation, nameof(DbHasManyAttribute.StoreAsCollection)) == "true")
                    continue;
                var inverse = LastSegment(Named(relation, nameof(DbRelationAttribute.InverseRelation)));
                var singleSided = inverse == nameof(DbRelationType.SingleSided)
                    || inverse is null && string.IsNullOrWhiteSpace(Named(relation, nameof(DbRelationAttribute.InverseProperty)));
                var targetName = property.Type.TypeArguments.FirstOrDefault()?.Name;
                if (singleSided && records.FirstOrDefault(r => r.Name == targetName) is { } target)
                    target.Properties.RemoveAll(p => p.Name == KeptKeyOf(owner.Name) && p.Type.Name == nameof(Key) && RelationAttribute(p) is null);
            }
    }

    /// <summary>
    /// Puts the model's properties and relations in the order of their positions, in the places
    /// the class gives them (developers' own members stay where they are), then writes each
    /// has-one's key property just before it, and the keys other models' single-sided has-manys
    /// keep on it after its members.
    /// </summary>
    private static void Order(CodeClass record, RecordModel model, ModelDocument document)
    {
        var members = model.Properties.Select((p, i) => (p.Name, p.Position, Index: i))
            .Concat(model.Relations.Select((r, i) => (r.Name, r.Position, Index: model.Properties.Count + i)))
            .OrderBy(m => m.Position ?? int.MaxValue).ThenBy(m => m.Index)
            .Select(m => record.Properties.First(p => p.Name == m.Name))
            .ToList();
        var slots = record.Properties.Select((p, i) => (p, i)).Where(x => members.Contains(x.p)).Select(x => x.i).ToList();
        for (var i = 0; i < slots.Count; i++)
            record.Properties[slots[i]] = members[i];

        foreach (var relation in model.Relations)
        {
            if (ForeignKeyOf(relation) is not { } key)
                continue;
            var navigation = record.Properties.First(p => p.Name == relation.Name);
            record.Properties.Insert(record.Properties.IndexOf(navigation), new CodeProperty
            {
                Name = key,
                Type = new CodeTypeRef(nameof(Key), typeof(Key).Namespace) { Nullable = true },
                Description = $"The key of {relation.Name}. Set it to relate a record without loading it."
            });
        }

        var kept = KeptOn(document, model.Name).DistinctBy(k => k.Name).ToList();
        if (kept.Count == 0)
            return;
        var at = members.Count == 0 ? record.Properties.Count : members.Max(m => record.Properties.IndexOf(m)) + 1;
        foreach (var key in kept)
            record.Properties.Insert(at++, new CodeProperty
            {
                Name = key.Name,
                Type = new CodeTypeRef(nameof(Key), typeof(Key).Namespace) { Nullable = true },
                Description = $"The key of the {key.Model} whose {key.Relation.Name} this record is in. Set it to add the record there without loading it."
            });
    }

    /// <summary>The database's JSON column type, for providers that have one (others store JSON as text).</summary>
    public static string? JsonColumnType(DataSourceProvider provider) => provider switch
    {
        DataSourceProvider.PgSql => "jsonb",
        DataSourceProvider.MySql => "json",
        _ => null
    };

    private static readonly HashSet<string> JsonColumnTypes = new(StringComparer.OrdinalIgnoreCase) { "jsonb", "json" };

    /// <summary>
    /// The foreign key property a relation gets on its own record: <c>{Name}Id</c> for a has-one
    /// that isn't one-to-one. EF's conventions pair it with the navigation, so apps read and set
    /// the relation through it without loading the target. <see langword="null"/> for the others:
    /// a has-many's key is on its targets, and a one-to-one's side is EF's choice.
    /// </summary>
    public static string? ForeignKeyOf(RelationModel relation)
        => relation.Kind == RelationKind.HasOne && InverseOf(relation) != DbRelationType.ToOne ? relation.Name + "Id" : null;

    /// <summary>
    /// A has many its target doesn't list (<c>Order.Lines</c> with no <c>OrderLine.Order</c>): its
    /// key is on the target's records, as <see cref="KeptKeyOf"/>.
    /// </summary>
    public static bool IsSingleSidedHasMany(RelationModel relation)
        => relation.Kind == RelationKind.HasMany && !relation.StoreAsCollection && InverseOf(relation) == DbRelationType.SingleSided;

    /// <summary>
    /// The key a single-sided has many on <paramref name="owner"/> keeps on its target's records:
    /// <c>{Owner}Id</c> (<c>OrderLine.OrderId</c>), the name EF's conventions give it.
    /// </summary>
    public static string KeptKeyOf(string owner) => owner + "Id";

    /// <summary>
    /// The keys <paramref name="model"/>'s records hold: their has-ones' (<c>Order.CustomerId</c>),
    /// then those other models' single-sided has-manys keep on them (<c>OrderLine.OrderId</c>, for
    /// <c>Order.Lines</c>).
    /// </summary>
    public static IReadOnlyList<RecordKey> ForeignKeysOf(ModelDocument document, RecordModel model)
        => [.. model.Relations.Select(r => (Relation: r, Key: ForeignKeyOf(r))).Where(x => x.Key is not null)
                .Select(x => new RecordKey(x.Key!, x.Relation.Target, model.Name, x.Relation)),
            .. KeptOn(document, model.Name)];

    /// <summary>The keys single-sided has-manys keep on <paramref name="target"/>'s records, by owner.</summary>
    public static IEnumerable<RecordKey> KeptOn(ModelDocument document, string target)
        => from owner in document.Models
           where owner.Source is null
           from relation in owner.Relations
           where relation.Target == target && IsSingleSidedHasMany(relation)
           orderby owner.Name, relation.Name
           select new RecordKey(KeptKeyOf(owner.Name), owner.Name, owner.Name, relation);

    /// <summary>
    /// A many-to-many the target doesn't list (a has many with <c>InverseRelation = ToMany</c> and no
    /// inverse property): what a multi-select dataset is. Its records are set through a join table.
    /// </summary>
    public static bool IsOneSidedManyToMany(RelationModel relation)
        => relation.Kind == RelationKind.HasMany && string.IsNullOrWhiteSpace(relation.InverseProperty) && relation.InverseRelation == InverseKind.ToMany;

    /// <summary>
    /// The relation's <c>InverseRelation</c>: as set, or worked out. Without an inverse property
    /// it's one-sided; with one, a has-many's inverse is one (each order line points to one
    /// order) and a has-one's is many.
    /// </summary>
    public static DbRelationType InverseOf(RelationModel relation) => relation.InverseRelation switch
    {
        InverseKind.ToOne => DbRelationType.ToOne,
        InverseKind.ToMany => DbRelationType.ToMany,
        InverseKind.SingleSided => DbRelationType.SingleSided,
        _ => string.IsNullOrWhiteSpace(relation.InverseProperty) ? DbRelationType.SingleSided
            : relation.Kind == RelationKind.HasMany ? DbRelationType.ToOne
            : DbRelationType.ToMany
    };

    #endregion

    #region Defaults

    /// <summary>Whether <paramref name="text"/> converts to <paramref name="type"/> (as Ternary.Data will).</summary>
    public static bool TryConvertDefault(PropertyType type, string text)
    {
        try
        {
            new DbDefaultValueAttribute(text).ValueFor(ClrType(type));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    internal static Type ClrType(PropertyType type) => Pipelines.Data.SourceRows.ClrType(type);

    #endregion

    #region Helpers

    /// <summary>The <see cref="CodeTypeRef"/> for a designer type.</summary>
    public static CodeTypeRef TypeRef(PropertyType type, bool nullable)
    {
        var reference = type switch
        {
            PropertyType.Int => CodeTypeRef.Int,
            PropertyType.Long => CodeTypeRef.Long,
            PropertyType.Decimal => CodeTypeRef.Decimal,
            PropertyType.Double => CodeTypeRef.Double,
            PropertyType.Bool => CodeTypeRef.Bool,
            PropertyType.DateTime => CodeTypeRef.DateTime,
            PropertyType.Date => CodeTypeRef.DateOnly,
            PropertyType.Time => CodeTypeRef.TimeOnly,
            PropertyType.Guid => CodeTypeRef.Guid,
            _ => CodeTypeRef.String
        };
        reference.Nullable = nullable;
        return reference;
    }

    /// <summary>The designer type of <paramref name="type"/>, or <see langword="null"/> when the designer can't show it.</summary>
    public static PropertyType? TypeOf(CodeTypeRef type)
    {
        if (type.ArrayRank > 0 || type.TypeArguments.Count > 0)
            return null;
        return type.Name switch
        {
            "string" or "String" => PropertyType.String,
            "int" or "Int32" => PropertyType.Int,
            "long" or "Int64" => PropertyType.Long,
            "decimal" or "Decimal" => PropertyType.Decimal,
            "double" or "Double" => PropertyType.Double,
            "bool" or "Boolean" => PropertyType.Bool,
            "DateTime" => PropertyType.DateTime,
            "DateOnly" => PropertyType.Date,
            "TimeOnly" => PropertyType.Time,
            "Guid" => PropertyType.Guid,
            _ => null
        };
    }

    /// <summary>"OnlineShop" → "Online Shop".</summary>
    public static string DisplayName(string pascal)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < pascal.Length; i++)
        {
            if (i > 0 && char.IsUpper(pascal[i]) && (char.IsLower(pascal[i - 1]) || i + 1 < pascal.Length && char.IsLower(pascal[i + 1]) && char.IsUpper(pascal[i - 1])))
                builder.Append(' ');
            builder.Append(pascal[i]);
        }
        return builder.ToString();
    }

    /// <summary>The record classes of <paramref name="category"/>, by name.</summary>
    public static IEnumerable<CodeClass> Records(CodeAssembly spec, CodeInterface category)
        => spec.Classes.Where(c => IsRecord(c) && c.BaseInterfaces.Any(i => i.Name == category.Name)).OrderBy(c => c.Name, StringComparer.Ordinal);

    private static bool IsRecord(CodeClass c) => c.BaseClass?.Name == nameof(RecordBase);

    internal static bool IsIdentifier(string name)
        => !string.IsNullOrEmpty(name) && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static CodeAttribute? RelationAttribute(CodeProperty property)
        => property.Attributes.FirstOrDefault(RelationAttribute);

    /// <summary>
    /// The item type of an array property: a <c>List&lt;T&gt;</c> of a designer type stored with the
    /// record (<c>[DbHasMany(StoreAsCollection = true)]</c>). <see langword="null"/> for anything else.
    /// </summary>
    private static PropertyType? ArrayElementType(CodeProperty property)
    {
        if (RelationAttribute(property) is not { } relation || !IsAttribute(relation, "DbHasMany")
            || Named(relation, nameof(DbHasManyAttribute.StoreAsCollection)) != "true"
            || property.Type.TypeArguments.Count != 1)
            return null;
        return TypeOf(property.Type.TypeArguments[0]);
    }

    private static bool RelationAttribute(CodeAttribute attribute)
        => IsAttribute(attribute, "DbHasOne") || IsAttribute(attribute, "DbHasMany");

    private static bool IsAttribute(CodeAttribute attribute, string shortName)
        => attribute.Type.Name == shortName || attribute.Type.Name == shortName + "Attribute";

    private static CodeAttribute? Find(List<CodeAttribute> attributes, string shortName)
        => attributes.FirstOrDefault(a => IsAttribute(a, shortName));

    private static string? Positional(CodeAttribute attribute)
        => attribute.Arguments.Where(a => a.ArgumentFormat == CodeArgumentFormat.ValueLiteral).OrderBy(a => a.Order).FirstOrDefault()?.Value;

    private static string? Named(CodeAttribute attribute, string name)
        => attribute.Arguments.FirstOrDefault(a => a.ArgumentFormat == CodeArgumentFormat.NameEquals && a.Name == name)?.Value;

    private static string? LastSegment(string? value) => value?.Split('.').Last();

    /// <summary>Adds a fresh attribute of type <typeparamref name="T"/> when <paramref name="on"/>, removing any existing one either way.</summary>
    private static void Set<T>(CodeProperty property, bool on, Action<CodeAttribute>? configure = null) where T : Attribute
    {
        var shortName = typeof(T).Name.EndsWith("Attribute", StringComparison.Ordinal) ? typeof(T).Name[..^"Attribute".Length] : typeof(T).Name;
        property.Attributes.RemoveAll(a => IsAttribute(a, shortName));
        if (!on)
            return;
        var attribute = property.HasAttribute<T>();
        configure?.Invoke(attribute);
    }

    #endregion
}