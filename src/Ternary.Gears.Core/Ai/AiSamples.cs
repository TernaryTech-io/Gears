using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Automation;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Ai;

/// <summary>
/// Sample data (AI-Studio-Plan step 5): records the AI writes for a model, kept in
/// <c>.gears/samples/{Model}.json</c> and committed with its turn, so the builder sees them and
/// Discard undoes them. A record is its values by property name, an optional <c>ref</c> other
/// samples link to, and a has-one relation by its name: the <c>ref</c> of a sample of its model,
/// or a dataset's value. They're loaded into Development at the next build (and again on asking),
/// replacing the samples loaded before and leaving other records alone. Development only.
/// </summary>
public static class AiSampleFiles
{
    /// <summary>Where they're kept.</summary>
    public const string Folder = ".gears/samples";

    /// <summary>The most records a model's samples hold.</summary>
    public const int MaxRecords = 200;

    /// <summary>A model's samples' file.</summary>
    public static string PathOf(string model) => $"{Folder}/{model}.json";

    /// <summary>A file's records (none when it isn't one).</summary>
    public static List<JsonObject> Records(JsonNode? file)
        => [.. (file?["records"] as JsonArray ?? []).OfType<JsonObject>()];

    /// <summary>The samples a set of files holds, by model.</summary>
    public static Dictionary<string, List<JsonObject>> Of(IEnumerable<KeyValuePair<string, JsonNode?>> files)
        => files.Where(f => f.Key.StartsWith(Folder + "/", StringComparison.Ordinal) && f.Key.EndsWith(".json", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f.Key), f => Records(f.Value), StringComparer.OrdinalIgnoreCase);

    /// <summary>A file of <paramref name="records"/>.</summary>
    public static JsonNode File(IEnumerable<JsonObject> records) => new JsonObject { ["records"] = new JsonArray([.. records.Select(r => (JsonNode)r.DeepClone())]) };

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>
    /// What's wrong with <paramref name="model"/>'s samples, against <paramref name="document"/>
    /// and the other models' samples (whose refs its relations name): a field it hasn't, a value its
    /// type doesn't take, a required value missing, a ref twice or one there isn't.
    /// </summary>
    public static List<string> Check(ModelDocument document, string model, IReadOnlyList<JsonObject> records, IReadOnlyDictionary<string, List<JsonObject>> all)
    {
        List<string> issues = [];
        var found = document.Models.FirstOrDefault(m => string.Equals(m.Name, model, StringComparison.OrdinalIgnoreCase));
        if (found is null)
            return [$"There's no model named {model}."];
        if (found.View || found.Source is { Length: > 0 } || found.Shape || found.FileType)
            return [$"{found.Name} {(found.FileType ? "is a file type: its records are files" : found.Shape ? "is a shape: it isn't stored" : "isn't the project's own: its records are its source's")}, so it takes no samples."];
        if (records.Count > MaxRecords)
            issues.Add($"{found.Name} has {records.Count} samples; at most {MaxRecords}.");
        var refs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];
            var at = $"{found.Name} sample {i + 1}";
            foreach (var (key, value) in record)
            {
                if (key == "ref")
                {
                    if (Text(value) is not { Length: > 0 } r)
                        issues.Add($"{at}: its ref must be text.");
                    else if (!refs.Add(r))
                        issues.Add($"{at}: the ref {r} is another sample's too.");
                    continue;
                }
                if (found.Relations.FirstOrDefault(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase)) is { } relation)
                {
                    issues.AddRange(CheckRelation(document, found, relation, value, all).Select(p => $"{at}: {p}"));
                    continue;
                }
                if (found.Properties.FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)) is not { } property)
                {
                    issues.Add(string.Equals(key, "Id", StringComparison.OrdinalIgnoreCase)
                        ? $"{at}: Gears gives each record its Id; use a ref to link to it."
                        : $"{at}: {found.Name} has no property or relation {key}.");
                    continue;
                }
                if (property.File)
                    issues.Add($"{at}: {property.Name} is a file; samples leave files out.");
                else if (ValueProblem(property, value) is { } problem)
                    issues.Add($"{at}: {property.Name} {problem}");
            }
            foreach (var required in found.Properties.Where(p => p.Required && !p.File && p.Default is null))
                if (!record.Any(f => string.Equals(f.Key, required.Name, StringComparison.OrdinalIgnoreCase) && f.Value is not null))
                    issues.Add($"{at}: {required.Name} is required.");
        }
        return issues;
    }

    private static IEnumerable<string> CheckRelation(ModelDocument document, RecordModel model, RelationModel relation, JsonNode? value, IReadOnlyDictionary<string, List<JsonObject>> all)
    {
        if (value is null)
            yield break;
        if (relation.Kind != RelationKind.HasOne)
        {
            yield return $"{relation.Name} is a has many: set it from the other side (each {relation.Target}'s {relation.InverseProperty ?? model.Name}).";
            yield break;
        }
        var text = Text(value) ?? (value is JsonValue v ? v.ToJsonString() : null);
        if (text is null)
        {
            yield return $"{relation.Name} takes a {relation.Target} sample's ref, as text.";
            yield break;
        }
        if (document.Datasets.FirstOrDefault(d => d.Name == relation.Target) is { } dataset)
        {
            if (!dataset.Values.Any(x => x.Value == text))
                yield return $"{relation.Name} must be one of {dataset.Name}'s values: {string.Join(", ", dataset.Values.Select(x => x.Value))}.";
            yield break;
        }
        if (!all.TryGetValue(relation.Target, out var targets) || !targets.Any(t => Text(t["ref"]) == text))
            yield return $"{relation.Name} names {text}, which no {relation.Target} sample has as its ref. Save {relation.Target}'s samples first, each with a ref.";
    }

    /// <summary>Why <paramref name="value"/> doesn't fit <paramref name="property"/>; null when it does.</summary>
    internal static string? ValueProblem(PropertyModel property, JsonNode? value)
    {
        if (value is null)
            return property.Required ? "is required, so it can't be null." : null;
        if (property.Array)
            return value is JsonArray list ? list.Select(item => One(property, item)).FirstOrDefault(p => p is not null) : "is a list: give its values in [ ].";
        return One(property, value);
    }

    private static string? One(PropertyModel property, JsonNode? value)
    {
        if (value is not JsonValue v)
            return "takes one value, not a list or an object.";
        var kind = v.GetValueKind();
        var text = kind == JsonValueKind.String ? v.GetValue<string>() : null;
        switch (property.Type)
        {
            case PropertyType.String:
                if (text is null)
                    return "is text: put it in quotes.";
                if (property.MaxLength is { } max && text.Length > max)
                    return $"is at most {max} characters.";
                return null;
            case PropertyType.Int or PropertyType.Long:
                return kind == JsonValueKind.Number && v.TryGetValue<long>(out _) ? null : "is a whole number.";
            case PropertyType.Decimal or PropertyType.Double:
                return kind == JsonValueKind.Number ? null : "is a number.";
            case PropertyType.Bool:
                return kind is JsonValueKind.True or JsonValueKind.False ? null : "is true or false.";
            case PropertyType.Date:
                return text is not null && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "is a date: YYYY-MM-DD.";
            case PropertyType.DateTime:
                return text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _) ? null : "is a moment: YYYY-MM-DDTHH:mm:ssZ.";
            case PropertyType.Time:
                return text is not null && TimeOnly.TryParseExact(text, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "is a time of day: HH:mm.";
            case PropertyType.Guid:
                return text is not null && Guid.TryParse(text, out _) ? null : "is a GUID.";
            default:
                return null;
        }
    }
}

/// <summary>What loading the samples did.</summary>
/// <param name="Loaded">Records added, by model.</param>
/// <param name="Replaced">The samples loaded before, updated in place or taken out.</param>
/// <param name="Kept">Samples loaded before that other records use, so they couldn't be taken out: left in, no longer samples, by model.</param>
/// <param name="Skipped">Nothing to do: the samples are as they were last loaded.</param>
public sealed record AiSampleLoad(IReadOnlyDictionary<string, int> Loaded, int Replaced, IReadOnlyDictionary<string, int> Kept, bool Skipped);

/// <summary>A model's samples: how many.</summary>
public sealed record AiSampleModel(string Model, int Records);

/// <summary>A project's samples, when they were last loaded into Development and how many records, and whether that load is of these.</summary>
public sealed record AiSampleState(IReadOnlyList<AiSampleModel> Models, DateTime? LoadedAt, int LoadedRecords, bool Current);

/// <summary>
/// Loads a project's samples into an environment's database (Development): at a build that
/// updates it (when they changed since they were last loaded), or on asking. The samples loaded
/// before are taken out first, by the keys Gears kept of them, so other records stay. A record's
/// has-one relations are set to the keys of the samples their refs name, or of the dataset values
/// they name.
/// </summary>
public sealed class AiSamples(ProjectWorkspace workspace, ModelLibraries libraries, EnvironmentService environments,
    IDataSourceProvider<IGearsRecord, Key> db, ILoggerFactory loggers) : IDevelopmentBuilt
{
    /// <summary>After a build that updated Development: loads the samples if they changed.</summary>
    public async Task BuiltAsync(GearsProject project, string commit, BuildContext context)
    {
        var load = await LoadAsync(project, EnvironmentSlug.Development, commit, force: false, context.Token);
        if (!load.Skipped && (load.Loaded.Count > 0 || load.Replaced > 0 || load.Kept.Count > 0))
            context.Log($"Loaded the sample data: {Describe(load)}.");
    }

    /// <summary>What a load did, in words.</summary>
    public static string Describe(AiSampleLoad load)
        => (load.Loaded.Count == 0 ? $"took out {load.Replaced} sample records"
                : string.Join(", ", load.Loaded.Select(l => $"{l.Value} {l.Key}")) + (load.Replaced > 0 ? $", in place of {load.Replaced} loaded before" : ""))
            + (load.Kept.Count > 0 ? $"; kept {string.Join(", ", load.Kept.Select(k => $"{k.Value} {k.Key}"))} loaded before, which other records use: they're no longer samples" : "");

    private async Task<Dictionary<string, List<JsonObject>>> ReadAsync(GearsProject project, string commit, CancellationToken token)
    {
        Dictionary<string, JsonNode?> files = new(StringComparer.Ordinal);
        foreach (var path in await workspace.PathsAtAsync(project, commit, ".gears", token))
            if (path.StartsWith(AiSampleFiles.Folder + "/", StringComparison.Ordinal) && await workspace.ReadBytesAtAsync(project, commit, path, token) is { } bytes)
                files[path] = JsonNode.Parse(Encoding.UTF8.GetString(bytes));
        return AiSampleFiles.Of(files);
    }

    private static string Hash(Dictionary<string, List<JsonObject>> samples)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", samples.OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => s.Key + "=" + new JsonArray([.. s.Value.Select(r => (JsonNode)r.DeepClone())]).ToJsonString())))));

    /// <summary>The project's samples at Development's head, and whether they're loaded as they are.</summary>
    public async Task<AiSampleState> StateAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new([], null, 0, true);
        var samples = await ReadAsync(project, await workspace.HeadAsync(project, token), token);
        var last = Loads(project, EnvironmentSlug.Development).FirstOrDefault();
        return new([.. samples.Select(s => new AiSampleModel(s.Key, s.Value.Count)).OrderBy(s => s.Model, StringComparer.Ordinal)], last?.At, last?.Records ?? 0,
            last?.Hash == Hash(samples) || (samples.Count == 0 && last is null));
    }

    private List<GearsAiSampleLoad> Loads(GearsProject project, EnvironmentSlug environment)
        => [.. db.Find<GearsAiSampleLoad>(q => q.Where(l => l.ProjectId == project.Id && l.Environment == environment.Value).ToList()).OrderByDescending(l => l.At)];

    /// <summary>
    /// Loads the samples at <paramref name="commit"/> into <paramref name="environment"/>'s
    /// database, in place of those loaded before; unless <paramref name="force"/>, only when they
    /// changed since. Its models are compiled as they are at the commit.
    /// </summary>
    /// <exception cref="GearsException">The environment has no database, or a sample doesn't fit its model.</exception>
    public async Task<AiSampleLoad> LoadAsync(GearsProject project, EnvironmentSlug environment, string commit, bool force, CancellationToken token = default)
    {
        var samples = await ReadAsync(project, commit, token);
        var hash = Hash(samples);
        var last = Loads(project, environment);
        List<GearsAiSample> tracked = [.. db.Find<GearsAiSample>(q => q.Where(s => s.ProjectId == project.Id && s.Environment == environment.Value).ToList())];
        if (!force && (last.FirstOrDefault()?.Hash == hash || (samples.Count == 0 && tracked.Count == 0)))
            return new(new Dictionary<string, int>(), 0, new Dictionary<string, int>(), true);

        var spec = await workspace.ReadSpecAtAsync(project, commit, token);
        var document = ExternalDataSources.Split(Datasets.Split(ModelMapper.Read(spec, commit), await workspace.ReadDatasetsAtAsync(project, commit, token)),
            await workspace.ReadDataSourcesAtAsync(project, commit, token));
        if (samples.SelectMany(s => AiSampleFiles.Check(document, s.Key, s.Value, samples)).FirstOrDefault() is { } wrong)
            throw new GearsException(GearsError.Validation, $"The sample data doesn't fit the model: {wrong}");

        var compiled = await libraries.GetAtAsync(project, environment, commit, token);
        var connection = environments.ConnectionString(project, environment)
            ?? throw new GearsException(GearsError.Conflict, $"{environments.Info(project, environment).Name} has no database yet.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TernaryData:DataSources:Database:Provider"] = project.Provider.ToString(),
            ["TernaryData:DataSources:Database:ConnectionString"] = connection
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton(loggers);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IConfiguration>(configuration);
        compiled.RegisterProjectDatabase(services, configuration);
        await using var provider = services.BuildServiceProvider();
        var models = new GearsModels(provider, compiled.Categories, []);

        // The ones others point at first; the models loaded before too, so those left over go in the right order.
        var order = Order(document, samples.Keys.Concat(tracked.Select(t => t.Model)).Distinct(StringComparer.OrdinalIgnoreCase));
        var before = tracked.GroupBy(t => t.Model, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        List<GearsAiSample> stale = [];
        Dictionary<(string Model, string Ref), Key> keys = [];
        Dictionary<string, int> loaded = new(StringComparer.Ordinal);
        var replaced = 0;
        foreach (var name in order)
        {
            var old = before.GetValueOrDefault(name) ?? [];
            if (!samples.TryGetValue(name, out var records))
            {
                stale.AddRange(old);
                continue;
            }
            var definition = document.Models.First(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            var model = models.Get(definition.Name);
            // A sample loaded before is updated in place, by its ref (or, without one, its place among those
            // without), so records the builder made that point at it keep it: only those left over go.
            var byRef = old.Where(o => o.Ref is not null).GroupBy(o => o.Ref!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var unnamed = new Queue<GearsAiSample>(old.Where(o => o.Ref is null || !ReferenceEquals(byRef[o.Ref], o)));
            List<(string? Ref, IRecord Record)> made = [];
            List<(string? Ref, IRecord Record)> again = [];
            foreach (var record in records)
            {
                var values = new JsonObject();
                List<(string Key, Key Id)> links = [];
                foreach (var (field, value) in record)
                {
                    if (field == "ref")
                        continue;
                    if (definition.Relations.FirstOrDefault(r => string.Equals(r.Name, field, StringComparison.OrdinalIgnoreCase)) is { } relation)
                    {
                        if (value is null || ModelMapper.ForeignKeyOf(relation) is not { } key)
                            continue;
                        var text = value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
                        if (document.Datasets.Any(d => d.Name == relation.Target))
                            links.Add((key, DatasetKey(models, relation.Target, text)));
                        // A sample of its own model (an employee's manager) isn't in yet: it's left empty.
                        else if (keys.TryGetValue((relation.Target, text), out var target))
                            links.Add((key, target));
                        continue;
                    }
                    var property = definition.Properties.First(p => string.Equals(p.Name, field, StringComparison.OrdinalIgnoreCase));
                    values[property.Name] = property.Type == PropertyType.Time && value is JsonValue t && t.TryGetValue<string>(out var time) && time.Length == 5
                        ? time + ":00" : value?.DeepClone();
                }
                var instance = models.New(model, values);
                foreach (var (key, id) in links)
                    model.Property(key)?.Info.SetValue(instance, id);
                var reference = record["ref"] is JsonValue r && r.TryGetValue<string>(out var named) ? named : null;

                GearsAiSample? was = reference is not null ? (byRef.Remove(reference, out var found) ? found : null) : unnamed.TryDequeue(out var first) ? first : null;
                if (was is not null && Key.TryParse(was.RecordId, out var wasId) && models.Fetch(model, wasId) is { } existing)
                {
                    // Its values become the sample's; its key, version and the records pointing at it stay.
                    foreach (var property in model.Properties.Where(p => p.Name != nameof(IRecord.Id) && !GearsModels.IsRelation(p.Type)))
                        property.Info.SetValue(existing, property.Info.GetValue(instance));
                    if (was.Ref != reference)
                    {
                        was.Ref = reference;
                        db.Update(was);
                    }
                    again.Add((reference, existing));
                    continue;
                }
                // Taken out since it was loaded: it's loaded afresh.
                if (was is not null)
                    db.Delete(was);
                made.Add((reference, (IRecord)instance));
            }
            stale.AddRange(byRef.Values);
            stale.AddRange(unnamed);

            if (again.Count > 0)
                models.Update(model, again.Select(a => a.Record));
            replaced += again.Count;
            foreach (var (reference, record) in again)
                if (reference is not null)
                    keys[(definition.Name, reference)] = record.Id;
            var inserted = models.Insert(model, made.Select(m => m.Record));
            for (var i = 0; i < inserted.Count; i++)
            {
                if (made[i].Ref is { } reference)
                    keys[(definition.Name, reference)] = inserted[i].Id;
                db.Insert(new GearsAiSample { ProjectId = project.Id, Environment = environment.Value, Model = definition.Name, Ref = made[i].Ref, RecordId = inserted[i].Id.ToString() });
            }
            loaded[definition.Name] = again.Count + inserted.Count;
        }

        // The samples loaded before and left over go, those pointing at others first. One another record
        // still uses (one the builder made) stays, as theirs: it's no longer a sample.
        var pending = stale.OrderByDescending(s => order.FindIndex(o => string.Equals(o, s.Model, StringComparison.OrdinalIgnoreCase))).ToList();
        Exception? refused = null;
        for (var progress = true; progress && pending.Count > 0;)
        {
            progress = false;
            foreach (var sample in pending.ToList())
            {
                try
                {
                    if (models.Find(sample.Model) is { } model && Key.TryParse(sample.RecordId, out var id) && models.Delete(model, id))
                        replaced++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    refused = e;
                    continue;
                }
                db.Delete(sample);
                pending.Remove(sample);
                progress = true;
            }
        }
        Dictionary<string, int> kept = new(StringComparer.Ordinal);
        foreach (var sample in pending)
        {
            db.Delete(sample);
            kept[sample.Model] = kept.GetValueOrDefault(sample.Model) + 1;
        }
        if (pending.Count > 0)
            loggers.CreateLogger<AiSamples>().LogInformation(refused, "Kept {Count} sample records in {Environment} of {Project} that couldn't be taken out: other records use them.",
                pending.Count, environment.Value, project.Slug);

        foreach (var old in last)
            db.Delete(old);
        db.Insert(new GearsAiSampleLoad { ProjectId = project.Id, Environment = environment.Value, Hash = hash, At = DateTime.UtcNow, Records = loaded.Values.Sum(), Commit = commit });
        return new(loaded, replaced, kept, false);
    }

    /// <summary>A dataset value's record's key.</summary>
    private static Key DatasetKey(GearsModels models, string dataset, string value)
        => models.FindBy(models.Get(dataset), Datasets.ValueProperty, value).FirstOrDefault()?.Id
            ?? throw new GearsException(GearsError.Validation, $"{dataset} has no value {value} in the database yet: build, then load the samples again.");

    /// <summary>The sampled models in the order to load them: those a has-one points at before it.</summary>
    internal static List<string> Order(ModelDocument document, IEnumerable<string> sampled)
    {
        var names = sampled.Select(s => document.Models.FirstOrDefault(m => string.Equals(m.Name, s, StringComparison.OrdinalIgnoreCase))?.Name ?? s).ToList();
        List<string> order = [];
        HashSet<string> visiting = [];
        void Visit(string name)
        {
            if (order.Contains(name) || !visiting.Add(name))
                return;
            foreach (var target in document.Models.FirstOrDefault(m => m.Name == name)?.Relations.Where(r => r.Kind == RelationKind.HasOne).Select(r => r.Target) ?? [])
                if (names.Contains(target))
                    Visit(target);
            order.Add(name);
        }
        foreach (var name in names.Order(StringComparer.Ordinal))
            Visit(name);
        return order;
    }
}
