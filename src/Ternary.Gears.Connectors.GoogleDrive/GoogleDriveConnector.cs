using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.GoogleDrive;

[assembly: GearsConnector("Google Drive", Key = GoogleDriveConnector.Key, Icon = "brand-google-drive",
    Description = "My Drive, shared drives and folders as connected storage, with drive and folder pickers and nodes.",
    DocsUrl = "https://developers.google.com/workspace/drive/api/guides/about-sdk")]

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>The Google Drive connector's names.</summary>
public static class GoogleDriveConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "google-drive";

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "GoogleDrive";

    /// <summary>The shared drive picker's key.</summary>
    public const string Drives = "google-drive.drives";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "google-drive.folders";

    /// <summary>What a node's credential picker takes: either Google shape.</summary>
    public const string CredentialKinds = GoogleServiceAccountCredentials.Shape + "," + GoogleSignInCredentials.Shape;

    /// <summary>The scope the connector asks for: all of the files the credential can see.</summary>
    public const string DriveScope = "https://www.googleapis.com/auth/drive";

    /// <summary>Drive's API address.</summary>
    public const string ApiUrl = "https://www.googleapis.com/";
}
