using System.Collections.Concurrent;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.ApiBuilder;

/// <summary>What a User Group may do with a model's records.</summary>
public sealed class ModelGrant
{
    /// <summary>Add records.</summary>
    public bool Create { get; set; }

    /// <summary>Read records (fetch, list, query, related; pages' data).</summary>
    public bool Read { get; set; }

    /// <summary>Change records.</summary>
    public bool Update { get; set; }

    /// <summary>Delete records.</summary>
    public bool Delete { get; set; }

    /// <summary>Whether it grants <paramref name="operation"/> (a single one).</summary>
    public bool Allows(ApiOperation operation) => operation switch
    {
        ApiOperation.Create => Create,
        ApiOperation.Read => Read,
        ApiOperation.Update => Update,
        ApiOperation.Delete => Delete,
        _ => true
    };

    /// <summary>Whether it grants anything.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Any => Create || Read || Update || Delete;
}

/// <summary>
/// <c>.gears/model-access.json</c>: the models limited to User Groups, by model name, then group
/// name, with what each group may do.
/// </summary>
public sealed class ModelAccessFile
{
    /// <summary>The grants by model name, then group name.</summary>
    public SortedDictionary<string, SortedDictionary<string, ModelGrant>> Models { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Model access per User Group (File-Storage-Plan S6a step 4; decided 2026-11-24): a model with no
/// grants works by roles alone. One with grants is narrowed for anyone below Builder: they need a
/// group granting each operation, and their role must still allow it (a Viewer never writes).
/// Builders and up, and service keys, aren't limited. Groups match by name, case aside, in each
/// environment by its own groups, so the file promotes as it is.
/// </summary>
public static class ModelAccess
{
    /// <summary>The file, beside the API Builder's.</summary>
    public const string Path = ".gears/model-access.json";

    /// <summary>The file's grants; none when it's missing.</summary>
    /// <exception cref="GearsException">It isn't valid JSON (<see cref="GearsError.Validation"/>).</exception>
    public static ModelAccessFile Parse(string? json) => Clean(AppBuilderRules.Parse<ModelAccessFile>(json, Path));

    /// <summary>The file in a working copy.</summary>
    public static ModelAccessFile Read(string root)
    {
        var file = System.IO.Path.Combine(root, Path);
        return Parse(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>The file in a working copy and a stamp of it, as <see cref="ApiSettings.ReadSaved"/>.</summary>
    public static (ModelAccessFile Access, string Stamp) ReadSaved(string root)
    {
        var info = new FileInfo(System.IO.Path.Combine(root, Path));
        return info.Exists ? (Parse(File.ReadAllText(info.FullName)), $"{info.LastWriteTimeUtc.Ticks}:{info.Length}") : (new(), "none");
    }

    /// <summary>Writes the file to a working copy; with no model limited, removes it.</summary>
    public static void Write(string root, ModelAccessFile access)
    {
        var file = System.IO.Path.Combine(root, Path);
        access = Clean(access);
        if (access.Models.Count == 0)
        {
            if (File.Exists(file))
                File.Delete(file);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AppBuilderRules.Serialize(access));
    }

    /// <summary>The grants without groups that grant nothing, or models left with no group.</summary>
    public static ModelAccessFile Clean(ModelAccessFile access)
    {
        var clean = new ModelAccessFile();
        foreach (var (model, groups) in access.Models)
        {
            var kept = new SortedDictionary<string, ModelGrant>(StringComparer.Ordinal);
            foreach (var (group, grant) in groups)
                if (grant is { Any: true })
                    kept[group] = grant;
            if (kept.Count > 0)
                clean.Models[model] = kept;
        }
        return clean;
    }

    /// <summary>What's wrong with the grants: models there aren't, and names that aren't groups' names.</summary>
    /// <param name="models">The models there are (the API Builder's list: models, datasets and External Data Sources' models).</param>
    public static List<string> Validate(ModelAccessFile access, IReadOnlyCollection<string> models)
    {
        List<string> issues = [];
        foreach (var (model, groups) in access.Models)
        {
            if (!models.Contains(model, StringComparer.Ordinal))
                issues.Add($"There's no model {model}.");
            foreach (var group in groups.Keys.Where(g => !GroupService.IsName(g)))
                issues.Add($"{model}'s group \"{group}\" isn't a group's name.");
        }
        return issues;
    }

    /// <summary>
    /// Whether someone may do <paramref name="operation"/> (one or more) with <paramref name="model"/>'s
    /// records, as far as groups go: their role is checked beside this. The model's name matches
    /// as routes do, case and '-' or '_' aside.
    /// </summary>
    /// <param name="role">Their role; <see langword="null"/> for a service key, which isn't limited.</param>
    /// <param name="groups">Their User Groups in the environment.</param>
    public static bool Allows(ModelAccessFile access, string model, ApiOperation operation, ProjectRole? role, IReadOnlyCollection<string> groups)
    {
        if (role is null or >= ProjectRole.Builder || GrantsOf(access, model) is not { Count: > 0 } grants)
            return true;
        var mine = grants.Where(g => groups.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => g.Value).ToList();
        return Enum.GetValues<ApiOperation>().Where(o => o != ApiOperation.None && operation.HasFlag(o)).All(o => mine.Any(g => g.Allows(o)));
    }

    /// <summary>The model's grants, by the name a route or a query gives.</summary>
    public static IReadOnlyDictionary<string, ModelGrant>? GrantsOf(ModelAccessFile access, string model)
    {
        var name = Normal(model);
        return access.Models.FirstOrDefault(m => Normal(m.Key) == name).Value;
    }

    /// <summary>Moves renamed models' grants to their new names, in a working copy (a model save). Returns whether the file changed.</summary>
    /// <param name="renames">Each renamed model's new name, and the name it had.</param>
    public static bool Rename(string root, IReadOnlyDictionary<string, string>? renames)
    {
        if (renames is null || renames.Count == 0)
            return false;
        var access = Read(root);
        var changed = false;
        foreach (var (name, was) in renames)
            if (access.Models.Remove(was, out var grants))
            {
                access.Models[name] = grants;
                changed = true;
            }
        if (changed)
            Write(root, access);
        return changed;
    }

    /// <summary>What a save did, for the commit message ("Order: Finance can Read, Update").</summary>
    public static List<string> Describe(ModelAccessFile before, ModelAccessFile after)
    {
        static string Ops(ModelGrant g) => string.Join(", ", new[] { (g.Create, "Create"), (g.Read, "Read"), (g.Update, "Update"), (g.Delete, "Delete") }.Where(o => o.Item1).Select(o => o.Item2));
        List<string> lines = [];
        foreach (var model in before.Models.Keys.Union(after.Models.Keys).Order(StringComparer.Ordinal))
        {
            var was = before.Models.GetValueOrDefault(model) ?? new(StringComparer.Ordinal);
            var now = after.Models.GetValueOrDefault(model) ?? new(StringComparer.Ordinal);
            if (now.Count == 0)
            {
                lines.Add($"{model}: open to every role again");
                continue;
            }
            foreach (var group in was.Keys.Union(now.Keys).Order(StringComparer.Ordinal))
            {
                var a = was.GetValueOrDefault(group);
                var b = now.GetValueOrDefault(group);
                if (b is null)
                    lines.Add($"{model}: {group} no longer has access");
                else if (a is null || Ops(a) != Ops(b))
                    lines.Add($"{model}: {group} can {Ops(b)}");
            }
        }
        return lines;
    }

    private static string Normal(string name)
    {
        var dot = name.LastIndexOf('.');
        return (dot >= 0 ? name[(dot + 1)..] : name).Replace("-", "").Replace("_", "").ToLowerInvariant();
    }
}

/// <summary>The models' group grants at a commit.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the project has a repository.</param>
/// <param name="Models">Every model there is (the API Builder's list), for the Model Builder to offer.</param>
public sealed record ModelAccessState(string? Commit, ModelAccessFile Access, IReadOnlyList<string> Models);

/// <summary>
/// <see cref="ModelAccess"/>'s storage and checks. Like the API Builder's file, a save commits to
/// Development without a build, and environments get it when promoted. Development follows the
/// latest save; another environment its applied commit.
/// </summary>
public sealed class ModelAccessService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, ModelService models,
    GroupService groups)
{
    private readonly ConcurrentDictionary<(Key Project, EnvironmentSlug Environment), (string Stamp, ModelAccessFile Access)> _read = new();

    /// <summary>The grants at the head of Development.</summary>
    public async Task<ModelAccessState> GetAsync(GearsProject project, CancellationToken token = default)
    {
        var names = Names((await models.ReadAsync(project, token)).Document);
        if (!workspace.Exists(project))
            return new ModelAccessState(null, new(), names);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return new ModelAccessState(await workspace.HeadAsync(project, token), ModelAccess.Read(workspace.Root(project)), names);
    }

    /// <summary>Saves the grants, all of them.</summary>
    /// <exception cref="GearsException">A model isn't the project's, or a group's name isn't one (<see cref="GearsError.Validation"/>).</exception>
    public async Task<ModelAccessState> SaveAsync(GearsProject project, GearsUser user, ModelAccessFile access, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var names = Names((await models.ReadAsync(project, token)).Document);
        var next = ModelAccess.Clean(access);
        if (ModelAccess.Validate(next, names) is { Count: > 0 } issues)
            throw new GearsException(GearsError.Validation, string.Join(" ", issues));
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var head = await workspace.HeadAsync(project, token);
            var lines = ModelAccess.Describe(ModelAccess.Read(root), next);
            if (lines.Count == 0)
                return new ModelAccessState(head, next, names);
            ModelAccess.Write(root, next);
            var title = lines.Count == 1 ? $"Model access: {lines[0]}" : "Save the models' access";
            var commit = await workspace.CommitAsync(project, user, lines.Count == 1 ? title : $"{title}\n\n{string.Join("\n", lines.Select(l => $"- {l}"))}", null, token);
            // Like the API Builder's file, it needs no build or database change.
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return new ModelAccessState(commit, next, names);
        }
    }

    /// <summary>The grants an environment has: Development's latest save, or another's applied commit (none before it's deployed).</summary>
    public async Task<ModelAccessFile> InAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        if (environment.IsDevelopment)
        {
            if (!workspace.Exists(project))
                return new();
            var root = workspace.Root(project);
            var stamp = new FileInfo(Path.Combine(root, ModelAccess.Path)) is { Exists: true } info ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "none";
            if (_read.TryGetValue((project.Id, environment), out var cached) && cached.Stamp == stamp)
                return cached.Access;
            var saved = ModelAccess.ReadSaved(root);
            _read[(project.Id, environment)] = (saved.Stamp, saved.Access);
            return saved.Access;
        }
        if (environments.Info(project, environment).AppliedCommit is not { } commit)
            return new();
        if (_read.TryGetValue((project.Id, environment), out var at) && at.Stamp == commit)
            return at.Access;
        var bytes = await workspace.ReadBytesAtAsync(project, commit, ModelAccess.Path, token);
        var access = ModelAccess.Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes));
        _read[(project.Id, environment)] = (commit, access);
        return access;
    }

    /// <summary>
    /// Refuses <paramref name="operation"/> on any of <paramref name="names"/> unless the caller's
    /// groups in the environment allow it (<see cref="ModelAccess.Allows"/>).
    /// </summary>
    /// <param name="role">The caller's role; <see langword="null"/> for a service key.</param>
    /// <param name="user">The Gears user whose groups count; <see langword="null"/> for none.</param>
    /// <exception cref="GearsException">They aren't allowed (<see cref="GearsError.Forbidden"/>).</exception>
    public async Task EnsureAsync(GearsProject project, EnvironmentSlug environment, IEnumerable<string> names, ApiOperation operation, ProjectRole? role, Key? user,
        CancellationToken token = default)
    {
        if (role is null or >= ProjectRole.Builder)
            return;
        var access = await InAsync(project, environment, token);
        if (access.Models.Count == 0)
            return;
        var mine = user is { } id ? groups.GroupsOf(project.Id, environment, id) : [];
        foreach (var name in names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal))
            if (!ModelAccess.Allows(access, name, operation, role, mine))
            {
                var what = string.Join(" or ", Enum.GetValues<ApiOperation>().Where(o => o != ApiOperation.None && operation.HasFlag(o)));
                throw new GearsException(GearsError.Forbidden, $"Your groups don't allow {what} on {name} in {environment}.");
            }
    }

    private static List<string> Names(ModelDocument document) => [.. ApiSettings.Endpoints(document, new()).Select(e => e.Model)];
}
