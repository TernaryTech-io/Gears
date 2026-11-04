using Csv;

namespace Ternary.Gears.Modeling;

/// <summary>A CSV file's columns and first rows, as its data source reads them.</summary>
/// <param name="Columns">The column names: the headers, or <c>Header0</c>, <c>Header1</c>, … without a header row.</param>
/// <param name="Rows">The first rows' values, by column.</param>
/// <param name="Error">Why the file couldn't be read with these settings, if it couldn't.</param>
public sealed record CsvPreviewResult(IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows, string? Error = null);

/// <summary>Reads CSV text with the Csv library and a data source's <see cref="CsvSettings"/>, as the generated app does.</summary>
public static class CsvPreview
{
    /// <summary>
    /// The columns and up to <paramref name="take"/> rows of <paramref name="text"/>. When the text is
    /// only the start of a file (<paramref name="truncated"/>), its last, maybe partial, line is left out.
    /// </summary>
    public static CsvPreviewResult Read(string text, CsvSettings settings, int take = 5, bool truncated = false)
    {
        if (truncated && text.LastIndexOf('\n') is var end and > 0)
            text = text[..end];
        text = text.TrimStart('﻿');
        try
        {
            var lines = CsvReader.ReadFromText(text, Options(settings)).Take(take + 1).ToList();
            if (settings.HeaderMode == CsvHeaderMode.HeaderAbsent)
            {
                var width = lines.Count == 0 ? 0 : lines.Max(l => l.ColumnCount);
                return new CsvPreviewResult([.. Enumerable.Range(0, width).Select(i => $"Header{i}")], [.. lines.Take(take).Select(l => l.Values)]);
            }
            if (lines.Count > 0)
                return new CsvPreviewResult(lines[0].Headers, [.. lines.Take(take).Select(l => l.Values)]);
            // Only a header row: read it as data to get its names.
            var header = CsvReader.ReadFromText(text, Options(settings, CsvHeaderMode.HeaderAbsent)).FirstOrDefault();
            return new CsvPreviewResult(header?.Values ?? [], []);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or IndexOutOfRangeException)
        {
            return new CsvPreviewResult([], [], e.Message);
        }
    }

    /// <summary>The Csv library's options for <paramref name="settings"/>.</summary>
    public static CsvOptions Options(CsvSettings settings, CsvHeaderMode? headerMode = null)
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
}
