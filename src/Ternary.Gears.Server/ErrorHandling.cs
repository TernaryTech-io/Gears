using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Ternary.Gears.Server;

/// <summary>Turns <see cref="GearsException"/>s into problem details; anything else is a 500 with no details.</summary>
internal static class ErrorHandling
{
    /// <summary>The HTTP status for each error.</summary>
    public static int StatusOf(GearsError error) => error switch
    {
        GearsError.Validation => StatusCodes.Status400BadRequest,
        GearsError.NotFound => StatusCodes.Status404NotFound,
        GearsError.Conflict => StatusCodes.Status409Conflict,
        GearsError.Unauthorized => StatusCodes.Status401Unauthorized,
        GearsError.SetupRequired => StatusCodes.Status409Conflict,
        GearsError.Platform => StatusCodes.Status502BadGateway,
        GearsError.Unavailable => StatusCodes.Status503ServiceUnavailable,
        GearsError.Busy => StatusCodes.Status429TooManyRequests,
        GearsError.Gone => StatusCodes.Status410Gone,
        _ => StatusCodes.Status403Forbidden
    };

    /// <summary>The exception handler: writes the problem for the request's exception.</summary>
    public static Task WriteProblemAsync(HttpContext context)
    {
        var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        if (exception is GearsException gears)
            return WriteAsync(context, gears);
        if (exception is BadHttpRequestException bad)
            return WriteAsync(context, new GearsException(GearsError.Validation, bad.Message));
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Ternary.Gears.Server")
            .LogError(exception, "Unhandled error on {Method} {Path}.", context.Request.Method, context.Request.Path);
        return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Something went wrong on the server.").ExecuteAsync(context);
    }

    /// <summary>Writes <paramref name="exception"/> as problem details with an <c>error</c> code.</summary>
    public static Task WriteAsync(HttpContext context, GearsException exception, string? code = null)
    {
        var problem = new ProblemDetails
        {
            Status = StatusOf(exception.Error),
            Title = exception.Message
        };
        problem.Extensions["error"] = code ?? ToCode(exception.Error);
        return Results.Problem(problem).ExecuteAsync(context);
    }

    private static string ToCode(GearsError error)
        => string.Concat(error.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? $"_{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
}
