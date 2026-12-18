using System.ComponentModel.DataAnnotations;
using Ternary.Data;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>Where a Dropbox storage's paths start.</summary>
public enum DropboxSpace
{
    /// <summary>The signed-in person's own Dropbox.</summary>
    Personal,
    /// <summary>Their team's space (Dropbox for teams), with its team folders.</summary>
    Team
}

/// <summary>Where a Dropbox storage is: a space, and a folder in it.</summary>
public sealed class DropboxLocation
{
    /// <summary>The person's own Dropbox, or their team's space.</summary>
    [Display(Name = "Space", Description = "The signed-in person's own Dropbox, or their team's space (Dropbox for teams), where team folders are.")]
    public DropboxSpace Space { get; set; } = DropboxSpace.Personal;

    /// <summary>The folder the storage keeps to: its id (<c>id:…</c>) or path; empty for all of the space.</summary>
    [Display(Name = "Folder", Description = "Keep to one folder: pick it, or give its path (/Clients/Acme); empty for all of the space."),
     Picks(SettingPicks.Option, Source = DropboxConnector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Delete for good instead of leaving deleted files to Dropbox's recovery window.</summary>
    [Display(Name = "Delete for good", Description = "Delete for good, past Dropbox's recovery window. Only Dropbox for teams allows it.")]
    public bool DeletePermanently { get; set; }
}

/// <summary>A Dropbox folder (or all of a space) as a kind of connected storage.</summary>
public sealed class DropboxStorageCapability : StorageCapability<DropboxLocation, DropboxSignInCredentials>
{
    /// <inheritdoc/>
    public override string Kind => DropboxConnector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "Dropbox";

    /// <inheritdoc/>
    public override string? Description => "A Dropbox folder, or all of it, in someone's own space or their team's, with their sign-in.";

    /// <inheritdoc/>
    public override IStorageProvider Create(DropboxLocation settings, DropboxSignInCredentials credentials, IServiceProvider services)
        => new DropboxStorageProvider(DropboxClient.For(credentials, services), settings);
}
