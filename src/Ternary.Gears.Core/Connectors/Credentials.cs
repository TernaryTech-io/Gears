using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Connectors;

/// <summary>The kind of a credential: how it signs in.</summary>
public enum CredentialKind
{
    /// <summary>An API key, in a header or the query.</summary>
    ApiKey,
    /// <summary>A user name and password.</summary>
    Basic,
    /// <summary>A fixed bearer token.</summary>
    Bearer,
    /// <summary>Fields of the connector's own, signed in by its own code (S3's access key, OnBase).</summary>
    Custom,
    /// <summary>OAuth 2, client credentials: the client signs in as itself (<see cref="OAuth2ClientCredentialsBase"/>).</summary>
    OAuth2ClientCredentials,
    /// <summary>OAuth 2, authorization code: a person signs in once with Connect, and the server keeps the token fresh (<see cref="OAuth2SignInCredentials"/>).</summary>
    OAuth2AuthorizationCode
}

/// <summary>
/// Marks a class as a <b>credentials shape</b>: its public properties are the credential's
/// fields (<see cref="CredentialFieldAttribute"/>, <see cref="RequiredAttribute"/>,
/// <see cref="DisplayAttribute"/>). A credential of the shape is one Vault secret holding its
/// fields as JSON, marked with the shape's key (<see cref="CredentialJson"/>).
/// </summary>
/// <param name="key">What the Vault marks it with: unique among the shapes Gears knows.</param>
/// <param name="name">What the Studio calls it.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CredentialShapeAttribute(string key, string name) : Attribute
{
    /// <summary>What the Vault marks it with.</summary>
    public string Key { get; } = key;

    /// <summary>What the Studio calls it.</summary>
    public string Name { get; } = name;

    /// <summary>How it signs in.</summary>
    public CredentialKind Kind { get; set; } = CredentialKind.Custom;

    /// <summary>What it's for, and where to get one.</summary>
    public string? Description { get; set; }
}

/// <summary>
/// Marks a class or interface as standing for several credentials shapes: a capability, node or
/// options source that takes it accepts a credential of any of them. Google Drive's storage takes
/// a service account or a person's sign-in this way.
/// </summary>
/// <param name="shapes">The shapes' classes: each has <see cref="CredentialShapeAttribute"/> and is assignable to the marked type.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, Inherited = false)]
public sealed class CredentialShapesAttribute(params Type[] shapes) : Attribute
{
    /// <summary>The shapes' classes.</summary>
    public IReadOnlyList<Type> Shapes { get; } = shapes;
}

/// <summary>How the Studio treats one of a credential's fields.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class CredentialFieldAttribute : Attribute
{
    /// <summary>It's a secret: hidden as it's typed, and never shown or logged once saved.</summary>
    public bool Secret { get; set; }

    /// <summary>Help for people: where to find it.</summary>
    public string? Help { get; set; }
}

/// <summary>A credentials shape, as the Studio draws its form.</summary>
public sealed record CredentialShapeDescriptor(string Key, string Name, CredentialKind Kind, string? Description, Type Type,
    IReadOnlyList<CredentialFieldDescriptor> Fields, string? Connector);

/// <summary>A field of a credentials shape.</summary>
/// <param name="Name">Its JSON name.</param>
/// <param name="Label">What the form calls it.</param>
/// <param name="Type">Its value's type: text, number, boolean or choice.</param>
/// <param name="Secret">Whether it's a secret.</param>
/// <param name="Required">Whether it must be set.</param>
/// <param name="Help">Help for people.</param>
/// <param name="Options">For a choice: its values.</param>
/// <param name="Default">Its value when it isn't set.</param>
public sealed record CredentialFieldDescriptor(string Name, string Label, string Type, bool Secret, bool Required, string? Help,
    IReadOnlyList<string>? Options, JsonNode? Default);

/// <summary>Where an API key goes.</summary>
public enum ApiKeyPlacement
{
    /// <summary>In a header.</summary>
    Header,
    /// <summary>In the query.</summary>
    Query
}

/// <summary>An API key: the built-in shape for <see cref="CredentialKind.ApiKey"/>.</summary>
[CredentialShape("apiKey", "API key", Kind = CredentialKind.ApiKey)]
public sealed class ApiKeyCredentials
{
    /// <summary>The key.</summary>
    [Required, CredentialField(Secret = true)]
    public string Key { get; set; } = "";

    /// <summary>Where it goes.</summary>
    [Display(Name = "Sent in")]
    public ApiKeyPlacement In { get; set; } = ApiKeyPlacement.Header;

    /// <summary>The header's or query value's name.</summary>
    [Required, Display(Name = "Name", Description = "The header's name (X-Api-Key) or the query value's (api_key).")]
    public string Name { get; set; } = "X-Api-Key";
}

/// <summary>A user name and password: the built-in shape for <see cref="CredentialKind.Basic"/>.</summary>
[CredentialShape("basic", "User name and password", Kind = CredentialKind.Basic)]
public sealed class BasicCredentials
{
    /// <summary>The user name.</summary>
    [Required, Display(Name = "User name")]
    public string User { get; set; } = "";

    /// <summary>The password.</summary>
    [Required, CredentialField(Secret = true)]
    public string Password { get; set; } = "";
}

/// <summary>A fixed bearer token: the built-in shape for <see cref="CredentialKind.Bearer"/>.</summary>
[CredentialShape("bearer", "Bearer token", Kind = CredentialKind.Bearer)]
public sealed class BearerCredentials
{
    /// <summary>The token.</summary>
    [Required, CredentialField(Secret = true)]
    public string Token { get; set; } = "";
}

/// <summary>Attaches a shape's credentials to a request: a connector's authentication functions, for REST calls.</summary>
/// <typeparam name="TCredentials">The credentials shape.</typeparam>
public interface ICredentialAuthentication<in TCredentials> where TCredentials : class
{
    /// <summary>Adds what signs the request in (a header, a query value, a signature).</summary>
    ValueTask ApplyAsync(HttpRequestMessage request, TCredentials credentials, CancellationToken token);
}

/// <summary>The result of testing a credential: whether it signs in, and why not.</summary>
/// <param name="Succeeded">Whether it signed in.</param>
/// <param name="Message">What happened, for people.</param>
public sealed record CredentialTestResult(bool Succeeded, string Message)
{
    /// <summary>It signed in.</summary>
    public static CredentialTestResult Success(string message = "Signed in.") => new(true, message);

    /// <summary>It didn't.</summary>
    public static CredentialTestResult Failure(string message) => new(false, message);

    /// <summary>
    /// What the test learned for fields left empty, by field name (an SFTP server's host key):
    /// the Studio puts them in the form, and saving keeps them. Trusted on first use, the way
    /// <c>ssh</c> asks once, so the message should show what to check.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Fill { get; init; }
}

/// <summary>Tests a shape's credentials against the outside system: the Studio's Test button.</summary>
/// <typeparam name="TCredentials">The credentials shape.</typeparam>
public interface ICredentialTest<in TCredentials> where TCredentials : class
{
    /// <summary>Tries to sign in with the credentials, changing nothing.</summary>
    Task<CredentialTestResult> TestAsync(TCredentials credentials, IServiceProvider services, CancellationToken token);
}

/// <summary>The built-in kinds' authentication: API key, Basic and Bearer.</summary>
public sealed class BuiltInAuthentication : ICredentialAuthentication<ApiKeyCredentials>, ICredentialAuthentication<BasicCredentials>,
    ICredentialAuthentication<BearerCredentials>
{
    /// <summary>The one instance.</summary>
    public static BuiltInAuthentication Instance { get; } = new();

    /// <inheritdoc/>
    public ValueTask ApplyAsync(HttpRequestMessage request, ApiKeyCredentials credentials, CancellationToken token)
    {
        if (credentials.In == ApiKeyPlacement.Header)
            request.Headers.TryAddWithoutValidation(credentials.Name, credentials.Key);
        else if (request.RequestUri is { } uri)
        {
            var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
            var query = $"{Uri.EscapeDataString(credentials.Name)}={Uri.EscapeDataString(credentials.Key)}";
            request.RequestUri = new Uri(uri.OriginalString + separator + query, uri.IsAbsoluteUri ? UriKind.Absolute : UriKind.Relative);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask ApplyAsync(HttpRequestMessage request, BasicCredentials credentials, CancellationToken token)
    {
        var pair = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.User}:{credentials.Password}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", pair);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask ApplyAsync(HttpRequestMessage request, BearerCredentials credentials, CancellationToken token)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Token);
        return ValueTask.CompletedTask;
    }

    /// <summary>Applies any of the built-in shapes' credentials.</summary>
    /// <exception cref="ArgumentException">They aren't one of the built-in shapes.</exception>
    public ValueTask ApplyAsync(HttpRequestMessage request, object credentials, CancellationToken token) => credentials switch
    {
        ApiKeyCredentials key => ApplyAsync(request, key, token),
        BasicCredentials basic => ApplyAsync(request, basic, token),
        BearerCredentials bearer => ApplyAsync(request, bearer, token),
        _ => throw new ArgumentException($"{credentials.GetType().Name} isn't a built-in credentials shape.", nameof(credentials))
    };
}

/// <summary>
/// A credential as the Vault keeps it: its fields as JSON (camelCase), with <c>"$shape"</c> naming
/// its shape.
/// </summary>
public static class CredentialJson
{
    /// <summary>The JSON property naming the shape.</summary>
    public const string ShapeProperty = "$shape";

    /// <summary>How fields are written: camelCase, enums as camelCase text.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>The shape key of a shape's class.</summary>
    /// <exception cref="ArgumentException">The class has no <see cref="CredentialShapeAttribute"/>.</exception>
    public static string ShapeOf(Type type)
        => (type.GetCustomAttributes(typeof(CredentialShapeAttribute), false).FirstOrDefault() as CredentialShapeAttribute)?.Key
           ?? throw new ArgumentException($"{type.Name} isn't a credentials shape: give it [CredentialShape].", nameof(type));

    /// <summary>
    /// The shape classes a type takes: the type itself when it's a shape, or those its
    /// <see cref="CredentialShapesAttribute"/> lists.
    /// </summary>
    /// <exception cref="ArgumentException">The type is neither, or a listed class isn't a shape assignable to it.</exception>
    public static IReadOnlyList<Type> ShapeTypesOf(Type type)
    {
        if (type.GetCustomAttributes(typeof(CredentialShapeAttribute), false).Length > 0)
            return [type];
        if (type.GetCustomAttributes(typeof(CredentialShapesAttribute), false).FirstOrDefault() is not CredentialShapesAttribute several || several.Shapes.Count == 0)
            throw new ArgumentException($"{type.Name} isn't a credentials shape: give it [CredentialShape], or [CredentialShapes] naming its shapes.", nameof(type));
        foreach (var shape in several.Shapes)
        {
            if (!type.IsAssignableFrom(shape))
                throw new ArgumentException($"{shape.Name}, one of {type.Name}'s shapes, isn't a {type.Name}.", nameof(type));
            ShapeOf(shape);
        }
        return several.Shapes;
    }

    /// <summary>The shape keys a type takes (<see cref="ShapeTypesOf"/>), separated by commas: what a capability's descriptor and a credential picker's <c>Kinds</c> hold.</summary>
    public static string ShapesOf(Type type) => string.Join(',', ShapeTypesOf(type).Select(ShapeOf));

    /// <summary>The Vault value for credentials.</summary>
    public static string Write<TCredentials>(TCredentials credentials) where TCredentials : class
    {
        var json = JsonSerializer.SerializeToNode(credentials, credentials.GetType(), Options)!.AsObject();
        json.Insert(0, ShapeProperty, ShapeOf(credentials.GetType()));
        if (credentials is OAuth2SignInCredentials { Token: { } token })
            json[OAuth2.TokenProperty] = JsonSerializer.SerializeToNode(token, Options);
        return json.ToJsonString();
    }

    /// <summary>The shape key a Vault value is marked with; null when it isn't a credential.</summary>
    public static string? ShapeIn(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart()[0] != '{')
            return null;
        try
        {
            return JsonNode.Parse(value) is JsonObject json && json[ShapeProperty] is JsonValue shape && shape.TryGetValue<string>(out var key) ? key : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a Vault value into a shape, checking it's that shape's and its required fields are set.</summary>
    /// <param name="name">The credential's name, for errors.</param>
    /// <param name="value">The Vault value.</param>
    /// <param name="type">The shape's class.</param>
    /// <exception cref="GearsException">It isn't a credential of the shape, or a required field is empty.</exception>
    public static object Read(string name, string value, Type type)
    {
        var shapes = ShapeTypesOf(type);
        var shape = string.Join(" or ", shapes.Select(ShapeOf));
        JsonObject json;
        try
        {
            json = JsonNode.Parse(value) as JsonObject ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new GearsException(GearsError.Validation, $"The Vault secret {name} isn't a credential: set it again as a {shape} credential.");
        }
        var marked = json[ShapeProperty]?.GetValue<string>();
        type = shapes.FirstOrDefault(s => string.Equals(marked, ShapeOf(s), StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.Validation, $"The Vault secret {name} is a {marked ?? "plain"} credential, not a {shape} one.");
        shape = ShapeOf(type);
        json.Remove(ShapeProperty);
        var kept = json[OAuth2.TokenProperty];
        json.Remove(OAuth2.TokenProperty);
        object credentials;
        try
        {
            credentials = json.Deserialize(type, Options) ?? throw new JsonException();
        }
        catch (JsonException e)
        {
            throw new GearsException(GearsError.Validation, $"The credential {name} can't be read as {shape}: {e.Message}");
        }
        var missing = type.GetProperties()
            .Where(p => p.GetCustomAttributes(typeof(RequiredAttribute), true).Length > 0 && p.GetValue(credentials) is null or "")
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .ToList();
        if (missing.Count > 0)
            throw new GearsException(GearsError.Validation, $"The credential {name} has no {string.Join(", ", missing)}.");
        if (credentials is OAuth2SignInCredentials signIn)
        {
            signIn.CredentialName = name;
            signIn.Token = kept is JsonObject token ? token.Deserialize<OAuth2Token>(Options) : null;
        }
        return credentials;
    }
}

/// <summary>
/// The environment's credentials, read from its Vault into their shapes. Node types,
/// capabilities and options take it in their constructors; a definition only ever names a
/// credential.
/// </summary>
public interface IConnectorCredentials
{
    /// <summary>The credential, read into its shape.</summary>
    /// <param name="name">The credential's Vault name.</param>
    /// <exception cref="GearsException">There's no such secret, it has no value, or it isn't a credential of the shape.</exception>
    TCredentials Get<TCredentials>(string name) where TCredentials : class;

    /// <inheritdoc cref="Get{TCredentials}"/>
    /// <param name="name">The credential's Vault name.</param>
    /// <param name="type">The shape's class.</param>
    object Get(string name, Type type);
}

/// <summary><see cref="IConnectorCredentials"/> over the environment's Vault (<see cref="IGearsSecrets"/>).</summary>
/// <param name="secrets">The environment's Vault.</param>
public sealed class VaultCredentials(IGearsSecrets secrets) : IConnectorCredentials
{
    /// <inheritdoc/>
    public TCredentials Get<TCredentials>(string name) where TCredentials : class => (TCredentials)Get(name, typeof(TCredentials));

    /// <inheritdoc/>
    public object Get(string name, Type type)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new GearsException(GearsError.Validation, $"No {string.Join(" or ", CredentialJson.ShapeTypesOf(type).Select(CredentialJson.ShapeOf))} credential was chosen.");
        var value = secrets.Reveal(name)
            ?? throw new GearsException(GearsError.Validation, $"The Vault secret {name} has no value in this environment.");
        return CredentialJson.Read(name, value, type);
    }
}
