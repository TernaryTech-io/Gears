using ClosedXML.Excel;
using Ternary.Data.Spreadsheet;

namespace Ternary.Gears.Modeling;

/// <summary>A workbook's sheet as its data source reads it: its columns, first rows, and how many rows it has.</summary>
/// <param name="Name">The sheet's name.</param>
/// <param name="Columns">Its headers by position; a blank header is its column's letter.</param>
/// <param name="Rows">The first rows' values, by column, as Excel shows them.</param>
/// <param name="RowCount">How many data rows it has (blank rows aren't counted).</param>
/// <param name="Table">The Excel Table that bounds its data, if it has one.</param>
public sealed record XlsxSheetPreview(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows, int RowCount, string? Table);

/// <summary>A workbook's sheets, as its data source reads them.</summary>
/// <param name="Sheets">The sheets, in the workbook's order.</param>
/// <param name="Error">Why the file couldn't be read, if it couldn't.</param>
public sealed record XlsxPreviewResult(IReadOnlyList<XlsxSheetPreview> Sheets, string? Error = null);

/// <summary>Reads a workbook with the Spreadsheet library and a data source's <see cref="XlsxSettings"/>, as the generated app does.</summary>
public static class XlsxPreview
{
    /// <summary>Each sheet's columns and up to <paramref name="take"/> rows of the workbook in <paramref name="stream"/>.</summary>
    public static XlsxPreviewResult Read(Stream stream, XlsxSettings settings, int take = 5)
    {
        try
        {
            using var workbook = WorkbookSheet.Open(stream);
            return new XlsxPreviewResult([.. workbook.Worksheets.Select(w => Sheet(Locate(w, settings), take))]);
        }
        catch (SpreadsheetException e)
        {
            return new XlsxPreviewResult([], e.Message);
        }
    }

    /// <summary>Where <paramref name="worksheet"/>'s data sits, read with <paramref name="settings"/>.</summary>
    public static WorkbookSheet Locate(IXLWorksheet worksheet, XlsxSettings settings)
        => WorkbookSheet.Locate(worksheet, Math.Max(settings.HeaderRow, 1));

    /// <summary>A sheet's column names: its headers, with a blank one named by its column's letter.</summary>
    public static List<string> Columns(WorkbookSheet sheet)
        => [.. sheet.Headers.Select((h, i) => h.Length > 0 ? h : XLHelper.GetColumnLetterFromNumber(sheet.FirstColumn + i))];

    private static XlsxSheetPreview Sheet(WorkbookSheet sheet, int take)
    {
        var columns = Columns(sheet);
        var rows = sheet.DataRows().ToList();
        return new XlsxSheetPreview(sheet.Name, columns,
            [.. rows.Take(take).Select(row => columns.Select((_, i) => sheet.Worksheet.Cell(row, sheet.FirstColumn + i).GetFormattedString()).ToArray())],
            rows.Count, sheet.Table?.Name);
    }
}
