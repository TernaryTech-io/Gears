namespace Ternary.Gears.Modeling;

/// <summary>
/// An external data source as <c>.gears/datasources.json</c> keeps it: its definition and its
/// models (a CSV file's one, or a model per sheet of a workbook). The file itself isn't in git:
/// each environment uploads its own into its Project Database.
/// </summary>
/// <param name="Name">Its name ("Customer List").</param>
/// <param name="Description">What the data is.</param>
/// <param name="Kind">What kind of file it is.</param>
/// <param name="Csv">How a CSV file is read.</param>
/// <param name="FileName">The file it was made from.</param>
/// <param name="Model">A CSV file's model: properties reading columns by position.</param>
/// <param name="Columns">A CSV file's columns when it was made.</param>
/// <param name="Xlsx">How a workbook is read.</param>
/// <param name="Sheets">A workbook's sheets when it was made, with their columns.</param>
/// <param name="Models">A workbook's models, each reading its sheet's columns by position; a database's, a table or view each.</param>
/// <param name="Database">How a database is reached.</param>
public sealed record DataSourceOptions(string Name, string? Description, DataSourceKind Kind, CsvSettings? Csv, string? FileName, RecordModel? Model,
    IReadOnlyList<string>? Columns = null, XlsxSettings? Xlsx = null, IReadOnlyList<DataSourceSheet>? Sheets = null, IReadOnlyList<RecordModel>? Models = null,
    DatabaseConnection? Database = null);
