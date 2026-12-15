using System.ComponentModel.DataAnnotations;
using Ternary.Data;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>Where a Google Drive storage is: a drive, and a folder in it.</summary>
public sealed class DriveLocation
{
    /// <summary>The shared drive's id; empty for My Drive.</summary>
    [Display(Name = "Shared drive", Description = "Empty for My Drive: the signed-in person's, or the service account's own."),
     Picks(SettingPicks.Option, Source = GoogleDriveConnector.Drives)]
    public string Drive { get; set; } = "";

    /// <summary>The folder's id the storage keeps to; empty for the whole drive.</summary>
    [Display(Name = "Folder", Description = "Keep to one folder of the drive; empty for all of it. A service account with no shared drive needs a folder shared with it."),
     Picks(SettingPicks.Option, Source = GoogleDriveConnector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Delete for good instead of moving to the trash.</summary>
    [Display(Name = "Delete for good", Description = "Delete files for good, instead of moving them to Drive's trash. On a shared drive that needs the Manager role.")]
    public bool DeletePermanently { get; set; }
}

/// <summary>Google Drive (My Drive, a shared drive, or a folder of either) as a kind of connected storage.</summary>
public sealed class DriveStorageCapability : StorageCapability<DriveLocation, IGoogleCredentials>
{
    /// <inheritdoc/>
    public override string Kind => GoogleDriveConnector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "Google Drive";

    /// <inheritdoc/>
    public override string? Description => "My Drive, a shared drive, or a folder of either, with a service account or someone's sign-in.";

    /// <inheritdoc/>
    public override IStorageProvider Create(DriveLocation settings, IGoogleCredentials credentials, IServiceProvider services)
        => new DriveStorageProvider(GoogleDriveClient.For(credentials, services), settings);
}
