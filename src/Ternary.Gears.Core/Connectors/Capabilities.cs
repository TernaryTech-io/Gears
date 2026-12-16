using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Ternary.Data;

namespace Ternary.Gears.Connectors;

/// <summary>
/// A <b>capability</b>: a generic thing Gears knows how to use, which a connector provides.
/// This one is file storage: a kind of connected storage (a drive in the File Explorer, a
/// storage Scan and Move nodes work with). Gears finds the public, non-abstract classes
/// implementing it in a connector's assembly, and makes them with no arguments.
/// </summary>
public interface IStorageCapability
{
    /// <summary>The storage kind's key, unique among the kinds Gears knows (<c>S3</c>, <c>SharePoint</c>).</summary>
    string Kind { get; }

    /// <summary>What the Studio calls it.</summary>
    string Name { get; }

    /// <summary>What it's for.</summary>
    string? Description { get; }

    /// <summary>The settings class for a storage's location (its bucket and prefix, its site and library), drawn as a form.</summary>
    Type SettingsType { get; }

    /// <summary>The credentials shape it signs in with; null when it needs none (a folder).</summary>
    Type? CredentialsType { get; }

    /// <summary>The storage, for a location and its credentials.</summary>
    /// <param name="settings">The location, read into <see cref="SettingsType"/>.</param>
    /// <param name="credentials">The credentials, read into <see cref="CredentialsType"/>; null when it needs none.</param>
    /// <param name="services">The run's or the app's services (an HTTP client factory, logging).</param>
    IStorageProvider Create(object settings, object? credentials, IServiceProvider services);

    /// <summary>Whether Gears can make a location of this kind (a managed storage's folder or bucket): <see cref="CreateLocationAsync"/>.</summary>
    bool CanCreate => false;

    /// <summary>Makes the location (the folder, the bucket) when it isn't there, for a storage the app manages.</summary>
    /// <param name="settings">The location, read into <see cref="SettingsType"/>.</param>
    /// <param name="credentials">The credentials, read into <see cref="CredentialsType"/>; null when it needs none.</param>
    /// <param name="services">The run's or the Studio's services.</param>
    /// <param name="token">A token to cancel it.</param>
    /// <returns>Whether it was made: false when it was there already.</returns>
    /// <exception cref="StorageNotSupportedException">The kind can't make its locations (<see cref="CanCreate"/> is false).</exception>
    Task<bool> CreateLocationAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token = default)
        => throw new StorageNotSupportedException($"{Name} storages are made outside Gears.");
}

/// <summary>A storage capability whose location has <typeparamref name="TSettings"/> and that signs in with <typeparamref name="TCredentials"/>.</summary>
public abstract class StorageCapability<TSettings, TCredentials> : IStorageCapability
    where TSettings : class, new()
    where TCredentials : class
{
    /// <inheritdoc/>
    public abstract string Kind { get; }

    /// <inheritdoc/>
    public abstract string Name { get; }

    /// <inheritdoc/>
    public virtual string? Description => null;

    /// <inheritdoc/>
    public Type SettingsType => typeof(TSettings);

    /// <inheritdoc/>
    public Type? CredentialsType => typeof(TCredentials);

    /// <inheritdoc/>
    public virtual bool CanCreate => false;

    /// <inheritdoc/>
    public IStorageProvider Create(object settings, object? credentials, IServiceProvider services)
        => Create((TSettings)settings, (TCredentials)(credentials ?? throw new ArgumentNullException(nameof(credentials))), services);

    /// <inheritdoc cref="IStorageCapability.Create"/>
    public abstract IStorageProvider Create(TSettings settings, TCredentials credentials, IServiceProvider services);

    /// <inheritdoc/>
    public Task<bool> CreateLocationAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token = default)
        => CreateLocationAsync((TSettings)settings, (TCredentials)(credentials ?? throw new ArgumentNullException(nameof(credentials))), services, token);

    /// <inheritdoc cref="IStorageCapability.CreateLocationAsync"/>
    public virtual Task<bool> CreateLocationAsync(TSettings settings, TCredentials credentials, IServiceProvider services, CancellationToken token = default)
        => throw new StorageNotSupportedException($"{Name} storages are made outside Gears.");
}

/// <summary>A storage capability whose location has <typeparamref name="TSettings"/> and that needs no credentials.</summary>
public abstract class StorageCapability<TSettings> : IStorageCapability where TSettings : class, new()
{
    /// <inheritdoc/>
    public abstract string Kind { get; }

    /// <inheritdoc/>
    public abstract string Name { get; }

    /// <inheritdoc/>
    public virtual string? Description => null;

    /// <inheritdoc/>
    public Type SettingsType => typeof(TSettings);

    /// <inheritdoc/>
    public Type? CredentialsType => null;

    /// <inheritdoc/>
    public virtual bool CanCreate => false;

    /// <inheritdoc/>
    public IStorageProvider Create(object settings, object? credentials, IServiceProvider services) => Create((TSettings)settings, services);

    /// <inheritdoc cref="IStorageCapability.Create"/>
    public abstract IStorageProvider Create(TSettings settings, IServiceProvider services);

    /// <inheritdoc/>
    public Task<bool> CreateLocationAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token = default)
        => CreateLocationAsync((TSettings)settings, services, token);

    /// <inheritdoc cref="IStorageCapability.CreateLocationAsync"/>
    public virtual Task<bool> CreateLocationAsync(TSettings settings, IServiceProvider services, CancellationToken token = default)
        => throw new StorageNotSupportedException($"{Name} storages are made outside Gears.");
}

/// <summary>A folder or share's location.</summary>
public sealed class PathStorageSettings
{
    /// <summary>The folder: a local path, or a UNC path (<c>\\server\share\folder</c>), as the machine using it reaches it.</summary>
    [Required, Display(Name = "Folder", Description = @"A local folder, or a share as the server and the Worker reach it: \\server\share\folder on Windows; on Linux, the folder it's mounted at.")]
    public string Root { get; set; } = "";

    /// <summary>Make the folder when it isn't there (a managed storage).</summary>
    [Display(Name = "Make the folder", Description = "Make it when it isn't there, for a storage the app manages.")]
    public bool CreateRoot { get; set; }

    /// <summary>Follow links and junctions inside it.</summary>
    [Display(Name = "Follow links", Description = "Follow symbolic links and junctions inside the folder; they can point outside it.")]
    public bool FollowLinks { get; set; }
}

/// <summary>Gears' own storage kind for folders and shares (<see cref="PathStorageProvider"/>): built in, with no connector.</summary>
public sealed class PathStorageCapability : StorageCapability<PathStorageSettings>
{
    /// <summary>The kind's key.</summary>
    public const string StorageKind = PathStorageProvider.StorageKind;

    /// <inheritdoc/>
    public override string Kind => StorageKind;

    /// <inheritdoc/>
    public override string Name => "Folder or share";

    /// <inheritdoc/>
    public override string? Description => "A folder on the server or a network share.";

    /// <inheritdoc/>
    public override IStorageProvider Create(PathStorageSettings settings, IServiceProvider services)
    {
        if (ShareNotOpenedHere(settings.Root) is { } problem)
            throw new FileStorageException(problem);
        return new PathStorageProvider(settings.Root, new PathStorageOptions { CreateRoot = settings.CreateRoot, FollowLinks = settings.FollowLinks });
    }

    /// <summary>
    /// What's wrong with <paramref name="root"/> when it names a share (<c>\\server\share</c>,
    /// <c>//server/share</c>, <c>smb://server/share</c>) on a machine that doesn't open share paths:
    /// any but Windows, where a share is mounted at a folder first. <c>null</c> when it's fine.
    /// </summary>
    internal static string? ShareNotOpenedHere(string? root, bool? windows = null)
    {
        if (windows ?? OperatingSystem.IsWindows())
            return null;
        var path = root?.Trim() ?? "";
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal)
            && !path.StartsWith("smb:", StringComparison.OrdinalIgnoreCase))
            return null;
        return $"{(OperatingSystem.IsLinux() ? "Linux" : "This system")} doesn't open share paths like {path}: "
            + "use the folder where the share is mounted (such as /mnt/share), or SMB storage, which signs in to the share itself.";
    }

    /// <inheritdoc/>
    public override bool CanCreate => true;

    /// <inheritdoc/>
    public override Task<bool> CreateLocationAsync(PathStorageSettings settings, IServiceProvider services, CancellationToken token = default)
    {
        if (ShareNotOpenedHere(settings.Root) is { } problem)
            throw new GearsException(GearsError.Validation, problem);
        if (string.IsNullOrWhiteSpace(settings.Root) || !System.IO.Path.IsPathFullyQualified(settings.Root))
            throw new GearsException(GearsError.Validation, $"The folder {settings.Root} isn't a full path: give a drive or a share.");
        if (Directory.Exists(settings.Root))
            return Task.FromResult(false);
        Directory.CreateDirectory(settings.Root);
        return Task.FromResult(true);
    }
}

/// <summary>
/// A source of pick-list values for settings: a connector's buckets, sites, libraries or
/// folders, read from the outside system with a credential. A setting uses one with
/// <c>[Picks(SettingPicks.Option, Source = "…")]</c>. Gears finds the public, non-abstract classes
/// implementing it in a connector's assembly, and makes them with no arguments.
/// </summary>
public interface IConnectorOptions
{
    /// <summary>The source's key, unique among the sources Gears knows: the connector's key, a dot, and a name (<c>s3.buckets</c>).</summary>
    string Key { get; }

    /// <summary>One page of values.</summary>
    /// <param name="request">The settings so far, what's typed to filter by, and the page.</param>
    /// <param name="services">The run's or the Studio's services: <see cref="IConnectorCredentials"/> among them.</param>
    /// <param name="token">A token to cancel the call.</param>
    Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token);
}

/// <summary>What an options source is asked for.</summary>
/// <param name="Settings">The form's settings so far (a credential, a bucket), by their JSON names.</param>
/// <param name="Filter">What's typed, to filter by; null for everything.</param>
/// <param name="Cursor">The previous page's cursor; null for the first.</param>
public sealed record OptionsRequest(JsonObject Settings, string? Filter = null, string? Cursor = null);

/// <summary>A value to pick.</summary>
/// <param name="Value">What the setting holds.</param>
/// <param name="Label">What the picker shows.</param>
/// <param name="Description">More about it.</param>
public sealed record OptionItem(string Value, string Label, string? Description = null);

/// <summary>One page of values.</summary>
/// <param name="Items">The values.</param>
/// <param name="Cursor">What to pass for the next page; null on the last.</param>
public sealed record OptionsPage(IReadOnlyList<OptionItem> Items, string? Cursor = null);
