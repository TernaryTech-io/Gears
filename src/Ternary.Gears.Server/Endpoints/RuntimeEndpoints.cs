using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Data.Conversion.Extensions;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Hosting;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pages;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A relation as the runtime uses it: what it points to, and the key it's set through.</summary>
public sealed record RuntimeRelation(string Name, RelationKind Kind, string Target, string? InverseProperty, string? ForeignKey, string? InverseKey);

/// <summary>A model as the runtime renders it.</summary>
/// <param name="Name">The model's name.</param>
/// <param name="Route">Its records in the app: <c>api/{project}/{model}</c>, from the base interface it implements.</param>
/// <param name="Display">The property that names a record (in pickers and related columns); <c>Id</c> when none is text.</param>
/// <param name="Properties">Its properties.</param>
/// <param name="Relations">Its relations.</param>
/// <param name="Dataset">When it's a dataset: how properties use it.</param>
/// <param name="Keys">The keys its records hold (<see cref="ModelMapper.ForeignKeysOf"/>): its has-ones', and those other models' single-sided has-manys keep on it.</param>
public sealed record RuntimeModel(string Name, string Route, string Display, IReadOnlyList<PropertyModel> Properties, IReadOnlyList<RuntimeRelation> Relations,
    RuntimeDataset? Dataset = null, IReadOnlyList<RuntimeKey>? Keys = null);

/// <summary>A key a model's records hold, and the model (or dataset) it points to.</summary>
public sealed record RuntimeKey(string Name, string Target);

/// <summary>A dataset as the runtime uses it: whether properties hold several of its values, whether users can add values, and how they're sorted.</summary>
public sealed record RuntimeDataset(bool Multiple, bool AllowNew, DatasetSort Sort);

/// <summary>The app's built-in Files page, for someone who may open it (File-Storage-Plan S7 step 6).</summary>
/// <param name="Title">Its title.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Api">The app's routes it calls, under the app's address: <c>api/{interface}</c> (its <c>storage/…</c> and <c>files</c>).</param>
public sealed record RuntimeFiles(string Title, string Icon, string Api);

/// <summary>What the app runtime needs for an environment: its commit, the caller's role, the app, the models, the App Builder's settings and the pages.</summary>
/// <param name="Builder">The App Builder's settings at that commit: the theme, logo and menu.</param>
/// <param name="Pages">The Page Builder's pages at that commit.</param>
/// <param name="ResultLimit">The most rows a page's component reads at once (a table without pages, a CSV download).</param>
/// <param name="Footer">The footer at that commit (shown while the theme turns it on); <see langword="null"/> when none is built.</param>
/// <param name="Groups">The caller's User Groups in the environment, by name (<c>{{ user.groups }}</c>).</param>
/// <param name="Files">The built-in Files page, when the app has one and the caller may open it.</param>
/// <param name="Project">The project's name.</param>
/// <param name="Environments">The environments whose apps the caller can open, to switch between (AU11).</param>
/// <param name="Audience">How the caller, not on the project, opens the app (AU11); <see langword="null"/> for a member.</param>
public sealed record RuntimeDto(EnvironmentSlug Environment, string? Commit, ProjectRole Role, AppDto App,
    IReadOnlyList<RuntimeModel> Models, AppBuilderDto? Builder = null, IReadOnlyList<PageDocument>? Pages = null,
    int ResultLimit = EnvironmentService.DefaultResultLimit, IReadOnlyList<ModuleDocument>? Modules = null, PageDocument? Footer = null,
    IReadOnlyList<string>? Groups = null, RuntimeFiles? Files = null, string? Project = null, IReadOnlyList<RuntimeEnvironment>? Environments = null,
    AppAudience? Audience = null);

/// <summary>An environment whose app the caller can open.</summary>
public sealed record RuntimeEnvironment(EnvironmentSlug Slug, string Name);

internal static class RuntimeEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/environments/{kind}/runtime</c>: what the app runtime renders, at the
    /// environment's commit (Development's head), for anyone on the project, anyone given the app,
    /// and anyone signed in when a page is open to everyone (AU11): then only those pages.
    /// </summary>
    public static RouteGroupBuilder MapRuntimeEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();

        project.MapGet("/environments/{kind}/runtime", async (string id, string kind, ProjectService projects, AppBuilderService builder, PageService pages, ModuleService modules,
            AppHostManager hosts, ProjectWorkspace workspace, EnvironmentService environments, BuildQueue queue, GroupService groups, HttpContext context, CancellationToken token) =>
        {
            var environment = HostingEndpoints.Kind(kind);
            var access = projects.App(context, id, environment, signedIn: true);
            var user = context.CurrentUser();
            var app = AppDto.From(id, hosts.Info(access.Project, environment), hosts.IsWanted(access.Project, environment));
            var mine = groups.GroupsOf(access.Project.Id, environment, user.Id);
            // The environments to switch between: a member's every one, someone given apps theirs.
            IReadOnlyList<RuntimeEnvironment> switchable = access.App switch
            {
                null => [.. environments.List(access.Project).Select(e => new RuntimeEnvironment(e.Slug, e.Name))],
                AppAudience.Granted => [.. environments.List(access.Project).Where(e => projects.Granted(user.Id, access.Project.Id, e.Slug))
                    .Select(e => new RuntimeEnvironment(e.Slug, e.Name))],
                _ => [.. environments.List(access.Project).Where(e => e.Slug == environment).Select(e => new RuntimeEnvironment(e.Slug, e.Name))]
            };
            // Pages limited to groups aren't sent to anyone else (Builders and up see every page);
            // someone only signed in is sent only the pages open to everyone, and with none, nothing.
            IReadOnlyList<PageDocument> Open(IReadOnlyList<PageDocument> all, AppBuilderState state)
            {
                var open = all.Where(p => AppBuilderRules.CanOpen(state.Navigation, p.Name, access.Role, mine, access.App)).ToList();
                return access.App == AppAudience.SignedIn && open.Count == 0 ? throw new GearsException(GearsError.NotFound, "No such project.") : open;
            }
            // So are modules placed only on such pages.
            // The Files page, when it's on and theirs to open.
            RuntimeFiles? Files(AppBuilderState state, ModelDocument model)
                => state.Navigation.Files is { } files && AppBuilderRules.CanOpen(state.Navigation, AppBuilderRules.FilesPage, access.Role, mine, access.App)
                    ? new RuntimeFiles(files.Title ?? AppBuilderRules.FilesTitle, files.Icon ?? AppBuilderRules.FilesIcon,
                        $"api/{ApiRoutes.Segment(model.Interface ?? "I")}")
                    : null;
            IReadOnlyList<ModuleDocument> Usable(IReadOnlyList<ModuleDocument> all, IReadOnlyList<PageDocument> placing, AppBuilderState state)
                => [.. all.Where(m => AppBuilderRules.CanUseModule(state.Navigation, placing, m.Name, access.Role, mine, access.App))];
            RuntimeDto Empty() => access.App == AppAudience.SignedIn ? throw new GearsException(GearsError.NotFound, "No such project.")
                : new RuntimeDto(environment, null, access.Role, app, [], Groups: mine, Project: access.Project.Name, Environments: switchable, Audience: access.App);
            if (!workspace.Exists(access.Project))
                return Results.Ok(Empty());

            if (environment == EnvironmentSlug.Development)
            {
                ModelDocument model;
                string head;
                using (await queue.LockAsync(access.Project, TimeSpan.FromSeconds(30)))
                {
                    head = await workspace.HeadAsync(access.Project, token);
                    model = ModelMapper.Read(workspace.ReadSpec(access.Project), head);
                }
                var datasets = await workspace.ReadDatasetsAtAsync(access.Project, head, token);
                var state = await builder.GetAsync(access.Project, token);
                var all = (await pages.ListAsync(access.Project, token)).Pages;
                return Results.Ok(new RuntimeDto(environment, head, access.Role, app, [.. Models(model, datasets), .. await DatabaseModelsAsync(workspace, access.Project, head, token)],
                    AppBuilderDto.From(state), Open(all, state),
                    environments.ResultLimit(access.Project, environment), Usable((await modules.ListAsync(access.Project, token)).Modules, all, state),
                    (await pages.FooterAsync(access.Project, token)).Footer, mine, Files(state, model), access.Project.Name, switchable, access.App));
            }

            if (environments.Info(access.Project, environment).AppliedCommit is not { } commit)
                return Results.Ok(Empty());
            var spec = ModelMapper.Read(await workspace.ReadSpecAtAsync(access.Project, commit, token), commit);
            var applied = await workspace.ReadDatasetsAtAsync(access.Project, commit, token);
            var at = await builder.GetAtAsync(access.Project, commit, token);
            var placed = (await pages.AtCommitAsync(access.Project, commit, token)).Pages;
            return Results.Ok(new RuntimeDto(environment, commit, access.Role, app, [.. Models(spec, applied), .. await DatabaseModelsAsync(workspace, access.Project, commit, token)],
                AppBuilderDto.From(at), Open(placed, at),
                environments.ResultLimit(access.Project, environment), Usable((await modules.AtCommitAsync(access.Project, commit, token)).Modules, placed, at),
                (await pages.FooterAtAsync(access.Project, commit, token)).Footer, mine, Files(at, spec), access.Project.Name, switchable, access.App));
        });

        return api;
    }

    private static List<RuntimeModel> Models(ModelDocument document, IReadOnlyList<DatasetOptions> datasets)
    {
        var models = document.Models.ToDictionary(m => m.Name);
        var options = datasets.ToDictionary(d => d.Name);
        return [.. from model in document.Models
                   let dataset = options.GetValueOrDefault(model.Name)
                   select new RuntimeModel(model.Name, ApiRoutes.Of(document, model),
                       dataset is null ? PageDataService.DisplayOf(model) : model.Properties.Any(p => p.Name == Datasets.DisplayProperty) ? Datasets.DisplayProperty : Datasets.ValueProperty,
                       model.Properties,
                       [.. model.Relations.Select(r => new RuntimeRelation(r.Name, r.Kind, r.Target, r.InverseProperty, ModelMapper.ForeignKeyOf(r),
                           r.Kind == RelationKind.HasMany && models.TryGetValue(r.Target, out var target)
                               ? ModelMapper.IsSingleSidedHasMany(r) ? ModelMapper.KeptKeyOf(model.Name)
                               : target.Relations.FirstOrDefault(i => i.Name == r.InverseProperty) is { } inverse ? ModelMapper.ForeignKeyOf(inverse) : null
                               : null))],
                       dataset is null ? null : new RuntimeDataset(dataset.Multiple, dataset.AllowNew, dataset.Sort),
                       [.. ModelMapper.ForeignKeysOf(document, model).DistinctBy(k => k.Name).Select(k => new RuntimeKey(k.Name, k.Target))])];
    }

    /// <summary>
    /// A read-write Database Data Source's models, once <paramref name="commit"/> has their code
    /// (Database Data Sources, step 6): forms and Editable tables save their records through the
    /// app, at the route of their own interface (<c>api/crm-database/crm-contact</c>), by the key
    /// as text the app writes as each record's <c>id</c>. What Check again marked missing isn't
    /// in the code, so it isn't here.
    /// </summary>
    private static async Task<List<RuntimeModel>> DatabaseModelsAsync(ProjectWorkspace workspace, GearsProject project, string commit, CancellationToken token)
    {
        if (await workspace.ReadBytesAtAsync(project, commit, $"src/{project.RootNamespace}.Api/{DatabaseCode.RegistrationFile}", token) is null)
            return [];
        List<RuntimeModel> found = [];
        foreach (var source in DatabaseCode.Databases(await workspace.ReadDataSourcesAtAsync(project, commit, token)).Where(s => s.Database!.ReadOnly == false))
        {
            // By its words, so an acronym stays one: ICRMDatabase is crm-database.
            var category = ApiRoutes.Segment(ExternalDataSources.InterfaceName(source.Name));
            foreach (var model in (source.Models ?? []).Where(m => !m.Missing && m.Name.Length > 0 && m.StoredName is not null))
                found.Add(new RuntimeModel(model.Name, $"api/{category}/{ApiRoutes.ModelSegment(model.Name)}", PageDataService.DisplayOf(model),
                    [.. model.Properties.Where(p => !p.Missing)], [], Keys: []));
        }
        return found;
    }
}

/// <summary>Removes the retired View builder's views from every project once the server is up (see <see cref="ViewCleanup"/>).</summary>
internal sealed class ViewCleanupService(ViewCleanup cleanup, Setup.SetupService setup, IHostApplicationLifetime lifetime, ILogger<ViewCleanupService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            try
            {
                if (setup.IsComplete)
                    await cleanup.RunAsync(lifetime.ApplicationStopping);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Removing the View builder's views failed.");
            }
        }));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Fires the Schedule triggers that are due (decision 36), every <see cref="Every"/>, once setup is
/// complete: every project's environments whose Schedules are on (see <see cref="Automation.AutomationTriggers"/>).
/// </summary>
internal sealed class ScheduleService(Automation.AutomationTriggers triggers, Setup.SetupService setup, IHostApplicationLifetime lifetime,
    ILogger<ScheduleService> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, lifetime.ApplicationStarted).ContinueWith(_ => { }, TaskScheduler.Default);
            using var timer = new PeriodicTimer(Every);
            do
            {
                if (!setup.IsComplete)
                    continue;
                try
                {
                    await triggers.TickAsync(DateTime.UtcNow, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogError(e, "The schedules couldn't be checked.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}

/// <summary>
/// Retries what moves to other storages left behind in each environment (File-Storage-Plan S8
/// step 2), every <see cref="Files.StorageCleanups.Every"/>.
/// </summary>
internal sealed class StorageCleanupService(Files.StorageCleanups cleanups, Setup.SetupService setup, IHostApplicationLifetime lifetime,
    ILogger<StorageCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, lifetime.ApplicationStarted).ContinueWith(_ => { }, TaskScheduler.Default);
            using var timer = new PeriodicTimer(Files.StorageCleanups.Every);
            do
            {
                if (!setup.IsComplete)
                    continue;
                try
                {
                    await cleanups.RunAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogError(e, "What moves left behind couldn't be cleaned up.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}

/// <summary>
/// Raises the file events waiting in each environment's catalog (File-Storage-Plan S4 step 3):
/// every <see cref="Automation.FileEventOutbox.Every"/>, and at once after an upload through the server.
/// </summary>
internal sealed class FileEventService(Automation.FileEventOutbox outbox, Setup.SetupService setup, IHostApplicationLifetime lifetime,
    ILogger<FileEventService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, lifetime.ApplicationStarted).ContinueWith(_ => { }, TaskScheduler.Default);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (setup.IsComplete)
                {
                    try
                    {
                        await outbox.DrainAsync(stoppingToken);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogError(e, "The file events couldn't be raised.");
                    }
                }
                await outbox.WaitAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }
}
