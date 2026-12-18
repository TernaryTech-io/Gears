using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;
using Expr = Ternary.Gears.Expressions.Expressions;

namespace Ternary.Gears.Connectors.Box;

/// <summary>Whether a Box id is a file's or a folder's: Box asks for it with each.</summary>
public enum BoxItemKind
{
    /// <summary>A file.</summary>
    File,
    /// <summary>A folder.</summary>
    Folder
}

/// <summary>What the Box nodes share: the credential, settings with <c>{{ }}</c> worked out per item, and a client.</summary>
public abstract class BoxNode<TSettings>(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options)
    : Node<TSettings> where TSettings : BoxNodeSettings, new()
{
    /// <summary>Whether it's an Execute step, which changes nothing.</summary>
    protected bool DryRun => options?.DryRun == true;

    /// <summary>A client for the node's credential.</summary>
    protected BoxClient Client() => BoxClient.For(credentials.Get<IBoxCredentials>(Settings.Credential), services);

    /// <summary>A setting's text with its <c>{{ }}</c> worked out for the item.</summary>
    protected static string Render(NodeContext context, string? text)
        => string.IsNullOrWhiteSpace(text) ? "" : Expr.Render(text, Expr.NamesOf(context.State.Values)).Trim();

    /// <summary>The file or folder the settings name, worked out for the item, looked up in Box.</summary>
    /// <exception cref="BoxException">It isn't an id, or isn't there.</exception>
    protected async Task<BoxItem> TargetAsync(NodeContext context, BoxClient client)
    {
        var id = Render(context, Settings.Item);
        if (!BoxClient.ValidId(id))
            throw new BoxException(System.Net.HttpStatusCode.BadRequest, "bad_request", $"Name the {Kind} by its id, a number (a storage's entries carry it as their id): '{id}'.");
        return (Settings.Kind == BoxItemKind.Folder ? await client.FolderAsync(id, context.Cancellation) : await client.FileAsync(id, context.Cancellation))
            ?? throw new BoxException(System.Net.HttpStatusCode.NotFound, "not_found", $"Box has no {Kind} {id}, or the credential can't see it.");
    }

    private string Kind => Settings.Kind == BoxItemKind.Folder ? "folder" : "file";

    /// <inheritdoc/>
    public sealed override async Task<NodeResult> RunAsync(NodeContext context)
    {
        try
        {
            return await RunBoxAsync(context);
        }
        catch (BoxException e)
        {
            return Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or Expressions.ExpressionException or Ternary.Data.FileStorageException)
        {
            return Failure(e.Message);
        }
    }

    /// <summary>What the node does; Box's refusals become the node's failure.</summary>
    protected abstract Task<NodeResult> RunBoxAsync(NodeContext context);
}

/// <summary>What every Box node's settings have: the credential, and the file or folder.</summary>
public abstract class BoxNodeSettings
{
    /// <summary>The Box credential.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = BoxConnector.CredentialKinds)]
    public string Credential { get; set; } = "";

    /// <summary>Whether the id is a file's or a folder's.</summary>
    [Display(Name = "Kind", Description = "Whether the id is a file's or a folder's.")]
    public BoxItemKind Kind { get; set; } = BoxItemKind.File;

    /// <summary>The file's or folder's id.</summary>
    [Required, Display(Name = "Id", Description = "The file's or folder's id. A Box storage's entries carry it as their id: {{ file.id }}."), Picks(SettingPicks.Template)]
    public string Item { get; set; } = "";
}

/// <summary>Who a Box shared link lets in.</summary>
public enum BoxLinkAccess
{
    /// <summary>People in the company.</summary>
    Company,
    /// <summary>Anyone with the link (when the enterprise allows it).</summary>
    Open,
    /// <summary>Only people it's shared with already.</summary>
    Collaborators
}

/// <summary>The Share link node's settings.</summary>
public sealed class BoxShareLinkSettings : BoxNodeSettings
{
    /// <summary>Who the link lets in.</summary>
    [Display(Name = "For", Description = "People in the company, anyone with the link (when the enterprise allows it), or only people it's shared with.")]
    public BoxLinkAccess Access { get; set; } = BoxLinkAccess.Company;

    /// <summary>The value the link goes into.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "link";
}

/// <summary>Gives a file or folder a shared link, or changes who its link lets in.</summary>
[NodeType("Box: Share link", Key = "box.share-link", Category = "Box",
    Description = "Gives a Box file or folder a shared link, for the company, anyone with it, or the people it's shared with.")]
public sealed class BoxShareLinkNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : BoxNode<BoxShareLinkSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunBoxAsync(NodeContext context)
    {
        var access = Settings.Access.ToString().ToLowerInvariant();
        using var client = Client();
        var item = await TargetAsync(context, client);
        if (DryRun)
            return Success($"{item.Name} would get a shared link for {Who(access)} (an Execute step makes nothing).");
        var shared = await client.UpdateAsync(item, new JsonObject { ["shared_link"] = new JsonObject { ["access"] = access } }, context.Cancellation);
        var url = shared.SharedLink?.Url ?? throw new BoxException(System.Net.HttpStatusCode.OK, null, $"Box gave {item.Name} no shared link.");
        context.State.Set(Settings.Into, new JsonObject
        {
            ["url"] = url,
            ["access"] = shared.SharedLink.Access ?? access,
            ["id"] = shared.Id,
            ["name"] = shared.Name
        });
        return Success($"Shared {shared.Name} with a link for {Who(shared.SharedLink.Access ?? access)}.");
    }

    private static string Who(string access) => access switch
    {
        "open" => "anyone with it",
        "collaborators" => "the people it's shared with",
        _ => "the company"
    };
}

/// <summary>The Set metadata node's settings.</summary>
public sealed class BoxSetMetadataSettings : BoxNodeSettings
{
    /// <summary>The template's key; <c>properties</c> for free-form keys.</summary>
    [Required, Display(Name = "Template", Description = "The metadata template's key (in the Admin Console: Content › Metadata), or properties for free-form keys.")]
    public string Template { get; set; } = "properties";

    /// <summary>The fields to set, by their keys.</summary>
    [Picks(SettingPicks.Pairs)]
    [Display(Name = "Fields", Description = "Each field by its key, and its value from text or {{ }}. In a template, numbers are sent as such; an empty value takes the field away.")]
    public List<NamedValue> Fields { get; set; } = [];

    /// <summary>The value the metadata goes into, as it is after.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "metadata";
}

/// <summary>Sets a Box file's or folder's metadata: an enterprise template's fields, or free-form properties.</summary>
[NodeType("Box: Set metadata", Key = "box.set-metadata", Category = "Box",
    Description = "Sets a Box file's or folder's metadata: the fields of one of the enterprise's templates, or free-form properties.")]
public sealed class BoxSetMetadataNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : BoxNode<BoxSetMetadataSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunBoxAsync(NodeContext context)
    {
        var template = Settings.Template.Trim();
        if (template.Length == 0)
            return Failure("Name the template, or properties for free-form keys.");
        var free = template == BoxStorageProvider.PropertiesTemplate;
        Dictionary<string, JsonNode?> values = new(StringComparer.Ordinal);
        foreach (var field in Settings.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Name)))
        {
            var key = field.Name.Trim();
            if (!BoxStorageProvider.ValidPropertyKey(key))
                return Failure($"'{key}' can't be a Box metadata key: give 1 to 256 characters, not starting with $.");
            var text = Render(context, field.Value);
            values[key] = text.Length == 0 ? null : free ? JsonValue.Create(text) : Value(text);
        }
        if (values.Count == 0)
            return Failure("Name a field to set.");
        using var client = Client();
        var item = await TargetAsync(context, client);
        if (DryRun)
            return Success($"{values.Count} field{(values.Count == 1 ? "" : "s")} of {item.Name} would be set (an Execute step sets nothing).");
        var scope = free ? BoxStorageProvider.PropertiesScope : "enterprise";
        var now = await client.SetMetadataAsync(item, scope, template, values, context.Cancellation);
        // Box's own keys ($id, $type…) stay out of what the pipeline sees.
        var fields = new JsonObject();
        foreach (var (key, value) in now.Where(p => !p.Key.StartsWith('$')))
            fields[key] = value?.DeepClone();
        context.State.Set(Settings.Into, fields);
        return Success($"Set {string.Join(", ", values.Keys)} on {item.Name}.");
    }

    /// <summary>A template field's value: a number as such, else the text (dates as Box wants them, RFC 3339).</summary>
    internal static JsonNode Value(string text)
        => double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            && !(text.Length > 1 && text[0] == '0' && text[1] != '.')
            ? JsonValue.Create(number)
            : JsonValue.Create(text);
}
