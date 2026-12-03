using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Integrations;

namespace Ternary.Gears.Pipelines.Data;

/// <summary>
/// The environment's file catalog, as the Storage nodes use it (File-Storage-Plan S4 step 2): App
/// files and the storages in <c>.gears/storage.json</c> this host can open, from where its Vault
/// says each one is. The Worker opens them from the definitions it was built with; the server from
/// the environment's commit.
/// </summary>
public interface IGearsStorages
{
    /// <summary>The catalog, the storages by name, and why any of them can't be opened here.</summary>
    Task<EnvironmentCatalog> OpenAsync(CancellationToken token = default);
}

/// <summary>
/// <see cref="IGearsStorages"/> from a storage file and a Vault: the Worker's (its build copies
/// <c>.gears/storage.json</c> beside it), with the storage kinds its integrations give.
/// </summary>
/// <param name="services">Where the integrations' credentials (<see cref="IIntegrationCredentials"/>) and the Vault (<see cref="IGearsSecrets"/>) come from.</param>
/// <param name="openDatabase">Opens the Project Database's file store: App files, and the catalog's records.</param>
/// <param name="registry">The storage kinds this host has.</param>
/// <param name="definitions">Reads the storage file's text; null when there's none.</param>
public sealed class DefinedStorages(IServiceProvider services, Func<IFileStore> openDatabase, IntegrationRegistry registry, Func<string?> definitions)
    : IGearsStorages
{
    /// <summary>Where a Worker's build puts the storage file: <c>gears/storage.json</c> beside it.</summary>
    public static string BesideApp => Path.Combine(AppContext.BaseDirectory, "gears", "storage.json");

    /// <summary>The storages from the file beside the host (<see cref="BesideApp"/>).</summary>
    public static DefinedStorages FromBuild(IServiceProvider services, Func<IFileStore> openDatabase, IntegrationRegistry registry)
        => new(services, openDatabase, registry, () => File.Exists(BesideApp) ? File.ReadAllText(BesideApp) : null);

    public Task<EnvironmentCatalog> OpenAsync(CancellationToken token = default)
    {
        var file = StorageDefinitions.Parse(definitions());
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<FileCatalog>() ?? NullLogger<FileCatalog>.Instance;
        var secrets = services.GetService<IGearsSecrets>();
        Dictionary<string, string> unavailable = new(StringComparer.OrdinalIgnoreCase);
        List<CatalogStorage> opened = [];
        foreach (var storage in file.Storages)
        {
            try
            {
                if (registry.StorageKind(storage.Kind) is null)
                {
                    unavailable[storage.Name] = $"{storage.Name} is a {storage.Kind} storage, and this host has no {storage.Kind} integration.";
                    continue;
                }
                string? value = null;
                try
                {
                    value = secrets?.Reveal(StorageDefinitions.LocationSecret(storage.Name));
                }
                catch (GearsException e) when (e.Error == GearsError.NotFound)
                {
                }
                if (StorageDefinitions.ReadLocation(value) is not { } location)
                {
                    unavailable[storage.Name] = $"{storage.Name} has no location here yet: a Builder sets it on the Storages page.";
                    continue;
                }
                if (!string.Equals(location.Kind, storage.Kind, StringComparison.OrdinalIgnoreCase))
                {
                    unavailable[storage.Name] = $"{storage.Name}'s location is a {location.Kind} one, but it's a {storage.Kind} storage.";
                    continue;
                }
                opened.Add(new CatalogStorage(storage.Name, registry.CreateStorage(storage.Kind, location.Settings, storage.Credential, services)) { ReadOnly = storage.ReadOnly });
            }
            catch (Exception e) when (e is GearsException or TernaryDataException or InvalidOperationException or ArgumentException or IOException
                or UnauthorizedAccessException)
            {
                unavailable[storage.Name] = $"{storage.Name} can't be opened: {e.Message}";
            }
        }
        foreach (var (name, why) in unavailable)
            logger.LogWarning("The storage {Storage} is left out: {Reason}", name, why);
        var readOnly = file.Storages.Where(s => s.ReadOnly).Select(s => s.Name).ToList();
        // Files a scan finds with no type get their storage's folder rules' (S6b step 6).
        var catalog = new FileCatalog(openDatabase, opened, readOnly.Count > 0 ? FileRules.ReadOnly(readOnly) : FileRules.None, logger) { TypeRules = FolderRules.For(file) };
        return Task.FromResult(new EnvironmentCatalog(catalog, file.Storages.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase), unavailable));
    }
}
