using Ternary.Data;
using Ternary.Gears.Pages;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record PageSetDto(string? Commit, IReadOnlyList<PageDocument> Pages, IReadOnlyList<PageIssue> Issues)
{
    public static PageSetDto From(PageSet set) => new(set.Commit, set.Pages, set.Issues);
}

public sealed record PageDto(string Commit, PageDocument Page);

/// <summary>Saves a page: a new one without <paramref name="OriginalName"/>, otherwise that one (renamed if <c>page.name</c> differs).</summary>
public sealed record SavePageRequest(PageDocument? Page, string? OriginalName);

/// <summary>
/// Records for <c>record('Model', key, 'Source'?)</c> (Related-Records-Plan step 5): of the saved
/// <paramref name="Page"/>, <paramref name="Module"/> or <paramref name="Footer"/> whose expressions
/// name the model, or none of them on the builder's canvas; by their keys, at most 100.
/// </summary>
public sealed record PageRecordsRequest(string? Page, string? Module, bool Footer, string Model, string? Source, List<string>? Keys);

/// <summary>The records asked for, by key; a key without a record isn't there.</summary>
public sealed record PageRecordsResult(Dictionary<string, Dictionary<string, object?>> Records);

/// <summary>Saving the footer: the footer, as a page.</summary>
public sealed record SaveFooterRequest(PageDocument? Footer);

public sealed record ModuleSetDto(string? Commit, IReadOnlyList<ModuleDocument> Modules, IReadOnlyList<PageIssue> Issues)
{
    public static ModuleSetDto From(ModuleSet set) => new(set.Commit, set.Modules, set.Issues);
}

/// <summary>Saves a module: a new one without <paramref name="OriginalName"/>, otherwise that one (renamed if <c>module.name</c> differs).</summary>
public sealed record SaveModuleRequest(ModuleDocument? Module, string? OriginalName);

internal static class PageEndpoints
{
    /// <summary>
    /// <c>/api/page-builder/components</c>: the component types, for anyone signed in.
    /// <c>/api/projects/{id}/pages</c>: the Page Builder's pages (read: Viewer, at Development's
    /// head or another environment's commit with <c>?environment=</c>; save and delete: Builder).
    /// <c>/api/projects/{id}/page-builder/data</c>: what data components can be bound to (Viewer).
    /// <c>/api/projects/{id}/environments/{kind}/page-data</c>: a page of a data component's rows,
    /// from a saved page's data item on that environment's data (Viewer, as reading the app is), or
    /// an unsaved page's item on Development (Builder); <c>…/page-data/choices</c>: the
    /// records a relation key can point to, for an Editable table's editor (Editor).
    /// </summary>
    public static RouteGroupBuilder MapPageEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/page-builder/components", () => Results.Ok(ComponentCatalog.Dto)).RequireAuthorization();

        var pages = api.MapGroup("/projects/{id}/pages").RequireAuthorization();

        api.MapGet("/projects/{id}/page-builder/data", async (string id, ProjectService projects, PageDataService data, HttpContext context, CancellationToken token) =>
            Results.Ok(await data.SchemaAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token))).RequireAuthorization();

        // A data item's rows: the saved page's, by name (Viewer, as reading the app is), or on the
        // builder's canvas an unsaved page's item as it's sent (Builder, Development only).
        api.MapPost("/projects/{id}/environments/{kind}/page-data", async (string id, string kind, PageDataRequest request, ProjectService projects,
            PageDataService data, PageService pages, ModuleService modules, GroupService groups, HttpContext context, CancellationToken token) =>
        {
            var environment = HostingEndpoints.Kind(kind);
            DataItem item;
            DataItem? parent = null;
            GearsProject project;
            Func<IReadOnlyList<string>, Task>? mayRead = null;
            Func<Ternary.Data.Query.QueryModel, Task>? limit = null;
            if (request.Definition is { } definition)
            {
                project = Access(projects, context, id, ProjectRole.Builder).Project;
                if (!environment.IsDevelopment)
                    throw new GearsException(GearsError.Validation, "An unsaved page's data is read from Development. Save the page to read it elsewhere.");
                item = definition;
                parent = request.ParentDefinition;
            }
            else
            {
                // Saved pages' data is read as the app reads it (AU11): by members, people given the
                // app, and anyone signed in on a page open to everyone.
                var access = projects.App(context, id, environment, signedIn: true);
                project = access.Project;
                mayRead = MayRead(access, environment, context);
                limit = LimitFiles(access, environment, context);
                // Someone only signed in reads a page's or module's data, never a page-less item.
                if (access.App == AppAudience.SignedIn && string.IsNullOrEmpty(request.Page) && string.IsNullOrEmpty(request.Module))
                    throw new GearsException(GearsError.NotFound, "No such project.");
                // A page limited to groups reads its data only for them (and Builders).
                if (!string.IsNullOrEmpty(request.Page) && string.IsNullOrEmpty(request.Module) && !(await OpensAsync(access, environment, context, token))(request.Page))
                    throw new GearsException(GearsError.NotFound, $"There's no page named {request.Page} in {environment}.");
                // A module's data item, by the module's name; otherwise the page's. A module placed
                // only on pages limited to groups reads its data only for them (and Builders), too.
                if (!string.IsNullOrEmpty(request.Module) && !string.IsNullOrEmpty(request.Item))
                {
                    if (!await UsesModuleAsync(access, environment, request.Module, pages, context, token))
                        throw new GearsException(GearsError.NotFound, $"There's no module named {request.Module} in {environment}.");
                    (item, parent) = await modules.DataItemAsync(project, environment, request.Module, request.Item, request.Component, token);
                    // A data input reads as the page's item the placing Module component gives it; given none, nothing.
                    if (item.Input)
                    {
                        if (await GivenAsync(pages, project, environment, request.Module, item, request.Placement, await OpensAsync(access, environment, context, token), token) is not { } given)
                            return Results.Ok(new PageDataResult([], [], 0));
                        (item, parent) = given;
                    }
                }
                else if (string.IsNullOrEmpty(request.Page) || string.IsNullOrEmpty(request.Item))
                    throw new GearsException(GearsError.Validation, "Name the page and its data item.");
                else
                    (item, parent) = await pages.DataItemAsync(project, environment, request.Page, request.Item, request.Component, token);
            }
            return Results.Ok(await data.QueryAsync(project, environment, item, request, token, mayRead, limit, ReaderOf(context, project, environment, groups, request.TimeZone), parent));
        }).RequireAuthorization();

        // record('Model', key) (Related-Records-Plan step 5): records of a model by key, for a saved
        // page, module or footer whose expressions name that model (Viewer, as its data items are),
        // or on the builder's canvas any model's (Builder, Development only).
        api.MapPost("/projects/{id}/environments/{kind}/page-data/record", async (string id, string kind, PageRecordsRequest request, ProjectService projects,
            PageDataService data, PageService pages, ModuleService modules, HttpContext context, CancellationToken token) =>
        {
            var environment = HostingEndpoints.Kind(kind);
            if (string.IsNullOrWhiteSpace(request.Model))
                throw new GearsException(GearsError.Validation, "Name the model record reads.");
            var model = request.Model.Trim();
            var source = string.IsNullOrWhiteSpace(request.Source) ? null : request.Source.Trim();
            GearsProject project;
            Func<IReadOnlyList<string>, Task>? mayRead = null;
            Func<Ternary.Data.Query.QueryModel, Task>? limit = null;
            if (string.IsNullOrEmpty(request.Page) && string.IsNullOrEmpty(request.Module) && !request.Footer)
            {
                project = Access(projects, context, id, ProjectRole.Builder).Project;
                if (!environment.IsDevelopment)
                    throw new GearsException(GearsError.Validation, "An unsaved page's records are read from Development. Save the page to read them elsewhere.");
            }
            else
            {
                var access = projects.App(context, id, environment, signedIn: true);
                project = access.Project;
                mayRead = MayRead(access, environment, context);
                limit = LimitFiles(access, environment, context);
                PageDocument named;
                if (!string.IsNullOrEmpty(request.Module))
                {
                    if (!await UsesModuleAsync(access, environment, request.Module, pages, context, token))
                        throw new GearsException(GearsError.NotFound, $"There's no module named {request.Module} in {environment}.");
                    named = (await modules.InAsync(project, environment, token)).FirstOrDefault(m => string.Equals(m.Name, request.Module, StringComparison.OrdinalIgnoreCase))?.AsPage()
                        ?? throw new GearsException(GearsError.NotFound, $"There's no module named {request.Module} in {environment}.");
                }
                else if (request.Footer)
                    named = await pages.FooterInAsync((await access.WithOpenPagesAsync(environment, context, token)).Project, environment, token)
                        ?? throw new GearsException(GearsError.NotFound, $"There's no footer in {environment}.");
                else
                {
                    if (!(await OpensAsync(access, environment, context, token))(request.Page!))
                        throw new GearsException(GearsError.NotFound, $"There's no page named {request.Page} in {environment}.");
                    named = await pages.PageInAsync(project, environment, request.Page!, token);
                }
                // Only what its expressions name: a page isn't a way to read every model.
                if (!PageDataService.RecordsNamed(named).Contains((model, source)))
                    throw new GearsException(GearsError.Forbidden, $"{named.Name} doesn't read {model}{(source is null ? "" : $" from {source}")} with record().");
            }
            return Results.Ok(new PageRecordsResult(await data.RecordsAsync(project, environment, model, source, request.Keys ?? [], token, mayRead, limit)));
        }).RequireAuthorization();

        // Files kept with the pages (.gears/assets/pages): listed for anyone, changed by Builders, and
        // read as each environment has them.
        api.MapGet("/projects/{id}/page-files", (string id, ProjectService projects, PageFileService files, HttpContext context) =>
            Results.Ok(files.List(Access(projects, context, id, ProjectRole.Viewer).Project))).RequireAuthorization();

        api.MapPut("/projects/{id}/page-files/{name}", async (string id, string name, ProjectService projects, PageFileService files, HttpContext context,
            CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var content = await ReadBodyAsync(context, PageFileService.MaxBytes, token);
            return Results.Ok(await files.SaveAsync(access.Project, context.CurrentUser(), name, content, token));
        }).RequireAuthorization();

        api.MapDelete("/projects/{id}/page-files/{name}", async (string id, string name, ProjectService projects, PageFileService files, HttpContext context,
            CancellationToken token) =>
        {
            await files.DeleteAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), name, token);
            return Results.NoContent();
        }).RequireAuthorization();

        api.MapGet("/projects/{id}/environments/{kind}/page-files/{name}", async (string id, string kind, string name, ProjectService projects,
            PageFileService files, HttpContext context, CancellationToken token) =>
        {
            // Images and documents kept with the pages, for anyone who opens one (AU11).
            var project = (await projects.App(context, id, HostingEndpoints.Kind(kind), signedIn: true)
                .WithOpenPagesAsync(HostingEndpoints.Kind(kind), context, token)).Project;
            var file = await files.ReadAsync(project, HostingEndpoints.Kind(kind), name, token)
                ?? throw new GearsException(GearsError.NotFound, $"There's no page file {name} in {kind}.");
            SafeFile(context, file.ContentType);
            return Results.File(file.Bytes, file.ContentType);
        }).RequireAuthorization();

        // A relation key's choices, for an Editable table's editor (Editor: only those who can save use them).
        api.MapPost("/projects/{id}/environments/{kind}/page-data/choices", async (string id, string kind, PageDataChoicesRequest request, ProjectService projects,
            PageDataService data, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Editor);
            var environment = HostingEndpoints.Kind(kind);
            return Results.Ok(await data.ChoicesAsync(access.Project, environment, request, token, MayRead(access, environment, context)));
        }).RequireAuthorization();

        pages.MapGet("", async (string id, string? environment, ProjectService projects, PageService service, EnvironmentService environments,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var project = access.Project;
            var kind = environment is null ? EnvironmentSlug.Development : HostingEndpoints.Kind(environment);
            if (kind != EnvironmentSlug.Development && environments.Info(project, kind).AppliedCommit is null)
                return Results.Ok(new PageSetDto(null, [], []));
            var set = kind == EnvironmentSlug.Development ? await service.ListAsync(project, token)
                : await service.AtCommitAsync(project, environments.Info(project, kind).AppliedCommit!, token);
            // Pages limited to groups are left out for anyone else below Builder.
            var opens = await OpensAsync(access, kind, context, token);
            return Results.Ok(new PageSetDto(set.Commit, [.. set.Pages.Where(p => opens(p.Name))], set.Issues));
        });

        pages.MapGet("/{name}", async (string id, string name, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var (commit, page) = await service.GetAsync(access.Project, name, token);
            if (!(await OpensAsync(access, EnvironmentSlug.Development, context, token))(page.Name))
                throw new GearsException(GearsError.NotFound, $"There's no page named {name}.");
            return Results.Ok(new PageDto(commit, page));
        });

        pages.MapPut("/{name}", async (string id, string name, SavePageRequest request, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (request.Page is null)
                throw new GearsException(GearsError.Validation, "Send the page.");
            return Results.Ok(PageSetDto.From(await service.SaveAsync(access.Project, context.CurrentUser(), request.Page, request.OriginalName, token)));
        });

        // The footer (FooterRules): read like a page (Viewer, at Development's head), saved and deleted by Builders.
        var footer = api.MapGroup("/projects/{id}/footer").RequireAuthorization();
        footer.MapGet("", async (string id, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.FooterAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token)));
        footer.MapPut("", async (string id, SaveFooterRequest request, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (request.Footer is null)
                throw new GearsException(GearsError.Validation, "Send the footer.");
            return Results.Ok(await service.SaveFooterAsync(access.Project, context.CurrentUser(), request.Footer, token));
        });
        footer.MapDelete("", async (string id, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.DeleteFooterAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), token)));

        // Modules (the Module Builder): read like pages (Viewer, at Development's head or another
        // environment's commit), saved and deleted by Builders.
        var moduleRoutes = api.MapGroup("/projects/{id}/modules").RequireAuthorization();
        moduleRoutes.MapGet("", async (string id, string? environment, ProjectService projects, ModuleService service, EnvironmentService environments,
            HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var kind = environment is null ? EnvironmentSlug.Development : HostingEndpoints.Kind(environment);
            if (kind == EnvironmentSlug.Development)
                return Results.Ok(ModuleSetDto.From(await service.ListAsync(project, token)));
            return environments.Info(project, kind).AppliedCommit is { } commit
                ? Results.Ok(ModuleSetDto.From(await service.AtCommitAsync(project, commit, token)))
                : Results.Ok(new ModuleSetDto(null, [], []));
        });
        moduleRoutes.MapPut("/{name}", async (string id, string name, SaveModuleRequest request, ProjectService projects, ModuleService service,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (request.Module is null)
                throw new GearsException(GearsError.Validation, "Send the module.");
            return Results.Ok(ModuleSetDto.From(await service.SaveAsync(access.Project, context.CurrentUser(), request.Module, request.OriginalName, token)));
        });
        moduleRoutes.MapDelete("/{name}", async (string id, string name, ProjectService projects, ModuleService service, HttpContext context, CancellationToken token) =>
            Results.Ok(ModuleSetDto.From(await service.DeleteAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), name, token))));

        pages.MapDelete("/{name}", async (string id, string name, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
            Results.Ok(PageSetDto.From(await service.DeleteAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), name, token))));

        return api;
    }

    /// <summary>Who reads a query, for its placeholders: the signed-in person, their groups in the environment, and their time zone.</summary>
    internal static Querying.QueryReader ReaderOf(HttpContext context, GearsProject project, EnvironmentSlug environment, GroupService groups, string? timeZone)
    {
        var user = context.CurrentUser();
        return new Querying.QueryReader(user.Id.ToString(), user.Name, user.Email, groups.GroupsOf(project.Id, environment, user.Id), Querying.QueryReader.ZoneOf(timeZone));
    }

    /// <summary>The request's body, refused once it passes <paramref name="most"/> bytes.</summary>
    internal static async Task<byte[]> ReadBodyAsync(HttpContext context, int most, CancellationToken token)
    {
        using var body = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, token)) > 0)
        {
            if (body.Length + read > most)
                throw new GearsException(GearsError.Validation, $"The file must be at most {most / 1024 / 1024} MB.");
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    /// <summary>
    /// Headers for a file someone uploaded, shown on the Studio's own address: its type is the one
    /// given (never sniffed), and an SVG can't run anything or load anything.
    /// </summary>
    internal static void SafeFile(HttpContext context, string contentType)
    {
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.CacheControl = "private, no-cache";
        if (contentType == "image/svg+xml")
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";
    }

    /// <summary>
    /// Which pages the caller may open in an environment, by name (File-Storage-Plan S6a step 3):
    /// Builders and up every page; anyone else those not limited to groups they aren't in there.
    /// </summary>
    internal static async Task<Func<string, bool>> OpensAsync(ProjectAccess access, EnvironmentSlug environment, HttpContext context, CancellationToken token)
    {
        if (access.App is null && access.Role >= ProjectRole.Builder)
            return _ => true;
        var navigation = await context.RequestServices.GetRequiredService<Views.AppBuilderService>().NavigationAsync(access.Project, environment, token);
        if (navigation.Access.Count == 0 && access.App != AppAudience.SignedIn)
            return _ => true;
        var groups = context.RequestServices.GetRequiredService<GroupService>().GroupsOf(access.Project.Id, environment, context.CurrentUser().Id);
        return page => Views.AppBuilderRules.CanOpen(navigation, page, access.Role, groups, access.App);
    }

    /// <summary>
    /// Narrows a query on the Project Database to the files the caller may see, by the File
    /// Category grants (File-Storage-Plan S6b step 4c). Builders and up see every file.
    /// </summary>
    internal static Func<Ternary.Data.Query.QueryModel, Task> LimitFiles(ProjectAccess access, EnvironmentSlug environment, HttpContext context)
        => async query =>
        {
            if (access.Role >= ProjectRole.Builder)
                return;
            var groups = context.RequestServices.GetRequiredService<GroupService>().GroupsOf(access.Project.Id, environment, context.CurrentUser().Id);
            var seen = await context.RequestServices.GetRequiredService<Files.EnvironmentCatalogs>()
                .VisibleAsync(access.Project, environment, new Files.FileCaller(access.Role, groups), context.RequestAborted);
            Querying.FileQueryLimits.Apply(query, seen);
        };

    /// <summary>The caller's check on reading models, by their groups (File-Storage-Plan S6a step 4).</summary>
    internal static Func<IReadOnlyList<string>, Task> MayRead(ProjectAccess access, EnvironmentSlug environment, HttpContext context)
        => names => context.RequestServices.GetRequiredService<ApiBuilder.ModelAccessService>()
            .EnsureAsync(access.Project, environment, names, ApiBuilder.ApiOperation.Read, access.Role, context.CurrentUser().Id, context.RequestAborted);

    /// <summary>
    /// The page's item a module's data input is given where it's placed: the Module component on the
    /// page (one the reader may open) shows that module and gives the input one of the page's items.
    /// Null when it gives the input none: the input reads nothing.
    /// </summary>
    private static async Task<(DataItem Item, DataItem? Parent)?> GivenAsync(PageService pages, GearsProject project, EnvironmentSlug environment, string module,
        DataItem input, PageDataPlacement? placement, Func<string, bool> opens, CancellationToken token)
    {
        if (placement is null || string.IsNullOrEmpty(placement.Page) || string.IsNullOrEmpty(placement.Component))
            throw new GearsException(GearsError.Validation, $"{input.Name} is a data input: say where {module} is placed, to read the item the page gives it.");
        if (!opens(placement.Page))
            throw new GearsException(GearsError.NotFound, $"There's no page named {placement.Page} in {environment}.");
        var page = await pages.PageInAsync(project, environment, placement.Page, token);
        var placed = PageRules.All(page).Select(c => c.Component).FirstOrDefault(c => c.Name == placement.Component && c.Type == ComponentCatalog.Module
                && string.Equals(PageRules.Text(c.Props, "module"), module, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"{placement.Page} has no Module component {placement.Component} showing {module}.");
        var given = (placed.Props.GetValueOrDefault("dataInputs") as System.Text.Json.Nodes.JsonObject)?[input.Name]?.GetValue<string>();
        if (string.IsNullOrEmpty(given))
            return null;
        var found = PageService.FindDataItem(page, given, null, environment);
        if (found.Item.Kind != input.Kind || found.Item.Model != input.Model || (found.Item.Source ?? "") != (input.Source ?? ""))
            throw new GearsException(GearsError.Validation, $"{module}'s data input {input.Name} is {PageRules.InputLabel(input)}: {given} is {PageRules.InputLabel(found.Item)}.");
        return found;
    }

    /// <summary>Whether the caller may use a module in an environment (<see cref="Views.AppBuilderRules.CanUseModule"/>).</summary>
    internal static async Task<bool> UsesModuleAsync(ProjectAccess access, EnvironmentSlug environment, string module, PageService pages, HttpContext context,
        CancellationToken token)
    {
        if (access.App is null && access.Role >= ProjectRole.Builder)
            return true;
        var navigation = await context.RequestServices.GetRequiredService<Views.AppBuilderService>().NavigationAsync(access.Project, environment, token);
        if (navigation.Access.Count == 0 && access.App != AppAudience.SignedIn)
            return true;
        IReadOnlyList<PageDocument> all = environment.IsDevelopment ? (await pages.ListAsync(access.Project, token)).Pages
            : context.RequestServices.GetRequiredService<EnvironmentService>().Info(access.Project, environment).AppliedCommit is { } commit
                ? (await pages.AtCommitAsync(access.Project, commit, token)).Pages : [];
        var groups = context.RequestServices.GetRequiredService<GroupService>().GroupsOf(access.Project.Id, environment, context.CurrentUser().Id);
        return Views.AppBuilderRules.CanUseModule(navigation, all, module, access.Role, groups, access.App);
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
