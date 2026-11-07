using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Data.Conversion.Extensions;
using Ternary.Gears.Hosting;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record ViewSetDto(string? Commit, IReadOnlyList<ViewDefinition> Views, IReadOnlyList<ViewIssue> Issues)
{
    public static ViewSetDto From(ViewSet set) => new(set.Commit, set.Views, set.Issues);
}

public sealed record SaveViewRequest(ViewDefinition View, string? OriginalName);
public sealed record DefaultViewsRequest(string Model);

/// <summary>A relation as the runtime uses it: what it points to, and the key it's set through.</summary>
public sealed record RuntimeRelation(string Name, RelationKind Kind, string Target, string? InverseProperty, string? ForeignKey, string? InverseKey);

/// <summary>A model as the runtime renders it.</summary>
/// <param name="Name">The model's name.</param>
/// <param name="Route">Its records in the app: <c>api/{project}/{model}</c>, from the base interface it implements.</param>
/// <param name="Display">The property that names a record (in pickers and related columns); <c>Id</c> when none is text.</param>
/// <param name="Properties">Its properties.</param>
/// <param name="Relations">Its relations.</param>
/// <param name="Dataset">When it's a dataset: how properties use it.</param>
public sealed record RuntimeModel(string Name, string Route, string Display, IReadOnlyList<PropertyModel> Properties, IReadOnlyList<RuntimeRelation> Relations,
    RuntimeDataset? Dataset = null);

/// <summary>A dataset as the runtime uses it: whether properties hold several of its values, whether users can add values, and how they're sorted.</summary>
public sealed record RuntimeDataset(bool Multiple, bool AllowNew, DatasetSort Sort);

/// <summary>What the app runtime needs for an environment: its models and views at its commit, the caller's role, and the app.</summary>
/// <param name="Builder">The App Builder's settings at that commit: the theme, logo and menu.</param>
/// <param name="Pages">The Page Builder's pages at that commit.</param>
public sealed record RuntimeDto(EnvironmentSlug Environment, string? Commit, ProjectRole Role, AppDto App,
    IReadOnlyList<RuntimeModel> Models, IReadOnlyList<ViewDefinition> Views, IReadOnlyList<ViewIssue> Issues, AppBuilderDto? Builder = null,
    IReadOnlyList<Pages.PageDocument>? Pages = null);

internal static class ViewEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/views</c>: the view builder (read: Viewer; save, delete and add
    /// defaults: Builder). <c>/api/projects/{id}/environments/{kind}/runtime</c>: what the app
    /// runtime renders, for anyone on the project.
    /// </summary>
    public static RouteGroupBuilder MapViewEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();

        project.MapGet("/views", async (string id, ProjectService projects, ViewService views, HttpContext context, CancellationToken token) =>
            Results.Ok(ViewSetDto.From(await views.ListAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token))));

        project.MapPut("/views/{name}", async (string id, string name, SaveViewRequest request, ProjectService projects, ViewService views, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (request.View is null)
                throw new GearsException(GearsError.Validation, "Send the view.");
            // A new view has no original name; a renamed one sends its new name in the body.
            return Results.Ok(ViewSetDto.From(await views.SaveAsync(access.Project, context.CurrentUser(), request.View, request.OriginalName, token)));
        });

        project.MapDelete("/views/{name}", async (string id, string name, ProjectService projects, ViewService views, HttpContext context, CancellationToken token) =>
            Results.Ok(ViewSetDto.From(await views.DeleteAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), name, token))));

        project.MapPost("/views/defaults", async (string id, DefaultViewsRequest request, ProjectService projects, ViewService views, HttpContext context, CancellationToken token) =>
            Results.Ok(ViewSetDto.From(await views.AddDefaultsAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request.Model, token))));

        project.MapGet("/environments/{kind}/runtime", async (string id, string kind, ProjectService projects, ViewService views, AppBuilderService builder,
            Pages.PageService pages, AppHostManager hosts, ProjectWorkspace workspace, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var environment = HostingEndpoints.Kind(kind);
            var app = AppDto.From(id, hosts.Info(access.Project, environment), hosts.IsWanted(access.Project, environment));
            var found = await views.ForEnvironmentAsync(access.Project, environment, token);
            if (found is not { } runtime)
                return Results.Ok(new RuntimeDto(environment, null, access.Role, app, [], [], []));
            var settings = environment == EnvironmentSlug.Development || runtime.Views.Commit is null
                ? await builder.GetAsync(access.Project, token)
                : await builder.GetAtAsync(access.Project, runtime.Views.Commit, token);
            var datasets = runtime.Views.Commit is { } commit ? await workspace.ReadDatasetsAtAsync(access.Project, commit, token) : [];
            var built = environment == EnvironmentSlug.Development || runtime.Views.Commit is null
                ? await pages.ListAsync(access.Project, token)
                : await pages.AtCommitAsync(access.Project, runtime.Views.Commit, token);
            return Results.Ok(new RuntimeDto(environment, runtime.Views.Commit, access.Role, app,
                Models(runtime.Model, datasets), runtime.Views.Views, runtime.Views.Issues, AppBuilderDto.From(settings), built.Pages));
        });

        return api;
    }

    private static List<RuntimeModel> Models(ModelDocument document, IReadOnlyList<DatasetOptions> datasets)
    {
        var models = document.Models.ToDictionary(m => m.Name);
        var options = datasets.ToDictionary(d => d.Name);
        return [.. from model in document.Models
                   let recordInterface = model.Interface ?? document.Interface ?? "I"
                   let dataset = options.GetValueOrDefault(model.Name)
                   select new RuntimeModel(model.Name,
                       $"api/{recordInterface[1..].ToKebabCase()}/{model.Name.ToKebabCase()}",
                       dataset is null ? Display(model) : model.Properties.Any(p => p.Name == Datasets.DisplayProperty) ? Datasets.DisplayProperty : Datasets.ValueProperty,
                       model.Properties,
                       [.. model.Relations.Select(r => new RuntimeRelation(r.Name, r.Kind, r.Target, r.InverseProperty, ModelMapper.ForeignKeyOf(r),
                           r.Kind == RelationKind.HasMany && models.TryGetValue(r.Target, out var target)
                               ? target.Relations.FirstOrDefault(i => i.Name == r.InverseProperty) is { } inverse ? ModelMapper.ForeignKeyOf(inverse) : null
                               : null))],
                       dataset is null ? null : new RuntimeDataset(dataset.Multiple, dataset.AllowNew, dataset.Sort))];
    }

    /// <summary>A name-like text property: Name, Title, Number or Code first, then the first required text, then any text.</summary>
    private static string Display(RecordModel model)
    {
        var text = model.Properties.Where(p => p.Type == PropertyType.String).ToList();
        string[] preferred = ["Name", "Title", "Number", "Code", "Label"];
        return text.FirstOrDefault(p => preferred.Any(n => p.Name.EndsWith(n, StringComparison.Ordinal)))?.Name
            ?? text.FirstOrDefault(p => p.Required)?.Name
            ?? text.FirstOrDefault()?.Name
            ?? "Id";
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
