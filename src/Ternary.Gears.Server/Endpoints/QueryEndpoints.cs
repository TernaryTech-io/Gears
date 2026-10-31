using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Projects;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record SavedQueryDto(string Id, string Name, bool Shared, SavedQueryMode Mode, EnvironmentKind Environment, string Definition,
    string OwnerName, bool Mine, bool CanEdit, DateTime Updated)
{
    public static SavedQueryDto From(SavedQueryView view)
        => new(view.Query.Id.ToString(), view.Query.Name, view.Query.Shared, view.Query.Mode, view.Query.Environment, view.Query.Definition,
            view.OwnerName, view.Mine, view.CanEdit, view.Query.Updated);
}

public sealed record RawQueryRequest(string Text, bool AllowWrites, EnvironmentKind Environment = EnvironmentKind.Development);

internal static class QueryEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/query/…</c>: the queryable models, translating and running builder
    /// queries, and raw queries on the Development database. Any member may read; writing raw
    /// queries needs Owner. <c>/api/projects/{id}/queries</c>: saved queries, the caller's and the
    /// shared ones. Also <c>/api/projects/{id}/code</c>: the generated model code.
    /// </summary>
    public static RouteGroupBuilder MapQueryEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();
        var query = project.MapGroup("/query");

        query.MapGet("/schema", async (string id, EnvironmentKind? environment, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id);
            var dialect = QuerySchema.DialectOf(access.Project.Provider);
            var sources = await queries.SchemaAsync(access.Project, environment ?? EnvironmentKind.Development, token);
            return Results.Ok(new
            {
                provider = access.Project.Provider,
                dialect,
                language = dialect == QueryDialect.MongoDb ? "json" : "sql",
                canWrite = access.Role == ProjectRole.Owner,
                sources = sources.Select(s => new
                {
                    s.Category,
                    s.Source.Name,
                    fields = s.Source.Fields.Select(f => new { f.Name, f.Type, f.Nullable, operators = QueryValues.OperatorsFor(f.Type) })
                })
            });
        });

        query.MapPost("/translate", async (string id, EnvironmentKind? environment, QueryModel model, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
            Results.Ok(Translation(await queries.TranslateAsync(Access(projects, context, id).Project, model, environment ?? EnvironmentKind.Development, token))));

        query.MapPost("/run", async (string id, EnvironmentKind? environment, QueryModel model, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
        {
            var (translated, result) = await queries.RunAsync(Access(projects, context, id).Project, model, environment ?? EnvironmentKind.Development, token);
            return Results.Ok(new { query = Translation(translated), result });
        });

        query.MapPost("/raw", async (string id, RawQueryRequest request, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id);
            return Results.Ok(await queries.RunRawAsync(access.Project, access.Role, request.Text, request.AllowWrites, request.Environment, token));
        });

        var saved = project.MapGroup("/queries");

        saved.MapGet("", (string id, ProjectService projects, SavedQueryService queries, HttpContext context) =>
            Results.Ok(queries.List(Access(projects, context, id), context.CurrentUser()).Select(SavedQueryDto.From)));

        saved.MapPost("", (string id, SavedQueryInput input, ProjectService projects, SavedQueryService queries, HttpContext context) =>
            Results.Ok(SavedQueryDto.From(queries.Create(Access(projects, context, id), context.CurrentUser(), input))));

        saved.MapPut("/{queryId}", (string id, string queryId, SavedQueryInput input, ProjectService projects, SavedQueryService queries, HttpContext context) =>
            Results.Ok(SavedQueryDto.From(queries.Update(Access(projects, context, id), context.CurrentUser(), QueryKey(queryId), input))));

        saved.MapDelete("/{queryId}", (string id, string queryId, ProjectService projects, SavedQueryService queries, HttpContext context) =>
        {
            queries.Delete(Access(projects, context, id), context.CurrentUser(), QueryKey(queryId));
            return Results.NoContent();
        });

        project.MapGet("/code", (string id, ProjectService projects, ProjectWorkspace workspace, HttpContext context) =>
        {
            var access = Access(projects, context, id);
            return Results.Ok(workspace.Exists(access.Project)
                ? workspace.GeneratedSources(access.Project).Select(f => new { f.Path, f.Content })
                : []);
        });
        return api;
    }

    private static object Translation(TranslatedQuery query) => new
    {
        query.Dialect,
        query.Text,
        query.Language,
        query.Warnings,
        columns = query.Columns.Select(c => new { c.Name, c.Type })
    };

    private static Key QueryKey(string id)
        => Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such query.");

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), ProjectRole.Viewer);
}
