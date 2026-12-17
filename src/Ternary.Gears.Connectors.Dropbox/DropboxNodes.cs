using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;
using Expr = Ternary.Gears.Expressions.Expressions;

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>Who a Dropbox shared link lets in.</summary>
public enum DropboxLinkAudience
{
    /// <summary>Anyone with the link.</summary>
    Public,
    /// <summary>People in the team (Dropbox for teams).</summary>
    Team,
    /// <summary>Only people who can open it already.</summary>
    NoOne
}

/// <summary>What a Dropbox shared link lets people do.</summary>
public enum DropboxLinkAccess
{
    /// <summary>View it.</summary>
    Viewer,
    /// <summary>Edit it (for files Dropbox can edit, and folders).</summary>
    Editor
}

/// <summary>The Share link node's settings.</summary>
public sealed class DropboxShareLinkSettings
{
    /// <summary>The Dropbox sign-in.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = DropboxSignInCredentials.Shape)]
    public string Credential { get; set; } = "";

    /// <summary>Where paths start: the person's own Dropbox, or their team's space.</summary>
    [Display(Name = "Space", Description = "Where a path starts: the person's own Dropbox, or their team's space. An id works in either.")]
    public DropboxSpace Space { get; set; } = DropboxSpace.Personal;

    /// <summary>The file or folder: its id or path.</summary>
    [Required, Display(Name = "File", Description = "The file or folder: its id (a Dropbox storage's entries carry it: {{ file.id }}) or its path."), Picks(SettingPicks.Template)]
    public string File { get; set; } = "";

    /// <summary>Who the link lets in.</summary>
    [Display(Name = "For", Description = "Anyone with the link, the team, or only people who can open it already.")]
    public DropboxLinkAudience Audience { get; set; } = DropboxLinkAudience.Public;

    /// <summary>What the link lets people do.</summary>
    [Display(Name = "Lets them")]
    public DropboxLinkAccess Access { get; set; } = DropboxLinkAccess.Viewer;

    /// <summary>The value the link goes into.</summary>
    [Display(Name = "Into")]
    public string Into { get; set; } = "link";
}

/// <summary>Makes a shared link to a Dropbox file or folder, or gives the one it has.</summary>
[NodeType("Dropbox: Share link", Key = "dropbox.share-link", Category = "Dropbox",
    Description = "Makes a shared link to a Dropbox file or folder, for anyone with it, the team, or people who can open it already.")]
public sealed class DropboxShareLinkNode(IConnectorCredentials credentials, IServiceProvider services, NodeRunOptions? options = null)
    : Node<DropboxShareLinkSettings>
{
    /// <inheritdoc/>
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        try
        {
            var file = string.IsNullOrWhiteSpace(Settings.File) ? "" : Expr.Render(Settings.File, Expr.NamesOf(context.State.Values)).Trim();
            if (file.Length == 0)
                return Failure("Name the file or folder: its id or path.");
            if (!DropboxClient.ValidId(file))
                file = "/" + file.Trim('/');
            var audience = Settings.Audience switch { DropboxLinkAudience.Team => "team", DropboxLinkAudience.NoOne => "no_one", _ => "public" };
            var access = Settings.Access == DropboxLinkAccess.Editor ? "editor" : "viewer";
            var who = audience switch { "team" => "the team", "no_one" => "people who can open it already", _ => "anyone with it" };
            if (options?.DryRun == true)
                return Success($"A link to {file} for {who} would be made (an Execute step makes nothing).");
            using var client = DropboxClient.For(credentials.Get<DropboxSignInCredentials>(Settings.Credential), services);
            await DropboxFolderOptions.SpaceAsync(client, Settings.Space.ToString(), context.Cancellation);
            var item = await client.MetadataAsync(file, context.Cancellation);
            if (item is null || item.IsDeleted)
                return Failure($"Dropbox has no {file}, or the sign-in can't see it.");
            var url = await client.ShareAsync(item.Id ?? file, audience, access, context.Cancellation);
            context.State.Set(Settings.Into, new JsonObject { ["url"] = url, ["id"] = item.Id, ["name"] = item.Name, ["path"] = item.PathDisplay });
            return Success($"Shared {item.Name} with a link for {who}.");
        }
        catch (DropboxException e)
        {
            return Failure(e.Message);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException or Expressions.ExpressionException)
        {
            return Failure(e.Message);
        }
    }
}
