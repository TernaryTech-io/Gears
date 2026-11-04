using System.Collections.Concurrent;
using System.Diagnostics;
using Csv;
using Ternary.Data;
using Ternary.Data.Conversion.Providers;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>What to load: the data source and its model as the builder has them (saved or still a draft), and how many rows.</summary>
/// <param name="Source">The data source: its name and how its file is read.</param>
/// <param name="Model">Its model: each property reads a column, as its type.</param>
/// <param name="Take">Only the first rows; <see langword="null"/> for all of them.</param>
public sealed record DataSourceLoadRequest(DataSourceModel Source, RecordModel Model, int? Take);

/// <summary>A property as a load read it.</summary>
public sealed record DataSourceLoadProperty(string Name, PropertyType Type, int Column, bool Required);

/// <summary>A value that didn't convert to its property's type.</summary>
/// <param name="Line">The file's line (1-based).</param>
/// <param name="Column">The column's position.</param>
/// <param name="Property">The property reading it.</param>
/// <param name="Value">The value as written in the file.</param>
/// <param name="Message">Why it didn't convert.</param>
public sealed record DataSourceLoadProblem(int Line, int Column, string Property, string Value, string Message);

/// <summary>A builder's load of a data source's file, as the Studio shows it.</summary>
/// <param name="Source">The data source.</param>
/// <param name="Model">Its model's name: what queries on the load name as their source.</param>
/// <param name="FileName">The file loaded.</param>
/// <param name="FileUploadedAt">When that file was uploaded.</param>
/// <param name="FileChanged">Whether the environment has had another file uploaded since (the load is stale).</param>
/// <param name="Take">The rows asked for; <see langword="null"/> for all.</param>
/// <param name="Rows">The rows read.</param>
/// <param name="Complete">Whether every row of the file was read.</param>
/// <param name="Milliseconds">How long the load took.</param>
/// <param name="Bytes">Roughly how much memory the rows hold.</param>
/// <param name="LoadedAt">When it was loaded.</param>
/// <param name="Csv">The settings it was read with.</param>
/// <param name="Properties">The properties it was read with.</param>
/// <param name="ProblemCount">How many values didn't convert.</param>
/// <param name="Problems">The first of them (at most <see cref="DataSourceLoads.MaxProblems"/>).</param>
public sealed record DataSourceLoadInfo(string Source, string Model, string FileName, DateTime FileUploadedAt, bool FileChanged, int? Take, int Rows,
    bool Complete, long Milliseconds, long Bytes, DateTime LoadedAt, CsvSettings Csv, IReadOnlyList<DataSourceLoadProperty> Properties,
    int ProblemCount, IReadOnlyList<DataSourceLoadProblem> Problems);

/// <summary>A page of a load's rows: the values in <paramref name="Columns"/>' order.</summary>
public sealed record DataSourceLoadRows(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, int Total);

/// <summary>
/// Builders' loads of external data sources' files, in memory on the Gears server. Each builder has
/// their own load per environment and data source, read from the copy Gears keeps
/// (<see cref="DataSourceFiles"/>) with the data source's options and typed by its model, through the
/// converters the Csv provider uses. A load is kept until it's unloaded or Gears restarts, and is
/// reused rather than read again. Queries run on a load in memory (<see cref="Query"/>).
/// </summary>
/// <remarks>Disposing of idle loads, and a limit on the memory loads hold, are still to be worked out.</remarks>
public sealed class DataSourceLoads(DataSourceFiles files)
{
    /// <summary>The most problems a load lists; the rest are only counted.</summary>
    public const int MaxProblems = 500;

    private sealed record LoadKey(string Project, string User, string Environment, string Source);

    private sealed record Load(DataSourceLoadInfo Info, IReadOnlyList<object?[]> Rows);

    private readonly ConcurrentDictionary<LoadKey, Load> loads = new();
    private readonly ConcurrentDictionary<LoadKey, SemaphoreSlim> locks = new();

    /// <summary>The builder's loads in the environment, each marked when its file has changed since.</summary>
    public IReadOnlyList<DataSourceLoadInfo> List(GearsProject project, GearsUser user, EnvironmentSlug slug)
        => [.. loads.Where(l => l.Key.Project == project.Id.ToString() && l.Key.User == user.Id.ToString() && l.Key.Environment == slug.Value)
            .Select(l => Current(project, slug, l.Value.Info)).OrderBy(i => i.Source, StringComparer.Ordinal)];

    /// <summary>
    /// Reads the environment's file for the request's data source into memory, replacing the builder's
    /// earlier load of it. A value that doesn't convert doesn't stop the load: it's left empty and listed.
    /// </summary>
    /// <exception cref="GearsException">There's no file, the request doesn't fit, or the file can't be read with these settings.</exception>
    public async Task<DataSourceLoadInfo> LoadAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, DataSourceLoadRequest request,
        CancellationToken token = default)
    {
        var source = request.Source ?? throw new GearsException(GearsError.Validation, "Say which data source to load.");
        if (source.Kind != DataSourceKind.Csv)
            throw new GearsException(GearsError.Validation, $"{source.Name}: only CSV files can be loaded so far.");
        if (request.Take is <= 0)
            throw new GearsException(GearsError.Validation, "Load at least one row.");
        var properties = Properties(source.Name, request.Model);
        if (files.Find(project, slug, source.Name) is not { } file)
            throw new GearsException(GearsError.Validation, $"{source.Name} has no file in this environment; upload one first.");

        var key = Key(project, user, slug, source.Name);
        var gate = locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            var load = await Task.Run(() => Read(file.Info, request.Model.Name, file.Path, source.Csv ?? new CsvSettings(), properties, request.Take, token), token);
            loads[key] = load;
            return load.Info;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>A page of the builder's load.</summary>
    /// <exception cref="GearsException">Nothing is loaded (<see cref="GearsError.NotFound"/>).</exception>
    public DataSourceLoadRows Rows(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, int skip, int take)
    {
        var load = Get(project, user, slug, source);
        skip = Math.Max(skip, 0);
        take = Math.Clamp(take, 1, 1000);
        return new DataSourceLoadRows([.. load.Info.Properties.Select(p => p.Name)], [.. load.Rows.Skip(skip).Take(take)], load.Rows.Count);
    }

    /// <summary>The builder's load as a query source: its model, with a field per property.</summary>
    /// <exception cref="GearsException">Nothing is loaded (<see cref="GearsError.NotFound"/>).</exception>
    public QuerySource Schema(GearsProject project, GearsUser user, EnvironmentSlug slug, string source)
        => SourceOf(Get(project, user, slug, source).Info);

    /// <summary>Runs a builder query on the builder's load, in memory: at most <see cref="QueryRunner.MaxRows"/> rows.</summary>
    /// <exception cref="GearsException">Nothing is loaded (<see cref="GearsError.NotFound"/>), or the query doesn't fit the model.</exception>
    public QueryResult Query(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, QueryModel query)
    {
        var load = Get(project, user, slug, source);
        var watch = Stopwatch.StartNew();
        var index = load.Info.Properties.Select((p, i) => (p.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.OrdinalIgnoreCase);
        query.Take = Math.Min(query.Take ?? QueryRunner.MaxRows, QueryRunner.MaxRows);
        try
        {
            var result = MemoryQuery.Run(query, SourceOf(load.Info), load.Rows.Select(row => (Func<string, object?>)(name => row[index[name]])));
            return new QueryResult([.. result.Columns.Select(c => new QueryColumn(c.Name, c.Type))], result.Rows, result.Total, null, false,
                watch.ElapsedMilliseconds);
        }
        catch (QueryException e)
        {
            throw new GearsException(GearsError.Validation, e.Message, e);
        }
    }

    /// <summary>Drops the builder's load, if there is one.</summary>
    public bool Unload(GearsProject project, GearsUser user, EnvironmentSlug slug, string source)
        => loads.TryRemove(Key(project, user, slug, source), out _);

    /// <summary>Drops every load of a deleted project.</summary>
    public void UnloadAll(GearsProject project)
    {
        foreach (var key in loads.Keys.Where(k => k.Project == project.Id.ToString()))
            loads.TryRemove(key, out _);
    }

    private Load Get(GearsProject project, GearsUser user, EnvironmentSlug slug, string source)
        => loads.GetValueOrDefault(Key(project, user, slug, source))
            ?? throw new GearsException(GearsError.NotFound, $"{source} isn't loaded. Load its file first.");

    private static QuerySource SourceOf(DataSourceLoadInfo info)
        => new(info.Model, info.Model, [.. info.Properties.Select(p => new QueryField(p.Name, p.Name, QuerySchema.FieldType(p.Type)))]);

    private DataSourceLoadInfo Current(GearsProject project, EnvironmentSlug slug, DataSourceLoadInfo info)
    {
        var file = files.Find(project, slug, info.Source);
        return info with { FileChanged = file is null || file.Value.Info.UploadedAt != info.FileUploadedAt || file.Value.Info.FileName != info.FileName };
    }

    private static LoadKey Key(GearsProject project, GearsUser user, EnvironmentSlug slug, string source)
        => new(project.Id.ToString(), user.Id.ToString(), slug.Value, source);

    private static List<DataSourceLoadProperty> Properties(string source, RecordModel? model)
    {
        if (model is null || model.Properties.Count == 0)
            throw new GearsException(GearsError.Validation, $"{source} has no model to read its file with.");
        List<DataSourceLoadProperty> properties = [];
        foreach (var property in model.Properties)
        {
            if (property.Column is not { } column || column < 0)
                throw new GearsException(GearsError.Validation, $"{model.Name}.{property.Name} doesn't read a column.");
            if (property.Array || !ExternalDataSources.ValueTypes.Contains(property.Type))
                throw new GearsException(GearsError.Validation, $"{model.Name}.{property.Name}: a file's columns can only be read as single values.");
            properties.Add(new DataSourceLoadProperty(property.Name, property.Type, column, property.Required));
        }
        return properties;
    }

    private static Load Read(DataSourceFileInfo file, string model, string path, CsvSettings settings, List<DataSourceLoadProperty> properties, int? take,
        CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var types = properties.Select(p => ModelMapper.ClrType(p.Type)).ToArray();
        var provider = new DataTypeConversionProvider();
        List<object?[]> rows = [];
        List<DataSourceLoadProblem> problems = [];
        var problemCount = 0;
        var complete = true;
        long bytes = 0;

        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        var line = 0;
        try
        {
            foreach (var csv in CsvReader.Read(reader, CsvPreview.Options(settings)))
            {
                line = csv.Index;
                if (take is { } limit && rows.Count == limit)
                {
                    complete = false;
                    break;
                }
                if (rows.Count % 1000 == 0)
                    token.ThrowIfCancellationRequested();
                var row = new object?[properties.Count];
                bytes += 24 + 8L * row.Length;
                for (var i = 0; i < properties.Count; i++)
                {
                    var property = properties[i];
                    var text = property.Column < csv.ColumnCount ? csv[property.Column] : null;
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        if (property.Required)
                            Problem(property, text ?? string.Empty, "It's required, but empty.");
                        continue;
                    }
                    if (types[i] == typeof(string))
                        row[i] = text;
                    else if (provider.TryParse(text, types[i], out var value) && value is not null)
                        row[i] = value;
                    else
                    {
                        Problem(property, text, $"Can't be read as {Describe(property.Type)}.");
                        continue;
                    }
                    bytes += row[i] is string s ? 22 + 2L * s.Length : 24;
                }
                rows.Add(row);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or IndexOutOfRangeException)
        {
            throw new GearsException(GearsError.Validation, $"{file.FileName} can't be read with these settings (after line {line}): {e.Message}");
        }

        return new Load(new DataSourceLoadInfo(file.Source, model, file.FileName, file.UploadedAt, false, take, rows.Count, complete,
            watch.ElapsedMilliseconds, bytes, DateTime.UtcNow, settings, properties, problemCount, problems), rows);

        void Problem(DataSourceLoadProperty property, string value, string message)
        {
            problemCount++;
            if (problems.Count < MaxProblems)
                problems.Add(new DataSourceLoadProblem(line, property.Column, property.Name, value, message));
        }
    }

    private static string Describe(PropertyType type) => type switch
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
}
