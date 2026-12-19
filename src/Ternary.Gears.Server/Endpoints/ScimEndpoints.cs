using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>
/// The SCIM 2.0 server identity providers provision through (Authentication plan, AU9), at
/// <c>/scim/v2</c>: Users and Groups, and what describes them. A provider authenticates with its
/// own bearer token (Settings › Sign-in), never a user's, and sees only the users linked to it.
/// </summary>
internal static class ScimEndpoints
{
    /// <summary>Where SCIM is served.</summary>
    public const string BasePath = "/scim/v2";

    private const string ContentType = "application/scim+json";

    public static IEndpointRouteBuilder MapScimEndpoints(this IEndpointRouteBuilder app)
    {
        var scim = app.MapGroup(BasePath);

        scim.MapGet("/Users", (string? filter, int? startIndex, int? count, ScimService service, HttpContext context) =>
            Run(context, provider => Ok(service.ListUsers(provider, filter, startIndex, count, Base(context)))));
        scim.MapGet("/Users/{id}", (string id, ScimService service, HttpContext context) =>
            Run(context, provider => Ok(service.GetUser(provider, id, Base(context)))));
        scim.MapPost("/Users", (ScimService service, HttpContext context) =>
            RunWithBody(context, (provider, body) => Created(service.CreateUser(provider, body, Base(context)))));
        scim.MapPut("/Users/{id}", (string id, ScimService service, HttpContext context) =>
            RunWithBody(context, (provider, body) => Ok(service.ReplaceUser(provider, id, body, Base(context)))));
        scim.MapPatch("/Users/{id}", (string id, ScimService service, HttpContext context) =>
            RunWithBody(context, (provider, body) => Ok(service.PatchUser(provider, id, body, Base(context)))));
        scim.MapDelete("/Users/{id}", (string id, ScimService service, HttpContext context) =>
            Run(context, provider =>
            {
                service.DeleteUser(provider, id);
                return Results.NoContent();
            }));

        scim.MapGet("/Groups", (string? filter, int? startIndex, int? count, string? excludedAttributes, ScimService service, HttpContext context) =>
            Run(context, provider => Ok(service.ListGroups(provider, filter, startIndex, count, Base(context), WithMembers(excludedAttributes)))));
        scim.MapGet("/Groups/{id}", (string id, string? excludedAttributes, ScimService service, HttpContext context) =>
            Run(context, provider => Ok(service.GetGroup(provider, id, Base(context), WithMembers(excludedAttributes)))));
        scim.MapPost("/Groups", (ScimService service, HttpContext context) =>
            RunWithBody(context, (provider, body) => Created(service.CreateGroup(provider, body, Base(context)))));
        scim.MapPut("/Groups/{id}", (string id, ScimService service, HttpContext context) =>
            RunWithBody(context, (provider, body) => Ok(service.ReplaceGroup(provider, id, body, Base(context)))));
        scim.MapPatch("/Groups/{id}", (string id, string? excludedAttributes, ScimService service, HttpContext context) =>
            RunWithBody(context, (provider, body) => Ok(service.PatchGroup(provider, id, body, Base(context), WithMembers(excludedAttributes)))));
        scim.MapDelete("/Groups/{id}", (string id, ScimService service, HttpContext context) =>
            Run(context, provider =>
            {
                service.DeleteGroup(provider, id);
                return Results.NoContent();
            }));

        // (A ScimService parameter keeps these off MapGet's RequestDelegate overload, which would drop the result.)
        scim.MapGet("/ServiceProviderConfig", (ScimService _, HttpContext context) => Run(context, _ => Ok(ServiceProviderConfig(context))));
        scim.MapGet("/ResourceTypes", (ScimService _, HttpContext context) => Run(context, _ => Ok(List(ResourceTypes(context)))));
        scim.MapGet("/Schemas", (ScimService _, HttpContext context) => Run(context, _ => Ok(List(Schemas()))));
        scim.MapFallback((HttpContext context) => Error(404, "No such SCIM endpoint."));
        return app;
    }

    private static Task<IResult> Run(HttpContext context, Func<IdentityProvider, IResult> action)
        => RunAsync(context, provider => Task.FromResult(action(provider)));

    private static Task<IResult> RunWithBody(HttpContext context, Func<IdentityProvider, JsonObject, IResult> action)
        => RunAsync(context, async provider =>
        {
            JsonNode? body;
            try
            {
                body = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                throw new ScimException(400, "The body isn't JSON.", "invalidSyntax");
            }
            return action(provider, body as JsonObject ?? throw new ScimException(400, "The body is a JSON object.", "invalidSyntax"));
        });

    private static async Task<IResult> RunAsync(HttpContext context, Func<IdentityProvider, Task<IResult>> action)
    {
        try
        {
            var provider = context.RequestServices.GetRequiredService<ScimService>().Authenticate(context.Request.Headers.Authorization.ToString());
            return await action(provider);
        }
        catch (ScimException e)
        {
            return Error(e.Status, e.Message, e.ScimType);
        }
        catch (GearsException e)
        {
            return e.Error switch
            {
                GearsError.Validation => Error(400, e.Message, "invalidValue"),
                GearsError.Conflict => Error(409, e.Message, "uniqueness"),
                GearsError.NotFound => Error(404, e.Message),
                GearsError.LicenseLimit or GearsError.LicenseExpired or GearsError.Forbidden => Error(403, e.Message),
                _ => Error(500, e.Message)
            };
        }
    }

    private static IResult Ok(JsonObject resource) => Json(resource, StatusCodes.Status200OK);

    private static IResult Created(JsonObject resource)
    {
        var result = Json(resource, StatusCodes.Status201Created);
        return resource["meta"]?["location"]?.GetValue<string>() is { } location ? new Located(result, location) : result;
    }

    private static IResult Json(JsonObject body, int status) => Results.Text(body.ToJsonString(), ContentType, Encoding.UTF8, status);

    private static IResult Error(int status, string detail, string? scimType = null)
    {
        var body = new JsonObject { ["schemas"] = new JsonArray(ScimService.ErrorSchema), ["status"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture), ["detail"] = detail };
        if (scimType is not null)
            body["scimType"] = scimType;
        return Json(body, status);
    }

    /// <summary>A result with a <c>Location</c> header, as a created resource's is.</summary>
    private sealed class Located(IResult inner, string location) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.Location = location;
            return inner.ExecuteAsync(httpContext);
        }
    }

    private static bool WithMembers(string? excludedAttributes)
        => excludedAttributes is null || !excludedAttributes.Split(',').Any(a => a.Trim().Equals("members", StringComparison.OrdinalIgnoreCase));

    private static string Base(HttpContext context) => IdentityProviderSchemes.PublicBase(context) + BasePath;

    private static JsonObject List(JsonArray resources) => new()
    {
        ["schemas"] = new JsonArray(ScimService.ListSchema),
        ["totalResults"] = resources.Count,
        ["startIndex"] = 1,
        ["itemsPerPage"] = resources.Count,
        ["Resources"] = resources
    };

    private static JsonObject ServiceProviderConfig(HttpContext context) => new()
    {
        ["schemas"] = new JsonArray("urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig"),
        ["patch"] = new JsonObject { ["supported"] = true },
        ["bulk"] = new JsonObject { ["supported"] = false, ["maxOperations"] = 0, ["maxPayloadSize"] = 0 },
        ["filter"] = new JsonObject { ["supported"] = true, ["maxResults"] = ScimService.MaxPage },
        ["changePassword"] = new JsonObject { ["supported"] = false },
        ["sort"] = new JsonObject { ["supported"] = false },
        ["etag"] = new JsonObject { ["supported"] = false },
        ["authenticationSchemes"] = new JsonArray(new JsonObject
        {
            ["type"] = "oauthbearertoken", ["name"] = "Bearer token",
            ["description"] = "The provider's SCIM token, made in Gears' Settings › Sign-in.", ["primary"] = true
        }),
        ["meta"] = new JsonObject { ["resourceType"] = "ServiceProviderConfig", ["location"] = Base(context) + "/ServiceProviderConfig" }
    };

    private static JsonArray ResourceTypes(HttpContext context) =>
    [
        new JsonObject
        {
            ["schemas"] = new JsonArray("urn:ietf:params:scim:schemas:core:2.0:ResourceType"),
            ["id"] = "User", ["name"] = "User", ["endpoint"] = "/Users", ["schema"] = ScimService.UserSchema,
            ["meta"] = new JsonObject { ["resourceType"] = "ResourceType", ["location"] = Base(context) + "/ResourceTypes/User" }
        },
        new JsonObject
        {
            ["schemas"] = new JsonArray("urn:ietf:params:scim:schemas:core:2.0:ResourceType"),
            ["id"] = "Group", ["name"] = "Group", ["endpoint"] = "/Groups", ["schema"] = ScimService.GroupSchema,
            ["meta"] = new JsonObject { ["resourceType"] = "ResourceType", ["location"] = Base(context) + "/ResourceTypes/Group" }
        }
    ];

    /// <summary>The attributes Gears keeps, in brief: the rest of what a provider sends is passed over.</summary>
    private static JsonArray Schemas()
    {
        static JsonObject Attribute(string name, string type, bool required = false, string uniqueness = "none", bool multi = false)
            => new()
            {
                ["name"] = name, ["type"] = type, ["multiValued"] = multi, ["required"] = required, ["caseExact"] = false,
                ["mutability"] = name == "id" ? "readOnly" : "readWrite", ["returned"] = "default", ["uniqueness"] = uniqueness
            };
        return
        [
            new JsonObject
            {
                ["id"] = ScimService.UserSchema, ["name"] = "User", ["description"] = "A Gears user, linked to the provider by externalId.",
                ["attributes"] = new JsonArray(
                    Attribute("userName", "string", required: true, uniqueness: "server"),
                    Attribute("externalId", "string", required: true, uniqueness: "server"),
                    Attribute("displayName", "string"),
                    Attribute("name", "complex"),
                    Attribute("emails", "complex", multi: true),
                    Attribute("active", "boolean"),
                    Attribute("groups", "complex", multi: true))
            },
            new JsonObject
            {
                ["id"] = ScimService.GroupSchema, ["name"] = "Group", ["description"] = "A provider's group, which counts through its group mappings.",
                ["attributes"] = new JsonArray(
                    Attribute("displayName", "string", required: true, uniqueness: "server"),
                    Attribute("externalId", "string"),
                    Attribute("members", "complex", multi: true))
            }
        ];
    }
}
