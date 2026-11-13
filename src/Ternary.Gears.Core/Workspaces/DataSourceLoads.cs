using System.Collections.Concurrent;
using System.Diagnostics;
using Csv;
using Ternary.Data;
using Ternary.Data.Conversion.Providers;
using Ternary.Data.Query;
using Ternary.Data.Spreadsheet;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>What to load: the data source and its models as the builder has them (saved or still a draft), and how many rows.</summary>
/// <param name="Source">The data source: its name and how its file is read.</param>
/// <param name="Models">Its models: a CSV file's one, or a workbook's, each reading its sheet. Each property reads a column, as its type.</param>
/// <param name="Take">Only the first rows (of each sheet); <see langword="null"/> for all of them.</param>
public sealed record DataSourceLoadRequest(DataSourceModel Source, IReadOnlyList<RecordModel> Models, int? Take);

/// <summary>A property as a load read it.</summary>
/// <param name="Converters">The Converters its values went through, in the order they were tried; none for the plain reading.</param>
public sealed record DataSourceLoadProperty(string Name, PropertyType Type, int Column, bool Required, IReadOnlyList<string>? Converters = null);

/// <summary>A value that didn't convert to its property's type.</summary>
/// <param name="Line">The file's line, or the sheet's row (1-based).</param>
/// <param name="Column">The column's position.</param>
/// <param name="Property">The property reading it.</param>
/// <param name="Value">The value as written in the file.</param>
/// <param name="Message">Why it didn't convert.</param>
public sealed record DataSourceLoadProblem(int Line, int Column, string Property, string Value, string Message);

/// <summary>A builder's load of one of a data source's models, as the Studio shows it.</summary>
/// <param name="Source">The data source.</param>
/// <param name="Model">The model's name: what queries on the load name as their source.</param>
/// <param name="Sheet">The sheet it read, for a workbook.</param>
/// <param name="FileName">The file loaded.</param>
/// <param name="FileUploadedAt">When that file was uploaded.</param>
/// <param name="FileChanged">Whether the environment has had another file uploaded since (the load is stale).</param>
/// <param name="Take">The rows asked for; <see langword="null"/> for all.</param>
/// <param name="Rows">The rows read.</param>
/// <param name="Complete">Whether every row of the file (or sheet) was read.</param>
/// <param name="Milliseconds">How long the load took.</param>
/// <param name="Bytes">Roughly how much memory the rows hold.</param>
/// <param name="LoadedAt">When it was loaded.</param>
/// <param name="Csv">The settings a CSV file was read with.</param>
/// <param name="Xlsx">The settings a workbook was read with.</param>
/// <param name="Properties">The properties it was read with.</param>
/// <param name="ProblemCount">How many values didn't convert.</param>
/// <param name="Problems">The first of them (at most <see cref="DataSourceLoads.MaxProblems"/>).</param>
public sealed record DataSourceLoadInfo(string Source, string Model, string? Sheet, string FileName, DateTime FileUploadedAt, bool FileChanged, int? Take,
    int Rows, bool Complete, long Milliseconds, long Bytes, DateTime LoadedAt, CsvSettings? Csv, XlsxSettings? Xlsx,
    IReadOnlyList<DataSourceLoadProperty> Properties, int ProblemCount, IReadOnlyList<DataSourceLoadProblem> Problems);

/// <summary>A page of a load's rows: the values in <paramref name="Columns"/>' order.</summary>
public sealed record DataSourceLoadRows(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, int Total);

/// <summary>
/// Builders' loads of external data sources' files, in memory on the Gears server. Each builder has
/// their own load per environment and data source, read from the environment's file store
/// (<see cref="DataSourceFiles"/>) with the data source's options and typed by its models: a CSV
/// file through the converters the Csv provider uses, a workbook's sheets through the Spreadsheet
/// provider's. A load is kept until it's unloaded or Gears restarts, and is reused rather than read
/// again. Queries run on a model's load in memory (<see cref="Query"/>).
/// <para>
/// Pages' components share one load per environment and data source (<see cref="QueryForPagesAsync"/>):
/// every row, typed by the models at the environment's commit, read again when the file or the data
/// source changes.
/// </para>
/// </summary>
/// <remarks>Disposing of idle loads, and a limit on the memory loads hold, are still to be worked out.</remarks>
public sealed class DataSourceLoads(DataSourceFiles files)
{
    /// <summary>The most problems a model's load lists; the rest are only counted.</summary>
    public const int MaxProblems = 500;

    private sealed record LoadKey(string Project, string User, string Environment, string Source);

    private sealed record ModelLoad(DataSourceLoadInfo Info, IReadOnlyList<object?[]> Rows);

    private readonly ConcurrentDictionary<LoadKey, IReadOnlyList<ModelLoad>> loads = new();
    private readonly ConcurrentDictionary<LoadKey, SemaphoreSlim> locks = new();

    /// <summary>What pages' loads were read from: the file and the data source's options.</summary>
    private readonly ConcurrentDictionary<LoadKey, string> pageSignatures = new();

    /// <summary>The user pages' loads are kept under: never a real user's id.</summary>
    private const string PagesUser = "(pages)";

    private static readonly System.Text.Json.JsonSerializerOptions SignatureJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>The builder's loads in the environment, a model each, marked when their file has changed since.</summary>
    public IReadOnlyList<DataSourceLoadInfo> List(GearsProject project, GearsUser user, EnvironmentSlug slug)
        => [.. loads.Where(l => l.Key.Project == project.Id.ToString() && l.Key.User == user.Id.ToString() && l.Key.Environment == slug.Value)
            .SelectMany(l => l.Value.Select(m => Current(project, slug, m.Info)))
            .OrderBy(i => i.Source, StringComparer.Ordinal).ThenBy(i => i.Model, StringComparer.Ordinal)];

    /// <summary>
    /// Reads the environment's file for the request's data source into memory, a model at a time,
    /// replacing the builder's earlier load of it. A value that doesn't convert doesn't stop the
    /// load: it's left empty and listed.
    /// </summary>
    /// <exception cref="GearsException">There's no file, the request doesn't fit, or the file can't be read with these settings.</exception>
    /// <param name="converters">The project's Converters, for the properties that use them (<see cref="PropertyModel.Conversions"/>).</param>
    public async Task<IReadOnlyList<DataSourceLoadInfo>> LoadAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, DataSourceLoadRequest request,
        ConvertersFile? converters = null, CancellationToken token = default)
    {
        var source = request.Source ?? throw new GearsException(GearsError.Validation, "Say which data source to load.");
        if (source.Kind == DataSourceKind.Database)
            throw new GearsException(GearsError.Validation, $"{source.Name} is a database, read live: there's no file to load.");
        if (request.Take is <= 0)
            throw new GearsException(GearsError.Validation, "Load at least one row.");
        var models = request.Models ?? [];
        if (models.Count == 0)
            throw new GearsException(GearsError.Validation, $"{source.Name} has no model to read its file with.");
        if (source.Kind == DataSourceKind.Csv && models.Count > 1)
            throw new GearsException(GearsError.Validation, $"{source.Name} holds one record type, so it has one model.");
        var reads = models.Select(m => Read(source.Name, source.Kind, m, converters)).ToList();
        if (files.Find(project, slug, source.Name) is not { } file)
            throw new GearsException(GearsError.Validation, $"{source.Name} has no file in this environment; upload one first.");

        var key = Key(project, user, slug, source.Name);
        var gate = locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            var loaded = await ReadAsync(project, slug, file, source, reads, request.Take, token);
            loads[key] = loaded;
            return [.. loaded.Select(l => l.Info)];
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Runs a page's query on the environment's shared load of <paramref name="source"/> (as it is
    /// at the environment's commit), in memory: at most <see cref="QueryRunner.MaxRows"/> rows. The
    /// first query reads every row of the file; later ones reuse it until the file, the data
    /// source, or the Converters its properties use change.
    /// </summary>
    /// <param name="converters">The project's Converters at the same commit as <paramref name="source"/>, with the properties' uses.</param>
    /// <exception cref="GearsException">There's no file, the data source can't read it, or the query doesn't fit the model.</exception>
    public async Task<QueryResult> QueryForPagesAsync(GearsProject project, EnvironmentSlug slug, DataSourceOptions source, QueryModel query,
        ConvertersFile? converters = null, CancellationToken token = default)
    {
        IReadOnlyList<RecordModel> models = source.Models is { Count: > 0 } many ? many : source.Model is { } one ? [one] : [];
        if (models.Count == 0)
            throw new GearsException(GearsError.Validation, $"{source.Name} has no model to read its file with.");
        if (files.Find(project, slug, source.Name) is not { } file)
            throw new GearsException(GearsError.Validation, $"{source.Name} has no file in {slug} yet. Upload one on its External Data Sources page.");

        var key = new LoadKey(project.Id.ToString(), PagesUser, slug.Value, source.Name);
        var reads = models.Select(m => Read(source.Name, source.Kind, m, converters)).ToList();
        // The Converters each property reads with, as they're set: a change to one means reading again.
        var used = reads.SelectMany(r => r.Chains.SelectMany(c => c ?? []).Select(runner => runner.Definition))
            .DistinctBy(d => d.Name).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        var signature = $"{file.Id}|{file.UploadedAt:O}|{file.FileName}|{System.Text.Json.JsonSerializer.Serialize(source, SignatureJson)}"
            + $"|{System.Text.Json.JsonSerializer.Serialize(reads.Select(r => r.Properties.Select(p => p.Converters)), SignatureJson)}"
            + $"|{System.Text.Json.JsonSerializer.Serialize(used, SignatureJson)}";
        if (!loads.ContainsKey(key) || pageSignatures.GetValueOrDefault(key) != signature)
        {
            var gate = locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(token);
            try
            {
                if (!loads.ContainsKey(key) || pageSignatures.GetValueOrDefault(key) != signature)
                {
                    var model = new DataSourceModel { Name = source.Name, Kind = source.Kind, Csv = source.Csv, Xlsx = source.Xlsx, FileName = source.FileName };
                    loads[key] = await ReadAsync(project, slug, file, model, reads, null, token);
                    pageSignatures[key] = signature;
                }
            }
            finally
            {
                gate.Release();
            }
        }
        return Run(Get(key, source.Name, string.IsNullOrEmpty(query.Source) ? null : query.Source), query);
    }

    private Task<IReadOnlyList<ModelLoad>> ReadAsync(GearsProject project, EnvironmentSlug slug, DataSourceFileInfo file, DataSourceModel source,
        List<ModelRead> reads, int? take, CancellationToken token)
        => Task.Run<IReadOnlyList<ModelLoad>>(() =>
        {
            using var content = files.Open(project, slug, file);
            return source.Kind == DataSourceKind.Xlsx
                ? ReadWorkbook(file, content, source.Xlsx ?? new XlsxSettings(), reads, take, token)
                : [ReadCsv(file, content, source.Csv ?? new CsvSettings(), reads[0], take, token)];
        }, token);

    /// <summary>A page of the builder's load of a model (<paramref name="model"/>, or the data source's only one).</summary>
    /// <exception cref="GearsException">Nothing is loaded (<see cref="GearsError.NotFound"/>).</exception>
    public DataSourceLoadRows Rows(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, string? model, int skip, int take)
    {
        var load = Get(project, user, slug, source, model);
        skip = Math.Max(skip, 0);
        take = Math.Clamp(take, 1, 1000);
        return new DataSourceLoadRows([.. load.Info.Properties.Select(p => p.Name)], [.. load.Rows.Skip(skip).Take(take)], load.Rows.Count);
    }

    /// <summary>The builder's load of a model as a query source: the model, with a field per property.</summary>
    /// <exception cref="GearsException">Nothing is loaded (<see cref="GearsError.NotFound"/>).</exception>
    public QuerySource Schema(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, string? model)
        => SourceOf(Get(project, user, slug, source, model).Info);

    /// <summary>Runs a builder query on the builder's load of a model, in memory: at most <see cref="QueryRunner.MaxRows"/> rows.</summary>
    /// <exception cref="GearsException">Nothing is loaded (<see cref="GearsError.NotFound"/>), or the query doesn't fit the model.</exception>
    public QueryResult Query(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, string? model, QueryModel query)
        => Run(Get(project, user, slug, source, model ?? query.Source), query);

    private static QueryResult Run(ModelLoad load, QueryModel query)
    {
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

    /// <summary>Drops the builder's load of a data source (every model), if there is one.</summary>
    public bool Unload(GearsProject project, GearsUser user, EnvironmentSlug slug, string source)
        => loads.TryRemove(Key(project, user, slug, source), out _);

    /// <summary>Drops every load of a deleted project.</summary>
    public void UnloadAll(GearsProject project)
    {
        foreach (var key in loads.Keys.Where(k => k.Project == project.Id.ToString()))
        {
            loads.TryRemove(key, out _);
            pageSignatures.TryRemove(key, out _);
        }
    }

    private ModelLoad Get(GearsProject project, GearsUser user, EnvironmentSlug slug, string source, string? model)
        => Get(Key(project, user, slug, source), source, model);

    private ModelLoad Get(LoadKey key, string source, string? model)
    {
        var loaded = loads.GetValueOrDefault(key)
            ?? throw new GearsException(GearsError.NotFound, $"{source} isn't loaded. Load its file first.");
        if (string.IsNullOrEmpty(model) && loaded.Count == 1)
            return loaded[0];
        return loaded.FirstOrDefault(l => string.Equals(l.Info.Model, model, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, string.IsNullOrEmpty(model)
                ? $"Say which of {source}'s models to read."
                : $"{model} isn't loaded from {source}. Load it again.");
    }

    private static QuerySource SourceOf(DataSourceLoadInfo info)
        => new(info.Model, info.Model, [.. info.Properties.Select(p => new QueryField(p.Name, p.Name, QuerySchema.FieldType(p.Type)))]);

    private DataSourceLoadInfo Current(GearsProject project, EnvironmentSlug slug, DataSourceLoadInfo info)
    {
        var file = files.Find(project, slug, info.Source);
        return info with { FileChanged = file is null || file.UploadedAt != info.FileUploadedAt || file.FileName != info.FileName };
    }

    private static LoadKey Key(GearsProject project, GearsUser user, EnvironmentSlug slug, string source)
        => new(project.Id.ToString(), user.Id.ToString(), slug.Value, source);

    private static string Sheet(RecordModel model)
        => model.Sheet?.Trim() is { Length: > 0 } sheet ? sheet : throw new GearsException(GearsError.Validation, $"{model.Name} doesn't say which sheet it reads.");

    /// <summary>
    /// What reading <paramref name="model"/> takes: its sheet, its properties, and each property's
    /// chain of Converters for values from <paramref name="source"/> (<see cref="ConverterUses.Chain"/>).
    /// A property's own <see cref="PropertyModel.Conversions"/> (a builder's draft) win over the
    /// saved uses. Converters that are gone or don't give the property's type are skipped.
    /// </summary>
    private static ModelRead Read(string source, DataSourceKind kind, RecordModel model, ConvertersFile? converters)
    {
        var properties = Properties(source, model);
        var byName = (converters?.Converters ?? []).ToDictionary(c => c.Name, StringComparer.Ordinal);
        Dictionary<string, ConverterRunner> runners = new(StringComparer.Ordinal);
        var chains = new ConverterRunner[]?[properties.Count];
        for (var i = 0; i < properties.Count; i++)
        {
            var property = model.Properties[i];
            var conversions = property.Conversions
                ?? converters?.Uses.FirstOrDefault(u => u.Model == model.Name && u.Property == property.Name)?.Converters;
            if (conversions is not { Count: > 0 })
                continue;
            List<ConverterRunner> chain = [];
            foreach (var conversion in ConverterUses.Chain(conversions, source))
            {
                if (byName.GetValueOrDefault(conversion.Converter) is not { } definition || definition.Output != property.Type || chain.Any(r => r.Definition.Name == definition.Name))
                    continue;
                if (!runners.TryGetValue(definition.Name, out var runner))
                    runners[definition.Name] = runner = new ConverterRunner(definition);
                chain.Add(runner);
            }
            if (chain.Count == 0)
                continue;
            chains[i] = [.. chain];
            properties[i] = properties[i] with { Converters = [.. chain.Select(r => r.Definition.Name)] };
        }
        return new ModelRead(model.Name, kind == DataSourceKind.Xlsx ? Sheet(model) : null, properties, chains);
    }

    private static List<DataSourceLoadProperty> Properties(string source, RecordModel? model)
    {
        if (model is null || model.Properties.Count == 0)
            throw new GearsException(GearsError.Validation, $"{model?.Name ?? source} has no properties to read its file with.");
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

    /// <summary>A model to read: its name, its sheet (for a workbook), its properties, and each one's Converters (null: read plainly).</summary>
    private sealed record ModelRead(string Model, string? Sheet, List<DataSourceLoadProperty> Properties, ConverterRunner[]?[] Chains);

    /// <summary>
    /// Runs a property's Converters on a value in turn: the first that reads it wins. When none
    /// does, the problem says what each one found.
    /// </summary>
    private static (bool Success, object? Value, string? Problem) Convert(ConverterRunner[] chain, object value)
    {
        List<string> problems = [];
        foreach (var runner in chain)
        {
            var result = runner.Run(value);
            if (result.Success)
                return (true, result.Value, null);
            problems.Add(chain.Length == 1 ? result.Problem ?? "It couldn't be read." : $"{runner.Definition.Name}: {result.Problem}");
        }
        return (false, null, chain.Length == 1
            ? $"{chain[0].Definition.Name} couldn't read it: {problems[0]}"
            : $"None of its Converters could read it. {string.Join(" ", problems)}");
    }

    private static ModelLoad ReadCsv(DataSourceFileInfo file, Stream content, CsvSettings settings, ModelRead read, int? take, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var properties = read.Properties;
        var types = properties.Select(p => ModelMapper.ClrType(p.Type)).ToArray();
        var provider = new DataTypeConversionProvider();
        var reading = new Reading();

        using var reader = new StreamReader(content, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        try
        {
            foreach (var csv in CsvReader.Read(reader, CsvPreview.Options(settings)))
            {
                reading.Line = csv.Index;
                if (take is { } limit && reading.Rows.Count == limit)
                {
                    reading.Complete = false;
                    break;
                }
                if (reading.Rows.Count % 1000 == 0)
                    token.ThrowIfCancellationRequested();
                var row = reading.Start(properties.Count);
                for (var i = 0; i < properties.Count; i++)
                {
                    var property = properties[i];
                    var text = property.Column < csv.ColumnCount ? csv[property.Column] : null;
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        if (property.Required)
                            reading.Problem(property, text ?? string.Empty, "It's required, but empty.");
                        continue;
                    }
                    if (read.Chains[i] is { } chain)
                    {
                        var (success, value, problem) = Convert(chain, text);
                        if (!success)
                            reading.Problem(property, text, problem!);
                        else if (value is not null)
                            reading.Set(row, i, value);
                        else if (property.Required)
                            reading.Problem(property, text, "It's required, but its Converter left it empty.");
                    }
                    else if (types[i] == typeof(string))
                        reading.Set(row, i, text);
                    else if (provider.TryParse(text, types[i], out var value) && value is not null)
                        reading.Set(row, i, value);
                    else
                        reading.Problem(property, text, $"Can't be read as {Describe(property.Type)}.");
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or IndexOutOfRangeException)
        {
            throw new GearsException(GearsError.Validation, $"{file.FileName} can't be read with these settings (after line {reading.Line}): {e.Message}");
        }

        return reading.Finish(file, read, take, watch, settings, null);
    }

    private static IReadOnlyList<ModelLoad> ReadWorkbook(DataSourceFileInfo file, Stream stream, XlsxSettings settings, List<ModelRead> reads, int? take,
        CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        using var workbook = Open(stream, file.FileName);
        var opened = watch.ElapsedMilliseconds;
        var provider = new DataTypeConversionProvider();
        List<ModelLoad> loaded = [];
        foreach (var read in reads)
        {
            // Opening the workbook is shared, so each model's time includes its share of it.
            var modelWatch = Stopwatch.StartNew();
            if (!workbook.TryGetWorksheet(read.Sheet, out var worksheet))
                throw new GearsException(GearsError.Validation, $"{file.FileName} has no sheet named {read.Sheet}, which {read.Model} reads.");
            var sheet = XlsxPreview.Locate(worksheet, settings);
            var properties = read.Properties;
            var types = properties.Select(p => ModelMapper.ClrType(p.Type)).ToArray();
            var reading = new Reading();
            foreach (var number in sheet.DataRows([.. properties.Select(p => p.Column)]))
            {
                reading.Line = number;
                if (take is { } limit && reading.Rows.Count == limit)
                {
                    reading.Complete = false;
                    break;
                }
                if (reading.Rows.Count % 1000 == 0)
                    token.ThrowIfCancellationRequested();
                var row = reading.Start(properties.Count);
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
                        reading.Problem(property, cell.ToString(), e.Message);
                        continue;
                    }
                    if (raw is null)
                    {
                        if (property.Required)
                            reading.Problem(property, string.Empty, "It's required, but empty.");
                        continue;
                    }
                    if (read.Chains[i] is { } chain)
                    {
                        var (success, value, problem) = Convert(chain, raw);
                        if (!success)
                            reading.Problem(property, CellValueConverter.FormatText(raw), problem!);
                        else if (value is not null)
                            reading.Set(row, i, value);
                        else if (property.Required)
                            reading.Problem(property, CellValueConverter.FormatText(raw), "It's required, but its Converter left it empty.");
                        continue;
                    }
                    try
                    {
                        reading.Set(row, i, CellValueConverter.ConvertTo(raw, types[i], provider));
                    }
                    catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException or ArgumentException)
                    {
                        reading.Problem(property, CellValueConverter.FormatText(raw), $"Can't be read as {Describe(property.Type)}.");
                    }
                }
            }
            loaded.Add(reading.Finish(file, read, take, modelWatch, null, settings, opened));
            opened = 0;
        }
        return loaded;
    }

    private static ClosedXML.Excel.XLWorkbook Open(Stream stream, string fileName)
    {
        try
        {
            return WorkbookSheet.Open(stream);
        }
        catch (SpreadsheetException e)
        {
            throw new GearsException(GearsError.Validation, $"{fileName} can't be read as a workbook: {e.Message}");
        }
    }

    /// <summary>A model's rows as they're read, with the values that didn't convert and roughly the memory they hold.</summary>
    private sealed class Reading
    {
        public List<object?[]> Rows { get; } = [];
        public List<DataSourceLoadProblem> Problems { get; } = [];
        public int ProblemCount { get; private set; }
        public bool Complete { get; set; } = true;
        public int Line { get; set; }
        private long bytes;

        public object?[] Start(int width)
        {
            var row = new object?[width];
            bytes += 24 + 8L * width;
            Rows.Add(row);
            return row;
        }

        public void Set(object?[] row, int i, object? value)
        {
            row[i] = value;
            bytes += value is string s ? 22 + 2L * s.Length : 24;
        }

        public void Problem(DataSourceLoadProperty property, string value, string message)
        {
            ProblemCount++;
            if (Problems.Count < MaxProblems)
                Problems.Add(new DataSourceLoadProblem(Line, property.Column, property.Name, value, message));
        }

        public ModelLoad Finish(DataSourceFileInfo file, ModelRead read, int? take, Stopwatch watch, CsvSettings? csv, XlsxSettings? xlsx, long extra = 0)
            => new(new DataSourceLoadInfo(file.Source, read.Model, read.Sheet, file.FileName, file.UploadedAt, false, take, Rows.Count, Complete,
                watch.ElapsedMilliseconds + extra, bytes, DateTime.UtcNow, csv, xlsx, read.Properties, ProblemCount, Problems), Rows);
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
