using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Projects;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record SavedQueryDto(string Id, string Name, bool Shared, SavedQueryMode Mode, string Definition,
    string OwnerName, bool Mine, bool CanEdit, DateTime Updated)
{
    public static SavedQueryDto From(SavedQueryView view)
        => new(view.Query.Id.ToString(), view.Query.Name, view.Query.Shared, view.Query.Mode, view.Query.Definition,
            view.OwnerName, view.Mine, view.CanEdit, view.Query.Updated);
}

/// <summary>A query written by hand.</summary>
/// <param name="DataSource">A Database Data Source to run it on, read-only (Builders); <see langword="null"/> for the Project Database.</param>
public sealed record RawQueryRequest(string Text, bool AllowWrites, EnvironmentSlug? Environment = null, string? DataSource = null);

internal static class QueryEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/query/…</c>: the queryable models, translating and running builder
    /// queries, and raw queries on the Development database. Any member may read; writing raw
    /// queries needs Owner. <c>/api/projects/{id}/queries</c>: saved queries, the caller's and the
    /// shared ones. Also <c>/api/projects/{id}/code</c>: the generated model code.
    /// </summary>
    /// <remarks>
    /// With <c>?dataSource=</c>, the query endpoints read a Database Data Source live instead, on
    /// the environment's connection (<see cref="DatabaseReads"/>): any member may run builder
    /// queries on its models; queries written by hand need a Builder and only read.
    /// </remarks>
    private static IEnumerable<object> Fields(QuerySource source)
        => source.Fields.Select(f => new { f.Name, f.Type, f.Nullable, operators = QueryValues.OperatorsFor(f.Type) });

    public static RouteGroupBuilder MapQueryEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();
        var query = project.MapGroup("/query");

        query.MapGet("/schema", async (string id, EnvironmentSlug? environment, string? dataSource, ProjectService projects, QueryService queries,
            DatabaseReads databases, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id);
            if (!string.IsNullOrEmpty(dataSource))
            {
                var source = await databases.SourceAsync(access.Project, environment ?? EnvironmentSlug.Development, dataSource, token);
                var provider = source.Database?.Provider ?? throw new GearsException(GearsError.Validation, $"{source.Name} isn't a database.");
                return Results.Ok(new
                {
                    provider,
                    dialect = QuerySchema.DialectOf(provider),
                    language = "sql",
                    canWrite = false,
                    canRaw = access.Role is ProjectRole.Owner or ProjectRole.Builder,
                    sources = DatabaseReads.Schema(source).Select(s => new
                    {
                        s.Name,
                        fields = Fields(s),
                        relations = QueryRelations.OfDatabase(source.Models ?? [], s.Name)
                    }),
                    datasets = Array.Empty<object>()
                });
            }
            var dialect = QuerySchema.DialectOf(access.Project.Provider);
            var sources = await queries.SchemaAsync(access.Project, environment ?? EnvironmentSlug.Development, token);
            return Results.Ok(new
            {
                provider = access.Project.Provider,
                dialect,
                language = dialect == QueryDialect.MongoDb ? "json" : "sql",
                canWrite = access.Role == ProjectRole.Owner,
                canRaw = true,
                sources = sources.Select(s => new
                {
                    s.Source.Name,
                    fields = Fields(s.Source),
                    relations = s.Relations
                }),
                // Joined by a dataset property's relation, not queried on their own.
                datasets = (await queries.DatasetsAsync(access.Project, environment ?? EnvironmentSlug.Development, token)).Select(d => new
                {
                    d.Name,
                    fields = Fields(d)
                })
            });
        });

        // Placeholders in filter values ({{ user.email }}, {{ addDays(today, -30) }}) are worked out for the caller (Page-Records-Plan step 4).
        query.MapPost("/translate", async (string id, EnvironmentSlug? environment, string? dataSource, string? timeZone, QueryModel model, ProjectService projects, QueryService queries,
            DatabaseReads databases, GroupService groups, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id).Project;
            var slug = environment ?? EnvironmentSlug.Development;
            model = QueryPlaceholders.Resolve(model, PageEndpoints.ReaderOf(context, project, slug, groups, timeZone));
            return Results.Ok(Translation(string.IsNullOrEmpty(dataSource)
                ? await queries.TranslateAsync(project, model, slug, token)
                : DatabaseReads.Translate(await databases.SourceAsync(project, slug, dataSource, token), model)));
        });

        query.MapPost("/run", async (string id, EnvironmentSlug? environment, string? dataSource, string? timeZone, QueryModel model, ProjectService projects, QueryService queries,
            DatabaseReads databases, GroupService groups, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id);
            var project = access.Project;
            var slug = environment ?? EnvironmentSlug.Development;
            model = QueryPlaceholders.Resolve(model, PageEndpoints.ReaderOf(context, project, slug, groups, timeZone));
            // A model limited to User Groups is read only by them, and the files only as the File
            // Category grants let the caller see them (S6b step 4c): once its joins are worked out.
            var mayRead = PageEndpoints.MayRead(access, slug, context);
            var limit = PageEndpoints.LimitFiles(access, slug, context);
            if (!string.IsNullOrEmpty(dataSource))
                await mayRead([model.Source, .. model.Joins.Select(j => j.Source)]);
            var (translated, result) = string.IsNullOrEmpty(dataSource)
                ? await queries.RunAsync(project, model, slug, token, async expanded =>
                {
                    await mayRead([expanded.Source, .. expanded.Joins.Select(j => j.Source)]);
                    await limit(expanded);
                })
                : await databases.RunAsync(project, slug, await databases.SourceAsync(project, slug, dataSource, token), model, token);
            return Results.Ok(new { query = Translation(translated), result });
        });

        query.MapPost("/raw", async (string id, RawQueryRequest request, ProjectService projects, QueryService queries, DatabaseReads databases,
            HttpContext context, CancellationToken token) =>
        {
            if (string.IsNullOrEmpty(request.DataSource))
            {
                var access = Access(projects, context, id);
                return Results.Ok(await queries.RunRawAsync(access.Project, access.Role, request.Text, request.AllowWrites, request.Environment, token));
            }
            // An External Data Source's database is the other application's: Builders read it, and nothing here changes it.
            var builder = projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), ProjectRole.Builder);
            if (request.AllowWrites)
                throw new GearsException(GearsError.Forbidden, $"Queries don't change {request.DataSource}: it's another application's database. Gears only reads it here.");
            var slug = request.Environment ?? EnvironmentSlug.Development;
            return Results.Ok(await databases.RunRawAsync(builder.Project, slug, await databases.SourceAsync(builder.Project, slug, request.DataSource, token), request.Text, token));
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
