using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;
using MyConnector.Authentication;
using MyConnector.Functions;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Pipelines;

namespace MyConnector.Storage;

/// <summary>A storage's location on the service: what the Storages page asks for, for each environment.</summary>
public sealed class ServiceStorageSettings
{
    /// <summary>The folder the storage keeps to; empty for all of the account's files.</summary>
    [Display(Name = "Folder", Description = "The folder the storage keeps to; empty for all of it."), Picks(SettingPicks.Option, Source = FolderOptions.Key)]
    public string Folder { get; set; } = "";
}

/// <summary>
/// The service as a kind of connected storage: it's listed on the Storages page, its storages are
/// drives in the File Explorer, and Scan and Move nodes work with them.
/// </summary>
public sealed class ServiceStorage : StorageCapability<ServiceStorageSettings, ServiceCredentials>
{
    /// <summary>The storage kind's key, which <c>.gears/storage.json</c> names.</summary>
    public const string StorageKind = "my-connector";

    /// <inheritdoc/>
    public override string Kind => StorageKind;

    /// <inheritdoc/>
    public override string Name => "MyConnector";

    /// <inheritdoc/>
    public override string? Description => "Files on MyConnector.";

    /// <inheritdoc/>
    public override IStorageProvider Create(ServiceStorageSettings settings, ServiceCredentials credentials, IServiceProvider services)
        => new ServiceStorageProvider(new ServiceClient(credentials, (services.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger<ServiceClient>(),
            services.GetService(typeof(HttpMessageHandler)) as HttpMessageHandler), string.IsNullOrWhiteSpace(settings.Folder) ? null : settings.Folder);
}
