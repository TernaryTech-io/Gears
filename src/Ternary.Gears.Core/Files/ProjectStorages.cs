using System.Text.Json.Nodes;
using Ternary.Gears.Hosting;
using Ternary.Gears.Connectors;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>A storage in an environment: as <c>.gears/storage.json</c> has it there, its kind as the environment knows it, and whether its location is set.</summary>
/// <param name="Storage">Its definition.</param>
/// <param name="Kind">Its kind; null when the environment doesn't know it (its connector isn't added or built).</param>
/// <param name="LocationSet">Whether the environment's Vault has its location (<see cref="StorageDefinitions.LocationSecret"/>).</param>
/// <param name="IndexPipeline">The pipeline in Development that scans it (its Index pipeline, or another with a Scan storage node for it); null when none does.</param>
public sealed record StorageView(StorageDefinition Storage, StorageKindInfo? Kind, bool LocationSet, string? IndexPipeline = null);

/// <summary>An environment's storages, at the commit they were read at.</summary>
/// <param name="Commit">The commit; null before the project has a repository, or when the environment has none applied.</param>
/// <param name="Storages">The storages, in the file's order.</param>
/// <param name="Kinds">Every storage kind the environment knows, for adding one.</param>
public sealed record StorageList(string? Commit, IReadOnlyList<StorageView> Storages, IReadOnlyList<StorageKindInfo> Kinds);

/// <summary>A storage's location in an environment.</summary>
/// <param name="Storage">The storage's name.</param>
/// <param name="Kind">The kind it's a location of.</param>
/// <param name="Settings">The kind's settings (a folder; a bucket and a prefix).</param>
/// <param name="Set">Whether it's set; when it isn't, <paramref name="Settings"/> are the kind's defaults.</param>
public sealed record StorageLocationView(string Storage, string Kind, JsonObject Settings, bool Set);

/// <summary>What making a managed storage's location did.</summary>
/// <param name="Created">Whether it was made: false when it was there already.</param>
/// <param name="Message">What to tell the Builder.</param>
public sealed record StorageCreateResult(bool Created, string Message);

/// <summary>
/// The project's storages for the Studio (File-Storage-Plan S3 step 1):
/// <list type="bullet">
/// <item>their definitions in <c>.gears/storage.json</c>, saved to Development as a commit without a
/// build (as the API Builder's settings are), and promoted with the rest;</item>
/// <item>each environment's location, one Vault secret per storage, checked against the kind's
/// settings;</item>
/// <item>Test, which opens the storage and lists its top; and Create, which makes a managed
/// storage's folder or bucket. Both run on the server for Gears' own, the shipped and the installed kinds (a
/// folder must be reachable from the server), and in the environment's running Worker for a
/// project's own.</item>
/// </list>
/// A storage's name and kind can't change once it's added: its files are recorded under its name.
/// </summary>
public sealed class ProjectStorages(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses,
    ProjectVault vault, ProjectConnectors connectors, AppHostManager hosts)
{
    /// <summary>The storages in an environment: at the head of Development, or at another's applied commit.</summary>
    public async Task<StorageList> ListAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token = default)
    {
        var (commit, file) = await FileAsync(project, slug, token);
        var kinds = connectors.StorageKinds(project, slug);
        var set = LocationsSet(project, slug);
        var scanned = IndexPipelines.All(workspace.Root(project));
        return new StorageList(commit, [.. file.Storages.Select(s => View(s, kinds, set, scanned))], kinds);
    }

    /// <summary>One storage in an environment.</summary>
    /// <exception cref="GearsException">There's no such storage there.</exception>
    public async Task<StorageView> GetAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token = default)
    {
        var (_, file) = await FileAsync(project, slug, token);
        var storage = StorageDefinitions.Find(file, name) ?? throw NoStorage(project, slug, name);
        return View(storage, connectors.StorageKinds(project, slug), LocationsSet(project, slug), IndexPipelines.All(workspace.Root(project)));
    }

    /// <summary>
    /// Adds a storage (<paramref name="adding"/>) or saves one, and commits it to Development. A
    /// save keeps the storage's name and kind, and its scan and rules when they aren't given.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who saves it.</param>
    /// <param name="storage">The storage.</param>
    /// <param name="adding">Whether it's added (its name mustn't be taken) rather than saved.</param>
    /// <param name="index">
    /// For a connected storage, its Index pipeline, written when no pipeline scans it yet: the
    /// schedule it's made with (<see cref="IndexPipelineOptions.Parse"/>: hourly, daily or manual),
    /// or <c>none</c> for none. Not given: an added one gets an hourly one, and a saved one nothing.
    /// </param>
    /// <param name="at">The time of day for a daily Index pipeline.</param>
    /// <param name="token">A token to cancel it.</param>
    /// <exception cref="GearsException">It has problems (<see cref="StorageDefinitions.Problems"/>), the name is taken, there's no such storage to save, or the schedule isn't one.</exception>
    public async Task<StorageView> SaveAsync(GearsProject project, GearsUser user, StorageDefinition storage, bool adding, CancellationToken token = default,
        string? index = null, string? at = null)
    {
        // The Index pipeline asked for: none when it's "none", the default when nothing's said.
        var indexOptions = index is null ? (adding ? new IndexPipelineOptions() : null) : IndexPipelineOptions.Parse(index, at);
        var kinds = connectors.StorageKinds(project, EnvironmentSlug.Development);
        var cleaned = Clean(storage, kinds);
        var kind = KindOf(cleaned.Kind, kinds);
        if (StorageDefinitions.Problems(cleaned, kind).FirstOrDefault() is { } problem)
            throw new GearsException(GearsError.Validation, problem);
        // Its scan filters must be readable (File-Storage-Plan S4).
        _ = StorageScanFilters.Read(cleaned.Scan);
        // Its folder rules name the project's file types (S6b step 6); an empty list clears them.
        if (cleaned.Rules is not null)
        {
            var fileTypes = File.Exists(Path.Combine(workspace.Root(project), Workspaces.ProjectWorkspace.SpecPath))
                ? Modeling.ModelMapper.Read(workspace.ReadSpec(project)).Models.Where(m => m.FileType).Select(m => m.Name).ToList()
                : [];
            if (FolderRules.Problems(cleaned, fileTypes).FirstOrDefault() is { } rule)
                throw new GearsException(GearsError.Validation, rule);
            cleaned.Rules = FolderRules.ToJson(FolderRules.Of(cleaned)) ?? [];
        }
        StorageDefinition saved = cleaned;
        await ChangeAsync(project, user, root =>
        {
            var file = StorageDefinitions.Read(root);
            var existing = StorageDefinitions.Find(file, cleaned.Name);
            if (adding && existing is not null)
                throw new GearsException(GearsError.Conflict, $"There's already a storage named {existing.Name}.");
            if (!adding && existing is null)
                throw new GearsException(GearsError.NotFound, $"There's no storage {cleaned.Name}.");
            if (existing is not null)
            {
                if (!string.Equals(existing.Kind, cleaned.Kind, StringComparison.OrdinalIgnoreCase))
                    throw new GearsException(GearsError.Validation, $"{existing.Name} is a {existing.Kind} storage: its kind can't change. Add a new storage instead.");
                cleaned.Name = existing.Name;
                cleaned.Scan ??= existing.Scan;
                cleaned.Rules ??= existing.Rules;
                if (cleaned.Rules is { Count: 0 })
                    cleaned.Rules = null;
                file.Storages[file.Storages.IndexOf(existing)] = cleaned;
            }
            else
                file.Storages.Add(cleaned);
            var lines = StorageDefinitions.Describe(existing, cleaned).ToList();
            // A connected storage is scanned (File-Storage-Plan S4): its Index pipeline comes with it, unless one scans it already.
            if (!cleaned.Managed && indexOptions is not null && IndexPipelines.Write(root, cleaned.Name, indexOptions))
                lines.Add($"{(existing is null ? "" : "add ")}its Index pipeline, {IndexPipelines.NameOf(cleaned.Name)}");
            if (lines.Count == 0)
                return null;
            StorageDefinitions.Write(root, file);
            saved = cleaned;
            return lines.Count == 1 ? $"Storage: {lines[0]}" : $"Storage: {(existing is null ? "add" : "save")} {cleaned.Name}\n\n{string.Join("\n", lines.Select(l => $"- {l}"))}";
        }, token);
        return View(saved, kinds, LocationsSet(project, EnvironmentSlug.Development), IndexPipelines.All(workspace.Root(project)));
    }

    /// <summary>
    /// Removes a storage from Development (other environments keep it until promoted). Its
    /// locations stay in each environment's Vault until they're deleted there.
    /// </summary>
    /// <exception cref="GearsException">There's no such storage.</exception>
    public Task DeleteAsync(GearsProject project, GearsUser user, string name, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var file = StorageDefinitions.Read(root);
            var existing = StorageDefinitions.Find(file, name) ?? throw new GearsException(GearsError.NotFound, $"There's no storage {name}.");
            file.Storages.Remove(existing);
            StorageDefinitions.Write(root, file);
            return $"Storage: remove {existing.Name}";
        }, token);

    /// <summary>A storage's location in an environment: its settings, or the kind's defaults when it isn't set.</summary>
    /// <exception cref="GearsException">There's no such storage there, or its kind isn't known there.</exception>
    public async Task<StorageLocationView> ReadLocationAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token = default)
    {
        var (storage, kind) = await KnownAsync(project, slug, name, token);
        if (Location(project, slug, storage) is { } location)
            return new StorageLocationView(storage.Name, storage.Kind, location, true);
        var defaults = new JsonObject();
        foreach (var field in kind.Settings.Where(f => f.Default is not null))
            defaults[field.Name] = field.Default!.DeepClone();
        return new StorageLocationView(storage.Name, storage.Kind, defaults, false);
    }

    /// <summary>Sets where a storage is in an environment: the kind's settings, checked, as its Vault secret.</summary>
    /// <exception cref="GearsException">There's no such storage there, or the settings don't fit its kind (<see cref="StorageDefinitions.CheckLocation"/>).</exception>
    public async Task<StorageLocationView> SaveLocationAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, string name, JsonObject settings,
        CancellationToken token = default)
    {
        var (storage, kind) = await KnownAsync(project, slug, name, token);
        var stored = StorageDefinitions.CheckLocation(kind, settings);
        vault.Set(project, user, slug, StorageDefinitions.LocationSecret(storage.Name), $"Where the {storage.Name} storage is in this environment.",
            StorageDefinitions.WriteLocation(storage.Kind, stored));
        return new StorageLocationView(storage.Name, storage.Kind, stored, true);
    }

    /// <summary>Tests a storage in an environment: opens it from its location and credential, and lists its top.</summary>
    /// <exception cref="GearsException">There's no such storage, its location isn't set, or (for a project's own kind) the Worker isn't running.</exception>
    public async Task<CredentialTestResult> TestAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token = default)
    {
        var (storage, location) = await ReadyAsync(project, slug, name, token);
        var registry = connectors.ServerRegistry(project, slug);
        if (registry.StorageKind(storage.Kind) is not null)
        {
            await using var services = connectors.Services(project, slug);
            return await registry.TestStorageAsync(storage.Kind, location, storage.Credential, services, token);
        }
        var result = await hosts.WorkerCommandAsync(project, slug, WorkerArgs(ConnectorCommands.TestStorage, storage, location), token);
        return new CredentialTestResult(result.GetProperty("succeeded").GetBoolean(), result.GetProperty("message").GetString() ?? "");
    }

    /// <summary>Makes a managed storage's location (its folder, its bucket) in an environment, when it isn't there.</summary>
    /// <exception cref="GearsException">The storage isn't managed, its kind can't make locations, its location isn't set, or making it failed.</exception>
    public async Task<StorageCreateResult> CreateAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token = default)
    {
        var (storage, location) = await ReadyAsync(project, slug, name, token);
        if (!storage.Managed)
            throw new GearsException(GearsError.Validation, $"{storage.Name} is connected: it's made and managed outside Gears.");
        var kind = KindOf(storage.Kind, connectors.StorageKinds(project, slug))!;
        if (!kind.Creatable)
            throw new GearsException(GearsError.Validation, $"{kind.Name} storages are made outside Gears.");
        bool created;
        try
        {
            var registry = connectors.ServerRegistry(project, slug);
            if (registry.StorageKind(storage.Kind) is not null)
            {
                await using var services = connectors.Services(project, slug);
                created = await registry.CreateLocationAsync(storage.Kind, location, storage.Credential, services, token);
            }
            else
                created = (await hosts.WorkerCommandAsync(project, slug, WorkerArgs(ConnectorCommands.CreateStorage, storage, location), token))
                    .GetProperty("created").GetBoolean();
        }
        catch (Exception e) when (e is not (GearsException or OperationCanceledException))
        {
            throw new GearsException(GearsError.Validation, $"{storage.Name} couldn't be made: {e.Message}");
        }
        return new StorageCreateResult(created, created ? $"{storage.Name} is made." : $"{storage.Name} was there already.");
    }

    /// <summary>A storage's definition and its location's settings, when the location is set and of its kind.</summary>
    private async Task<(StorageDefinition Storage, JsonObject Location)> ReadyAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token)
    {
        var (storage, _) = await KnownAsync(project, slug, name, token);
        var location = Location(project, slug, storage)
            ?? throw new GearsException(GearsError.Validation, $"Set where {storage.Name} is in {environments.Info(project, slug).Name} first.");
        return (storage, location);
    }

    /// <summary>A storage in an environment, and its kind as the environment knows it.</summary>
    private async Task<(StorageDefinition Storage, StorageKindInfo Kind)> KnownAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token)
    {
        var (_, file) = await FileAsync(project, slug, token);
        var storage = StorageDefinitions.Find(file, name) ?? throw NoStorage(project, slug, name);
        var kind = KindOf(storage.Kind, connectors.StorageKinds(project, slug))
            ?? throw new GearsException(GearsError.Validation, $"{storage.Name} is a {storage.Kind} storage, which this environment doesn't know: is its connector added and built?");
        return (storage, kind);
    }

    /// <summary>A storage's location settings in an environment; null when it isn't set.</summary>
    /// <exception cref="GearsException">The secret holds a location of another kind, or something that isn't a location.</exception>
    internal JsonObject? Location(GearsProject project, EnvironmentSlug slug, StorageDefinition storage)
    {
        var secret = StorageDefinitions.LocationSecret(storage.Name);
        if (!LocationsSet(project, slug).Contains(secret))
            return null;
        var value = vault.Reveal(project, slug, secret);
        if (string.IsNullOrEmpty(value))
            return null;
        var (kind, settings) = StorageDefinitions.ReadLocation(value)
            ?? throw new GearsException(GearsError.Validation, $"The vault's {secret} isn't a storage location: set where {storage.Name} is again.");
        if (!string.Equals(kind, storage.Kind, StringComparison.OrdinalIgnoreCase))
            throw new GearsException(GearsError.Validation, $"The vault's {secret} is a {kind} location, but {storage.Name} is a {storage.Kind} storage: set where it is again.");
        return settings;
    }

    private static List<string> WorkerArgs(string command, StorageDefinition storage, JsonObject location)
    {
        List<string> args = [command, storage.Kind, "--settings", location.ToJsonString()];
        if (storage.Credential is { Length: > 0 } credential)
            args.AddRange(["--credential", credential]);
        return args;
    }

    /// <summary>The names of the secrets in the environment's Vault with a value (case-insensitive).</summary>
    private HashSet<string> LocationsSet(GearsProject project, EnvironmentSlug slug)
        => new(vault.List(project, slug).Secrets.Where(s => s.HasValue).Select(s => s.Name), StringComparer.OrdinalIgnoreCase);

    private static StorageView View(StorageDefinition storage, IReadOnlyList<StorageKindInfo> kinds, HashSet<string> set, IReadOnlyDictionary<string, string> scanned)
        => new(storage, KindOf(storage.Kind, kinds), set.Contains(StorageDefinitions.LocationSecret(storage.Name)), scanned.GetValueOrDefault(storage.Name));

    private static StorageKindInfo? KindOf(string kind, IReadOnlyList<StorageKindInfo> kinds)
        => kinds.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>A storage as it's sent, trimmed: the kind as the environment spells it, and no credential for a kind that doesn't sign in.</summary>
    private static StorageDefinition Clean(StorageDefinition storage, IReadOnlyList<StorageKindInfo> kinds)
    {
        var kind = KindOf(storage.Kind?.Trim() ?? "", kinds);
        return new StorageDefinition
        {
            Name = storage.Name?.Trim() ?? "",
            Description = string.IsNullOrWhiteSpace(storage.Description) ? null : storage.Description.Trim(),
            Kind = kind?.Kind ?? storage.Kind?.Trim() ?? "",
            Managed = storage.Managed,
            ReadOnly = storage.ReadOnly,
            MaxUploadMb = storage.MaxUploadMb,
            Credential = kind is { Credentials: null } || string.IsNullOrWhiteSpace(storage.Credential) ? null : storage.Credential.Trim(),
            Scan = storage.Scan,
            Rules = storage.Rules
        };
    }

    private GearsException NoStorage(GearsProject project, EnvironmentSlug slug, string name)
        => new(GearsError.NotFound, $"There's no storage {name}{(slug.IsDevelopment ? "" : $" in {environments.Info(project, slug).Name}")}.");

    /// <summary>The storage file in an environment: Development's working copy, or another's applied commit.</summary>
    internal async Task<(string? Commit, StorageFile File)> FileAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token)
    {
        if (!workspace.Exists(project))
            return (null, new StorageFile());
        if (!slug.IsDevelopment)
        {
            var commit = environments.Info(project, slug).AppliedCommit;
            var bytes = commit is null ? null : await workspace.ReadBytesAtAsync(project, commit, StorageDefinitions.Path, token);
            return (commit, StorageDefinitions.Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes)));
        }
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return (await workspace.HeadAsync(project, token), StorageDefinitions.Read(workspace.Root(project)));
    }

    /// <summary>
    /// Changes the file in Development's working copy and commits it (<paramref name="change"/>
    /// returns the message, or null for no change). Like the API Builder's settings, it needs no
    /// build, so Development stays applied if it was.
    /// </summary>
    private async Task ChangeAsync(GearsProject project, GearsUser user, Func<string, string?> change, CancellationToken token)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var head = await workspace.HeadAsync(project, token);
            if (change(workspace.Root(project)) is not { } message)
                return;
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
        }
    }
}
