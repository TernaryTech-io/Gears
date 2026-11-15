using System.Text;
using System.Text.Json;
using Microsoft.Net.Http.Headers;
using Ternary.Data;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.ApiDocs;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Publishes the API documentation, or stops publishing it.</summary>
public sealed record ApiDocumentationRequest(bool Enabled);

/// <summary>An environment's API documentation, as members see it.</summary>
/// <param name="Published">Whether anyone with <paramref name="Address"/> reads it (<c>.gears/api.json</c> at the environment's commit).</param>
/// <param name="Address">Where it's published: <c>/docs/{environment}/{stub}</c>.</param>
/// <param name="Commit">The commit it describes; <see langword="null"/> while the environment has none.</param>
/// <param name="Release">The environment's release then (<c>v12</c>).</param>
/// <param name="BuiltAt">When its document last changed.</param>
/// <param name="Reason">Why it was built: <c>applied</c> or <c>requested</c>.</param>
/// <param name="Hash">Its document's hash.</param>
/// <param name="Spec">The OpenAPI document.</param>
public sealed record ApiDocsDto(bool Published, string Address, string? Commit, string? Release, DateTime? BuiltAt, string? Reason, string? Hash, JsonElement? Spec);

internal static class ApiDocsEndpoints
{
    /// <summary>
    /// The API documentation for members: <c>PUT /api/projects/{id}/api-builder/documentation</c>
    /// publishes it (Builders; a commit, like the endpoints' save), and
    /// <c>/api/projects/{id}/environments/{kind}/api-docs</c> reads it, published or not (Viewer),
    /// with <c>…/openapi.json</c> and <c>…/openapi.yaml</c> to download.
    /// </summary>
    public static RouteGroupBuilder MapApiDocsEndpoints(this RouteGroupBuilder api)
    {
        api.MapPut("/projects/{id}/api-builder/documentation", async (string id, ApiDocumentationRequest request, ProjectService projects, ApiBuilderService apis,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await apis.SetDocumentationAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request.Enabled, token)))
            .RequireAuthorization();

        var docs = api.MapGroup("/projects/{id}/environments/{kind}/api-docs").RequireAuthorization();

        docs.MapGet("", async (string id, string kind, ProjectService projects, ApiDocsService service, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var environment = HostingEndpoints.Kind(kind);
            var spec = await service.GetAsync(project, environment, token);
            var address = $"/docs/{environment.Value}/{projects.AppStub(project)}";
            return Results.Ok(spec is null
                ? new ApiDocsDto(false, address, null, null, null, null, null, null)
                : new ApiDocsDto(spec.Published, address, spec.Commit, spec.Release, spec.BuiltAt, spec.Reason, spec.Hash, JsonDocument.Parse(spec.Json).RootElement.Clone()));
        });

        docs.MapGet("/openapi.{format:regex(^(json|yaml)$)}", async (string id, string kind, string format, ProjectService projects, ApiDocsService service,
            HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var environment = HostingEndpoints.Kind(kind);
            var spec = await service.GetAsync(project, environment, token)
                ?? throw new GearsException(GearsError.NotFound, $"The {environment} environment has no commit yet, so it has no API documentation.");
            return Download(context, spec, format, projects.AppStub(project));
        });

        return api;
    }

    /// <summary>
    /// <c>/docs/{environment}/{stub}/openapi.json</c> (and <c>.yaml</c>): the published
    /// documentation, for anyone, signed in or not. When it isn't published, or there's no such app
    /// or environment, the answer is the same 404, so the address doesn't tell which.
    /// </summary>
    public static WebApplication MapPublicApiDocs(this WebApplication app)
    {
        app.MapGet("/docs/{environment}/{stub}/openapi.{format:regex(^(json|yaml)$)}", async (string environment, string stub, string format,
            HttpContext context, ProjectService projects, ApiDocsService service, CancellationToken token) =>
        {
            var spec = EnvironmentSlug.TryParse(environment, out var slug) && projects.FindByStub(stub) is { } project
                ? await service.GetPublishedAsync(project, slug, token)
                : null;
            if (spec is null)
                throw new GearsException(GearsError.NotFound, "No API documentation is published here.");
            // Anyone may read it, from anywhere (an OpenAPI tool in a browser, say); nothing signed in is sent or needed.
            context.Response.Headers.AccessControlAllowOrigin = "*";
            return Download(context, spec, format, stub);
        }).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// The document as a download (<c>{stub}-{environment}-openapi.json</c>), with its hash as the
    /// ETag: a client asking again with <c>If-None-Match</c> gets 304 until it changes.
    /// </summary>
    private static IResult Download(HttpContext context, GearsApiSpec spec, string format, string stub)
    {
        var yaml = format == "yaml";
        var tag = new EntityTagHeaderValue($"\"{spec.Hash[..Math.Min(32, spec.Hash.Length)]}{(yaml ? "-yaml" : "")}\"");
        var headers = context.Response.GetTypedHeaders();
        headers.ETag = tag;
        headers.LastModified = new DateTimeOffset(DateTime.SpecifyKind(spec.BuiltAt, DateTimeKind.Utc));
        context.Response.Headers.CacheControl = "no-cache";
        if (context.Request.GetTypedHeaders().IfNoneMatch is { Count: > 0 } asked && asked.Any(t => t.Compare(tag, useStrongComparison: false)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = $"{stub}-{spec.Environment}-openapi.{format}" }.ToString();
        return yaml
            ? Results.Text(OpenApiBuilder.JsonToYaml(spec.Json), "application/yaml", Encoding.UTF8)
            : Results.Text(spec.Json, "application/json", Encoding.UTF8);
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
