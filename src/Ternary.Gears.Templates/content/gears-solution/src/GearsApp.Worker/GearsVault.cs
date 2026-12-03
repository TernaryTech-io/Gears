// Only ModelLibrary from the models: importing their namespace would let a model's name (Task, say) clash with a framework type.
using ModelLibrary = GearsApp.Models.ModelLibrary;
using Ternary.Data;
using Ternary.Data.GearsProvider;
using Ternary.Gears.Integrations;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Vault;

namespace GearsApp.Worker;

/// <summary>
/// The vault's record interface in the Worker: the environment's secrets and credentials, set on
/// the Studio's Vault page, in the project database's <c>gears_vault</c> table (the app reads the
/// same table). Ternary.Data finds an interface's data source only in its own assembly, so the
/// record, and its data source in <c>GearsVault.Data.cs</c>, live here.
/// </summary>
/// <remarks>Gears owns this file: it's brought up to the current template when the model is saved.</remarks>
public interface IGearsVaultRecord : IRecord;

/// <summary>A secret, as Gears stores it: the value encrypted.</summary>
[DbTable("gears_vault")]
public class GearsVaultSecret : RecordBase, IGearsVaultRecord
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ProtectedValue { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>Registers the environment's vault for node types: its secrets (<see cref="IGearsSecrets"/>) and credentials (<see cref="IIntegrationCredentials"/>).</summary>
public static class GearsVault
{
    /// <summary>
    /// The vault on the project database, decrypted with the environment's key, which Gears gives
    /// the Worker when it starts it (<c>Gears:VaultKey</c>).
    /// </summary>
    public static IServiceCollection AddGearsVault(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = DependenctInjectionExtentions.ReadSettings(configuration, ModelLibrary.DatabaseName);
        settings.Protection.NeverDeleteDatabase = true;
        // Gears makes the table; the project's migrations never touch it.
        settings.Migrations.Enabled = false;
        services.UseGearsProviderDataSource(typeof(IGearsVaultRecord), settings);
        services.AddSingleton<IGearsSecrets>(sp => new StoredSecrets(
            () => [.. sp.GetRequiredService<GearsVaultProvider>().Find<GearsVaultSecret>(q => q.ToList()).Select(s => new StoredSecret(s.Name, s.ProtectedValue))],
            configuration[StoredSecrets.KeySetting]));
        services.AddSingleton<IIntegrationCredentials>(sp => new VaultCredentials(sp.GetRequiredService<IGearsSecrets>()));
        return services;
    }
}
