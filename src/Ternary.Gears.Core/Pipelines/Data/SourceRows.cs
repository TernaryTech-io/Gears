using ClosedXML.Excel;
using Csv;
using Ternary.Data.Conversion.Providers;
using Ternary.Data.Spreadsheet;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Pipelines.Data;

/// <summary>A property as a file is read into it: its column, its type, and the Converters its values go through (none: read plainly).</summary>
public sealed record SourceProperty(string Name, PropertyType Type, int Column, bool Required, IReadOnlyList<ConverterRunner> Converters)
{
    /// <summary>The .NET type its values are read as.</summary>
    public Type ClrType { get; } = SourceRows.ClrType(Type);
}

/// <summary>A value that wasn't read: where, what it was, and why.</summary>
public sealed record SourceProblem(int Line, int Column, string Property, string Value, string Message);

/// <summary>A row of a file, typed by its model: a value per property (null where empty or not read), and its problems.</summary>
public sealed record SourceRow(int Line, object?[] Values, IReadOnlyList<SourceProblem> Problems);

/// <summary>
/// Reads an External Data Source's file a row at a time, typed by one of its models: each
/// property's column, read through its Converters (the first that reads a value wins) or plainly
/// as its type. The Studio's load and the Data Source node read files the same way, with the
/// same problems for the same values. It streams: a caller that stops early reads no further.
/// </summary>
public static class SourceRows
{
    /// <summary>The properties to read <paramref name="model"/> with, each with its Converters' runners.</summary>
    /// <param name="model">A file data source's model: every property reads a column.</param>
    /// <param name="converters">A property's Converters, in the order they're tried. Ones that don't give its type are skipped.</param>
    /// <param name="runners">Runners already built, by Converter, to share across models.</param>
    /// <exception cref="InvalidOperationException">The model has no properties, or one that doesn't read a column as a single value.</exception>
    public static IReadOnlyList<SourceProperty> Properties(RecordModel model, Func<PropertyModel, IEnumerable<ConverterDefinition>> converters,
        Dictionary<string, ConverterRunner>? runners = null)
    {
        if (model.Properties.Count == 0)
            throw new InvalidOperationException($"{model.Name} has no properties to read its file with.");
        runners ??= new(StringComparer.Ordinal);
        List<SourceProperty> properties = [];
        foreach (var property in model.Properties)
        {
            if (property.Column is not { } column || column < 0)
                throw new InvalidOperationException($"{model.Name}.{property.Name} doesn't read a column.");
            if (property.Array || !IsValue(property.Type))
                throw new InvalidOperationException($"{model.Name}.{property.Name}: a file's columns can only be read as single values.");
            List<ConverterRunner> chain = [];
            foreach (var definition in converters(property))
            {
                if (definition.Output != property.Type || chain.Any(r => r.Definition.Name == definition.Name))
                    continue;
                if (!runners.TryGetValue(definition.Name, out var runner))
                    runners[definition.Name] = runner = new ConverterRunner(definition);
                chain.Add(runner);
            }
            properties.Add(new SourceProperty(property.Name, property.Type, column, property.Required, chain));
        }
        return properties;
    }

    /// <summary>A CSV file's rows. Reading throws (<see cref="InvalidOperationException"/>, <see cref="FormatException"/>…) where the file can't be read with <paramref name="settings"/>.</summary>
    public static IEnumerable<SourceRow> Csv(TextReader reader, CsvSettings settings, IReadOnlyList<SourceProperty> properties, CancellationToken token = default)
    {
        var provider = new DataTypeConversionProvider();
        var count = 0;
        foreach (var line in CsvReader.Read(reader, CsvOptions(settings)))
        {
            if (++count % 1000 == 0)
                token.ThrowIfCancellationRequested();
            var values = new object?[properties.Count];
            List<SourceProblem>? problems = null;
            for (var i = 0; i < properties.Count; i++)
            {
                var property = properties[i];
                var text = property.Column < line.ColumnCount ? line[property.Column] : null;
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (property.Required)
                        (problems ??= []).Add(new(line.Index, property.Column, property.Name, text ?? string.Empty, "It's required, but empty."));
                    continue;
                }
                if (Read(property, text, text, provider, out var value) is { } problem)
                    (problems ??= []).Add(new(line.Index, property.Column, property.Name, text, problem));
                else
                    values[i] = value;
            }
            yield return new SourceRow(line.Index, values, problems ?? (IReadOnlyList<SourceProblem>)[]);
        }
    }

    /// <summary>Opens a workbook.</summary>
    /// <exception cref="SpreadsheetException">It isn't one.</exception>
    public static XLWorkbook OpenWorkbook(Stream stream) => WorkbookSheet.Open(stream);

    /// <summary>Where a worksheet's data sits, read with <paramref name="settings"/>.</summary>
    public static WorkbookSheet Locate(IXLWorksheet worksheet, XlsxSettings settings)
        => WorkbookSheet.Locate(worksheet, Math.Max(settings.HeaderRow, 1));

    /// <summary>A sheet's rows (its numbers in the sheet as lines). Cells keep their types: a number or a date is taken as it is.</summary>
    public static IEnumerable<SourceRow> Sheet(WorkbookSheet sheet, IReadOnlyList<SourceProperty> properties, CancellationToken token = default)
    {
        var provider = new DataTypeConversionProvider();
        var count = 0;
        foreach (var number in sheet.DataRows([.. properties.Select(p => p.Column)]))
        {
            if (++count % 1000 == 0)
                token.ThrowIfCancellationRequested();
            var values = new object?[properties.Count];
            List<SourceProblem>? problems = null;
            for (var i = 0; i < properties.Count; i++)
            {
                var property = properties[i];
                var cell = sheet.Value(number, property.Column);
                object? raw;
                try
                {
                    raw = CellValueConverter.ToRaw(cell);
                }
                catch (SpreadsheetException e)
                {
                    (problems ??= []).Add(new(number, property.Column, property.Name, cell.ToString(), e.Message));
                    continue;
                }
                if (raw is null)
                {
                    if (property.Required)
                        (problems ??= []).Add(new(number, property.Column, property.Name, string.Empty, "It's required, but empty."));
                    continue;
                }
                if (Read(property, raw, CellValueConverter.FormatText(raw), provider, out var value) is { } problem)
                    (problems ??= []).Add(new(number, property.Column, property.Name, CellValueConverter.FormatText(raw), problem));
                else
                    values[i] = value;
            }
            yield return new SourceRow(number, values, problems ?? (IReadOnlyList<SourceProblem>)[]);
        }
    }

    /// <summary>
    /// Reads one value as its property: through its Converters, or plainly as its type. Returns
    /// the problem, or null with the value (null when a Converter left it empty and it's optional).
    /// </summary>
    private static string? Read(SourceProperty property, object raw, string shown, DataTypeConversionProvider provider, out object? value)
    {
        value = null;
        if (property.Converters.Count > 0)
        {
            var (success, converted, problem) = Convert(property.Converters, raw);
            if (!success)
                return problem;
            value = converted;
            return converted is null && property.Required ? "It's required, but its Converter left it empty." : null;
        }
        if (raw is string text)
        {
            if (property.ClrType == typeof(string))
            {
                value = text;
                return null;
            }
            return provider.TryParse(text, property.ClrType, out value) && value is not null ? null : $"Can't be read as {Describe(property.Type)}.";
        }
        try
        {
            value = CellValueConverter.ConvertTo(raw, property.ClrType, provider);
            return null;
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            return $"Can't be read as {Describe(property.Type)}.";
        }
    }

    /// <summary>
    /// Runs a property's Converters on a value in turn: the first that reads it wins. When none
    /// does, the problem says what each one found.
    /// </summary>
    public static (bool Success, object? Value, string? Problem) Convert(IReadOnlyList<ConverterRunner> chain, object value)
    {
        List<string> problems = [];
        foreach (var runner in chain)
        {
            var result = runner.Run(value);
            if (result.Success)
                return (true, result.Value, null);
            problems.Add(chain.Count == 1 ? result.Problem ?? "It couldn't be read." : $"{runner.Definition.Name}: {result.Problem}");
        }
        return (false, null, chain.Count == 1
            ? $"{chain[0].Definition.Name} couldn't read it: {problems[0]}"
            : $"None of its Converters could read it. {string.Join(" ", problems)}");
    }

    /// <summary>The Csv library's options for <paramref name="settings"/>.</summary>
    public static CsvOptions CsvOptions(CsvSettings settings, CsvHeaderMode? headerMode = null)
    {
        var options = new CsvOptions
        {
            RowsToSkip = settings.RowsToSkip,
            Separator = settings.Separator is { Length: > 0 } separator ? separator[0] : '\0',
            TrimData = settings.TrimData,
            HeaderMode = (headerMode ?? settings.HeaderMode) == CsvHeaderMode.HeaderAbsent ? HeaderMode.HeaderAbsent : HeaderMode.HeaderPresent,
            ValidateColumnCount = settings.ValidateColumnCount,
            ReturnEmptyForMissingColumn = settings.ReturnEmptyForMissingColumn,
            Aliases = settings.Aliases.Count == 0 ? null : [.. settings.Aliases.Where(a => a.Count > 0).Select(a => a.ToArray())],
            AllowNewLineInEnclosedFieldValues = settings.AllowNewLineInEnclosedFieldValues,
            AllowBackSlashToEscapeQuote = settings.AllowBackSlashToEscapeQuote,
            AllowSingleQuoteToEncloseFieldValues = settings.AllowSingleQuoteToEncloseFieldValues,
            AllowEnclosedFieldValues = settings.AllowEnclosedFieldValues,
            AutoRenameHeaders = settings.AutoRenameHeaders
        };
        if (settings.NewLine is { Length: > 0 } newLine)
            options.NewLine = newLine;
        return options;
    }

    /// <summary>The .NET type a property type's values are read as.</summary>
    public static Type ClrType(PropertyType type) => type switch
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

    /// <summary>What a type's values are, for a problem: "a whole number", "a date".</summary>
    public static string Describe(PropertyType type) => type switch
    {
        PropertyType.Int or PropertyType.Long => "a whole number",
        PropertyType.Double or PropertyType.Decimal => "a number",
        PropertyType.Bool => "yes or no",
        PropertyType.DateTime => "a date and time",
        PropertyType.Date => "a date",
        PropertyType.Time => "a time",
        PropertyType.Guid => "a GUID",
        _ => type.ToString()
    };

    private static bool IsValue(PropertyType type) => type is PropertyType.String or PropertyType.Int or PropertyType.Long or PropertyType.Double
        or PropertyType.Decimal or PropertyType.Bool or PropertyType.DateTime or PropertyType.Date or PropertyType.Time or PropertyType.Guid;
}
