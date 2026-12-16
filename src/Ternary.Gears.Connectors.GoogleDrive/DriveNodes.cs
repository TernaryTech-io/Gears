using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Expr = Ternary.Gears.Expressions.Expressions;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>What the Google Drive nodes share: the credential, settings with <c>{{ }}</c> worked out per item, and a client.</summary>
public abstract class DriveNode<TSettings>(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options)
    : Node<TSettings> where TSettings : DriveNodeSettings, new()
{
    /// <summary>Whether it's an Execute step, which changes nothing.</summary>
    protected bool DryRun => options?.DryRun == true;

    /// <summary>A client for the node's credential.</summary>
    protected GoogleDriveClient Client() => GoogleDriveClient.For(credentials.Get<IGoogleCredentials>(Settings.Credential), services);

    /// <summary>A setting's text with its <c>{{ }}</c> worked out for the item.</summary>
    protected static string Render(NodeContext context, string? text)
        => string.IsNullOrWhiteSpace(text) ? "" : Expr.Render(text, Expr.NamesOf(context.State.Values)).Trim();

    /// <inheritdoc/>
    public sealed override async Task<NodeResult> RunAsync(NodeContext context)
    {
        try
        {
            return await RunDriveAsync(context);
        }
        catch (GoogleDriveException e)
        {
            return Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or Expressions.ExpressionException)
        {
            return Failure(e.Message);
        }
    }

    /// <summary>What the node does; Drive's refusals become the node's failure.</summary>
    protected abstract Task<NodeResult> RunDriveAsync(NodeContext context);

    /// <summary>A file's details as the nodes put them in an item.</summary>
    protected static JsonObject Describe(DriveFile file) => new()
    {
        ["id"] = file.Id,
        ["name"] = file.Name,
        ["mimeType"] = file.MimeType,
        ["isFolder"] = file.IsFolder,
        ["size"] = file.Size,
        ["modifiedTime"] = file.ModifiedTime,
        ["folder"] = file.Parents?.FirstOrDefault(),
        ["webViewLink"] = file.WebViewLink
    };
}

/// <summary>What every Google Drive node's settings have.</summary>
public abstract class DriveNodeSettings
{
    /// <summary>The Google credential.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = GoogleDriveConnector.CredentialKinds)]
    public string Credential { get; set; } = "";
}

/// <summary>The Find files node's settings.</summary>
public sealed class FindFilesSettings : DriveNodeSettings
{
    /// <summary>The folder to look in.</summary>
    [Display(Name = "Folder id", Description = "The folder to look in (not its subfolders); empty for anywhere the credential sees."), Picks(SettingPicks.Template)]
    public string? Folder { get; set; }

    /// <summary>Text the names have in them.</summary>
    [Display(Name = "Name has", Description = "Only files whose names have this in them."), Picks(SettingPicks.Template)]
    public string? NameContains { get; set; }

    /// <summary>A MIME type the files have.</summary>
    [Display(Name = "Type", Description = "Only files of this MIME type: application/pdf, application/vnd.google-apps.document.")]
    public string? MimeType { get; set; }

    /// <summary>The most files to find.</summary>
    [Display(Name = "At most")]
    public int Limit { get; set; } = 100;

    /// <summary>The value the files go into.</summary>
    [Display(Name = "Into", Description = "The value the list of files goes into: each with its id, name, type, size, folder and link.")]
    public string Into { get; set; } = "files";
}

/// <summary>Finds files by folder, name and type, newest first, into a list on the item.</summary>
[NodeType("Google Drive: Find files", Key = "google-drive.find", Category = "Google Drive",
    Description = "Finds files in a folder, or anywhere, by name and type, newest first, into a list on the item.")]
public sealed class FindFilesNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : DriveNode<FindFilesSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunDriveAsync(NodeContext context)
    {
        List<string> terms = ["trashed = false"];
        if (Render(context, Settings.Folder) is { Length: > 0 } folder)
            terms.Add($"'{GoogleDriveClient.Escape(folder)}' in parents");
        if (Render(context, Settings.NameContains) is { Length: > 0 } name)
            terms.Add($"name contains '{GoogleDriveClient.Escape(name)}'");
        if (!string.IsNullOrWhiteSpace(Settings.MimeType))
            terms.Add($"mimeType = '{GoogleDriveClient.Escape(Settings.MimeType.Trim())}'");
        var limit = Math.Clamp(Settings.Limit, 1, 10_000);
        using var client = Client();
        var found = new JsonArray();
        string? page = null;
        do
        {
            var list = await client.ListAsync(string.Join(" and ", terms), null, page, Math.Min(1000, limit - found.Count), "modifiedTime desc", context.Cancellation);
            foreach (var file in list.Files.Take(limit - found.Count))
                found.Add(Describe(file));
            page = list.NextPageToken;
        }
        while (page != null && found.Count < limit);
        context.State.Set(Settings.Into, found);
        return Success($"Found {found.Count} file{(found.Count == 1 ? "" : "s")}.");
    }
}

/// <summary>The Export as PDF node's settings.</summary>
public sealed class ExportPdfSettings : DriveNodeSettings
{
    /// <summary>The Google file to export.</summary>
    [Required, Display(Name = "File id", Description = "A Google Doc, Sheet, Slides or Drawing."), Picks(SettingPicks.Template)]
    public string File { get; set; } = "";

    /// <summary>The folder the PDF goes in.</summary>
    [Display(Name = "Folder id", Description = "Where the PDF goes; empty for the file's own folder."), Picks(SettingPicks.Template)]
    public string? Folder { get; set; }

    /// <summary>The PDF's name.</summary>
    [Display(Name = "Name", Description = "The PDF's name; empty for the file's, with .pdf."), Picks(SettingPicks.Template)]
    public string? Name { get; set; }

    /// <summary>The value the PDF's details go into.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "pdf";
}

/// <summary>Exports a Google Doc, Sheet, Slides or Drawing as a PDF, saved in Drive.</summary>
[NodeType("Google Drive: Export as PDF", Key = "google-drive.export-pdf", Category = "Google Drive",
    Description = "Saves a PDF of a Google Doc, Sheet, Slides or Drawing in Drive: next to it, or in a folder.")]
public sealed class ExportPdfNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : DriveNode<ExportPdfSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunDriveAsync(NodeContext context)
    {
        using var client = Client();
        var id = Render(context, Settings.File);
        var file = await client.GetAsync(id, context.Cancellation);
        if (file is null || file.Trashed)
            return Failure($"Google Drive has no file {id}, or the credential can't see it.");
        if (!file.IsGoogleFile || file.MimeType == GoogleDriveClient.ShortcutType)
            return Failure($"{file.Name} isn't a Google Doc, Sheet, Slides or Drawing: only Google's own files export.");
        var folder = Render(context, Settings.Folder) is { Length: > 0 } f ? f : file.Parents?.FirstOrDefault()
            ?? throw new GoogleDriveException(System.Net.HttpStatusCode.BadRequest, null, $"{file.Name} has no folder: give one.");
        var name = Render(context, Settings.Name) is { Length: > 0 } n ? n : file.Name + ".pdf";
        if (DryRun)
            return Success($"{name} would be saved (an Execute step saves nothing).");
        await using var pdf = await client.ExportAsync(file.Id, "application/pdf", context.Cancellation);
        var saved = await client.UploadAsync(null, new JsonObject { ["name"] = name, ["parents"] = new JsonArray(folder), ["mimeType"] = "application/pdf" },
            pdf, "application/pdf", null, context.Cancellation);
        context.State.Set(Settings.Into, Describe(saved));
        return Success($"Saved {saved.Name}.");
    }
}

/// <summary>What someone may do with a shared file.</summary>
public enum DriveShareRole
{
    /// <summary>Read it.</summary>
    Reader,
    /// <summary>Read and comment.</summary>
    Commenter,
    /// <summary>Change it.</summary>
    Writer
}

/// <summary>The Share node's settings.</summary>
public sealed class ShareFileSettings : DriveNodeSettings
{
    /// <summary>The file or folder.</summary>
    [Required, Display(Name = "File id", Description = "The file or folder to share."), Picks(SettingPicks.Template)]
    public string File { get; set; } = "";

    /// <summary>Who to share it with.</summary>
    [Required, Display(Name = "With", Description = "Their email."), Picks(SettingPicks.Template)]
    public string Email { get; set; } = "";

    /// <summary>What they may do.</summary>
    [Display(Name = "Role")]
    public DriveShareRole Role { get; set; } = DriveShareRole.Reader;

    /// <summary>Whether Google emails them.</summary>
    [Display(Name = "Email them", Description = "Google emails them a link.")]
    public bool Notify { get; set; } = true;

    /// <summary>The email's message.</summary>
    [Display(Name = "Message"), Picks(SettingPicks.Template)]
    public string? Message { get; set; }
}

/// <summary>Shares a file or folder with someone.</summary>
[NodeType("Google Drive: Share", Key = "google-drive.share", Category = "Google Drive",
    Description = "Shares a file or folder with someone, as a reader, commenter or writer.")]
public sealed class ShareFileNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : DriveNode<ShareFileSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunDriveAsync(NodeContext context)
    {
        var id = Render(context, Settings.File);
        var email = Render(context, Settings.Email);
        if (id.Length == 0 || email.Length == 0)
            return Failure("Name the file and who to share it with.");
        var role = Settings.Role.ToString().ToLowerInvariant();
        if (DryRun)
            return Success($"{id} would be shared with {email} as a {role} (an Execute step shares nothing).");
        using var client = Client();
        await client.ShareAsync(id, email, role, Settings.Notify, Render(context, Settings.Message), context.Cancellation);
        return Success($"Shared with {email} as a {role}.");
    }
}

/// <summary>The Create folder node's settings.</summary>
public sealed class CreateFolderSettings : DriveNodeSettings
{
    /// <summary>The folder it goes in.</summary>
    [Required, Display(Name = "In folder id", Description = "The folder (or shared drive) it goes in."), Picks(SettingPicks.Template)]
    public string Parent { get; set; } = "";

    /// <summary>Its name.</summary>
    [Required, Display(Name = "Name"), Picks(SettingPicks.Template)]
    public string Name { get; set; } = "";

    /// <summary>The value the folder's details go into.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "folder";
}

/// <summary>Makes a folder, or finds the one of that name that's there.</summary>
[NodeType("Google Drive: Create folder", Key = "google-drive.create-folder", Category = "Google Drive",
    Description = "Makes a folder, unless there's one of that name already: either way, its details go on the item.")]
public sealed class CreateFolderNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : DriveNode<CreateFolderSettings>(credentials, services, options)
{
    /// <inheritdoc/>
    protected override async Task<NodeResult> RunDriveAsync(NodeContext context)
    {
        var parent = Render(context, Settings.Parent);
        var name = Render(context, Settings.Name);
        if (parent.Length == 0 || name.Length == 0)
            return Failure("Name the folder and where it goes.");
        using var client = Client();
        var there = (await client.ListAsync($"'{GoogleDriveClient.Escape(parent)}' in parents and name = '{GoogleDriveClient.Escape(name)}' and mimeType = '{GoogleDriveClient.FolderType}' and trashed = false",
            null, null, 1, null, context.Cancellation)).Files.FirstOrDefault();
        if (there != null)
        {
            context.State.Set(Settings.Into, Describe(there));
            return Success($"{name} is there already.");
        }
        if (DryRun)
            return Success($"{name} would be made (an Execute step makes nothing).");
        var made = await client.CreateFolderAsync(parent, name, context.Cancellation);
        context.State.Set(Settings.Into, Describe(made));
        return Success($"Made {name}.");
    }
}
