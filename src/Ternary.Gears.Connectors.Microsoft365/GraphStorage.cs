using System.ComponentModel.DataAnnotations;
using Ternary.Data;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>Where a OneDrive and SharePoint storage's drive is.</summary>
public enum MicrosoftDriveSource
{
    /// <summary>A SharePoint site's document library.</summary>
    SharePoint,
    /// <summary>A person's OneDrive.</summary>
    OneDrive
}

/// <summary>Where a OneDrive and SharePoint storage is: a drive (a site's library, or someone's OneDrive), and a folder in it.</summary>
public sealed class GraphLocation
{
    /// <summary>A SharePoint library, or a OneDrive.</summary>
    [Display(Name = "Where", Description = "A SharePoint site's document library, or a person's OneDrive.")]
    public MicrosoftDriveSource Where { get; set; } = MicrosoftDriveSource.SharePoint;

    /// <summary>The SharePoint site: its id, or its address.</summary>
    [Display(Name = "Site", Description = "For SharePoint: pick the site, or paste its address (https://contoso.sharepoint.com/sites/team). An app with Sites.Selected can't search, so paste it."),
     Picks(SettingPicks.Option, Source = Microsoft365Connector.Sites), ShownWhen(nameof(Where), MicrosoftDriveSource.SharePoint)]
    public string Site { get; set; } = "";

    /// <summary>Whose OneDrive: a user's email or id; empty for the signed-in person's.</summary>
    [Display(Name = "User", Description = "For OneDrive: whose it is, by email. Empty for the signed-in person's own; an app has none, so it needs one."),
     ShownWhen(nameof(Where), MicrosoftDriveSource.OneDrive)]
    public string User { get; set; } = "";

    /// <summary>The drive's id: one of the site's libraries. A OneDrive is the user's own drive, so it's ignored there.</summary>
    [Display(Name = "Library", Description = "The site's document library; empty for its Documents."),
     Picks(SettingPicks.Option, Source = Microsoft365Connector.Drives), ShownWhen(nameof(Where), MicrosoftDriveSource.SharePoint)]
    public string Drive { get; set; } = "";

    /// <summary>The folder's id the storage keeps to; empty for the whole drive.</summary>
    [Display(Name = "Folder", Description = "Keep to one folder of the library or OneDrive; empty for all of it."),
     Picks(SettingPicks.Option, Source = Microsoft365Connector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Delete for good instead of moving to the recycle bin.</summary>
    [Display(Name = "Delete for good", Description = "Delete files for good, past the recycle bin (not for personal OneDrives).")]
    public bool DeletePermanently { get; set; }
}

/// <summary>A OneDrive or a SharePoint document library (or a folder of either) as a kind of connected storage.</summary>
public sealed class GraphStorageCapability : StorageCapability<GraphLocation, IMicrosoftCredentials>
{
    /// <inheritdoc/>
    public override string Kind => Microsoft365Connector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "OneDrive and SharePoint";

    /// <inheritdoc/>
    public override string? Description => "A SharePoint document library or a OneDrive, or a folder of either, with an Entra ID app or someone's sign-in.";

    /// <inheritdoc/>
    public override IStorageProvider Create(GraphLocation settings, IMicrosoftCredentials credentials, IServiceProvider services)
        => new GraphStorageProvider(GraphClient.For(credentials, services), settings, credentials is MicrosoftAppCredentials, credentials is MicrosoftPersonalCredentials);
}
