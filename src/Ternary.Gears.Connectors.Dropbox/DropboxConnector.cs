using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Dropbox;

[assembly: GearsConnector("Dropbox", Key = DropboxConnector.Key, Icon = "brand-dropbox",
    Description = "A Dropbox folder, in someone's own space or their team's, as connected storage, with a folder picker and a node.",
    DocsUrl = "https://www.dropbox.com/developers/documentation/http/documentation")]

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>The Dropbox connector's names.</summary>
public static class DropboxConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "dropbox";

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "Dropbox";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "dropbox.folders";

    /// <summary>Dropbox's API address (calls that send and answer JSON).</summary>
    public const string ApiUrl = "https://api.dropboxapi.com/2/";

    /// <summary>Dropbox's content address (uploads and downloads).</summary>
    public const string ContentUrl = "https://content.dropboxapi.com/2/";

    /// <summary>Dropbox's sign-in address.</summary>
    public const string AuthorizeUrl = "https://www.dropbox.com/oauth2/authorize";

    /// <summary>Dropbox's token address.</summary>
    public const string TokenUrl = "https://api.dropboxapi.com/oauth2/token";

    /// <summary>The scopes the connector asks for: the account, files and their content, and sharing.</summary>
    public const string Scopes = "account_info.read files.metadata.read files.metadata.write files.content.read files.content.write sharing.read sharing.write";
}
