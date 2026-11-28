using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Sharing;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Ai;

/// <summary>
/// What an AI turn changes (AI-Studio-Plan step 2, decision 1): the project as Development's head
/// has it, its model document and its <c>.gears</c> files, edited by the AI's tools, each change
/// checked as the Studio checks it before it's kept. When the turn ends it's committed as one
/// commit marked as AI (<see cref="AiDrafts.CommitAsync"/>), which Discard or rollback undoes;
/// nothing is built until the builder builds.
/// </summary>
public sealed class AiDraft
{
    private readonly string originalModel;
    private readonly Dictionary<string, string> originalFiles;
    private readonly List<(string Kind, string Name, string Verb)> changes = [];

    internal AiDraft(GearsProject project, ModelDocument model, SortedDictionary<string, JsonNode?> files)
    {
        Project = project;
        Model = model;
        Files = files;
        originalModel = Text(model);
        originalFiles = files.ToDictionary(f => f.Key, f => f.Value?.ToJsonString() ?? "null", StringComparer.Ordinal);
    }

    /// <summary>The project.</summary>
    public GearsProject Project { get; }

    /// <summary>The model document, as the turn has it.</summary>
    public ModelDocument Model { get; internal set; }

    /// <summary>The <c>.gears</c> files (but the model's), by path, as the turn has them.</summary>
    public SortedDictionary<string, JsonNode?> Files { get; }

    /// <summary>What the turn changed, in order: "Add the model Job", "Change the page Jobs".</summary>
    public IReadOnlyList<string> Changes => [.. changes.Select(c => c.Name.Length > 0 ? $"{c.Verb} the {c.Kind} {c.Name}" : $"{c.Verb} the {c.Kind}")];

    /// <summary>Whether there's anything to commit.</summary>
    public bool Changed => Text(Model) != originalModel || Files.Count != originalFiles.Count
        || Files.Any(f => !originalFiles.TryGetValue(f.Key, out var was) || was != (f.Value?.ToJsonString() ?? "null"));

    /// <summary>Whether the turn changed the model document.</summary>
    public bool ModelChanged => Text(Model) != originalModel;

    /// <summary>The model document as the turn found it.</summary>
    public ModelDocument OriginalModel() => JsonSerializer.Deserialize<ModelDocument>(originalModel, TextOptions)!;

    /// <summary>The files to write (new or changed) and to delete, against the head.</summary>
    internal (IReadOnlyList<string> Write, IReadOnlyList<string> Delete) FileChanges()
        => ([.. Files.Where(f => !originalFiles.TryGetValue(f.Key, out var was) || was != (f.Value?.ToJsonString() ?? "null")).Select(f => f.Key)],
            [.. originalFiles.Keys.Where(p => !Files.ContainsKey(p))]);

    /// <summary>
    /// Notes a change for the commit's message: a thing added then changed is still added; added
    /// then removed is nothing; a renamed thing is noted by its new name.
    /// </summary>
    internal void Note(string kind, string name, string verb)
    {
        var at = changes.FindIndex(c => c.Kind == kind && AiSpecs.Same(c.Name, name));
        if (at < 0)
        {
            changes.Add((kind, name, verb));
            return;
        }
        var before = changes[at].Verb;
        if (before == "Add" && verb == "Remove")
            changes.RemoveAt(at);
        else if (before != "Add")
            changes[at] = (kind, name, verb);
    }

    /// <summary>Notes a rename: what was noted under the old name follows it.</summary>
    internal void Renamed(string kind, string from, string to)
    {
        var at = changes.FindIndex(c => c.Kind == kind && AiSpecs.Same(c.Name, from));
        if (at >= 0)
            changes[at] = (kind, to, changes[at].Verb);
        else
            changes.Add((kind, to, $"Rename {from} to"));
    }

    // The forms made in this turn, by path, as they were made (an edit of one makes it the AI's).
    private readonly Dictionary<string, string> madeForms = new(StringComparer.Ordinal);

    /// <summary>
    /// The forms Gears makes for a new model ("&lt;Model&gt; form" and "&lt;Model&gt; details", with
    /// "Make forms for models" on), made as the turn adds models, so its pages can place them before
    /// it's committed (AI-Build-Quality-Plan step 2). They follow their model through the turn (a
    /// change, a rename, a removal); one the AI has edited is left as it is. Existing models' forms
    /// are the commit's to bring up to date, as for any model save.
    /// </summary>
    internal void SyncForms()
    {
        foreach (var (path, text) in madeForms.ToList())
            if (!Files.TryGetValue(path, out var now) || (now?.ToJsonString() ?? "") != text)
                madeForms.Remove(path);
            else
                Files.Remove(path);
        var made = madeForms.Keys.ToHashSet(StringComparer.Ordinal);
        madeForms.Clear();

        var application = Views.AppBuilderRules.Parse<Views.AppApplication>(
            Files.GetValueOrDefault(Views.AppBuilderRules.ApplicationPath)?.ToJsonString(), Views.AppBuilderRules.ApplicationPath);
        if (!Pages.ModelForms.Enabled(application))
            return;
        var datasets = Model.Datasets.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        var models = Model.Models.Where(m => m.Source is null && m.Name.Length > 0 && !datasets.Contains(m.Name)).ToList();
        var original = OriginalModel().Models.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var model in models.Where(m => !original.Contains(m.Name)))
            foreach (var kind in new[] { Pages.ModelForms.Form, Pages.ModelForms.Details })
            {
                var path = Pages.ModuleRules.PathOf(Pages.ModelForms.NameOf(model.Name, kind));
                if (Files.Keys.Any(k => string.Equals(k, path, StringComparison.OrdinalIgnoreCase)) && !made.Contains(path))
                    continue;
                var node = JsonNode.Parse(Pages.ModuleRules.Serialize(Pages.ModelForms.Make(model, kind, models)));
                Files[path] = node;
                madeForms[path] = node?.ToJsonString() ?? "";
            }
    }

    private static readonly JsonSerializerOptions TextOptions = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static string Text(ModelDocument model) => JsonSerializer.Serialize(model, TextOptions);
}

/// <summary>A turn's commit: its id (none when nothing changed), what it changed, and what stopped it.</summary>
public sealed record AiCommit(string? Commit, string? Message, IReadOnlyList<string> Changes, IReadOnlyList<string> Issues);

/// <summary>Opens a project as an AI turn's draft, and commits a draft as one commit.</summary>
public sealed class AiDrafts(ModelService models, ProjectExport exports, ProjectWorkspace workspace, BuildQueue queue, AiChecker checker)
{
    /// <summary>The prefix that marks a commit as the AI's.</summary>
    public const string Mark = "AI: ";

    /// <summary>The project as Development's head has it (an empty one when nothing's saved yet).</summary>
    public async Task<AiDraft> OpenAsync(GearsProject project, CancellationToken token = default)
    {
        var model = (await models.ReadAsync(project, token, shapes: true)).Document;
        var files = workspace.Exists(project) ? (await exports.ExportAsync(project, token)).Files : new SortedDictionary<string, JsonNode?>(StringComparer.Ordinal);
        return new AiDraft(project, model, files);
    }

    /// <summary>
    /// Commits <paramref name="draft"/> as one commit, its message marked as the AI's and naming
    /// what changed: the model saved without a build (destructive changes too: the builder sees
    /// them and builds), the changed files written and the removed ones deleted, under the
    /// project's lock. Checked once more first; what's wrong stops it, with nothing written.
    /// </summary>
    /// <exception cref="GearsException">The project changed since the draft was opened (<see cref="GearsError.Conflict"/>), or a build is running.</exception>
    public async Task<AiCommit> CommitAsync(AiDraft draft, GearsUser user, CancellationToken token = default)
    {
        if (!draft.Changed)
            return new(null, null, [], []);
        if (await checker.AllAsync(draft, token) is { Count: > 0 } issues)
            return new(null, null, draft.Changes, issues);
        var listed = draft.Changes.Count == 0 ? ["Change the project"] : draft.Changes;
        var message = Mark + Summary(listed);
        var (write, delete) = draft.FileChanges();
        Task WriteAsync(string root)
        {
            foreach (var path in write)
            {
                var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, draft.Files[path]?.ToJsonString(Indented) ?? "null");
            }
            foreach (var path in delete)
            {
                var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file))
                    File.Delete(file);
            }
            return Task.CompletedTask;
        }
        var saved = await models.SaveAsync(draft.Project, user, draft.Model, confirmed: true, message, token, build: false, WriteAsync);
        if (saved.Issues.Count > 0)
            return new(null, message, listed, [.. saved.Issues.Select(i => AiChecks.Describe(draft.Model, i))]);
        var run = await queue.WaitAsync(saved.Run!).WaitAsync(token);
        if (run.Status != BuildStatus.Succeeded)
            throw new GearsException(GearsError.Platform, $"The AI's changes couldn't be saved:\n{run.Log}");
        return new(run.Commit, message, listed, []);
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The changes, as a commit's title: the first few, then how many more.</summary>
    internal static string Summary(IReadOnlyList<string> changes)
    {
        var shown = changes.Take(3).ToList();
        var text = string.Join(", ", shown.Select((c, i) => i == 0 ? c : char.ToLowerInvariant(c[0]) + c[1..]));
        return changes.Count > 3 ? $"{text} and {changes.Count - 3} more" : text;
    }
}
