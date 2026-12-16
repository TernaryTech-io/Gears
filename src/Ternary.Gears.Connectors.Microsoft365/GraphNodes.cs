using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;
using Expr = Ternary.Gears.Expressions.Expressions;

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>What the OneDrive and SharePoint nodes share: the credential, settings with <c>{{ }}</c> worked out per item, and a client.</summary>
public abstract class GraphNode<TSettings>(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options)
    : Node<TSettings> where TSettings : GraphNodeSettings, new()
{
    /// <summary>Whether it's an Execute step, which changes nothing.</summary>
    protected bool DryRun => options?.DryRun == true;

    /// <summary>A client for the node's credential.</summary>
    protected GraphClient Client() => GraphClient.For(credentials.Get<IMicrosoftCredentials>(Settings.Credential), services);

    /// <summary>A setting's text with its <c>{{ }}</c> worked out for the item.</summary>
    protected static string Render(NodeContext context, string? text)
        => string.IsNullOrWhiteSpace(text) ? "" : Expr.Render(text, Expr.NamesOf(context.State.Values)).Trim();

    /// <summary>The drive and the item the settings name, worked out for the item.</summary>
    /// <exception cref="GraphException">Either is missing, or isn't an id.</exception>
    protected (string Drive, string Item) Target(NodeContext context, string? item)
    {
        var drive = Render(context, Settings.Drive);
        var id = Render(context, item);
        if (!GraphClient.ValidId(drive) || !GraphClient.ValidId(id))
            throw new GraphException(System.Net.HttpStatusCode.BadRequest, "invalidRequest",
                $"Name the drive and the file by their ids (a storage's files carry their drive's as {GraphStorageProvider.DriveIdProperty}): '{drive}', '{id}'.");
        return (drive, id);
    }

    /// <inheritdoc/>
    public sealed override async Task<NodeResult> RunAsync(NodeContext context)
    {
        try
        {
            return await RunGraphAsync(context);
        }
        catch (GraphException e)
        {
            return Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or Expressions.ExpressionException or Ternary.Data.FileStorageException)
        {
            return Failure(e.Message);
        }
    }

    /// <summary>What the node does; Graph's refusals become the node's failure.</summary>
    protected abstract Task<NodeResult> RunGraphAsync(NodeContext context);

    /// <summary>An item's details as the nodes put them in an item.</summary>
    protected static JsonObject Describe(GraphItem item, string drive) => new()
    {
        ["id"] = item.Id,
        ["name"] = item.Name,
        ["driveId"] = item.ParentReference?.DriveId ?? drive,
        ["isFolder"] = item.IsFolder,
        ["size"] = item.Size,
        ["modified"] = item.LastModifiedDateTime,
        ["folder"] = item.ParentReference?.Id,
        ["webUrl"] = item.WebUrl
    };
}

/// <summary>What every OneDrive and SharePoint node's settings have: the credential, and the drive.</summary>
public abstract class GraphNodeSettings
{
    /// <summary>The Microsoft credential.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = Microsoft365Connector.CredentialKinds)]
    public string Credential { get; set; } = "";

    /// <summary>The drive's id.</summary>
    [Required, Display(Name = "Drive id", Description = "The library's or OneDrive's id. A storage's files carry it as driveId: {{ file.properties.driveId }}."),
     Picks(SettingPicks.Template)]
    public string Drive { get; set; } = "";
}

/// <summary>The Export as PDF node's settings.</summary>
public sealed class GraphExportPdfSettings : GraphNodeSettings
{
    /// <summary>The file to convert.</summary>
    [Required, Display(Name = "File id", Description = "A Word, Excel, PowerPoint or other file OneDrive and SharePoint convert to PDF."), Picks(SettingPicks.Template)]
    public string File { get; set; } = "";

    /// <summary>The folder the PDF goes in.</summary>
    [Display(Name = "Folder id", Description = "Where the PDF goes, in the same drive; empty for the file's own folder."), Picks(SettingPicks.Template)]
    public string? Folder { get; set; }

    /// <summary>The PDF's name.</summary>
    [Display(Name = "Name", Description = "The PDF's name; empty for the file's, with .pdf in place of its extension."), Picks(SettingPicks.Template)]
    public string? Name { get; set; }

    /// <summary>Whether a PDF of that name is replaced.</summary>
    [Display(Name = "Replace", Description = "Replace a file of that name; otherwise one that's there stops the node.")]
    public bool Replace { get; set; }

    /// <summary>The value the PDF's details go into.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "pdf";
}

/// <summary>Saves a PDF of a file (Word, Excel, PowerPoint and more), converted by OneDrive or SharePoint.</summary>
[NodeType("OneDrive and SharePoint: Export as PDF", Key = "microsoft-365.export-pdf", Category = "OneDrive and SharePoint",
    Description = "Saves a PDF of a Word, Excel, PowerPoint or other file, converted by OneDrive or SharePoint: next to it, or in a folder.")]
public sealed class GraphExportPdfNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : GraphNode<GraphExportPdfSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunGraphAsync(NodeContext context)
    {
        var (drive, id) = Target(context, Settings.File);
        using var client = Client();
        var file = await client.GetAsync(drive, id, context.Cancellation);
        if (file is null)
            return Failure($"There's no file {id} in the drive, or the credential can't see it.");
        if (!file.IsFile)
            return Failure($"{file.Name} isn't a file: only files convert to PDF.");
        var folder = Render(context, Settings.Folder) is { Length: > 0 } f ? f : file.ParentReference?.Id
            ?? throw new GraphException(System.Net.HttpStatusCode.BadRequest, "invalidRequest", $"{file.Name} has no folder: give one.");
        var name = Render(context, Settings.Name) is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(file.Name) + ".pdf";
        if (DryRun)
            return Success($"{name} would be saved (an Execute step saves nothing).");
        if (!Settings.Replace && await client.ChildAsync(drive, folder, name, context.Cancellation) is { } there)
            return Failure($"{there.Name} is already there: turn on Replace, or give another name.");
        await using var pdf = await client.DownloadAsync(drive, file.Id, format: "pdf", token: context.Cancellation);
        var saved = await client.UploadAsync(drive, folder, name, pdf, null, Settings.Replace, context.Cancellation);
        context.State.Set(Settings.Into, Describe(saved, drive));
        return Success($"Saved {saved.Name}.");
    }
}

/// <summary>Who a sharing link lets in.</summary>
public enum GraphLinkScope
{
    /// <summary>People in the organization.</summary>
    Organization,
    /// <summary>Anyone with the link (if the tenant allows it).</summary>
    Anyone
}

/// <summary>What a sharing link lets people do.</summary>
public enum GraphLinkType
{
    /// <summary>Read it.</summary>
    View,
    /// <summary>Change it.</summary>
    Edit
}

/// <summary>The Share link node's settings.</summary>
public sealed class GraphShareLinkSettings : GraphNodeSettings
{
    /// <summary>The file or folder.</summary>
    [Required, Display(Name = "File id", Description = "The file or folder to link to."), Picks(SettingPicks.Template)]
    public string File { get; set; } = "";

    /// <summary>What the link lets people do.</summary>
    [Display(Name = "Lets them")]
    public GraphLinkType Type { get; set; } = GraphLinkType.View;

    /// <summary>Who the link lets in.</summary>
    [Display(Name = "For", Description = "People in the organization, or anyone with the link (when the tenant allows it).")]
    public GraphLinkScope Scope { get; set; } = GraphLinkScope.Organization;

    /// <summary>The value the link goes into.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "link";
}

/// <summary>Makes a sharing link to a file or folder.</summary>
[NodeType("OneDrive and SharePoint: Share link", Key = "microsoft-365.share-link", Category = "OneDrive and SharePoint",
    Description = "Makes a link to a file or folder, to view or edit, for the organization or anyone with it.")]
public sealed class GraphShareLinkNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : GraphNode<GraphShareLinkSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunGraphAsync(NodeContext context)
    {
        var (drive, id) = Target(context, Settings.File);
        var type = Settings.Type == GraphLinkType.Edit ? "edit" : "view";
        var scope = Settings.Scope == GraphLinkScope.Anyone ? "anonymous" : "organization";
        if (DryRun)
            return Success($"{(type == "edit" ? "An" : "A")} {type} link to {id} would be made (an Execute step makes nothing).");
        using var client = Client();
        var link = await client.CreateLinkAsync(drive, id, type, scope, context.Cancellation);
        context.State.Set(Settings.Into, link);
        return Success($"Made {(type == "edit" ? "an" : "a")} {type} link for {(scope == "anonymous" ? "anyone with it" : "the organization")}.");
    }
}

/// <summary>The Set SharePoint columns node's settings.</summary>
public sealed class GraphSetColumnsSettings : GraphNodeSettings
{
    /// <summary>The file or folder.</summary>
    [Required, Display(Name = "File id", Description = "The file or folder in a SharePoint library."), Picks(SettingPicks.Template)]
    public string File { get; set; } = "";

    /// <summary>The columns to set, by their internal names.</summary>
    [Picks(SettingPicks.Pairs)]
    [Display(Name = "Columns", Description = "Each column by its internal name, and its value from text or {{ }}. Numbers and true/false are sent as such; an empty value clears the column.")]
    public List<NamedValue> Columns { get; set; } = [];

    /// <summary>The value the columns go into, as they are after.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "columns";
}

/// <summary>Sets a SharePoint file's or folder's columns (its list item's fields).</summary>
[NodeType("OneDrive and SharePoint: Set columns", Key = "microsoft-365.set-columns", Category = "OneDrive and SharePoint",
    Description = "Sets a SharePoint file's or folder's columns, such as its metadata, by their internal names.")]
public sealed class GraphSetColumnsNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : GraphNode<GraphSetColumnsSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunGraphAsync(NodeContext context)
    {
        var (drive, id) = Target(context, Settings.File);
        var fields = new JsonObject();
        foreach (var column in Settings.Columns.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
            fields[column.Name.Trim()] = Value(Render(context, column.Value));
        if (fields.Count == 0)
            return Failure("Name a column to set.");
        if (DryRun)
            return Success($"{fields.Count} column{(fields.Count == 1 ? "" : "s")} would be set (an Execute step sets nothing).");
        using var client = Client();
        var now = await client.SetFieldsAsync(drive, id, fields, context.Cancellation);
        context.State.Set(Settings.Into, now);
        return Success($"Set {string.Join(", ", fields.Select(f => f.Key))}.");
    }

    /// <summary>A column's value: a number or true/false as such, nothing for empty, else the text.</summary>
    internal static JsonNode? Value(string text)
    {
        if (text.Length == 0)
            return null;
        if (text is "true" or "false")
            return JsonValue.Create(text == "true");
        if (decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            && !(text.Length > 1 && text[0] == '0' && text[1] != '.'))
            return JsonValue.Create(number);
        return JsonValue.Create(text);
    }
}
