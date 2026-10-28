using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Projects;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record RawQueryRequest(string Text, bool AllowWrites);

internal static class QueryEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/query/…</c>: the queryable models, translating and running builder
    /// queries, and raw queries on the Development database. Any member may read; writing raw
    /// queries needs Owner. Also <c>/api/projects/{id}/code</c>: the generated model code.
    /// </summary>
    public static RouteGroupBuilder MapQueryEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();
        var query = project.MapGroup("/query");

        query.MapGet("/schema", async (string id, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id);
            var dialect = QuerySchema.DialectOf(access.Project.Provider);
            var sources = await queries.SchemaAsync(access.Project, token);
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

        query.MapPost("/translate", async (string id, QueryModel model, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
            Results.Ok(Translation(await queries.TranslateAsync(Access(projects, context, id).Project, model, token))));

        query.MapPost("/run", async (string id, QueryModel model, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
        {
            var (translated, result) = await queries.RunAsync(Access(projects, context, id).Project, model, token);
            return Results.Ok(new { query = Translation(translated), result });
        });

        query.MapPost("/raw", async (string id, RawQueryRequest request, ProjectService projects, QueryService queries, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id);
            return Results.Ok(await queries.RunRawAsync(access.Project, access.Role, request.Text, request.AllowWrites, token));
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

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), ProjectRole.Viewer);
}
