using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Microsoft365;

[assembly: GearsConnector("OneDrive and SharePoint", Key = Microsoft365Connector.Key, Icon = "brand-onedrive",
    Description = "A OneDrive or a SharePoint document library as connected storage, with site, library and folder pickers and nodes.",
    DocsUrl = "https://learn.microsoft.com/graph/api/resources/onedrive")]

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>The OneDrive and SharePoint connector's names.</summary>
public static class Microsoft365Connector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "microsoft-365";

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "Microsoft365";

    /// <summary>The SharePoint site picker's key.</summary>
    public const string Sites = "microsoft-365.sites";

    /// <summary>The drive (document library) picker's key.</summary>
    public const string Drives = "microsoft-365.drives";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "microsoft-365.folders";

    /// <summary>What a node's credential picker takes: any Microsoft shape.</summary>
    public const string CredentialKinds = MicrosoftAppCredentials.Shape + "," + MicrosoftSignInCredentials.Shape + "," + MicrosoftPersonalCredentials.Shape;

    /// <summary>Microsoft Graph's address.</summary>
    public const string ApiUrl = "https://graph.microsoft.com/v1.0/";

    /// <summary>Microsoft Entra ID's sign-in address.</summary>
    public const string LoginUrl = "https://login.microsoftonline.com/";

    /// <summary>What an app asks for: every Graph permission an admin granted it.</summary>
    public const string AppScope = "https://graph.microsoft.com/.default";

    /// <summary>What a sign-in asks for: a refresh token, who's signed in, and the files and sites they can reach.</summary>
    public const string SignInScopes = "offline_access User.Read Files.ReadWrite.All Sites.ReadWrite.All";

    /// <summary>What a personal account's sign-in asks for: a refresh token, who's signed in, and their files (a personal account has no SharePoint).</summary>
    public const string PersonalScopes = "offline_access User.Read Files.ReadWrite.All";

    /// <summary>The tenant personal Microsoft accounts sign in through (Outlook.com, Hotmail, Live).</summary>
    public const string PersonalTenant = "consumers";
}
