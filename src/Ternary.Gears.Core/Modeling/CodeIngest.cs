using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;

namespace Ternary.Gears.Modeling;

/// <summary>
/// A rename made in code, as passed to <c>gears build</c>/<c>gears push --rename</c>:
/// <c>Product.Name=Title</c> (a property) or <c>Product=Item</c> (a model).
/// </summary>
/// <param name="Model">The model the property is on (its new name); <see langword="null"/> for a model rename.</param>
/// <param name="From">The old name.</param>
/// <param name="To">The new name.</param>
public sealed record CodeRename(string? Model, string From, string To)
{
    /// <summary>Parses <c>Model.From=To</c> or <c>From=To</c>.</summary>
    /// <exception cref="GearsException">The text isn't in either form.</exception>
    public static CodeRename Parse(string text)
    {
        var parts = text.Split('=', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
            throw new GearsException(GearsError.Validation, $"'{text}' isn't a rename. Use Model.OldName=NewName for a property, or OldModel=NewModel.");
        var dot = parts[0].LastIndexOf('.');
        return dot < 0 ? new CodeRename(null, parts[0], parts[1]) : new CodeRename(parts[0][..dot], parts[0][(dot + 1)..], parts[1]);
    }

    /// <inheritdoc/>
    public override string ToString() => Model is null ? $"{From}={To}" : $"{Model}.{From}={To}";
}

/// <summary>What reading pushed code would change, or why it can't be read.</summary>
/// <param name="Issues">Problems with the model (names, provider rules, spec validation).</param>
/// <param name="Unsupported">Code the spec can't express, with file and line; any refuses the push.</param>
/// <param name="Changes">The changes against the base, most severe first.</param>
/// <param name="NeedsConfirmation">Whether a change is risky or destructive.</param>
/// <param name="Spec">The spec read from the code, when there were no unsupported parts.</param>
public sealed record IngestResult(List<ModelIssue> Issues, List<string> Unsupported, List<ModelChange> Changes, bool NeedsConfirmation, CodeAssembly? Spec)
{
    /// <summary>Whether it can be saved (with confirmation, if <see cref="NeedsConfirmation"/>).</summary>
    public bool CanSave => Issues.Count == 0 && Unsupported.Count == 0 && Spec is not null;
}

/// <summary>
/// Reads a project's generated model files back into a spec (D2): developers may edit model
/// declarations in <c>Models/Generated/*.g.cs</c>, and Gears reads them back. Whatever the spec
/// can't express is refused rather than dropped, so regenerating loses nothing.
/// </summary>
public static class CodeIngest
{
    /// <summary>Parser diagnostics that mean code would be lost on regeneration.</summary>
    private static readonly HashSet<string> Blocking =
    [
        CodeDiagnosticIds.SourceError, CodeDiagnosticIds.UnsupportedType,
        CodeDiagnosticIds.UnsupportedMember, CodeDiagnosticIds.AccessibilityChanged
    ];

    /// <summary>
    /// Reads <paramref name="sources"/> (the generated files) into a spec with
    /// <paramref name="baseSpec"/>'s header, pins <paramref name="renames"/>, regenerates the data
    /// sources, and diffs against <paramref name="baseSpec"/>. Items are matched by their stored
    /// name, so a property renamed with <c>[DbColumn("Old")]</c> (or <c>--rename</c>) is a rename.
    /// Models implement the project's <paramref name="baseInterface"/>; code can't add other record
    /// interfaces.
    /// </summary>
    public static IngestResult Check(CodeAssembly baseSpec, IReadOnlyList<CodeSourceFile> sources, DataSourceProvider provider, IReadOnlyList<CodeRename> renames, string baseInterface)
    {
        var header = CodeSpecJson.Deserialize(CodeSpecJson.Serialize(baseSpec)).GetValueOrThrow();
        header.Classes.Clear();
        header.Interfaces.Clear();
        header.Enums.Clear();
        var project = new CodeProject
        {
            Path = $"{header.Name}.csproj",
            Assembly = header,
            Properties = new Dictionary<string, string>()
        };
        var parsed = CSharpParser.Parse(sources, project, new CodeParseOptions { Scope = CodeParseScope.All });

        var unsupported = parsed.Diagnostics
            .Where(d => Blocking.Contains(d.Id))
            .Select(d => d.FilePath is null ? d.Message : $"{d.FilePath}({d.Line}): {d.Message}")
            .ToList();
        if (unsupported.Count > 0 || parsed.Value is not { } spec)
            return new IngestResult([], unsupported.Count > 0 ? unsupported : [.. parsed.Errors.Select(e => e.Message)], [], false, null);

        var baseDocument = ModelMapper.Read(baseSpec);
        List<ModelIssue> issues = [];
        foreach (var rename in renames)
            Pin(spec, baseDocument, rename, renames, issues);
        ModelMapper.RegenerateDataSources(spec, provider);

        var document = ModelMapper.Read(spec);
        document.Interface = baseInterface;
        var known = baseSpec.Interfaces.Where(DataSourceSpecExtensions.IsCategory).Select(i => i.Name).Append(baseInterface).ToHashSet(StringComparer.Ordinal);
        foreach (var added in spec.Interfaces.Where(i => DataSourceSpecExtensions.IsCategory(i) && !known.Contains(i.Name)))
            issues.Add(new ModelIssue($"interfaces.{added.Name}", $"{added.Name} is a new record interface. Models implement the project's {baseInterface}; categories are no longer supported."));
        MatchOriginals(baseDocument, document);
        issues.AddRange(ModelMapper.Validate(document, provider));
        var validation = spec.Validate();
        issues.AddRange(validation.Errors.Select(e => new ModelIssue(e.SpecPath ?? "", e.Message)));

        var changes = ModelDiff.Compare(baseDocument, document);
        return new IngestResult(issues, [], changes, changes.Any(c => c.Risk != ChangeRisk.Safe), spec);
    }

    /// <summary>Adds <c>[DbTable("Old")]</c> or <c>[DbColumn("Old")]</c> for a rename, unless the code already pins a stored name.</summary>
    private static void Pin(CodeAssembly spec, ModelDocument baseDocument, CodeRename rename, IReadOnlyList<CodeRename> all, List<ModelIssue> issues)
    {
        var models = baseDocument.Models;
        if (rename.Model is null)
        {
            var record = spec.Classes.FirstOrDefault(c => c.Name == rename.To);
            var old = models.FirstOrDefault(m => m.Name == rename.From);
            if (record is null || old is null)
            {
                issues.Add(new ModelIssue($"rename:{rename}", $"Rename {rename}: there's no model {(record is null ? rename.To : rename.From)} to rename."));
                return;
            }
            if (!record.Attributes.Any(a => a.Type.Name is "DbTable" or "DbTableAttribute"))
                record.HasAttribute<DbTableAttribute>().HasPositionalArgument(old.StoredName ?? old.Name);
            return;
        }

        // The model may itself be renamed in the same push.
        var oldModelName = all.FirstOrDefault(r => r.Model is null && r.To == rename.Model)?.From ?? rename.Model;
        var property = spec.Classes.FirstOrDefault(c => c.Name == rename.Model)?.Properties.FirstOrDefault(p => p.Name == rename.To);
        var oldProperty = models.FirstOrDefault(m => m.Name == oldModelName)?.Properties.FirstOrDefault(p => p.Name == rename.From);
        if (property is null || oldProperty is null)
        {
            issues.Add(new ModelIssue($"rename:{rename}", $"Rename {rename}: there's no property {(property is null ? $"{rename.Model}.{rename.To}" : $"{oldModelName}.{rename.From}")} to rename."));
            return;
        }
        var column = property.Attributes.FirstOrDefault(a => a.Type.Name is "DbColumn" or "DbColumnAttribute");
        if (column is null)
            property.HasAttribute<DbColumnAttribute>().HasPositionalArgument(oldProperty.StoredName ?? oldProperty.Name);
        else if (!column.Arguments.Any(a => a.ArgumentFormat == CodeArgumentFormat.ValueLiteral))
            column.HasPositionalArgument(oldProperty.StoredName ?? oldProperty.Name);
    }

    /// <summary>
    /// Sets each item's <c>OriginalName</c> to its match in the base, by stored name (a pinned
    /// table or column name, else the C# name), so renames that keep their data read as renames.
    /// </summary>
    private static void MatchOriginals(ModelDocument baseDocument, ModelDocument document)
    {
        var baseModels = baseDocument.Models.ToDictionary(m => m.StoredName ?? m.Name, StringComparer.Ordinal);
        foreach (var model in document.Models)
        {
            baseModels.TryGetValue(model.StoredName ?? model.Name, out var old);
            model.OriginalName = old?.Name;
            var oldProperties = old?.Properties.ToDictionary(p => p.StoredName ?? p.Name, StringComparer.Ordinal) ?? [];
            foreach (var property in model.Properties)
                property.OriginalName = oldProperties.TryGetValue(property.StoredName ?? property.Name, out var p) ? p.Name : null;
            var oldRelations = old?.Relations.Select(r => r.Name).ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var relation in model.Relations)
                relation.OriginalName = oldRelations.Contains(relation.Name) ? relation.Name : null;
        }
    }
}
