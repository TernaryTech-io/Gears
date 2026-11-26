using System.Reflection;
using System.Security.Claims;
using Ternary.Data;
using Ternary.Gears;
using Ternary.Gears.Files;
using Ternary.Gears.Integrations;
using Ternary.Gears.Pipelines.Data;

[assembly: HostingStartup(typeof(GearsApp.Api.GearsStorageStartup))]

namespace GearsApp.Api;

/// <summary>
/// The app's files: App files (the project database's own file store) and the storages on the
/// Studio's Storages page (<c>.gears/storage.json</c>, built with the app), each opened from where
/// the environment's vault says it is (<c>Storage.{name}</c>) and the credential it names. The REST
/// API's <c>files</c> routes go through it (<see cref="IFileCatalog"/>), and code in this app can
/// inject it too: uploads to a storage, in parts, downloads with ranges, links to records.
/// </summary>
/// <remarks>
/// The storage kinds are Gears' own (folders and shares), the integrations shipped with Gears (S3),
/// and the integrations in the project's node projects, which <c>Directory.Build.targets</c>
/// references. A storage whose location isn't set here, or can't be opened, is left out, and the
/// app logs why. Gears owns this file: it's brought up to the current template when the model is saved.
/// </remarks>
public static class GearsStorage
{
    /// <summary>The storage file, as the build copies it beside the app.</summary>
    public static string DefinitionsFile => Path.Combine(AppContext.BaseDirectory, "gears", "storage.json");

    /// <summary>The integrations this app has: the shipped ones and its node projects', named in its assembly's metadata by the build.</summary>
    public static IntegrationRegistry Registry => _registry.Value;

    private static readonly Lazy<IntegrationRegistry> _registry = new(() => IntegrationRegistry.FromAssemblies(Integrations()));

    /// <summary>The app's catalog, for the vault as it is now.</summary>
    public static IFileCatalog Open(IServiceProvider services)
    {
        var vault = services.GetRequiredService<IGearsVault>();
        var logger = services.GetRequiredService<ILogger<FileCatalog>>();
        var file = StorageDefinitions.Parse(File.Exists(DefinitionsFile) ? File.ReadAllText(DefinitionsFile) : null);
        List<CatalogStorage> storages = [];
        foreach (var storage in file.Storages)
        {
            try
            {
                if (StorageDefinitions.ReadLocation(vault.Get(StorageDefinitions.LocationSecret(storage.Name))) is not { } location)
                {
                    logger.LogWarning("The storage {Storage} has no location in this environment's vault, so it's left out.", storage.Name);
                    continue;
                }
                if (!string.Equals(location.Kind, storage.Kind, StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogWarning("The storage {Storage}'s location is a {Kind} one, but it's a {StorageKind} storage, so it's left out.", storage.Name, location.Kind, storage.Kind);
                    continue;
                }
                storages.Add(new CatalogStorage(storage.Name, Registry.CreateStorage(storage.Kind, location.Settings, storage.Credential, services)) { ReadOnly = storage.ReadOnly });
            }
            catch (Exception e) when (e is GearsException or TernaryDataException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The storage {Storage} can't be opened, so it's left out: {Reason}", storage.Name, e.Message);
            }
        }
        var readOnly = file.Storages.Where(s => s.ReadOnly).Select(s => s.Name).ToList();
        var database = services.GetRequiredService<GearsVaultProvider>();
        // Files arriving with no type get their storage's folder rules' (File-Storage-Plan S6b step 6).
        return new FileCatalog(database.OpenFileStore, storages,
            FileRules.All(readOnly.Count > 0 ? FileRules.ReadOnly(readOnly) : FileRules.None, CallerRules(services, database)), logger)
        {
            TypeRules = FolderRules.For(file)
        };
    }

    /// <summary>
    /// The caller's File Category grants (File-Storage-Plan S6b): their role and groups as the
    /// proxy says (<see cref="GearsHost"/>), and this environment's categories and grants, which
    /// Gears keeps beside the vault. None for code with no request, a service key, or a Builder and up.
    /// </summary>
    private static IFileRules CallerRules(IServiceProvider services, GearsVaultProvider database)
    {
        var user = services.GetService<IHttpContextAccessor>()?.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true
            || !Enum.TryParse<Ternary.Gears.Records.ProjectRole>(user.FindFirstValue(ClaimTypes.Role), out var role)
            || role >= Ternary.Gears.Records.ProjectRole.Builder)
            return FileRules.None;
        var categories = new FileCategoriesFile
        {
            Categories = [.. database.Find<GearsFileCategory>(q => q.ToList())
                .Select(c => new FileCategory { Name = c.Category, FileTypes = [.. c.FileTypes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] })]
        };
        var grants = database.Find<GearsFileGrant>(q => q.ToList()).Select(g => (g.Category, new FileGrantView(g.Grantee,
            Enum.TryParse<GranteeKind>(g.GranteeKind, out var kind) ? kind : GranteeKind.Group,
            new FilePermissions(g.See, g.Add, g.Change, g.Move, g.Delete, g.ManageHolds))));
        return CategoryRules.For(new FileCaller(role, [.. user.FindAll(GearsHost.GroupClaim).Select(c => c.Value)]), categories, grants);
    }

    // The build names each integration's assembly in this one's metadata (GearsIntegration).
    private static IEnumerable<Assembly> Integrations()
        => (Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>() ?? [])
            .Where(a => a.Key == "GearsIntegration" && !string.IsNullOrWhiteSpace(a.Value))
            .Select(a => Assembly.Load(new AssemblyName(a.Value!)));
}

/// <summary>The app's vault, as integrations read secrets and credentials.</summary>
internal sealed class GearsVaultSecrets(IGearsVault vault) : IGearsSecrets
{
    public string? Reveal(string name) => vault.Get(name);
}

/// <summary>
/// Registers <see cref="IFileCatalog"/> (for each request, so a changed location is used at once)
/// and the vault as integrations read it. Loaded as a hosting startup, so <c>Program.cs</c> doesn't call it.
/// </summary>
internal sealed class GearsStorageStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
        => builder.ConfigureServices(services =>
        {
            // The request's caller, for the File Category grants.
            services.AddHttpContextAccessor();
            services.AddSingleton<IGearsSecrets, GearsVaultSecrets>();
            services.AddSingleton<IIntegrationCredentials>(provider => new VaultCredentials(provider.GetRequiredService<IGearsSecrets>()));
            services.AddScoped<IFileCatalog>(GearsStorage.Open);
        });
}
