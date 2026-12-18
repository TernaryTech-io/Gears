using System.ComponentModel.DataAnnotations;
using Ternary.Data;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Connectors.Box;

/// <summary>Where a Box storage is: a folder, or all of the account's files.</summary>
public sealed class BoxLocation
{
    /// <summary>The folder's id the storage keeps to; empty (or 0) for All Files.</summary>
    [Display(Name = "Folder", Description = "Keep to one folder; empty for All Files. An app's service account sees only folders shared with it, so pick one of those."),
     Picks(SettingPicks.Option, Source = BoxConnector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Delete for good instead of moving to the trash.</summary>
    [Display(Name = "Delete for good", Description = "Delete files and folders for good, past Box's trash.")]
    public bool DeletePermanently { get; set; }
}

/// <summary>A Box folder (or all of an account's files) as a kind of connected storage.</summary>
public sealed class BoxStorageCapability : StorageCapability<BoxLocation, IBoxCredentials>
{
    /// <inheritdoc/>
    public override string Kind => BoxConnector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "Box";

    /// <inheritdoc/>
    public override string? Description => "A Box folder, or all of an account's files, with a Box app or someone's sign-in.";

    /// <inheritdoc/>
    public override IStorageProvider Create(BoxLocation settings, IBoxCredentials credentials, IServiceProvider services)
        => new BoxStorageProvider(BoxClient.For(credentials, services), settings);
}
