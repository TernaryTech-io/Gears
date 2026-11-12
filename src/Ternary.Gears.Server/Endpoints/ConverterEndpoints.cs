using Ternary.Data;
using Ternary.Gears.Converters;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Saves the project's Converters, in order: those left out are removed.</summary>
public sealed record SaveConvertersRequest(List<ConverterDefinition>? Converters);

/// <summary>Runs a Converter, as it's being edited (saved or not), on sample values.</summary>
public sealed record TestConverterRequest(ConverterDefinition? Converter, List<string?>? Values);

/// <summary>What the Converter made of one sample value.</summary>
/// <param name="Value">The converted value as text, the same in every culture; null when empty or failed.</param>
public sealed record ConverterTestResult(string? Input, bool Success, string? Value, string? Problem, IReadOnlyList<ConverterStep> Steps);

/// <summary>A culture a Converter can read with.</summary>
public sealed record ConverterCultureDto(string Name, string Label);

/// <summary>What a Converter can be set up with: the cultures, and the number and date styles.</summary>
public sealed record ConverterOptionsDto(IReadOnlyList<ConverterCultureDto> Cultures, IReadOnlyList<string> NumberStyles, IReadOnlyList<string> DateStyles);

internal static class ConverterEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/converters</c>: the project's Converters (Schema › Converters). Anyone
    /// on the project reads them; Builders change them. <c>/api/converters/options</c>: what a
    /// Converter can be set up with.
    /// </summary>
    public static RouteGroupBuilder MapConverterEndpoints(this RouteGroupBuilder api)
    {
        var converters = api.MapGroup("/projects/{id}/converters").RequireAuthorization();

        converters.MapGet("", async (string id, ProjectService projects, ConverterService service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token)));

        converters.MapPut("", async (string id, SaveConvertersRequest request, ProjectService projects, ConverterService service, HttpContext context, CancellationToken token) =>
        {
            var saved = await service.SaveAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request.Converters ?? [], token);
            return saved.Issues.Count > 0
                ? Results.Json(new { error = "invalid_converters", title = "Some Converters have problems.", saved.Issues }, statusCode: StatusCodes.Status400BadRequest)
                : Results.Ok(saved.State);
        });

        // The Test panel: the Converter being edited, on up to 50 sample values. Nothing is saved.
        converters.MapPost("/test", (string id, TestConverterRequest request, ProjectService projects, HttpContext context) =>
        {
            Access(projects, context, id, ProjectRole.Viewer);
            if (request.Converter is null)
                throw new GearsException(GearsError.Validation, "Send the Converter to test.");
            var values = request.Values ?? [];
            if (values.Count > 50 || values.Any(v => v is { Length: > 1000 }))
                throw new GearsException(GearsError.Validation, "Test at most 50 values, each at most 1,000 characters.");
            var converter = ConverterSettings.Normalize(new ConvertersFile { Converters = [request.Converter] }).Converters[0];
            // Its name isn't needed to test it.
            if (converter.Name.Length == 0)
                converter.Name = "Test";
            var issues = ConverterSettings.Validate(new ConvertersFile { Converters = [converter] });
            if (issues.Count > 0)
                return Results.Json(new { error = "invalid_converters", title = "The Converter has problems.", issues }, statusCode: StatusCodes.Status400BadRequest);
            var runner = new ConverterRunner(converter);
            return Results.Ok(values.Select(v =>
            {
                var result = runner.Run(v);
                return new ConverterTestResult(v, result.Success, result.Shown, result.Problem, result.Steps);
            }).ToList());
        });

        api.MapGet("/converters/options", () => Results.Ok(new ConverterOptionsDto(
            [.. ConverterSettings.Cultures().Select(c => new ConverterCultureDto(c.Name, c.Label))],
            ConverterSettings.NumberStyleFlags, ConverterSettings.DateStyleFlags))).RequireAuthorization();

        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
