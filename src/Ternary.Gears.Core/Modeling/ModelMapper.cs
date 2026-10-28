using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Data.Types;

namespace Ternary.Gears.Modeling;

/// <summary>A problem with a model document, at a path the Studio can point to (<c>categories[0].models[1].properties[2].name</c>).</summary>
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

    /// <summary>The document for <paramref name="spec"/>, with every <c>OriginalName</c> set to the current name.</summary>
    public static ModelDocument Read(CodeAssembly spec, string? commit = null)
    {
        var document = new ModelDocument { BaseCommit = commit };
        foreach (var category in spec.Interfaces.Where(DataSourceSpecExtensions.IsCategory).OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            var name = DisplayName(RecordSpecExtensions.CategoryBaseName(category));
            var categoryModel = new CategoryModel { Name = name, OriginalName = name, Description = category.Description };
            foreach (var record in Records(spec, category))
                categoryModel.Models.Add(ReadRecord(record));
            document.Categories.Add(categoryModel);
        }
        return document;
    }

    private static RecordModel ReadRecord(CodeClass record)
    {
        var model = new RecordModel
        {
            Name = record.Name,
            OriginalName = record.Name,
            Description = record.Description,
            StoredName = Find(record.Attributes, "DbTable") is { } table ? Positional(table) : null
        };
        foreach (var property in record.Properties)
        {
            if (RelationAttribute(property) is { } relation)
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
                    StoreAsCollection = Named(relation, nameof(DbHasManyAttribute.StoreAsCollection)) == "true"
                });
            }
            else if (TypeOf(property.Type) is { } type)
            {
                model.Properties.Add(ReadProperty(property, type));
            }
        }
        return model;
    }

    private static PropertyModel ReadProperty(CodeProperty property, PropertyType type)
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
            Nullable = property.Type.Nullable,
            Required = Find(property.Attributes, "Required") is not null,
            MaxLength = Find(property.Attributes, "MaxLength") is { } max && int.TryParse(Positional(max), out var length) ? length : null,
            Precision = column is not null && int.TryParse(Named(column, nameof(DbColumnAttribute.Precision)), out var precision) ? precision : null,
            Scale = column is not null && int.TryParse(Named(column, nameof(DbColumnAttribute.Scale)), out var scale) ? scale : null,
            Default = Find(property.Attributes, "DbDefaultValue") is { } fallback ? Positional(fallback) : null,
            Label = display is null ? null : Named(display, nameof(DisplayAttribute.Name)),
            Description = property.Description,
            Format = format is not null && Enum.TryParse<DataTypeFormat>(LastSegment(Positional(format)), out var f) ? f : null,
            Indexed = index is not null,
            Unique = index is not null && Named(index, nameof(DbIndexAttribute.Unique)) == "true",
            StoredName = column is null ? null : Positional(column)
        };
    }

    #endregion

    #region Validation

    /// <summary>Everything wrong with <paramref name="document"/> for <paramref name="provider"/>; empty when it can be saved.</summary>
    public static List<ModelIssue> Validate(ModelDocument document, DataSourceProvider provider)
    {
        List<ModelIssue> issues = [];
        var categoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modelNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allModels = document.Categories.SelectMany(c => c.Models).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);

        for (var c = 0; c < document.Categories.Count; c++)
        {
            var category = document.Categories[c];
            var path = $"categories[{c}]";
            if (string.IsNullOrWhiteSpace(category.Name) || !IdentifierRules.TryToPascalCase(category.Name, out _))
                issues.Add(new($"{path}.name", "Name the category with letters or digits."));
            else if (!categoryNames.Add(RecordSpecExtensions.CategoryInterfaceName(category.Name)))
                issues.Add(new($"{path}.name", $"There's already a category named {category.Name}."));

            for (var m = 0; m < category.Models.Count; m++)
            {
                var model = category.Models[m];
                var modelPath = $"{path}.models[{m}]";
                if (!IsIdentifier(model.Name))
                    issues.Add(new($"{modelPath}.name", "A model name must be a C# identifier: a letter first, then letters, digits or _."));
                else if (!modelNames.Add(model.Name))
                    issues.Add(new($"{modelPath}.name", $"There's already a model named {model.Name}."));
                else if (category.Name.Length > 0 && IdentifierRules.TryToPascalCase(category.Name, out var cat) && (model.Name == cat || model.Name == $"{cat}Db" || model.Name == $"{cat}Provider"))
                    issues.Add(new($"{modelPath}.name", $"{model.Name} is taken by the category's generated classes."));

                var members = new HashSet<string>(StringComparer.Ordinal);
                for (var p = 0; p < model.Properties.Count; p++)
                    ValidateProperty(model.Properties[p], $"{modelPath}.properties[{p}]", model.Name, members, issues);
                for (var r = 0; r < model.Relations.Count; r++)
                {
                    var relation = model.Relations[r];
                    var relationPath = $"{modelPath}.relations[{r}]";
                    ValidateMemberName(relation.Name, $"{relationPath}.name", model.Name, members, issues);
                    if (!allModels.Contains(relation.Target))
                        issues.Add(new($"{relationPath}.target", $"There's no model named {relation.Target}."));
                    if (!provider.SupportsReferences())
                        issues.Add(new($"{relationPath}.kind", $"{provider} can't store relations between records. Use separate lookups, or pick a relational database for the project."));
                }
            }
        }
        return issues;
    }

    private static void ValidateProperty(PropertyModel property, string path, string model, HashSet<string> members, List<ModelIssue> issues)
    {
        ValidateMemberName(property.Name, $"{path}.name", model, members, issues);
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
    /// the categories' data sources for <paramref name="provider"/>. Validate the document first.
    /// </summary>
    public static CodeAssembly Merge(CodeAssembly spec, ModelDocument document, DataSourceProvider provider)
    {
        var result = CodeSpecJson.Deserialize(CodeSpecJson.Serialize(spec)).GetValueOrThrow();
        result.AsRecordLibrary();

        // Categories: match by original name, rename or add; drop the rest.
        Dictionary<CategoryModel, CodeInterface> categories = [];
        foreach (var category in document.Categories)
        {
            var name = RecordSpecExtensions.CategoryInterfaceName(category.Name);
            var existing = category.OriginalName is { } original
                ? result.Interfaces.FirstOrDefault(i => i.Name == RecordSpecExtensions.CategoryInterfaceName(original))
                : null;
            if (existing is null)
                existing = result.HasCategory(category.Name);
            else if (existing.Name != name)
            {
                foreach (var reference in result.Classes.SelectMany(c => c.BaseInterfaces).Where(i => i.Name == existing.Name))
                    reference.Name = name;
                existing.Name = name;
            }
            existing.Description = Blank(category.Description);
            categories[category] = existing;
        }
        var keptCategories = categories.Values.ToHashSet();
        var categoryNames = result.Interfaces.Where(DataSourceSpecExtensions.IsCategory).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        result.Interfaces.RemoveAll(i => DataSourceSpecExtensions.IsCategory(i) && !keptCategories.Contains(i));

        // Models: match by original name among record classes.
        var records = result.Classes.Where(IsRecord).ToList();
        HashSet<CodeClass> keptRecords = [];
        foreach (var (category, codeInterface) in categories)
        {
            foreach (var model in category.Models)
            {
                var record = model.OriginalName is { } original ? records.FirstOrDefault(r => r.Name == original) : null;
                if (record is null)
                    record = result.HasRecord(codeInterface, model.Name);
                else
                {
                    if (record.Name != model.Name)
                    {
                        if (Find(record.Attributes, "DbTable") is null)
                            record.HasAttribute<DbTableAttribute>().HasPositionalArgument(record.Name);
                        record.Name = model.Name;
                    }
                    // Move it to its (possibly new) category; developers' own interfaces stay.
                    record.BaseInterfaces.RemoveAll(i => i.Name is { } n && categoryNames.Contains(n));
                    record.BaseInterfaces.Add(new CodeTypeRef(codeInterface.Name, codeInterface.Namespace));
                }
                record.Description = Blank(model.Description);
                MergeProperties(record, model);
                MergeRelations(record, model);
                keptRecords.Add(record);
            }
        }
        result.Classes.RemoveAll(c => IsRecord(c) && !keptRecords.Contains(c));

        RegenerateDataSources(result, provider);
        return result;
    }

    /// <summary>
    /// Replaces the data source and provider classes with fresh ones for the spec's current
    /// categories and <paramref name="provider"/>. They're not partial: they need no developer file.
    /// </summary>
    public static void RegenerateDataSources(CodeAssembly spec, DataSourceProvider provider)
    {
        spec.Classes.RemoveAll(c => c.BaseClass?.Name is { } baseName && DataSourceBases.Contains(baseName));
        spec.HasDataSources(provider);
        foreach (var generated in spec.Classes.Where(c => c.BaseClass?.Name is { } b && DataSourceBases.Contains(b)))
            generated.Modifiers = CodeClassModifiers.None;
        spec.Link();
    }

    private static void MergeProperties(CodeClass record, RecordModel model)
    {
        // Only properties the designer can show are managed; the rest belong to developers.
        var managed = record.Properties.Where(p => RelationAttribute(p) is null && TypeOf(p.Type) is not null).ToList();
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
            ApplyProperty(existing, property);
            kept.Add(existing);
        }
        record.Properties.RemoveAll(p => managed.Contains(p) && !kept.Contains(p));
    }

    private static void ApplyProperty(CodeProperty target, PropertyModel property)
    {
        target.Type = TypeRef(property.Type, property.Nullable);
        target.Description = Blank(property.Description);
        target.DefaultValue = property.Type == PropertyType.String && !property.Nullable ? "\"\"" : null;

        Set<RequiredAttribute>(target, property.Required);
        Set<MaxLengthAttribute>(target, property.MaxLength is not null, a => a.HasPositionalArgument(property.MaxLength!.Value));
        Set<DbDefaultValueAttribute>(target, !string.IsNullOrEmpty(property.Default), a => a.HasPositionalArgument(property.Default));
        Set<DbFormatAttribute>(target, property.Format is not null, a => a.HasPositionalArgument(property.Format!.Value));
        Set<DisplayAttribute>(target, !string.IsNullOrWhiteSpace(property.Label), a => a.HasNamedArgument(nameof(DisplayAttribute.Name), property.Label!.Trim()));
        Set<DbIndexAttribute>(target, property.Indexed || property.Unique, a => { if (property.Unique) a.HasNamedArgument(nameof(DbIndexAttribute.Unique), true); });

        // [DbColumn] carries the pinned stored name (positional) and precision/scale (named).
        var column = Find(target.Attributes, "DbColumn");
        var stored = column is null ? null : Positional(column);
        target.Attributes.RemoveAll(a => IsAttribute(a, "DbColumn"));
        if (stored is not null || property.Precision is not null)
        {
            var attribute = target.HasAttribute<DbColumnAttribute>();
            if (stored is not null)
                attribute.HasPositionalArgument(stored);
            if (property.Precision is { } precision)
                attribute.HasNamedArgument(nameof(DbColumnAttribute.Precision), precision);
            if (property.Scale is { } scale && property.Precision is not null)
                attribute.HasNamedArgument(nameof(DbColumnAttribute.Scale), scale);
        }
    }

    private static void MergeRelations(CodeClass record, RecordModel model)
    {
        var managed = record.Properties.Where(p => RelationAttribute(p) is not null).ToList();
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

    private static Type ClrType(PropertyType type) => type switch
    {
        PropertyType.Int => typeof(int),
        PropertyType.Long => typeof(long),
        PropertyType.Decimal => typeof(decimal),
        PropertyType.Double => typeof(double),
        PropertyType.Bool => typeof(bool),
        PropertyType.DateTime => typeof(DateTime),
        PropertyType.Date => typeof(DateOnly),
        PropertyType.Time => typeof(TimeOnly),
        PropertyType.Guid => typeof(Guid),
        _ => typeof(string)
    };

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

    private static bool IsIdentifier(string name)
        => !string.IsNullOrEmpty(name) && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static CodeAttribute? RelationAttribute(CodeProperty property)
        => property.Attributes.FirstOrDefault(RelationAttribute);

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
