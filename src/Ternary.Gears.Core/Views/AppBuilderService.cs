using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Views;

/// <summary>The App Builder's settings at a commit.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the project has a repository.</param>
/// <param name="Logo">The logo's file name in <c>.gears/assets</c> (<c>logo.png</c>), if there is one.</param>
public sealed record AppBuilderState(string? Commit, AppApplication Application, AppTheme Theme, AppNavigation Navigation, string? Logo);

/// <summary>
/// The App Builder's storage beside the pages: whether the project has an Application
/// (<c>.gears/application.json</c>), its theme (<c>.gears/theme.json</c>) and logo
/// (<c>.gears/assets/logo.*</c>), and its menu (<c>.gears/navigation.json</c>). Like views, each
/// save commits to Development without a build, and environments get them when promoted.
/// </summary>
public sealed class AppBuilderService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses)
{
    private static readonly string[] LogoExtensions = ["png", "jpg", "webp"];

    /// <summary>The settings at the head of Development; the defaults before the first model save.</summary>
    public async Task<AppBuilderState> GetAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new AppBuilderState(null, new(), new(), new(), null);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return Read(await workspace.HeadAsync(project, token), workspace.Root(project));
    }

    /// <summary>The settings at <paramref name="commit"/>, for an environment's Application.</summary>
    public async Task<AppBuilderState> GetAtAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var files = await workspace.ReadFilesAtAsync(project, commit, ".gears", token);
        string? Text(string path) => files.FirstOrDefault(f => f.Path == path).Text;
        var logo = files.Select(f => f.Path).FirstOrDefault(p => p.StartsWith(AppBuilderRules.AssetsFolder + "/logo.", StringComparison.Ordinal));
        return new AppBuilderState(commit,
            AppBuilderRules.Parse<AppApplication>(Text(AppBuilderRules.ApplicationPath), AppBuilderRules.ApplicationPath),
            AppBuilderRules.Parse<AppTheme>(Text(AppBuilderRules.ThemePath), AppBuilderRules.ThemePath),
            AppBuilderRules.Parse<AppNavigation>(Text(AppBuilderRules.NavigationPath), AppBuilderRules.NavigationPath),
            logo is null ? null : Path.GetFileName(logo));
    }

    /// <summary>The menu an environment's Application has: Development's head, or another's applied commit (none before its first).</summary>
    public async Task<AppNavigation> NavigationAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        if (environment.IsDevelopment)
            return (await GetAsync(project, token)).Navigation;
        return environments.Info(project, environment).AppliedCommit is { } commit ? (await GetAtAsync(project, commit, token)).Navigation : new();
    }

    /// <summary>Turns the Application on or off.</summary>
    public Task<AppBuilderState> SetApplicationAsync(GearsProject project, GearsUser user, bool hasApplication, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var application = AppBuilderRules.ReadApplication(root);
            application.HasApplication = hasApplication;
            Write(root, AppBuilderRules.ApplicationPath, application);
            return hasApplication ? "Turn the Application on" : "Turn the Application off";
        }, token);

    /// <summary>Turns pages' scripts on or off, and sets how long one may run (1 to 30 seconds).</summary>
    /// <exception cref="GearsException">The time limit isn't one (<see cref="GearsError.Validation"/>).</exception>
    public Task<AppBuilderState> SetScriptsAsync(GearsProject project, GearsUser user, bool on, int seconds, CancellationToken token = default)
    {
        if (seconds is < 1 or > AppBuilderRules.MaxScriptSeconds)
            throw new GearsException(GearsError.Validation, $"A script's time limit is 1 to {AppBuilderRules.MaxScriptSeconds} seconds.");
        return ChangeAsync(project, user, root =>
        {
            var application = AppBuilderRules.ReadApplication(root);
            application.Scripts = on ? null : false;
            application.ScriptSeconds = seconds == AppBuilderRules.DefaultScriptSeconds ? null : seconds;
            Write(root, AppBuilderRules.ApplicationPath, application);
            return on ? $"Let pages run scripts (for {seconds} seconds at most)" : "Turn pages' scripts off";
        }, token);
    }

    /// <summary>
    /// Turns "Make forms for models" on or off. Turning it on makes the forms for the models that
    /// have none yet, once.
    /// </summary>
    public Task<AppBuilderState> SetMakeFormsAsync(GearsProject project, GearsUser user, bool on, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var application = AppBuilderRules.ReadApplication(root);
            application.MakeForms = on;
            Write(root, AppBuilderRules.ApplicationPath, application);
            if (!on)
                return "Stop making forms for models";
            var models = Pages.ModelForms.ModelsOf(workspace, project);
            var made = Pages.ModelForms.Sync(root, models, [.. models.Select(m => m.Name)]);
            return made.Count == 0 ? "Make forms for models" : $"Make forms for models\n\n{string.Join("\n", made.Select(m => $"- {m}"))}";
        }, token);

    /// <summary>Sets the sites a page's iframes may show (<see langword="null"/>: any), checked against the pages there are.</summary>
    /// <exception cref="GearsException">A domain isn't one, or a page has an iframe of another site (<see cref="GearsError.Validation"/>).</exception>
    public Task<AppBuilderState> SaveFrameDomainsAsync(GearsProject project, GearsUser user, IReadOnlyCollection<string>? domains, CancellationToken token = default)
    {
        List<string>? list = domains is null ? null : [.. domains.Select(d => d.Trim().ToLowerInvariant()).Where(d => d.Length > 0).Distinct()];
        if (list is not null && AppBuilderRules.ValidateFrameDomains(list) is { Count: > 0 } issues)
            throw new GearsException(GearsError.Validation, string.Join(" ", issues));
        return ChangeAsync(project, user, root =>
        {
            // The pages' iframes must keep to them.
            if (list is not null)
            {
                var wrong = Pages.PageService.ReadAll(root).SelectMany(p => Pages.PageRules.CheckFrameDomains(p, list)).ToList();
                if (wrong.Count > 0)
                    throw new GearsException(GearsError.Validation, string.Join(" ", wrong.Take(5).Select(i => $"{i.Page}: {i.Message}")));
            }
            var application = AppBuilderRules.ReadApplication(root);
            application.FrameDomains = list;
            Write(root, AppBuilderRules.ApplicationPath, application);
            return list is null ? "Let iframes show any site" : "Set the sites iframes may show";
        }, token);
    }

    /// <summary>Saves the theme.</summary>
    /// <exception cref="GearsException">A value isn't one the theme takes (<see cref="GearsError.Validation"/>).</exception>
    public Task<AppBuilderState> SaveThemeAsync(GearsProject project, GearsUser user, AppTheme theme, CancellationToken token = default)
    {
        if (AppBuilderRules.Validate(AppBuilderRules.Normalize(theme)) is { Count: > 0 } issues)
            throw new GearsException(GearsError.Validation, string.Join(" ", issues));
        return ChangeAsync(project, user, root =>
        {
            Write(root, AppBuilderRules.ThemePath, theme);
            return "Save the theme";
        }, token);
    }

    /// <summary>Saves the menu, checked against the pages there are.</summary>
    /// <exception cref="GearsException">It names a page there isn't, or nests too deep (<see cref="GearsError.Validation"/>).</exception>
    public Task<AppBuilderState> SaveNavigationAsync(GearsProject project, GearsUser user, AppNavigation navigation, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var pages = ReadPages(root);
            // The Files page turned off leaves the menu with it.
            if (navigation.Files is null)
                AppBuilderRules.RemovePage(navigation, AppBuilderRules.FilesPage);
            if (AppBuilderRules.Validate(navigation, pages) is { Count: > 0 } issues)
                throw new GearsException(GearsError.Validation, string.Join(" ", issues));
            Write(root, AppBuilderRules.NavigationPath, navigation);
            return "Save the menu";
        }, token);

    /// <summary>Saves the logo, replacing any other.</summary>
    /// <exception cref="GearsException">It isn't a square PNG, JPG or WebP image of the right size (<see cref="GearsError.Validation"/>).</exception>
    public Task<AppBuilderState> SaveLogoAsync(GearsProject project, GearsUser user, byte[] image, CancellationToken token = default)
    {
        var info = AppBuilderRules.CheckLogo(image);
        return ChangeAsync(project, user, root =>
        {
            DeleteLogo(root);
            var folder = Path.Combine(root, AppBuilderRules.AssetsFolder);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, $"logo.{info.Extension}"), image);
            return "Save the logo";
        }, token);
    }

    /// <summary>Removes the logo.</summary>
    public Task<AppBuilderState> RemoveLogoAsync(GearsProject project, GearsUser user, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            DeleteLogo(root);
            return "Remove the logo";
        }, token);

    /// <summary>The logo at the head of Development, or at <paramref name="commit"/>; <see langword="null"/> when there's none.</summary>
    public async Task<(byte[] Bytes, string ContentType)?> LogoAsync(GearsProject project, string? commit, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return null;
        if (commit is null)
        {
            var file = LogoFile(workspace.Root(project));
            return file is null ? null : (await File.ReadAllBytesAsync(file, token), AppBuilderRules.ContentTypeOf(Path.GetExtension(file)[1..]));
        }
        foreach (var extension in LogoExtensions)
            if (await workspace.ReadBytesAtAsync(project, commit, $"{AppBuilderRules.AssetsFolder}/logo.{extension}", token) is { } bytes)
                return (bytes, AppBuilderRules.ContentTypeOf(extension));
        return null;
    }

    /// <summary>
    /// Changes the files under the project lock: <paramref name="change"/> writes them and returns
    /// the commit message. The result is committed and, when Development was up to date, applied.
    /// </summary>
    private async Task<AppBuilderState> ChangeAsync(GearsProject project, GearsUser user, Func<string, string> change, CancellationToken token)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var before = await workspace.HeadAsync(project, token);
            var message = change(workspace.Root(project));
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Like pages, these need no build or database change, so Development stays applied if it was.
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return Read(commit, workspace.Root(project));
        }
    }

    private static AppBuilderState Read(string commit, string root)
    {
        string? Text(string path) => File.Exists(Path.Combine(root, path)) ? File.ReadAllText(Path.Combine(root, path)) : null;
        return new AppBuilderState(commit,
            AppBuilderRules.Parse<AppApplication>(Text(AppBuilderRules.ApplicationPath), AppBuilderRules.ApplicationPath),
            AppBuilderRules.Parse<AppTheme>(Text(AppBuilderRules.ThemePath), AppBuilderRules.ThemePath),
            AppBuilderRules.Parse<AppNavigation>(Text(AppBuilderRules.NavigationPath), AppBuilderRules.NavigationPath),
            LogoFile(root) is { } logo ? Path.GetFileName(logo) : null);
    }

    /// <summary>The Page Builder's page names in the working copy.</summary>
    private static List<string> ReadPages(string root) => [.. Pages.PageService.Names(root)];

    private static void Write<T>(string root, string path, T value)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AppBuilderRules.Serialize(value));
    }

    private static string? LogoFile(string root)
        => LogoExtensions.Select(e => Path.Combine(root, AppBuilderRules.AssetsFolder, $"logo.{e}")).FirstOrDefault(File.Exists);

    private static void DeleteLogo(string root)
    {
        if (LogoFile(root) is { } file)
            File.Delete(file);
    }

    /// <summary>Applies a page rename or delete to the working copy's menu (inside a page change, which commits it).</summary>
    internal static void UpdateMenu(string root, Action<AppNavigation> update)
    {
        var file = Path.Combine(root, AppBuilderRules.NavigationPath);
        if (!File.Exists(file))
            return;
        var navigation = AppBuilderRules.Parse<AppNavigation>(File.ReadAllText(file), AppBuilderRules.NavigationPath);
        update(navigation);
        File.WriteAllText(file, AppBuilderRules.Serialize(navigation));
    }
}
